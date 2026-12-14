using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Rendering;
using SkiaSharp;

namespace MeteoBarbucha.Desktop.Infrastructure
{
    /// <summary>
    /// Thread-safe in-memory SKBitmap tile cache backed by CuzkTileService (30-day disk cache).
    /// Prefetches Czechia bounding box tiles (z=8: 136..141, 85..88) asynchronously without blocking UI.
    /// </summary>
    public sealed class CuzkTileCacheManager : IDisposable
    {
        private readonly ConcurrentDictionary<(CuzkBasemapLayer Layer, int Z, int X, int Y), SKBitmap> _tiles = new();
        private bool _disposed;

        public IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> GetSnapshot(CuzkMapStyle style, int z = 8)
        {
            var layer = style == CuzkMapStyle.Ortofoto ? CuzkBasemapLayer.OrtofotoWm : CuzkBasemapLayer.ZtmWm;
            var dict = new Dictionary<(int Z, int X, int Y), SKBitmap>();
            foreach (var kv in _tiles)
            {
                if (kv.Key.Layer == layer && kv.Key.Z == z && kv.Value != null && kv.Value.Handle != IntPtr.Zero)
                    dict[(kv.Key.Z, kv.Key.X, kv.Key.Y)] = kv.Value;
            }
            return dict;
        }

        public async Task<int> EnsureCzechiaTilesAsync(CuzkMapStyle style, int z = 8, CancellationToken ct = default)
        {
            if (_disposed) return 0;
            var layer = style == CuzkMapStyle.Ortofoto ? CuzkBasemapLayer.OrtofotoWm : CuzkBasemapLayer.ZtmWm;
            var (x0, y0) = CuzkTileService.LatLonToTile(CzechMapSkiaRenderer.ViewMaxLat, CzechMapSkiaRenderer.ViewMinLon, z);
            var (x1, y1) = CuzkTileService.LatLonToTile(CzechMapSkiaRenderer.ViewMinLat, CzechMapSkiaRenderer.ViewMaxLon, z);

            int loaded = 0;
            using var sem = new SemaphoreSlim(6);
            var tasks = new List<Task>();

            for (int x = x0; x <= x1; x++)
            {
                for (int y = y0; y <= y1; y++)
                {
                    var key = (layer, z, x, y);
                    if (_tiles.ContainsKey(key)) { loaded++; continue; }

                    int cx = x, cy = y;
                    tasks.Add(Task.Run(async () =>
                    {
                        await sem.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            byte[] png = await CuzkTileService.GetTilePngAsync(layer, z, cx, cy, ct).ConfigureAwait(false);
                            if (png != null && png.Length > 100 && !_disposed)
                            {
                                var bmp = SKBitmap.Decode(png);
                                if (bmp != null)
                                {
                                    if (!_tiles.TryAdd((layer, z, cx, cy), bmp))
                                        bmp.Dispose();
                                    else
                                        Interlocked.Increment(ref loaded);
                                }
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch { }
                        finally { sem.Release(); }
                    }, ct));
                }
            }

            if (tasks.Count > 0)
                await Task.WhenAll(tasks).ConfigureAwait(false);

            return loaded;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var kv in _tiles)
            {
                try { kv.Value?.Dispose(); } catch { }
            }
            _tiles.Clear();
        }
    }
}
