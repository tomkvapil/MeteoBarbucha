using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
        public bool ShowHeaderAndLegend { get; set; } = true;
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

        // Static pre-rendered field image cache (LRU)

        private static readonly ConcurrentDictionary<string, SKImage> FieldImageCache = new();
        private const int MaxFieldCacheEntries = 48;
        private const double FieldMinLon = 11.95;
        private const double FieldMaxLon = 19.00;
        private const double FieldMinLat = 48.45;
        private const double FieldMaxLat = 51.12;
        private const int FieldRasterW = 240;
        private const int FieldRasterH = 128;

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
        private static readonly Lazy<SKPath> StaticCzechRiversMercatorPath = new(BuildStaticCzechRiversMercatorPath);
        private static readonly Lazy<SKPath> StaticOrpMercatorPath = new(BuildStaticOrpMercatorPath);
        private static readonly Lazy<SKPath> StaticNeighborBordersMercatorPath = new(BuildStaticNeighborBordersMercatorPath);
        private static readonly Lazy<byte[]> StaticCzechiaRasterMask = new(BuildStaticCzechiaRasterMask);

        private static SKPath BuildStaticCzechOuterBorderMercatorPath()
        {
            var union = new SKPath();
            if (CzechGeoData.KrajePolygons == null) return union;
            const float minStepSq = 0.00055f * 0.00055f;
            for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
            {
                var poly = CzechGeoData.KrajePolygons[i];
                if (poly == null || poly.Length < 6) continue;
                using var p = new SKPath();
                float lastX = 0, lastY = 0;
                for (int k = 0; k < poly.Length - 1; k += 2)
                {
                    float mx = (float)(poly[k] * Math.PI / 180.0);
                    float my = (float)(-ColorRamps.MercatorY(poly[k + 1]));
                    if (k == 0) { p.MoveTo(mx, my); lastX = mx; lastY = my; }
                    else
                    {
                        float dx = mx - lastX, dy = my - lastY;
                        if (dx * dx + dy * dy >= minStepSq) { p.LineTo(mx, my); lastX = mx; lastY = my; }
                    }
                }
                p.Close();
                if (i == 0)
                {
                    union.AddPath(p);
                }
                else
                {
                    var next = union.Op(p, SKPathOp.Union);
                    if (next != null)
                    {
                        union.Dispose();
                        union = next;
                    }
                }
            }
            return union;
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

        private static SKPath BuildStaticKrajeMercatorPath()
        {
            var path = new SKPath();
            if (CzechGeoData.KrajePolygons == null) return path;
            const float minStepSq = 0.00045f * 0.00045f;
            for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
            {
                var poly = CzechGeoData.KrajePolygons[i];
                if (poly == null || poly.Length < 6) continue;
                float lastX = 0, lastY = 0;
                for (int k = 0; k < poly.Length - 1; k += 2)
                {
                    float mx = (float)(poly[k] * Math.PI / 180.0);
                    float my = (float)(-ColorRamps.MercatorY(poly[k + 1]));
                    if (k == 0) { path.MoveTo(mx, my); lastX = mx; lastY = my; }
                    else
                    {
                        float dx = mx - lastX, dy = my - lastY;
                        if (dx * dx + dy * dy >= minStepSq) { path.LineTo(mx, my); lastX = mx; lastY = my; }
                    }
                }
                path.Close();
            }
            return path;
        }

        private static SKPath BuildStaticOrpMercatorPath()
        {
            var path = new SKPath();
            if (CzechGeoData.OrpPolygons == null) return path;
            const float minStepSq = 0.00055f * 0.00055f;
            for (int i = 0; i < CzechGeoData.OrpPolygons.Length; i++)
            {
                var poly = CzechGeoData.OrpPolygons[i];
                if (poly == null || poly.Length < 6) continue;
                float lastX = 0, lastY = 0;
                for (int k = 0; k < poly.Length - 1; k += 2)
                {
                    float mx = (float)(poly[k] * Math.PI / 180.0);
                    float my = (float)(-ColorRamps.MercatorY(poly[k + 1]));
                    if (k == 0) { path.MoveTo(mx, my); lastX = mx; lastY = my; }
                    else
                    {
                        float dx = mx - lastX, dy = my - lastY;
                        if (dx * dx + dy * dy >= minStepSq) { path.LineTo(mx, my); lastX = mx; lastY = my; }
                    }
                }
                path.Close();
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
            if (EuropeGeoData.Borders == null) return path;

            for (int i = 0; i < EuropeGeoData.Borders.Length; i++)
            {
                var line = EuropeGeoData.Borders[i];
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

                // Bounding-box culling must consider whole segments, not only vertices.
                if (maxLon < 9.5 || minLon > 21.5 || maxLat < 46.8 || minLat > 52.8)
                    continue;

                foreach (var fragment in SplitNeighborBorderLine(line))
                {
                    var first = fragment[0];
                    path.MoveTo(
                        (float)(first.Lon * Math.PI / 180.0),
                        (float)(-ColorRamps.MercatorY(first.Lat)));

                    for (int k = 1; k < fragment.Count; k++)
                    {
                        var point = fragment[k];
                        path.LineTo(
                            (float)(point.Lon * Math.PI / 180.0),
                            (float)(-ColorRamps.MercatorY(point.Lat)));
                    }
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
                c.DrawPath(StaticKrajeMercatorPath.Value, fill);
            }

            var raw = new int[FieldRasterW * FieldRasterH];
            Marshal.Copy(bmp.GetPixels(), raw, 0, raw.Length);
            for (int i = 0; i < raw.Length; i++)
                mask[i] = (byte)((raw[i] >> 24) & 0xFF);
            return mask;
        }

        public static void ClearFieldCache()
        {
            foreach (var kv in FieldImageCache)
            {
                if (FieldImageCache.TryRemove(kv.Key, out var img))
                {
                    try { img?.Dispose(); } catch { }
                }
            }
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

            // 1. Clean surrounding countries borders (pre-filtered outside Czechia -> zero double border) + bright Czechia fill
            canvas.Save();
            canvas.Concat(mercToScreen);
            using (var borderPaint = new SKPaint
            {
                Color = new SKColor(71, 85, 105, 195),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.15f / (float)scale,
                StrokeJoin = SKStrokeJoin.Bevel,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticNeighborBordersMercatorPath.Value, borderPaint);
            }

            using (var czBase = new SKPaint { Color = new SKColor(249, 251, 253), Style = SKPaintStyle.Fill, IsAntialias = true })
            {
                canvas.DrawPath(StaticCzechOuterBorderMercatorPath.Value, czBase);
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

            if (zoom >= 1.6)
            {
                using var orpBorder = new SKPaint
                {
                    Color = new SKColor(71, 85, 105, zoom >= 2.2 ? (byte)130 : (byte)88),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0f,
                    IsAntialias = true
                };
                canvas.DrawPath(StaticOrpMercatorPath.Value, orpBorder);
            }

            using (var krajStroke = new SKPaint
            {
                Color = new SKColor(51, 65, 85, 200),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0f,
                IsAntialias = true
            })
            {
                canvas.DrawPath(StaticKrajeMercatorPath.Value, krajStroke);
            }

            using (var czOuterStroke = new SKPaint
            {
                Color = new SKColor(15, 23, 42, 245),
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

            SKImage fieldImg = GetOrBuildFieldImage(f, req.ModelKey, hasCuzkBasemap);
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
            canvas.DrawImage(fieldImg, dst, sampling, paint);
        }

        private static SKImage GetOrBuildFieldImage(ForecastResult f, string modelKey, bool hasCuzkBasemap)
        {
            string cacheKey = string.Concat(
                RuntimeHelpers.GetHashCode(f).ToString(CultureInfo.InvariantCulture), "|",
                modelKey, "|",
                f.SelectedTimeStepIndex.ToString(CultureInfo.InvariantCulture), "|",
                ((int)f.ActiveComparisonMode).ToString(CultureInfo.InvariantCulture), "|",
                f.ReferenceModelId ?? "", "|",
                f.RollingWindowHours.ToString(CultureInfo.InvariantCulture), "|",
                f.WindInMs ? "1" : "0", "|",
                hasCuzkBasemap ? "1" : "0");

            if (FieldImageCache.TryGetValue(cacheKey, out var cached) && cached != null && cached.Handle != IntPtr.Zero)
                return cached;

            var pts = f.GridPoints;
            var samples = new List<(double Lon, double Lat, double Val)>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                double? v = WeatherService.GetEffectiveGridPointValue(f, pts[i], modelKey, f.SelectedTimeStepIndex);
                if (v.HasValue && !double.IsNaN(v.Value))
                    samples.Add((pts[i].Longitude, pts[i].Latitude, v.Value));
            }
            if (samples.Count == 0) return null;

            bool isAgreement = modelKey == EnsembleStats.KeyAgreement;
            bool isDelta = f.ActiveComparisonMode != ComparisonMode.StandardValues &&
                           !isAgreement &&
                           modelKey != EnsembleStats.KeySpread;
            bool isCategorical = f.Parameter == CzechWeatherParameter.SignificantWeather ||
                                 f.Parameter == CzechWeatherParameter.WinterRoadIndex;
            byte alpha = hasCuzkBasemap ? (byte)162 : (byte)230;

            double xMinM = FieldMinLon * Math.PI / 180.0;
            double xMaxM = FieldMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(FieldMinLat);
            double yMaxM = ColorRamps.MercatorY(FieldMaxLat);

            // Precompute Mercator-aligned lon/lat lookup tables (zero trig in inner loop!)
            var lons = new double[FieldRasterW];
            for (int x = 0; x < FieldRasterW; x++)
                lons[x] = (xMinM + (x + 0.5) / FieldRasterW * (xMaxM - xMinM)) * 180.0 / Math.PI;

            var lats = new double[FieldRasterH];
            for (int y = 0; y < FieldRasterH; y++)
            {
                double my = yMaxM - (y + 0.5) / FieldRasterH * (yMaxM - yMinM);
                lats[y] = ColorRamps.InverseMercatorY(my);
            }

            int nSamples = samples.Count;
            var sLon = new double[nSamples];
            var sLat = new double[nSamples];
            var sVal = new double[nSamples];
            for (int i = 0; i < nSamples; i++)
            {
                sLon[i] = samples[i].Lon;
                sLat[i] = samples[i].Lat;
                sVal[i] = samples[i].Val;
            }

            byte[] mask = StaticCzechiaRasterMask.Value;
            var pixels = new int[FieldRasterW * FieldRasterH];
            for (int y = 0; y < FieldRasterH; y++)
            {
                double lat = lats[y];
                int rowOff = y * FieldRasterW;
                for (int x = 0; x < FieldRasterW; x++)
                {
                    byte mAlpha = mask[rowOff + x];
                    if (mAlpha == 0) continue;

                    double lon = lons[x];
                    double num = 0, den = 0;
                    double bestD2 = double.MaxValue;
                    double nearestVal = 0;
                    for (int i = 0; i < nSamples; i++)
                    {
                        double dLon = (lon - sLon[i]) * 0.646;
                        double dLat = lat - sLat[i];
                        double d2 = dLon * dLon + dLat * dLat;
                        if (d2 < bestD2) { bestD2 = d2; nearestVal = sVal[i]; }
                        if (d2 < 1e-6) { num = sVal[i]; den = 1.0; break; }
                        double w = 1.0 / (d2 * d2);
                        num += w * sVal[i];
                        den += w;
                    }
                    double val = (isCategorical || den <= 0) ? nearestVal : num / den;

                    SKColor c = isAgreement
                        ? ColorRamps.SampleAgreementColor(val)
                        : isDelta
                            ? ColorRamps.SampleDeltaColor(val)
                            : ColorRamps.SampleParameterColor(f.Parameter, val, f.WindInMs);

                    // Premultiplied BGRA8888 modulated by antialiased Czechia border mask
                    int a = (alpha * mAlpha + 127) / 255;
                    int r = (c.Red * a + 127) / 255;
                    int g = (c.Green * a + 127) / 255;
                    int b = (c.Blue * a + 127) / 255;
                    pixels[rowOff + x] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }

            using var bmp = new SKBitmap(FieldRasterW, FieldRasterH, SKColorType.Bgra8888, SKAlphaType.Premul);
            Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
            bmp.SetImmutable();
            var img = SKImage.FromBitmap(bmp);

            if (FieldImageCache.Count >= MaxFieldCacheEntries)
                ClearFieldCache();

            return FieldImageCache.GetOrAdd(cacheKey, img);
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

            // Progressive 59 District towns at zoom >= 1.35x
            if (zoom >= 1.35)
            {
                DrawTownTier(canvas, mapRect, OrpCatalog.DistrictTowns, project, placed, FontDistrict, 2.0f, new SKColor(30, 41, 59));
            }

            // Progressive 134 secondary ORP towns at zoom >= 2.25x
            if (zoom >= 2.25)
            {
                DrawTownTier(canvas, mapRect, OrpCatalog.SecondaryOrpTowns, project, placed, FontOrp, 1.6f, new SKColor(51, 65, 85));
            }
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
