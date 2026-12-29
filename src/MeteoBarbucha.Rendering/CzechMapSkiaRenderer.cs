using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public sealed class CzechMapRenderRequest
    {
        public string ModelKey { get; set; }
        public string ModelDisplayName { get; set; }
        public string RunBadge { get; set; }
        public ForecastResult Forecast { get; set; }
        public Dictionary<string, double?> ValuesByRegion { get; set; }
        public CuzkMapStyle BasemapStyle { get; set; } = CuzkMapStyle.GrayDesaturated;
        public IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> BasemapTiles { get; set; }
        public int TileZoom { get; set; } = 8;
        public double ZoomLevel { get; set; } = 1.0;
        public double PanPxX { get; set; }
        public double PanPxY { get; set; }
        public double PanOffsetLon { get; set; }
        public double PanOffsetLat { get; set; }
        public bool ShowChmiStations { get; set; } = true;
        public bool ShowOrpBorders { get; set; }
        public bool ShowDistrictTowns { get; set; }
        public bool ShowHighways { get; set; }
        public bool ShowHeaderAndLegend { get; set; } = true;
        public SKPoint? HoverScreenPoint { get; set; }
        public string HoverTooltipText { get; set; }
    }

    /// <summary>
    /// GPU/SkiaSharp renderer for Czech Republic meteorological maps with real official
    /// ČÚZK topographic basemap tiles (ZTM_WM / Ortofoto), surrounding countries from
    /// Natural Earth 1:50m, translucent IDW meteorological fields, progressive district/ORP
    /// vector zoom layers, ČHMÚ live station pins, and cs-CZ decimal commas.
    /// </summary>
    public static class CzechMapSkiaRenderer
    {
        public const double ViewMinLon = 11.45;
        public const double ViewMaxLon = 19.55;
        public const double ViewMinLat = 48.10;
        public const double ViewMaxLat = 51.35;

        private static readonly (string Name, double Lon, double Lat, bool IsCountry)[] NeighborLabels =
        {
            ("NĚMECKO", 12.05, 50.86, true),
            ("POLSKO", 16.95, 50.98, true),
            ("SLOVENSKO", 18.42, 48.72, true),
            ("RAKOUSKO", 15.05, 48.35, true),
            ("Drážďany", 13.74, 51.05, false),
            ("Vídeň", 16.37, 48.21, false),
            ("Bratislava", 17.11, 48.15, false),
            ("Vratislav", 17.04, 51.11, false),
            ("Linec", 14.29, 48.31, false)
        };

        // Bounded LRU cache. Images are leased while a draw is in progress so eviction
        // and explicit clears cannot dispose an SKImage currently used by another viewport.
        private sealed class CachedFieldImage
        {
            public string Key;
            public SKImage Image;
            public int ActiveLeases;
            public bool DisposeWhenReleased;
            public LinkedListNode<CachedFieldImage> LruNode;
        }

        private sealed class FieldImageLease : IDisposable
        {
            private CachedFieldImage _entry;

            public SKImage Image => _entry?.Image;

            public FieldImageLease(CachedFieldImage entry) => _entry = entry;

            public void Dispose()
            {
                var entry = Interlocked.Exchange(ref _entry, null);
                if (entry != null) ReleaseFieldImage(entry);
            }
        }

        private static readonly object FieldImageCacheGate = new();
        private static readonly Dictionary<string, CachedFieldImage> FieldImageCache = new(StringComparer.Ordinal);
        private static readonly LinkedList<CachedFieldImage> FieldImageLru = new();
        private const int MaxFieldCacheEntries = 160;
        private const double FieldMinLon = 11.95;
        private const double FieldMaxLon = 19.00;
        private const double FieldMinLat = 48.45;
        private const double FieldMaxLat = 51.12;
        private const int FieldRasterW = 320;
        private const int FieldRasterH = 176;
        private const int IdwGridW = 160;
        private const int IdwGridH = 88;
        private static readonly double[] StaticIdwLonsMetric = BuildStaticIdwLonsMetric();
        private static readonly double[] StaticIdwLats = BuildStaticIdwLats();

        private static double[] BuildStaticIdwLonsMetric()
        {
            double xMinM = FieldMinLon * Math.PI / 180.0;
            double xMaxM = FieldMaxLon * Math.PI / 180.0;
            var arr = new double[IdwGridW];
            for (int x = 0; x < IdwGridW; x++)
                arr[x] = ((xMinM + (x + 0.5) / IdwGridW * (xMaxM - xMinM)) * 180.0 / Math.PI) * 0.646;
            return arr;
        }

        private static double[] BuildStaticIdwLats()
        {
            double yMinM = ColorRamps.MercatorY(FieldMinLat);
            double yMaxM = ColorRamps.MercatorY(FieldMaxLat);
            var arr = new double[IdwGridH];
            for (int y = 0; y < IdwGridH; y++)
            {
                double my = yMaxM - (y + 0.5) / IdwGridH * (yMaxM - yMinM);
                arr[y] = ColorRamps.InverseMercatorY(my);
            }
            return arr;
        }

        // Reusable static fonts (avoids repeated typeface/font allocation per frame)
        private static readonly SKFont FontCityBold = new(SKTypeface.Default, 10.5f) { Embolden = true };
        private static readonly SKFont FontDistrict = new(SKTypeface.Default, 9.5f);
        private static readonly SKFont FontOrp = new(SKTypeface.Default, 8.8f);
        private static readonly SKFont FontCountry = new(SKTypeface.Default, 10f) { Embolden = true };
        private static readonly SKFont FontNeighborCity = new(SKTypeface.Default, 9.5f);
        private static readonly SKFont FontBadgeBold = new(SKTypeface.Default, 11f) { Embolden = true };

        // Pre-projected static Mercator geometries (built ONCE per process -> zero Math.Log/SKPath allocations per frame!)
        private static readonly Lazy<SKPath> StaticKrajeMercatorPath = new(BuildStaticKrajeMercatorPath);
        private static readonly Lazy<SKPath> StaticCzechOuterBorderMercatorPath = new(BuildStaticCzechOuterBorderMercatorPath);
        private static readonly Lazy<List<float[]>> StaticCzechOuterBorderLonLatRings = new(BuildStaticCzechOuterBorderLonLatRings);
        private static readonly Lazy<SKPath> StaticCzechRiversMercatorPath = new(BuildStaticCzechRiversMercatorPath);
        private static readonly Lazy<SKPath> StaticCzechHighwaysMercatorPath = new(BuildStaticCzechHighwaysMercatorPath);
        private static readonly Lazy<SKPath> StaticOrpMercatorPath = new(BuildStaticOrpMercatorPath);
        private static readonly Lazy<SKPath> StaticNeighborBordersMercatorPath = new(BuildStaticNeighborBordersMercatorPath);
        private static readonly Lazy<byte[]> StaticCzechiaRasterMask = new(BuildStaticCzechiaRasterMask);

        internal static IReadOnlyList<float[]> GetCzechOuterBorderLonLatRings() => StaticCzechOuterBorderLonLatRings.Value;

        private const float UnionOpScale = 10000f;

        private static SKPath CreateMercatorPolygonPath(float[] poly, float scale = 1f)
        {
            var path = new SKPath();
            if (poly == null || poly.Length < 6) return path;

            // Keep the source vertices. Fixed world-coordinate thinning distorted shared
            // boundaries at higher zoom levels and made the field mask disagree with the outline.
            path.MoveTo(
                (float)(poly[0] * Math.PI / 180.0) * scale,
                (float)(-ColorRamps.MercatorY(poly[1])) * scale);

            for (int k = 2; k < poly.Length - 1; k += 2)
            {
                path.LineTo(
                    (float)(poly[k] * Math.PI / 180.0) * scale,
                    (float)(-ColorRamps.MercatorY(poly[k + 1])) * scale);
            }

            path.Close();
            return path;
        }

        private static SKPath BuildStaticCzechOuterBorderMercatorPath()
        {
            var union = new SKPath();
            if (CzechGeoData.KrajePolygons == null) return union;

            // Skia SkPathOps uses pixel-scale internal epsilon tolerances (~1e-3).
            // Running SKPathOp.Union directly in tiny Mercator radians (0.21..0.33) numerically
            // collapses and silently drops western/southern Bohemia while creating diagonal slashes.
            // Scaling by 10,000x puts all coordinates into ~2100..3300 space where Union is exact.
            bool hasPolygon = false;
            for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
            {
                using var polygon = CreateMercatorPolygonPath(CzechGeoData.KrajePolygons[i], UnionOpScale);
                if (polygon.IsEmpty) continue;

                if (!hasPolygon)
                {
                    union.AddPath(polygon);
                    hasPolygon = true;
                    continue;
                }

                var next = union.Op(polygon, SKPathOp.Union);
                if (next != null && !next.IsEmpty)
                {
                    union.Dispose();
                    union = next;
                }
                else
                {
                    next?.Dispose();
                    union.AddPath(polygon);
                }
            }

            union.Transform(SKMatrix.CreateScale(1f / UnionOpScale, 1f / UnionOpScale));
            return KeepLargestContour(union);
        }

        private static SKPath KeepLargestContour(SKPath source)
        {
            if (source == null || source.IsEmpty) return source;

            var contours = new List<List<SKPoint>>();
            List<SKPoint> current = null;
            using (var iter = source.CreateRawIterator())
            {
                var pts = new SKPoint[4];
                SKPathVerb verb;
                while ((verb = iter.Next(pts)) != SKPathVerb.Done)
                {
                    switch (verb)
                    {
                        case SKPathVerb.Move:
                            current = new List<SKPoint> { pts[0] };
                            contours.Add(current);
                            break;
                        case SKPathVerb.Line:
                            current?.Add(pts[1]);
                            break;
                        case SKPathVerb.Close:
                            current = null;
                            break;
                    }
                }
            }

            if (contours.Count <= 1) return source;

            List<SKPoint> best = null;
            double bestArea = -1.0;
            foreach (var c in contours)
            {
                if (c.Count < 3) continue;
                double area = 0.0;
                for (int i = 0; i < c.Count; i++)
                {
                    var a = c[i];
                    var b = c[(i + 1) % c.Count];
                    area += (double)a.X * b.Y - (double)b.X * a.Y;
                }
                area = Math.Abs(area) * 0.5;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = c;
                }
            }

            if (best == null) return source;

            var cleaned = new SKPath();
            cleaned.MoveTo(best[0]);
            for (int i = 1; i < best.Count; i++)
                cleaned.LineTo(best[i]);
            cleaned.Close();
            source.Dispose();
            return cleaned;
        }

        private static List<float[]> BuildStaticCzechOuterBorderLonLatRings()
        {
            var rings = new List<float[]>();
            var path = StaticCzechOuterBorderMercatorPath.Value;
            if (path == null || path.IsEmpty) return rings;

            using var iter = path.CreateRawIterator();
            var pts = new SKPoint[4];
            var current = new List<float>(512);
            SKPathVerb verb;
            while ((verb = iter.Next(pts)) != SKPathVerb.Done)
            {
                switch (verb)
                {
                    case SKPathVerb.Move:
                        if (current.Count >= 6) rings.Add(current.ToArray());
                        current.Clear();
                        AddMercPointAsLonLat(current, pts[0]);
                        break;
                    case SKPathVerb.Line:
                        AddMercPointAsLonLat(current, pts[1]);
                        break;
                    case SKPathVerb.Close:
                        if (current.Count >= 6) rings.Add(current.ToArray());
                        current.Clear();
                        break;
                }
            }
            if (current.Count >= 6) rings.Add(current.ToArray());
            return rings;
        }

        private static void AddMercPointAsLonLat(List<float> target, SKPoint merc)
        {
            float lon = (float)(merc.X * 180.0 / Math.PI);
            float lat = (float)ColorRamps.InverseMercatorY(-merc.Y);
            target.Add(lon);
            target.Add(lat);
        }

        private static SKPath BuildStaticCzechRiversMercatorPath()
        {
            var path = new SKPath();
            if (CzechRiversGeoData.MajorRivers == null) return path;
            for (int i = 0; i < CzechRiversGeoData.MajorRivers.Length; i++)
            {
                var river = CzechRiversGeoData.MajorRivers[i];
                if (river == null || river.Length < 4) continue;
                for (int k = 0; k < river.Length - 1; k += 2)
                {
                    float mx = (float)(river[k] * Math.PI / 180.0);
                    float my = (float)(-ColorRamps.MercatorY(river[k + 1]));
                    if (k == 0) path.MoveTo(mx, my);
                    else path.LineTo(mx, my);
                }
            }
            return path;
        }

        private static SKPath BuildStaticCzechHighwaysMercatorPath()
        {
            var path = new SKPath();
            if (CzechHighwaysGeoData.Motorways == null) return path;
            for (int i = 0; i < CzechHighwaysGeoData.Motorways.Length; i++)
            {
                var hw = CzechHighwaysGeoData.Motorways[i];
                if (hw == null || hw.Length < 4) continue;
                for (int k = 0; k < hw.Length - 1; k += 2)
                {
                    float mx = (float)(hw[k] * Math.PI / 180.0);
                    float my = (float)(-ColorRamps.MercatorY(hw[k + 1]));
                    if (k == 0) path.MoveTo(mx, my);
                    else path.LineTo(mx, my);
                }
            }
            return path;
        }

        private static SKPath BuildStaticKrajeMercatorPath()
        {
            var path = new SKPath();
            if (CzechGeoData.KrajePolygons == null) return path;

            foreach (var polygon in CzechGeoData.KrajePolygons)
            {
                using var polygonPath = CreateMercatorPolygonPath(polygon);
                path.AddPath(polygonPath);
            }

            return path;
        }

        private static SKPath BuildStaticOrpMercatorPath()
        {
            var path = new SKPath();
            if (CzechGeoData.OrpPolygons == null) return path;

            foreach (var polygon in CzechGeoData.OrpPolygons)
            {
                using var polygonPath = CreateMercatorPolygonPath(polygon);
                path.AddPath(polygonPath);
            }

            return path;
        }

        private const double NeighborBorderCzechBufferDeg = 0.075;
        private const double NeighborBorderSampleStepDeg = 0.01;
        private const float NeighborBorderMinStepSq = 0.00025f * 0.00025f;

        // A Natural Earth polyline can have two outside vertices whose straight connecting
        // segment crosses Czechia. Test interpolated points along every segment and split the
        // line as it enters/leaves the Czech buffer; filtering source vertices alone is unsafe.
        internal static List<List<(double Lon, double Lat)>> SplitNeighborBorderLine(float[] line)
        {
            var fragments = new List<List<(double Lon, double Lat)>>();
            if (line == null || line.Length < 4)
                return fragments;

            List<(double Lon, double Lat)> current = null;
            for (int k = 0; k < line.Length - 2; k += 2)
            {
                double lon1 = line[k];
                double lat1 = line[k + 1];
                double lon2 = line[k + 2];
                double lat2 = line[k + 3];

                int samples = Math.Max(1, (int)Math.Ceiling(
                    Math.Max(Math.Abs(lon2 - lon1), Math.Abs(lat2 - lat1)) / NeighborBorderSampleStepDeg));

                for (int sample = (k == 0 ? 0 : 1); sample <= samples; sample++)
                {
                    double t = (double)sample / samples;
                    double lon = lon1 + (lon2 - lon1) * t;
                    double lat = lat1 + (lat2 - lat1) * t;

                    if (CzechData.IsNearOrInsideCzechia(lat, lon, NeighborBorderCzechBufferDeg))
                    {
                        current = null;
                        continue;
                    }

                    if (current == null)
                    {
                        current = new List<(double Lon, double Lat)>();
                        fragments.Add(current);
                        current.Add((lon, lat));
                        continue;
                    }

                    var last = current[current.Count - 1];
                    float lastX = (float)(last.Lon * Math.PI / 180.0);
                    float lastY = (float)(-ColorRamps.MercatorY(last.Lat));
                    float nextX = (float)(lon * Math.PI / 180.0);
                    float nextY = (float)(-ColorRamps.MercatorY(lat));
                    float dx = nextX - lastX;
                    float dy = nextY - lastY;
                    if (dx * dx + dy * dy >= NeighborBorderMinStepSq)
                        current.Add((lon, lat));
                }
            }

            fragments.RemoveAll(fragment => fragment.Count < 2);
            return fragments;
        }

        private static SKPath BuildStaticNeighborBordersMercatorPath()
        {
            var path = new SKPath();
            // Use crisp Natural Earth 1:10m non-Czech Central European borders snapped directly
            // to all four Czech tripoints (DE-PL, DE-AT, AT-SK, PL-SK) -> zero gaps, zero coarse double lines.
            var source = CentralEuropeBordersGeoData.NeighborBorders;
            if (source == null) return path;

            for (int i = 0; i < source.Length; i++)
            {
                var line = source[i];
                if (line == null || line.Length < 4) continue;

                double minLon = double.MaxValue, maxLon = double.MinValue;
                double minLat = double.MaxValue, maxLat = double.MinValue;
                for (int k = 0; k < line.Length - 1; k += 2)
                {
                    minLon = Math.Min(minLon, line[k]);
                    maxLon = Math.Max(maxLon, line[k]);
                    minLat = Math.Min(minLat, line[k + 1]);
                    maxLat = Math.Max(maxLat, line[k + 1]);
                }

                if (maxLon < 9.0 || minLon > 22.0 || maxLat < 46.5 || minLat > 53.0)
                    continue;

                path.MoveTo(
                    (float)(line[0] * Math.PI / 180.0),
                    (float)(-ColorRamps.MercatorY(line[1])));

                for (int k = 2; k < line.Length - 1; k += 2)
                {
                    path.LineTo(
                        (float)(line[k] * Math.PI / 180.0),
                        (float)(-ColorRamps.MercatorY(line[k + 1])));
                }
            }

            return path;
        }

        private static byte[] BuildStaticCzechiaRasterMask()
        {
            var mask = new byte[FieldRasterW * FieldRasterH];
            double xMinM = FieldMinLon * Math.PI / 180.0;
            double xMaxM = FieldMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(FieldMinLat);
            double yMaxM = ColorRamps.MercatorY(FieldMaxLat);

            using var bmp = new SKBitmap(FieldRasterW, FieldRasterH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(bmp))
            {
                c.Clear(SKColors.Transparent);
                float sx = (float)(FieldRasterW / (xMaxM - xMinM));
                float sy = (float)(FieldRasterH / (yMaxM - yMinM));
                var mat = SKMatrix.CreateScale(sx, sy);
                mat = SKMatrix.Concat(mat, SKMatrix.CreateTranslation((float)-xMinM, (float)yMaxM));
                c.Concat(mat);
                using var fill = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
                // Fill all 14 Kraje polygons directly (non-zero winding) so 100% of Czechia is always
                // covered without any risk of boolean-union dropout across western/southern Bohemia.
                c.DrawPath(StaticKrajeMercatorPath.Value, fill);
            }

            var raw = new int[FieldRasterW * FieldRasterH];
            Marshal.Copy(bmp.GetPixels(), raw, 0, raw.Length);
            for (int i = 0; i < raw.Length; i++)
                mask[i] = (byte)((raw[i] >> 24) & 0xFF);
            return mask;
        }

        internal static bool IsInsideCzechiaRasterMask(double lon, double lat)
        {
            if (lon < FieldMinLon || lon > FieldMaxLon || lat < FieldMinLat || lat > FieldMaxLat)
                return false;

            double xMinM = FieldMinLon * Math.PI / 180.0;
            double xMaxM = FieldMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(FieldMinLat);
            double yMaxM = ColorRamps.MercatorY(FieldMaxLat);

            int x = (int)Math.Clamp(
                Math.Floor((lon * Math.PI / 180.0 - xMinM) / (xMaxM - xMinM) * FieldRasterW),
                0, FieldRasterW - 1);
            int y = (int)Math.Clamp(
                Math.Floor((yMaxM - ColorRamps.MercatorY(lat)) / (yMaxM - yMinM) * FieldRasterH),
                0, FieldRasterH - 1);

            return StaticCzechiaRasterMask.Value[y * FieldRasterW + x] >= 128;
        }

        public static void ClearFieldCache()
        {
            var dispose = new List<SKImage>();
            lock (FieldImageCacheGate)
            {
                foreach (var entry in FieldImageCache.Values)
                {
                    entry.DisposeWhenReleased = true;
                    if (entry.ActiveLeases == 0 && entry.Image != null)
                    {
                        dispose.Add(entry.Image);
                        entry.Image = null;
                    }
                }

                FieldImageCache.Clear();
                FieldImageLru.Clear();
            }

            foreach (var image in dispose)
                image.Dispose();
        }

        private static void TouchFieldImageCacheEntry(CachedFieldImage entry)
        {
            if (entry.LruNode != null)
                FieldImageLru.Remove(entry.LruNode);

            entry.LruNode = FieldImageLru.AddLast(entry);
        }

        private static void ReleaseFieldImage(CachedFieldImage entry)
        {
            SKImage dispose = null;
            lock (FieldImageCacheGate)
            {
                if (entry.ActiveLeases > 0)
                    entry.ActiveLeases--;

                if (entry.ActiveLeases == 0 && entry.DisposeWhenReleased)
                {
                    dispose = entry.Image;
                    entry.Image = null;
                }
            }

            dispose?.Dispose();
        }

        public static GeoPoint? ScreenToLatLon(
            SKRect bounds,
            double zoomLevel,
            double panPxX,
            double panPxY,
            bool showHeaderAndLegend,
            float screenX,
            float screenY)
        {
            float headerH = showHeaderAndLegend ? 32f : 0f;
            float legendH = showHeaderAndLegend ? 30f : 0f;
            var mapRect = new SKRect(bounds.Left, bounds.Top + headerH, bounds.Right, bounds.Bottom - legendH);
            if (mapRect.Height < 16) mapRect = bounds;
            if (!mapRect.Contains(screenX, screenY)) return null;

            double xMinM = ViewMinLon * Math.PI / 180.0;
            double xMaxM = ViewMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(ViewMinLat);
            double yMaxM = ColorRamps.MercatorY(ViewMaxLat);
            double zoom = Math.Max(1.0, Math.Min(8.0, zoomLevel));
            double scale = Math.Min((mapRect.Width - 6.0) / (xMaxM - xMinM), (mapRect.Height - 6.0) / (yMaxM - yMinM)) * zoom;
            double cxM = ((ViewMinLon + ViewMaxLon) * 0.5) * Math.PI / 180.0;
            double cyM = ColorRamps.MercatorY((ViewMinLat + ViewMaxLat) * 0.5);

            double lon = ((screenX - (mapRect.MidX + panPxX)) / scale + cxM) * 180.0 / Math.PI;
            double my = cyM - (screenY - (mapRect.MidY + panPxY)) / scale;
            double lat = ColorRamps.InverseMercatorY(my);
            if (lon < 10.5 || lon > 20.5 || lat < 47.5 || lat > 52.0) return null;
            return new GeoPoint((float)lon, (float)lat);
        }

        public static SKBitmap RenderToBitmap(int width, int height, CzechMapRenderRequest req)
        {
            int w = Math.Max(64, width);
            int h = Math.Max(64, height);
            var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            Render(canvas, new SKRect(0, 0, w, h), req);
            return bmp;
        }

        public static void Render(SKCanvas canvas, SKRect bounds, CzechMapRenderRequest req)
        {
            if (canvas == null || bounds.Width < 16 || bounds.Height < 16) return;
            req ??= new CzechMapRenderRequest();

            float headerH = req.ShowHeaderAndLegend ? 32f : 0f;
            float legendH = req.ShowHeaderAndLegend ? 30f : 0f;
            var mapRect = new SKRect(bounds.Left, bounds.Top + headerH, bounds.Right, bounds.Bottom - legendH);
            if (mapRect.Height < 16) mapRect = bounds;

            // Unified clean ČHMÚ-style vector basemap (#E4E9EF surrounding countries, #F9FBFD Czechia)
            using (var bg = new SKPaint { Color = new SKColor(228, 233, 239), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            // Conformal Web Mercator projection
            double xMinM = ViewMinLon * Math.PI / 180.0;
            double xMaxM = ViewMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(ViewMinLat);
            double yMaxM = ColorRamps.MercatorY(ViewMaxLat);
            double spanX = xMaxM - xMinM;
            double spanY = yMaxM - yMinM;
            double zoom = Math.Max(1.0, Math.Min(8.0, req.ZoomLevel));
            double scale = Math.Min((mapRect.Width - 6.0) / spanX, (mapRect.Height - 6.0) / spanY) * zoom;
            double cxM = ((ViewMinLon + ViewMaxLon) * 0.5 + req.PanOffsetLon) * Math.PI / 180.0;
            double cyM = ColorRamps.MercatorY((ViewMinLat + ViewMaxLat) * 0.5 + req.PanOffsetLat);
            double originX = mapRect.MidX + req.PanPxX;
            double originY = mapRect.MidY + req.PanPxY;

            SKPoint Project(double lon, double lat)
            {
                float px = (float)(originX + (lon * Math.PI / 180.0 - cxM) * scale);
                float py = (float)(originY - (ColorRamps.MercatorY(lat) - cyM) * scale);
                return new SKPoint(px, py);
            }

            canvas.Save();
            canvas.ClipRect(mapRect);

            // Subtle lat/lon reference graticule
            using (var gridPaint = new SKPaint { Color = new SKColor(148, 163, 184, 38), StrokeWidth = 0f, Style = SKPaintStyle.Stroke })
            {
                for (int lon = 12; lon <= 19; lon++)
                {
                    float x = Project(lon, 49.8).X;
                    canvas.DrawLine(x, mapRect.Top, x, mapRect.Bottom, gridPaint);
                }
                for (double lat = 48.5; lat <= 51.5; lat += 0.5)
                {
                    float y = Project(15.5, lat).Y;
                    canvas.DrawLine(mapRect.Left, y, mapRect.Right, y, gridPaint);
                }
            }

            // Build single affine transform from Mercator (xM, -yM) to screen pixels
            var mercToScreen = SKMatrix.CreateTranslation((float)originX, (float)originY);
            mercToScreen = SKMatrix.Concat(mercToScreen, SKMatrix.CreateScale((float)scale, (float)scale));
            mercToScreen = SKMatrix.Concat(mercToScreen, SKMatrix.CreateTranslation((float)-cxM, (float)cyM));

            // 1. Crisp 1:10m surrounding countries borders (snapped to Czech tripoints) + bright Czechia fill
            canvas.Save();
            canvas.Concat(mercToScreen);
            using (var borderPaint = new SKPaint
            {
                Color = MapBorderTheme.GetNeighborBorderColor(200),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0f,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticNeighborBordersMercatorPath.Value, borderPaint);
            }

            using (var czBase = new SKPaint { Color = new SKColor(249, 251, 253), Style = SKPaintStyle.Fill, IsAntialias = true })
            {
                canvas.DrawPath(StaticKrajeMercatorPath.Value, czBase);
            }
            canvas.Restore();

            DrawNeighborLabelsOnly(canvas, mapRect, Project);

            // 2. Pre-masked smooth IDW meteorological field (single GPU DrawImage, crisp ČHMÚ colors)
            bool hasField = req.Forecast != null && !string.IsNullOrEmpty(req.ModelKey);
            if (hasField)
            {
                DrawMeteorologicalField(canvas, req, Project, hasCuzkBasemap: false);
            }

            // 3. Subtle blue major Czech rivers + crisp 206 ORP (at zoom) + 14 Kraje + bold national Czechia border
            canvas.Save();
            canvas.Concat(mercToScreen);

            using (var riverPaint = new SKPaint
            {
                Color = hasField ? new SKColor(59, 130, 246, 128) : new SKColor(59, 130, 246, 175),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.15f / (float)scale,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Bevel,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticCzechRiversMercatorPath.Value, riverPaint);
            }

            if (req.ShowHighways)
            {
                using var hwHalo = new SKPaint
                {
                    Color = new SKColor(255, 255, 255, 195),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 2.6f / (float)scale,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    IsAntialias = true
                };
                canvas.DrawPath(StaticCzechHighwaysMercatorPath.Value, hwHalo);

                using var hwStroke = new SKPaint
                {
                    Color = new SKColor(217, 119, 6, 235),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.45f / (float)scale,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    IsAntialias = true
                };
                canvas.DrawPath(StaticCzechHighwaysMercatorPath.Value, hwStroke);
            }

            if (req.ShowOrpBorders)
            {
                using var orpBorder = new SKPaint
                {
                    Color = MapBorderTheme.CzechRegionColor.WithAlpha(zoom >= 1.8 ? (byte)140 : (byte)95),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0f,
                    IsAntialias = true
                };
                canvas.DrawPath(StaticOrpMercatorPath.Value, orpBorder);
            }

            using (var krajStroke = new SKPaint
            {
                Color = MapBorderTheme.CzechRegionColor.WithAlpha(215),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0f,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticKrajeMercatorPath.Value, krajStroke);
            }

            using (var czOuterStroke = new SKPaint
            {
                Color = MapBorderTheme.CzechOuterColor.WithAlpha(245),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.75f / (float)scale,
                StrokeJoin = SKStrokeJoin.Bevel,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticCzechOuterBorderMercatorPath.Value, czOuterStroke);
            }
            canvas.Restore();

            // 7. Regional value badges (Prague ri==0 -> PH, SC pill offset per #4 item 12) & progressive towns
            var placedRects = new List<SKRect>();
            DrawRegionAndTownLabels(canvas, mapRect, req, zoom, Project, placedRects);

            // 8. Live ČHMÚ station pins
            if (req.ShowChmiStations && req.Forecast != null && req.Forecast.ChmiStations != null && req.Forecast.ChmiStations.Count > 0)
            {
                DrawChmiStations(canvas, mapRect, req.Forecast, Project, placedRects);
            }

            // Zoom badge in top-right when zoomed
            if (zoom > 1.05)
            {
                string zText = ColorRamps.FormatCz(zoom, "0.00") + "×";
                using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 195), Style = SKPaintStyle.Fill, IsAntialias = true };
                var pill = new SKRect(mapRect.Right - 58, mapRect.Top + 6, mapRect.Right - 8, mapRect.Top + 26);
                canvas.DrawRoundRect(pill, 5, 5, pillBg);
                using var zPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.DrawText(zText, pill.MidX, pill.MidY + 4, SKTextAlign.Center, FontBadgeBold, zPaint);
            }

            // Interactive cursor hover value tooltip (with meteorological wind barb on wind/gust maps)
            if (req.HoverScreenPoint.HasValue && !string.IsNullOrEmpty(req.HoverTooltipText))
            {
                double? hoverWindMs = null;
                double? hoverWindDir = null;
                if (req.Forecast != null &&
                    (req.Forecast.Parameter == CzechWeatherParameter.WindSpeed10m ||
                     req.Forecast.Parameter == CzechWeatherParameter.WindGusts10m))
                {
                    var geo = ScreenToLatLon(bounds, zoom, req.PanPxX, req.PanPxY, req.ShowHeaderAndLegend,
                        req.HoverScreenPoint.Value.X, req.HoverScreenPoint.Value.Y);
                    if (geo.HasValue && IsInsideCzechiaRasterMask(geo.Value.Lon, geo.Value.Lat))
                    {
                        double? spd = SampleForecastValueAt(req.Forecast, req.ModelKey, geo.Value.Lon, geo.Value.Lat);
                        double? dir = SampleForecastWindDirectionAt(req.Forecast, req.ModelKey, geo.Value.Lon, geo.Value.Lat);
                        if (spd.HasValue && dir.HasValue)
                        {
                            hoverWindMs = req.Forecast.WindInMs ? spd.Value : spd.Value / 3.6;
                            hoverWindDir = dir.Value;
                        }
                    }
                }
                DrawCursorTooltip(canvas, mapRect, req.HoverScreenPoint.Value, req.HoverTooltipText, hoverWindMs, hoverWindDir);
            }

            canvas.Restore(); // end mapRect clip

            // 9. Optional header & calibrated colorbar legend
            if (req.ShowHeaderAndLegend)
            {
                DrawHeader(canvas, new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Top + headerH), req);
                DrawColorbar(canvas, new SKRect(bounds.Left, bounds.Bottom - legendH, bounds.Right, bounds.Bottom), req);
            }
        }

        private static void DrawNeighborLabelsOnly(SKCanvas canvas, SKRect mapRect, Func<double, double, SKPoint> project)
        {
            using var dotPaint = new SKPaint { Color = new SKColor(71, 85, 105, 165), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var cPaint = new SKPaint { Color = new SKColor(71, 85, 105, 155), IsAntialias = true };
            using var tPaint = new SKPaint { Color = new SKColor(51, 65, 85, 180), IsAntialias = true };

            foreach (var nl in NeighborLabels)
            {
                var pt = project(nl.Lon, nl.Lat);
                if (!mapRect.Contains(pt)) continue;
                if (nl.IsCountry)
                {
                    canvas.DrawText(nl.Name, pt.X, pt.Y, SKTextAlign.Left, FontCountry, cPaint);
                }
                else
                {
                    canvas.DrawCircle(pt.X, pt.Y, 2.0f, dotPaint);
                    canvas.DrawText(nl.Name, pt.X + 4.5f, pt.Y + 3.2f, SKTextAlign.Left, FontNeighborCity, tPaint);
                }
            }
        }

        private static void DrawMeteorologicalField(
            SKCanvas canvas,
            CzechMapRenderRequest req,
            Func<double, double, SKPoint> project,
            bool hasCuzkBasemap)
        {
            var f = req.Forecast;
            if (f?.GridPoints == null || f.GridPoints.Count == 0) return;

            using var lease = GetOrBuildFieldImage(f, req.ModelKey, hasCuzkBasemap);
            var fieldImg = lease?.Image;
            if (fieldImg == null || fieldImg.Handle == IntPtr.Zero) return;

            var tl = project(FieldMinLon, FieldMaxLat);
            var br = project(FieldMaxLon, FieldMinLat);
            var dst = new SKRect(tl.X, tl.Y, br.X, br.Y);

            using var paint = new SKPaint
            {
                IsAntialias = false,
                BlendMode = hasCuzkBasemap ? SKBlendMode.Multiply : SKBlendMode.SrcOver
            };
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
            // The lease remains alive through DrawImage. Clear/eviction only disposes the
            // native SKImage after the last in-flight viewport draw releases its lease.
            canvas.DrawImage(fieldImg, dst, sampling, paint);
        }

        private static readonly Lazy<byte[]> StaticIdwActiveMask = new(BuildStaticIdwActiveMask);

        private static byte[] BuildStaticIdwActiveMask()
        {
            byte[] hiMask = StaticCzechiaRasterMask.Value;
            var coarse = new byte[IdwGridW * IdwGridH];
            for (int y = 0; y < FieldRasterH; y++)
            {
                int cy = y >> 1;
                int rowOff = y * FieldRasterW;
                for (int x = 0; x < FieldRasterW; x++)
                {
                    if (hiMask[rowOff + x] == 0) continue;
                    int cx = x >> 1;
                    // Mark 3x3 neighborhood so bilinear upsample near Czech borders always has valid neighbors
                    int y0 = Math.Max(0, cy - 1);
                    int y1 = Math.Min(IdwGridH - 1, cy + 1);
                    int x0 = Math.Max(0, cx - 1);
                    int x1 = Math.Min(IdwGridW - 1, cx + 1);
                    for (int ny = y0; ny <= y1; ny++)
                        for (int nx = x0; nx <= x1; nx++)
                            coarse[ny * IdwGridW + nx] = 1;
                }
            }
            return coarse;
        }

        private static FieldImageLease GetOrBuildFieldImage(ForecastResult f, string modelKey, bool hasCuzkBasemap, bool parallelizeRows = true)
        {
            string cacheKey = string.Concat(
                RuntimeHelpers.GetHashCode(f).ToString(CultureInfo.InvariantCulture), "|",
                modelKey, "|",
                f.Parameter.ToString(), "|",
                f.SelectedTimeStepIndex.ToString(CultureInfo.InvariantCulture), "|",
                ((int)f.ActiveComparisonMode).ToString(CultureInfo.InvariantCulture), "|",
                f.ReferenceModelId ?? "", "|",
                f.RollingWindowHours.ToString(CultureInfo.InvariantCulture), "|",
                f.WindInMs ? "1" : "0", "|",
                hasCuzkBasemap ? "1" : "0");

            lock (FieldImageCacheGate)
            {
                if (FieldImageCache.TryGetValue(cacheKey, out var cached))
                {
                    TouchFieldImageCacheEntry(cached);
                    cached.ActiveLeases++;
                    return new FieldImageLease(cached);
                }
            }

            // Build outside the cache lock so one cold model/map does not block all other
            // Multi-view cards from drawing. A duplicate builder is resolved on publication.
            var candidate = BuildFieldImage(f, modelKey, hasCuzkBasemap, parallelizeRows);
            if (candidate == null) return null;

            var dispose = new List<SKImage>();
            FieldImageLease lease;
            lock (FieldImageCacheGate)
            {
                if (FieldImageCache.TryGetValue(cacheKey, out var existing))
                {
                    TouchFieldImageCacheEntry(existing);
                    existing.ActiveLeases++;
                    lease = new FieldImageLease(existing);
                    dispose.Add(candidate);
                }
                else
                {
                    while (FieldImageCache.Count >= MaxFieldCacheEntries && FieldImageLru.First != null)
                    {
                        var oldest = FieldImageLru.First.Value;
                        FieldImageLru.RemoveFirst();
                        oldest.LruNode = null;
                        FieldImageCache.Remove(oldest.Key);
                        oldest.DisposeWhenReleased = true;

                        if (oldest.ActiveLeases == 0 && oldest.Image != null)
                        {
                            dispose.Add(oldest.Image);
                            oldest.Image = null;
                        }
                    }

                    var entry = new CachedFieldImage
                    {
                        Key = cacheKey,
                        Image = candidate,
                        ActiveLeases = 1
                    };
                    FieldImageCache.Add(cacheKey, entry);
                    TouchFieldImageCacheEntry(entry);
                    lease = new FieldImageLease(entry);
                }
            }

            foreach (var image in dispose)
                image.Dispose();

            return lease;
        }

        /// <summary>
        /// Pre-builds and caches the IDW raster SKImages for all given Multi-view model cards
        /// in parallel on background threads, eliminating UI-thread cold-render stalls when
        /// switching parameters or periods.
        /// </summary>
        public static void PrewarmFieldImages(
            ForecastResult f,
            IEnumerable<string> modelKeys,
            bool hasCuzkBasemap = false,
            CancellationToken ct = default)
        {
            if (f?.GridPoints == null || f.GridPoints.Count == 0 || modelKeys == null)
                return;

            var distinctKeys = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string mk in modelKeys)
            {
                if (!string.IsNullOrEmpty(mk) && seen.Add(mk))
                    distinctKeys.Add(mk);
            }
            if (distinctKeys.Count == 0)
                return;

            // Ensure static raster mask & coarse IDW mask are initialized once before fanning out
            _ = StaticCzechiaRasterMask.Value;
            _ = StaticIdwActiveMask.Value;

            Parallel.ForEach(
                distinctKeys,
                new ParallelOptions
                {
                    CancellationToken = ct,
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(distinctKeys.Count, Environment.ProcessorCount))
                },
                mk =>
                {
                    using var lease = GetOrBuildFieldImage(f, mk, hasCuzkBasemap, parallelizeRows: false);
                });
        }

        private static SKImage BuildFieldImage(ForecastResult f, string modelKey, bool hasCuzkBasemap, bool parallelizeRows)
        {
            var pts = f.GridPoints;
            var samples = new List<(double Lon, double Lat, double Val)>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                double? v = WeatherService.GetEffectiveGridPointValue(f, pts[i], modelKey, f.SelectedTimeStepIndex);
                if (v.HasValue && !double.IsNaN(v.Value) && !double.IsInfinity(v.Value))
                    samples.Add((pts[i].Longitude, pts[i].Latitude, v.Value));
            }
            if (samples.Count == 0) return null;

            bool isAgreement = modelKey == EnsembleStats.KeyAgreement;
            bool isDelta = f.ActiveComparisonMode != ComparisonMode.StandardValues &&
                           !isAgreement &&
                           modelKey != EnsembleStats.KeySpread;
            bool isSoftCategorical = !isAgreement && !isDelta &&
                                     (f.Parameter == CzechWeatherParameter.SignificantWeather ||
                                      f.Parameter == CzechWeatherParameter.WinterRoadIndex);
            byte alpha = hasCuzkBasemap ? (byte)162 : (byte)230;

            int nSamples = samples.Count;
            var sLon = new double[nSamples];
            var sLat = new double[nSamples];
            var sVal = new double[nSamples];
            for (int i = 0; i < nSamples; i++)
            {
                // Approximate metric x coordinate compensates for longitude convergence at 50°N.
                sLon[i] = samples[i].Lon * 0.646;
                sLat[i] = samples[i].Lat;
                sVal[i] = samples[i].Val;
            }

            // Evaluate smooth IDW on 160x88 grid (~2.5 km spacing, k=8 nearest samples), then bilinearly
            // upsample to 320x176 under the full-resolution crisp Czechia border mask (~8x faster cold render!).
            var idw = new IdwInterpolator(sLon, sLat, sVal, neighborCount: 8);
            double[] lonsMetric = StaticIdwLonsMetric;
            double[] lats = StaticIdwLats;
            byte[] coarseMask = StaticIdwActiveMask.Value;
            byte[] mask = StaticCzechiaRasterMask.Value;
            var pixels = new int[FieldRasterW * FieldRasterH];
            var param = f.Parameter;
            bool windInMs = f.WindInMs;

            if (isSoftCategorical)
            {
                // Soft RGB-space IDW blending for Significant Weather / Winter Road Index:
                // creates smooth, organic meteorological transitions between weather zones
                // without sharp Voronoi block edges and without inventing fake intermediate WMO codes!
                var coarseR = new float[IdwGridW * IdwGridH];
                var coarseG = new float[IdwGridW * IdwGridH];
                var coarseB = new float[IdwGridW * IdwGridH];
                const double SofteningDistSq = 0.028; // ~18 km Gaussian-like feathering across transition zones

                (byte R, byte G, byte B) ColorLookup(double wmoOrCat)
                {
                    SKColor sc = ColorRamps.SampleParameterColor(param, wmoOrCat, windInMs);
                    return (sc.Red, sc.Green, sc.Blue);
                }

                void ComputeSoftRow(int cy, IdwInterpolator.Neighbor[] scratch)
                {
                    double lat = lats[cy];
                    int cOff = cy * IdwGridW;
                    for (int cx = 0; cx < IdwGridW; cx++)
                    {
                        if (coarseMask[cOff + cx] == 0) continue;
                        idw.InterpolateBlendedColor(lonsMetric[cx], lat, scratch, ColorLookup, SofteningDistSq,
                            out coarseR[cOff + cx], out coarseG[cOff + cx], out coarseB[cOff + cx]);
                    }
                }

                if (parallelizeRows)
                {
                    Parallel.For(
                        0,
                        IdwGridH,
                        () => idw.CreateScratchBuffer(),
                        (cy, _, scratch) => { ComputeSoftRow(cy, scratch); return scratch; },
                        _ => { });
                }
                else
                {
                    var scratch = idw.CreateScratchBuffer();
                    for (int cy = 0; cy < IdwGridH; cy++)
                        ComputeSoftRow(cy, scratch);
                }

                for (int y = 0; y < FieldRasterH; y++)
                {
                    int rowOff = y * FieldRasterW;
                    double fy = (y + 0.5) * 0.5 - 0.5;
                    int y0 = Math.Clamp((int)Math.Floor(fy), 0, IdwGridH - 1);
                    int y1 = Math.Min(IdwGridH - 1, y0 + 1);
                    float wy = (float)Math.Clamp(fy - y0, 0.0, 1.0);
                    float iwy = 1f - wy;
                    int cRow0 = y0 * IdwGridW;
                    int cRow1 = y1 * IdwGridW;

                    for (int x = 0; x < FieldRasterW; x++)
                    {
                        byte mAlpha = mask[rowOff + x];
                        if (mAlpha == 0) continue;

                        double fx = (x + 0.5) * 0.5 - 0.5;
                        int x0 = Math.Clamp((int)Math.Floor(fx), 0, IdwGridW - 1);
                        int x1 = Math.Min(IdwGridW - 1, x0 + 1);
                        float wx = (float)Math.Clamp(fx - x0, 0.0, 1.0);
                        float iwx = 1f - wx;

                        int i00 = cRow0 + x0, i10 = cRow0 + x1, i01 = cRow1 + x0, i11 = cRow1 + x1;
                        float rF = (coarseR[i00] * iwx + coarseR[i10] * wx) * iwy + (coarseR[i01] * iwx + coarseR[i11] * wx) * wy;
                        float gF = (coarseG[i00] * iwx + coarseG[i10] * wx) * iwy + (coarseG[i01] * iwx + coarseG[i11] * wx) * wy;
                        float bF = (coarseB[i00] * iwx + coarseB[i10] * wx) * iwy + (coarseB[i01] * iwx + coarseB[i11] * wx) * wy;

                        int a = (alpha * mAlpha + 127) / 255;
                        int r = (Math.Clamp((int)Math.Round(rF), 0, 255) * a + 127) / 255;
                        int g = (Math.Clamp((int)Math.Round(gF), 0, 255) * a + 127) / 255;
                        int b = (Math.Clamp((int)Math.Round(bF), 0, 255) * a + 127) / 255;
                        pixels[rowOff + x] = (a << 24) | (r << 16) | (g << 8) | b;
                    }
                }
            }
            else
            {
                var coarseVals = new double[IdwGridW * IdwGridH];

                void ComputeCoarseRow(int cy, IdwInterpolator.Neighbor[] scratch)
                {
                    double lat = lats[cy];
                    int cOff = cy * IdwGridW;
                    for (int cx = 0; cx < IdwGridW; cx++)
                    {
                        if (coarseMask[cOff + cx] == 0) continue;
                        coarseVals[cOff + cx] = idw.Interpolate(lonsMetric[cx], lat, scratch, out _);
                    }
                }

                if (parallelizeRows)
                {
                    Parallel.For(
                        0,
                        IdwGridH,
                        () => idw.CreateScratchBuffer(),
                        (cy, _, scratch) => { ComputeCoarseRow(cy, scratch); return scratch; },
                        _ => { });
                }
                else
                {
                    var scratch = idw.CreateScratchBuffer();
                    for (int cy = 0; cy < IdwGridH; cy++)
                        ComputeCoarseRow(cy, scratch);
                }

                for (int y = 0; y < FieldRasterH; y++)
                {
                    int rowOff = y * FieldRasterW;
                    double fy = (y + 0.5) * 0.5 - 0.5;
                    int y0 = Math.Clamp((int)Math.Floor(fy), 0, IdwGridH - 1);
                    int y1 = Math.Min(IdwGridH - 1, y0 + 1);
                    double wy = Math.Clamp(fy - y0, 0.0, 1.0);
                    int cRow0 = y0 * IdwGridW;
                    int cRow1 = y1 * IdwGridW;

                    for (int x = 0; x < FieldRasterW; x++)
                    {
                        byte mAlpha = mask[rowOff + x];
                        if (mAlpha == 0) continue;

                        double fx = (x + 0.5) * 0.5 - 0.5;
                        int x0 = Math.Clamp((int)Math.Floor(fx), 0, IdwGridW - 1);
                        int x1 = Math.Min(IdwGridW - 1, x0 + 1);
                        double wx = Math.Clamp(fx - x0, 0.0, 1.0);

                        double v00 = coarseVals[cRow0 + x0];
                        double v10 = coarseVals[cRow0 + x1];
                        double v01 = coarseVals[cRow1 + x0];
                        double v11 = coarseVals[cRow1 + x1];
                        double val = (v00 * (1.0 - wx) + v10 * wx) * (1.0 - wy) +
                                     (v01 * (1.0 - wx) + v11 * wx) * wy;

                        SKColor c = isAgreement
                            ? ColorRamps.SampleAgreementColor(val)
                            : isDelta
                                ? ColorRamps.SampleDeltaColor(val)
                                : ColorRamps.SampleParameterColor(param, val, windInMs);

                        int a = (alpha * mAlpha + 127) / 255;
                        int r = (c.Red * a + 127) / 255;
                        int g = (c.Green * a + 127) / 255;
                        int b = (c.Blue * a + 127) / 255;
                        pixels[rowOff + x] = (a << 24) | (r << 16) | (g << 8) | b;
                    }
                }
            }

            using var bmp = new SKBitmap(FieldRasterW, FieldRasterH, SKColorType.Bgra8888, SKAlphaType.Premul);
            Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
            bmp.SetImmutable();
            return SKImage.FromBitmap(bmp);
        }

        /// <summary>
        /// Draws pixel-exact Czech regional and national borders (and optionally major rivers)
        /// matching CzechMapSkiaRenderer.Render's conformal Web Mercator projection, intended
        /// for crisp light overlays over semi-opaque CZRAD radar echoes without doubled outlines.
        /// </summary>
        internal static void DrawCzechBorderOverlay(SKCanvas canvas, SKRect bounds, bool showRivers = false)
        {
            if (bounds.Width < 20 || bounds.Height < 20) return;

            double xMinM = ViewMinLon * Math.PI / 180.0;
            double xMaxM = ViewMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(ViewMinLat);
            double yMaxM = ColorRamps.MercatorY(ViewMaxLat);
            double scale = Math.Min((bounds.Width - 6.0) / (xMaxM - xMinM), (bounds.Height - 6.0) / (yMaxM - yMinM));
            double cxM = ((ViewMinLon + ViewMaxLon) * 0.5) * Math.PI / 180.0;
            double cyM = ColorRamps.MercatorY((ViewMinLat + ViewMaxLat) * 0.5);

            var mercToScreen = SKMatrix.CreateTranslation(bounds.MidX, bounds.MidY);
            mercToScreen = SKMatrix.Concat(mercToScreen, SKMatrix.CreateScale((float)scale, (float)scale));
            mercToScreen = SKMatrix.Concat(mercToScreen, SKMatrix.CreateTranslation((float)-cxM, (float)cyM));

            canvas.Save();
            canvas.ClipRect(bounds);
            canvas.Concat(mercToScreen);

            if (showRivers)
            {
                using var riverPaint = new SKPaint
                {
                    Color = new SKColor(59, 130, 246, 110),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.0f / (float)scale,
                    StrokeCap = SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Bevel,
                    IsAntialias = true
                };
                canvas.DrawPath(StaticCzechRiversMercatorPath.Value, riverPaint);
            }

            using (var krajStroke = new SKPaint
            {
                Color = MapBorderTheme.CzechRegionColor.WithAlpha(155),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0f,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticKrajeMercatorPath.Value, krajStroke);
            }

            using (var czOuterStroke = new SKPaint
            {
                Color = MapBorderTheme.CzechOuterColor.WithAlpha(225),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.6f / (float)scale,
                StrokeJoin = SKStrokeJoin.Bevel,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticCzechOuterBorderMercatorPath.Value, czOuterStroke);
            }

            canvas.Restore();
        }

        private static void DrawRegionAndTownLabels(
            SKCanvas canvas,
            SKRect mapRect,
            CzechMapRenderRequest req,
            double zoom,
            Func<double, double, SKPoint> project,
            List<SKRect> placed)
        {
            using var dotFill = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var dotRing = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f, IsAntialias = true };
            using var pillBg = new SKPaint { Color = new SKColor(255, 255, 255, 218), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var textPaint = new SKPaint { Color = new SKColor(15, 23, 42), IsAntialias = true };

            // Regional centers + values (offset SC so PH Prague pill never collides — #4 item 12)
            for (int ri = 0; ri < CzechData.Regions.Count; ri++)
            {
                var reg = CzechData.Regions[ri];
                var pt = project(reg.Longitude, reg.Latitude);
                if (reg.Code == "SC") pt = new SKPoint(pt.X + 18, pt.Y + 18);
                else if (reg.Code == "PH") pt = new SKPoint(pt.X, pt.Y - 4);
                if (!mapRect.Contains(pt)) continue;

                double? val = null;
                if (req.ValuesByRegion != null && req.ValuesByRegion.TryGetValue(reg.Code, out double? rv))
                    val = rv;

                string cityLabel = string.IsNullOrEmpty(reg.CapitalCity) ? reg.Name : reg.CapitalCity;
                string lbl = val.HasValue
                    ? cityLabel + " " + ColorRamps.FormatCz(val.Value, "0.0")
                    : cityLabel;

                float estW = lbl.Length * 5.8f + 6f;
                var box = new SKRect(pt.X + 3f, pt.Y - 8.5f, pt.X + 3f + estW, pt.Y + 5.5f);
                canvas.DrawCircle(pt.X, pt.Y, 2.6f, dotFill);
                canvas.DrawCircle(pt.X, pt.Y, 2.6f, dotRing);
                canvas.DrawRoundRect(box, 3f, 3f, pillBg);
                canvas.DrawText(lbl, pt.X + 5.5f, pt.Y + 3.2f, SKTextAlign.Left, FontCityBold, textPaint);
                placed.Add(new SKRect(pt.X - 2, pt.Y - 9, box.Right + 2, pt.Y + 6));
            }

            // District towns (59 towns): controlled directly by ShowDistrictTowns checkbox
            if (req.ShowDistrictTowns)
            {
                DrawTownTier(canvas, mapRect, OrpCatalog.DistrictTowns, project, placed, FontDistrict, 2.0f, new SKColor(30, 41, 59));
            }

            // Progressive 134 secondary ORP towns at zoom >= 2.25x when ORP layer is enabled
            if (req.ShowOrpBorders && zoom >= 2.25)
            {
                DrawTownTier(canvas, mapRect, OrpCatalog.SecondaryOrpTowns, project, placed, FontOrp, 1.6f, new SKColor(51, 65, 85));
            }
        }

        /// <summary>
        /// Samples the interpolated meteorological value at (lon, lat) matching the rendered IDW field.
        /// </summary>
        public static double? SampleForecastValueAt(ForecastResult forecast, string modelKey, double lon, double lat)
        {
            if (forecast?.GridPoints == null || forecast.GridPoints.Count == 0 || string.IsNullOrEmpty(modelKey))
                return null;

            bool isCategorical = forecast.Parameter == CzechWeatherParameter.SignificantWeather ||
                                 forecast.Parameter == CzechWeatherParameter.WinterRoadIndex;
            double cosLat = Math.Cos(49.8 * Math.PI / 180.0);
            double xMetric = lon * cosLat;

            double sumW = 0.0;
            double sumWV = 0.0;
            double bestD2 = double.MaxValue;
            double? nearestVal = null;

            for (int i = 0; i < forecast.GridPoints.Count; i++)
            {
                var gp = forecast.GridPoints[i];
                double? v = WeatherService.GetEffectiveGridPointValue(forecast, gp, modelKey, forecast.SelectedTimeStepIndex);
                if (!v.HasValue) continue;

                double dx = gp.Longitude * cosLat - xMetric;
                double dy = gp.Latitude - lat;
                double d2 = dx * dx + dy * dy;
                if (d2 < bestD2)
                {
                    bestD2 = d2;
                    nearestVal = v.Value;
                }
                if (d2 < 1e-8)
                    return v.Value;

                double w = 1.0 / d2;
                sumW += w;
                sumWV += w * v.Value;
            }

            if (!nearestVal.HasValue || bestD2 > 0.35)
                return null;
            return isCategorical ? nearestVal : (sumW > 0 ? sumWV / sumW : nearestVal);
        }

        private static readonly string[] CompassPointsCz =
        {
            "S", "SSV", "SV", "VSV", "V", "VJV", "JV", "JJV",
            "J", "JJZ", "JZ", "ZJZ", "Z", "ZSZ", "SZ", "SSZ"
        };

        public static string FormatCompassCzech(double degrees)
        {
            double norm = ((degrees % 360.0) + 360.0) % 360.0;
            int idx = (int)Math.Round(norm / 22.5) % 16;
            return CompassPointsCz[idx];
        }

        /// <summary>
        /// Samples circularly-interpolated wind direction (0..360° meteorological "from") at (lon, lat).
        /// Supports both individual models and ensemble summary maps (Min/Median/Max/Mean).
        /// </summary>
        public static double? SampleForecastWindDirectionAt(ForecastResult forecast, string modelKey, double lon, double lat)
        {
            if (forecast?.GridPoints == null || forecast.GridPoints.Count == 0 || string.IsNullOrEmpty(modelKey))
                return null;
            if (forecast.Parameter != CzechWeatherParameter.WindSpeed10m &&
                forecast.Parameter != CzechWeatherParameter.WindGusts10m)
                return null;

            double cosLat = Math.Cos(49.8 * Math.PI / 180.0);
            double xMetric = lon * cosLat;
            bool isSummary = EnsembleStats.IsSummaryMapKey(modelKey);

            double sumSin = 0.0, sumCos = 0.0, sumW = 0.0;
            double bestD2 = double.MaxValue;

            for (int i = 0; i < forecast.GridPoints.Count; i++)
            {
                var gp = forecast.GridPoints[i];
                double? dir = null;

                if (isSummary)
                {
                    double mSin = 0.0, mCos = 0.0;
                    int mCnt = 0;
                    if (forecast.Models != null)
                    {
                        for (int mi = 0; mi < forecast.Models.Count; mi++)
                        {
                            string mid = forecast.Models[mi]?.Id;
                            if (string.IsNullOrEmpty(mid) || EnsembleStats.IsSummaryMapKey(mid)) continue;
                            double? md = WeatherService.GetGridPointWindDirection(gp, mid, forecast.SelectedTimeStepIndex);
                            if (md.HasValue && !double.IsNaN(md.Value))
                            {
                                double rad = md.Value * Math.PI / 180.0;
                                mSin += Math.Sin(rad);
                                mCos += Math.Cos(rad);
                                mCnt++;
                            }
                        }
                    }
                    if (mCnt > 0 && (Math.Abs(mSin) > 1e-6 || Math.Abs(mCos) > 1e-6))
                        dir = (Math.Atan2(mSin, mCos) * 180.0 / Math.PI + 360.0) % 360.0;
                }
                else
                {
                    dir = WeatherService.GetGridPointWindDirection(gp, modelKey, forecast.SelectedTimeStepIndex);
                }

                if (!dir.HasValue || double.IsNaN(dir.Value)) continue;

                double dx = gp.Longitude * cosLat - xMetric;
                double dy = gp.Latitude - lat;
                double d2 = dx * dx + dy * dy;
                if (d2 < bestD2) bestD2 = d2;
                if (d2 < 1e-8) return ((dir.Value % 360.0) + 360.0) % 360.0;

                double w = 1.0 / d2;
                double r = dir.Value * Math.PI / 180.0;
                sumSin += w * Math.Sin(r);
                sumCos += w * Math.Cos(r);
                sumW += w;
            }

            if (sumW <= 0.0 || bestD2 > 0.35 || (Math.Abs(sumSin) < 1e-6 && Math.Abs(sumCos) < 1e-6))
                return null;
            return (Math.Atan2(sumSin, sumCos) * 180.0 / Math.PI + 360.0) % 360.0;
        }

        /// <summary>
        /// Formats an interactive cursor readout (region + live value in Czech formatting + wind direction + coordinates).
        /// </summary>
        public static string FormatHoverTooltip(ForecastResult forecast, string modelKey, double lon, double lat)
        {
            if (!IsInsideCzechiaRasterMask(lon, lat))
                return null;

            string regionCode = CzechData.FindRegionCode(lat, lon);
            var reg = CzechData.Regions.Find(r => r.Code == regionCode);
            string place = reg != null ? reg.Name : "ČR";

            double? val = SampleForecastValueAt(forecast, modelKey, lon, lat);
            if (!val.HasValue)
                return string.Format(ColorRamps.CzCulture, "{0} ({1:0.00}°N, {2:0.00}°E)", place, lat, lon);

            string formattedVal;
            if (forecast.Parameter == CzechWeatherParameter.SignificantWeather)
                formattedVal = CzechData.GetWmoShortLabel(val.Value);
            else if (forecast.Parameter == CzechWeatherParameter.WinterRoadIndex)
                formattedVal = WinterRoadCalculator.GetShortLabel(val.Value);
            else
            {
                string unit = string.IsNullOrEmpty(forecast.Unit) ? "" : " " + forecast.Unit;
                string fmt = forecast.Parameter == CzechWeatherParameter.FreezingLevelHeight ||
                             forecast.Parameter == CzechWeatherParameter.Cape ||
                             forecast.Parameter == CzechWeatherParameter.CloudCover
                    ? "0" : "0.0";
                formattedVal = ColorRamps.FormatCz(val.Value, fmt) + unit;
            }

            if (forecast.Parameter == CzechWeatherParameter.WindSpeed10m ||
                forecast.Parameter == CzechWeatherParameter.WindGusts10m)
            {
                double? windDir = SampleForecastWindDirectionAt(forecast, modelKey, lon, lat);
                if (windDir.HasValue)
                {
                    int degRounded = ((int)Math.Round(windDir.Value)) % 360;
                    formattedVal += string.Format(ColorRamps.CzCulture, " • {0} ({1}°)", FormatCompassCzech(degRounded), degRounded);
                }
            }

            return string.Format(ColorRamps.CzCulture, "{0}: {1}  ({2:0.00}°N, {3:0.00}°E)", place, formattedVal, lat, lon);
        }

        /// <summary>
        /// Draws a crisp floating tooltip pill next to the mouse cursor (clamped inside mapRect),
        /// optionally including a meteorological wind barb icon when hovering wind/gust maps.
        /// </summary>
        public static void DrawCursorTooltip(
            SKCanvas canvas,
            SKRect mapRect,
            SKPoint cursorPt,
            string text,
            double? windSpeedMs = null,
            double? windDirDeg = null)
        {
            if (string.IsNullOrWhiteSpace(text) || !mapRect.Contains(cursorPt))
                return;

            using (var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, IsAntialias = true })
                canvas.DrawCircle(cursorPt, 4.5f, ring);
            using (var dot = new SKPaint { Color = new SKColor(14, 165, 233), Style = SKPaintStyle.Fill, IsAntialias = true })
                canvas.DrawCircle(cursorPt, 3.0f, dot);

            bool hasBarb = windSpeedMs.HasValue && windDirDeg.HasValue &&
                           !double.IsNaN(windSpeedMs.Value) && !double.IsNaN(windDirDeg.Value);
            float barbSlotW = hasBarb ? 28f : 0f;
            float textW = FontBadgeBold.MeasureText(text);
            float padX = 8f;
            float boxW = padX * 2f + barbSlotW + textW;
            float boxH = hasBarb ? 30f : 22f;

            float x = cursorPt.X + 12f;
            float y = cursorPt.Y - boxH - 8f;
            if (x + boxW > mapRect.Right - 4f) x = cursorPt.X - boxW - 12f;
            if (x < mapRect.Left + 4f) x = mapRect.Left + 4f;
            if (y < mapRect.Top + 4f) y = cursorPt.Y + 14f;
            if (y + boxH > mapRect.Bottom - 4f) y = mapRect.Bottom - boxH - 4f;

            var box = new SKRect(x, y, x + boxW, y + boxH);
            using var bg = new SKPaint { Color = new SKColor(15, 23, 42, 236), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var border = new SKPaint { Color = new SKColor(56, 189, 248, 225), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
            using var txt = new SKPaint { Color = SKColors.White, IsAntialias = true };

            canvas.DrawRoundRect(box, 5f, 5f, bg);
            canvas.DrawRoundRect(box, 5f, 5f, border);

            if (hasBarb)
            {
                float barbCx = box.Left + padX + 11f;
                float barbCy = box.MidY;
                ColorRamps.DrawWindBarb(canvas, barbCx, barbCy, Math.Max(0.0, windSpeedMs.Value), windDirDeg.Value, new SKColor(56, 189, 248), 11.5f);
            }

            canvas.DrawText(text, box.Left + padX + barbSlotW, box.MidY + 4f, SKTextAlign.Left, FontBadgeBold, txt);
        }

        private static void DrawTownTier(
            SKCanvas canvas,
            SKRect mapRect,
            IReadOnlyList<OrpAreaInfo> towns,
            Func<double, double, SKPoint> project,
            List<SKRect> placed,
            SKFont font,
            float radius,
            SKColor textColor)
        {
            if (towns == null) return;
            using var dot = new SKPaint { Color = textColor, Style = SKPaintStyle.Fill, IsAntialias = true };
            using var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
            using var pillBg = new SKPaint { Color = new SKColor(255, 255, 255, 200), Style = SKPaintStyle.Fill, IsAntialias = false };
            using var txt = new SKPaint { Color = textColor, IsAntialias = true };

            for (int i = 0; i < towns.Count; i++)
            {
                var t = towns[i];
                var pt = project(t.CenterLon, t.CenterLat);
                if (!mapRect.Contains(pt)) continue;
                var box = new SKRect(pt.X - 2, pt.Y - 8, pt.X + 6 + t.Name.Length * 5.2f, pt.Y + 5);
                bool overlaps = false;
                for (int j = 0; j < placed.Count; j++)
                {
                    if (placed[j].IntersectsWith(box)) { overlaps = true; break; }
                }
                if (overlaps) continue;
                placed.Add(box);
                canvas.DrawCircle(pt.X, pt.Y, radius, dot);
                canvas.DrawCircle(pt.X, pt.Y, radius, ring);
                canvas.DrawRect(pt.X + 3.5f, pt.Y - 7.5f, box.Width - 5f, 12f, pillBg);
                canvas.DrawText(t.Name, pt.X + 4.5f, pt.Y + 3f, SKTextAlign.Left, font, txt);
            }
        }

        private static void DrawChmiStations(
            SKCanvas canvas,
            SKRect mapRect,
            ForecastResult forecast,
            Func<double, double, SKPoint> project,
            List<SKRect> placed)
        {
            using var pinFill = new SKPaint { Color = new SKColor(16, 185, 129), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var pinStroke = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
            using var font = new SKFont(SKTypeface.Default, 9.2f) { Embolden = true };

            foreach (var st in forecast.ChmiStations)
            {
                double? obs = st.CurrentValue;
                if (obs.HasValue && (forecast.Parameter == CzechWeatherParameter.WindSpeed10m || forecast.Parameter == CzechWeatherParameter.WindGusts10m) && !forecast.WindInMs)
                    obs = obs.Value * 3.6;
                if (!obs.HasValue) continue;
                var pt = project(st.Longitude, st.Latitude);
                if (!mapRect.Contains(pt)) continue;
                canvas.DrawCircle(pt.X, pt.Y, 3.2f, pinFill);
                canvas.DrawCircle(pt.X, pt.Y, 3.2f, pinStroke);

                string txt = ColorRamps.FormatCz(obs.Value, "0.0");
                var box = new SKRect(pt.X + 3, pt.Y - 11, pt.X + 32, pt.Y + 2);
                bool hit = false;
                for (int j = 0; j < placed.Count; j++) if (placed[j].IntersectsWith(box)) { hit = true; break; }
                if (!hit)
                {
                    placed.Add(box);
                    ColorRamps.DrawTextWithHalo(canvas, txt, pt.X + 4.5f, pt.Y - 2f, font, new SKColor(6, 95, 70), new SKColor(255, 255, 255, 235), 2.5f);
                }
            }
        }

        private static void DrawHeader(SKCanvas canvas, SKRect rect, CzechMapRenderRequest req)
        {
            bool isSummary = EnsembleStats.IsSummaryMapKey(req.ModelKey);
            using var bg = new SKPaint { Color = isSummary ? new SKColor(51, 65, 85) : new SKColor(15, 23, 42), Style = SKPaintStyle.Fill };
            canvas.DrawRect(rect, bg);

            string title = req.ModelDisplayName ?? req.ModelKey ?? "Mapa ČR";
            if (!string.IsNullOrEmpty(req.RunBadge)) title += " [" + req.RunBadge + "]";
            using var font = new SKFont(SKTypeface.Default, 12f) { Embolden = true };
            using var textPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawText(title, rect.Left + 10, rect.MidY + 4, SKTextAlign.Left, font, textPaint);

            string right = req.Forecast != null ? CzechData.GetParameterInfo(req.Forecast.Parameter).MapTitle : "Mapa ČR";
            using var subFont = new SKFont(SKTypeface.Default, 10.5f);
            using var subPaint = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
            canvas.DrawText(right, rect.Right - 10, rect.MidY + 3.5f, SKTextAlign.Right, subFont, subPaint);
        }

        private static void DrawColorbar(SKCanvas canvas, SKRect rect, CzechMapRenderRequest req)
        {
            using var bg = new SKPaint { Color = new SKColor(246, 248, 251), Style = SKPaintStyle.Fill };
            canvas.DrawRect(rect, bg);
            using var sep = new SKPaint { Color = new SKColor(203, 213, 225), StrokeWidth = 1f };
            canvas.DrawLine(rect.Left, rect.Top, rect.Right, rect.Top, sep);

            var param = req.Forecast != null ? req.Forecast.Parameter : CzechWeatherParameter.TotalPrecipitation;
            bool windMs = req.Forecast == null || req.Forecast.WindInMs;
            string unit = req.Forecast != null && !string.IsNullOrEmpty(req.Forecast.Unit)
                ? req.Forecast.Unit
                : CzechData.GetParameterInfo(param).Unit;

            double[] ticks = GetTicksForParameter(param, windMs);
            float barX = rect.Left + 12f;
            float barW = Math.Max(40f, rect.Width - 24f);
            float barY = rect.Top + 4f;
            float barH = 8f;

            var colors = new SKColor[ticks.Length];
            var positions = new float[ticks.Length];
            for (int i = 0; i < ticks.Length; i++)
            {
                colors[i] = ColorRamps.SampleParameterColor(param, ticks[i], windMs);
                positions[i] = (float)i / Math.Max(1, ticks.Length - 1);
            }
            using (var grad = SKShader.CreateLinearGradient(new SKPoint(barX, 0), new SKPoint(barX + barW, 0), colors, positions, SKShaderTileMode.Clamp))
            using (var fill = new SKPaint { Shader = grad, Style = SKPaintStyle.Fill })
                canvas.DrawRect(barX, barY, barW, barH, fill);

            using var border = new SKPaint { Color = new SKColor(100, 116, 139, 120), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f };
            canvas.DrawRect(barX, barY, barW, barH, border);

            using var font = new SKFont(SKTypeface.Default, 9.5f) { Embolden = true };
            using var txt = new SKPaint { Color = new SKColor(51, 65, 85), IsAntialias = true };
            for (int i = 0; i < ticks.Length; i++)
            {
                float tx = barX + barW * positions[i];
                string label = ColorRamps.FormatCz(ticks[i], "0.#");
                if (i == ticks.Length - 1) label += " " + unit;
                var align = i == 0 ? SKTextAlign.Left : i == ticks.Length - 1 ? SKTextAlign.Right : SKTextAlign.Center;
                canvas.DrawText(label, tx, rect.Bottom - 4f, align, font, txt);
            }
        }

        private static double[] GetTicksForParameter(CzechWeatherParameter param, bool windMs)
        {
            switch (param)
            {
                case CzechWeatherParameter.TotalPrecipitation: return new[] { 0.0, 2.0, 6.0, 15.0, 30.0, 55.0 };
                case CzechWeatherParameter.Snowfall: return new[] { 0.0, 2.0, 5.0, 15.0, 30.0, 50.0 };
                case CzechWeatherParameter.Temperature2mMax:
                case CzechWeatherParameter.Temperature2mMin:
                case CzechWeatherParameter.DewPoint2m:
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin: return new[] { -15.0, -5.0, 0.0, 10.0, 20.0, 30.0 };
                case CzechWeatherParameter.Temperature850hPa: return new[] { -16.0, -8.0, 0.0, 8.0, 16.0 };
                case CzechWeatherParameter.CloudCover:
                case CzechWeatherParameter.SunshineDuration: return new[] { 0.0, 25.0, 50.0, 75.0, 100.0 };
                case CzechWeatherParameter.WindGusts10m:
                case CzechWeatherParameter.WindSpeed10m: return windMs ? new[] { 0.0, 6.0, 12.0, 18.0, 25.0, 32.0 } : new[] { 0.0, 20.0, 45.0, 65.0, 90.0, 115.0 };
                case CzechWeatherParameter.Cape: return new[] { 0.0, 250.0, 600.0, 1200.0, 2000.0 };
                case CzechWeatherParameter.FreezingLevelHeight: return new[] { 0.0, 800.0, 1600.0, 2600.0, 3800.0 };
                default: return new[] { 0.0, 1.0, 2.0, 3.0, 4.0 };
            }
        }
    }
}
