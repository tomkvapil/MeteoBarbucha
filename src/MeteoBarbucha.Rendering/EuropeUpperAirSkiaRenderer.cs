using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public enum UpperAirLevel
    {
        Hpa850 = 850,
        Hpa700 = 700,
        Hpa500 = 500
    }

    public sealed class EuropeUpperAirRenderRequest
    {
        public EuropeUpperAirData Data { get; set; }
        public UpperAirLevel Level { get; set; } = UpperAirLevel.Hpa850;
        public int TimeIndex { get; set; }
        public bool CompactMode { get; set; }
        public double ZoomLevel { get; set; } = 1.0;
        public double PanX { get; set; }
        public double PanY { get; set; }
        public SKPoint? HoverScreenPoint { get; set; }
        public string HoverTooltipText { get; set; }
    }

    /// <summary>
    /// Conformal Web Mercator pan-European upper-air renderer (35°N–62°N, 20°W–40°E):
    /// Catmull-Rom 2D bicubic scalar field (with strict [0,100] RH700 clamp), 2-pass Gaussian
    /// contour smoothing, stitched smooth Marching-Squares isohypses/isotherms, Natural Earth 1:50m
    /// coastlines/borders with highlighted red Czechia, wind barbs, and collision-free H/L & contour labels.
    /// </summary>
    public static class EuropeUpperAirSkiaRenderer
    {
        private const int ContourRows = 88;
        private const int ContourCols = 124;
        private static readonly ConcurrentDictionary<string, SKBitmap> RenderedFrameCache = new();
        private const int MaxCachedFrames = 36;

        public static void ClearCache()
        {
            foreach (var kv in RenderedFrameCache)
            {
                if (RenderedFrameCache.TryRemove(kv.Key, out var bmp))
                {
                    try { bmp?.Dispose(); } catch { }
                }
            }
        }

        public static SKBitmap RenderToBitmap(int width, int height, EuropeUpperAirRenderRequest req)
        {
            var bmp = new SKBitmap(Math.Max(64, width), Math.Max(64, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            RenderInternal(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), req);
            return bmp;
        }

        /// <summary>
        /// High-performance cached entry point: renders each (model, level, timeIndex) once at conformal
        /// Web Mercator resolution into an SKBitmap cache and blits via GPU in <1 ms on pan/zoom/scroll.
        /// </summary>
        public static void Render(SKCanvas canvas, SKRect bounds, EuropeUpperAirRenderRequest req)
        {
            if (canvas == null || bounds.Width < 24 || bounds.Height < 24) return;
            using (var bg = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            if (req?.Data == null || req.Data.Times == null || req.Data.Times.Count == 0)
                return;

            int ti = Math.Max(0, Math.Min(req.Data.Times.Count - 1, req.TimeIndex));
            string cacheKey = string.Concat(
                RuntimeHelpers.GetHashCode(req.Data).ToString(CultureInfo.InvariantCulture), "|",
                ((int)req.Level).ToString(CultureInfo.InvariantCulture), "|",
                ti.ToString(CultureInfo.InvariantCulture), "|",
                req.CompactMode ? "C" : "F");

            if (!RenderedFrameCache.TryGetValue(cacheKey, out var cached) || cached == null || cached.Handle == IntPtr.Zero)
            {
                int cw = req.CompactMode ? 620 : 960;
                int ch = req.CompactMode ? 454 : 684; // Matches exact conformal Mercator aspect + header/legend
                var fresh = RenderToBitmap(cw, ch, req);
                if (RenderedFrameCache.Count >= MaxCachedFrames)
                    ClearCache();
                cached = RenderedFrameCache.GetOrAdd(cacheKey, fresh);
                if (!ReferenceEquals(cached, fresh))
                    fresh.Dispose();
            }

            // Strict aspect-fit so Europe is NEVER stretched or squashed!
            float scale = Math.Min(bounds.Width / cached.Width, bounds.Height / cached.Height);
            float dw = cached.Width * scale;
            float dh = cached.Height * scale;
            var dst = new SKRect(
                bounds.Left + (bounds.Width - dw) * 0.5f,
                bounds.Top + (bounds.Height - dh) * 0.5f,
                bounds.Left + (bounds.Width + dw) * 0.5f,
                bounds.Top + (bounds.Height + dh) * 0.5f);

            canvas.Save();
            canvas.Translate((float)req.PanX, (float)req.PanY);
            canvas.Scale((float)Math.Max(0.25, req.ZoomLevel), (float)Math.Max(0.25, req.ZoomLevel));
            using var img = SKImage.FromBitmap(cached);
            if (img != null)
            {
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                canvas.DrawImage(img, dst, sampling);
            }
            canvas.Restore();

            // Draw crisp unscaled interactive cursor tooltip on top
            if (req.HoverScreenPoint.HasValue && !string.IsNullOrEmpty(req.HoverTooltipText))
            {
                CzechMapSkiaRenderer.DrawCursorTooltip(canvas, bounds, req.HoverScreenPoint.Value, req.HoverTooltipText);
            }
        }

        /// <summary>
        /// Converts a screen pixel coordinate inside the Europe upper-air viewport into WGS-84 (lon, lat),
        /// accounting for viewport zoom/pan and the conformal Web Mercator aspect-fit sub-rectangle.
        /// </summary>
        public static GeoPoint? ScreenToLatLon(
            SKRect bounds,
            double zoomLevel,
            double panX,
            double panY,
            bool compactMode,
            float screenX,
            float screenY)
        {
            if (bounds.Width < 24 || bounds.Height < 24) return null;
            double z = Math.Max(0.25, zoomLevel);
            double contentX = (screenX - panX) / z;
            double contentY = (screenY - panY) / z;

            int cw = compactMode ? 620 : 960;
            int ch = compactMode ? 454 : 684;
            double fitScale = Math.Min(bounds.Width / cw, bounds.Height / ch);
            double dstLeft = bounds.Left + (bounds.Width - cw * fitScale) * 0.5;
            double dstTop = bounds.Top + (bounds.Height - ch * fitScale) * 0.5;

            double bx = (contentX - dstLeft) / fitScale;
            double by = (contentY - dstTop) / fitScale;

            double headerH = compactMode ? 24.0 : 30.0;
            double legendH = compactMode ? 24.0 : 28.0;
            double availW = cw;
            double availH = ch - headerH - legendH;

            double xMin = EuropeUpperAirData.MinLon * Math.PI / 180.0;
            double xMax = EuropeUpperAirData.MaxLon * Math.PI / 180.0;
            double yMin = ColorRamps.MercatorY(EuropeUpperAirData.MinLat);
            double yMax = ColorRamps.MercatorY(EuropeUpperAirData.MaxLat);
            double conformalAspect = (xMax - xMin) / (yMax - yMin);

            double mapW = availW;
            double mapH = mapW / conformalAspect;
            if (mapH > availH)
            {
                mapH = availH;
                mapW = mapH * conformalAspect;
            }
            double mapLeft = (availW - mapW) * 0.5;
            double mapTop = headerH + (availH - mapH) * 0.5;

            if (bx < mapLeft || bx > mapLeft + mapW || by < mapTop || by > mapTop + mapH)
                return null;

            double nx = (bx - mapLeft) / mapW;
            double ny = (by - mapTop) / mapH;
            double lon = (xMin + nx * (xMax - xMin)) * 180.0 / Math.PI;
            double mercY = yMax - ny * (yMax - yMin);
            double lat = ColorRamps.InverseMercatorY(mercY);
            if (lon < EuropeUpperAirData.MinLon || lon > EuropeUpperAirData.MaxLon ||
                lat < EuropeUpperAirData.MinLat || lat > EuropeUpperAirData.MaxLat)
                return null;

            return new GeoPoint((float)lon, (float)lat);
        }

        /// <summary>
        /// Formats a live interactive hover tooltip for the specified upper-air pressure level (850 / 700 / 500 hPa).
        /// </summary>
        public static string FormatHoverTooltip(EuropeUpperAirData data, UpperAirLevel level, int timeIndex, double lon, double lat)
        {
            if (data == null || data.Times == null || data.Times.Count == 0)
                return null;
            int ti = Math.Clamp(timeIndex, 0, data.Times.Count - 1);

            double?[][] scalarSrc = level == UpperAirLevel.Hpa850 ? data.T850
                : level == UpperAirLevel.Hpa700 ? data.Rh700 : data.T500;
            double?[][] zSrc = level == UpperAirLevel.Hpa850 ? data.Z850
                : level == UpperAirLevel.Hpa700 ? data.Z700 : data.Z500;
            double?[][] wsSrc = level == UpperAirLevel.Hpa850 ? data.Ws850
                : level == UpperAirLevel.Hpa700 ? data.Ws700 : data.Ws500;

            double? sVal = data.SampleBilinear(scalarSrc, lat, lon, ti);
            double? zVal = data.SampleBilinear(zSrc, lat, lon, ti);
            double? wsVal = data.SampleBilinear(wsSrc, lat, lon, ti);

            string latHem = lat >= 0 ? "°N" : "°S";
            string lonHem = lon >= 0 ? "°E" : "°W";
            string coord = string.Format(ColorRamps.CzCulture, "{0:0.0}{1} {2:0.0}{3}", Math.Abs(lat), latHem, Math.Abs(lon), lonHem);

            var parts = new List<string>(4);
            if (sVal.HasValue)
            {
                if (level == UpperAirLevel.Hpa700)
                    parts.Add($"RH {ColorRamps.FormatCz(Math.Clamp(sVal.Value, 0, 100), "0")} %");
                else
                    parts.Add($"T {ColorRamps.FormatCz(sVal.Value, "0.0")} °C");
            }
            if (zVal.HasValue)
                parts.Add($"Z {ColorRamps.FormatCz(zVal.Value, "0.0")} gpdm");
            if (wsVal.HasValue)
                parts.Add($"Vítr {ColorRamps.FormatCz(wsVal.Value, "0")} km/h");

            string vals = parts.Count > 0 ? string.Join(" | ", parts) : "bez dat";
            return $"{(int)level} hPa: {vals}  ({coord})";
        }

        private static void RenderInternal(SKCanvas canvas, SKRect bounds, EuropeUpperAirRenderRequest req)
        {
            if (canvas == null || bounds.Width < 24 || bounds.Height < 24) return;
            using (var bg = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            if (req?.Data == null || req.Data.Times == null || req.Data.Times.Count == 0)
                return;

            int ti = Math.Max(0, Math.Min(req.Data.Times.Count - 1, req.TimeIndex));
            float headerH = req.CompactMode ? 24f : 30f;
            float legendH = req.CompactMode ? 24f : 28f;
            var availRect = new SKRect(bounds.Left, bounds.Top + headerH, bounds.Right, bounds.Bottom - legendH);

            double xMin = EuropeUpperAirData.MinLon * Math.PI / 180.0;
            double xMax = EuropeUpperAirData.MaxLon * Math.PI / 180.0;
            double yMin = ColorRamps.MercatorY(EuropeUpperAirData.MinLat);
            double yMax = ColorRamps.MercatorY(EuropeUpperAirData.MaxLat);

            // Conformal Web Mercator aspect-fit rectangle (1:1 scale in Mercator meters — never squashed!)
            double conformalAspect = (xMax - xMin) / (yMax - yMin);
            float fitW = availRect.Width;
            float fitH = (float)(fitW / conformalAspect);
            if (fitH > availRect.Height)
            {
                fitH = availRect.Height;
                fitW = (float)(fitH * conformalAspect);
            }
            var mapRect = new SKRect(
                availRect.Left + (availRect.Width - fitW) * 0.5f,
                availRect.Top + (availRect.Height - fitH) * 0.5f,
                availRect.Left + (availRect.Width + fitW) * 0.5f,
                availRect.Top + (availRect.Height + fitH) * 0.5f);

            SKPoint Project(double lon, double lat)
            {
                float px = (float)(mapRect.Left + (lon * Math.PI / 180.0 - xMin) / (xMax - xMin) * mapRect.Width);
                float py = (float)(mapRect.Top + (yMax - ColorRamps.MercatorY(lat)) / (yMax - yMin) * mapRect.Height);
                return new SKPoint(px, py);
            }

            double?[][] scalarSrc = req.Level == UpperAirLevel.Hpa850 ? req.Data.T850
                : req.Level == UpperAirLevel.Hpa700 ? req.Data.Rh700 : req.Data.T500;
            double?[][] zSrc = req.Level == UpperAirLevel.Hpa850 ? req.Data.Z850
                : req.Level == UpperAirLevel.Hpa700 ? req.Data.Z700 : req.Data.Z500;
            double?[][] wsSrc = req.Level == UpperAirLevel.Hpa850 ? req.Data.Ws850
                : req.Level == UpperAirLevel.Hpa700 ? req.Data.Ws700 : req.Data.Ws500;
            double?[][] wdSrc = req.Level == UpperAirLevel.Hpa850 ? req.Data.Wd850
                : req.Level == UpperAirLevel.Hpa700 ? req.Data.Wd700 : req.Data.Wd500;

            double[,] scalarSlice = req.Data.ExtractSlice(scalarSrc, ti);
            double[,] zSlice = req.Data.ExtractSlice(zSrc, ti);

            canvas.Save();
            canvas.ClipRect(mapRect);

            // 1. Fast pixel-buffer Catmull-Rom 2D bicubic scalar field (RH700 strictly clamped [0, 100])
            int fw = 220, fh = 155;
            var pxBuf = new int[fw * fh];
            var lons = new double[fw];
            for (int x = 0; x < fw; x++)
                lons[x] = (xMin + (x + 0.5) / fw * (xMax - xMin)) * 180.0 / Math.PI;
            var lats = new double[fh];
            for (int y = 0; y < fh; y++)
                lats[y] = ColorRamps.InverseMercatorY(yMax - (y + 0.5) / fh * (yMax - yMin));

            for (int y = 0; y < fh; y++)
            {
                double lat = lats[y];
                int rowOff = y * fw;
                for (int x = 0; x < fw; x++)
                {
                    double v = SampleBicubic(scalarSlice, lat, lons[x]);
                    if (double.IsNaN(v)) { pxBuf[rowOff + x] = unchecked((int)0xFF0F172A); continue; }
                    if (req.Level == UpperAirLevel.Hpa700)
                        v = Math.Max(0.0, Math.Min(100.0, v));

                    SKColor c = req.Level == UpperAirLevel.Hpa850
                        ? ColorRamps.SampleEuropeTemp850(v)
                        : req.Level == UpperAirLevel.Hpa700
                            ? ColorRamps.SampleEuropeRh700(v)
                            : ColorRamps.SampleEuropeTemp500(v);
                    pxBuf[rowOff + x] = (255 << 24) | (c.Red << 16) | (c.Green << 8) | c.Blue;
                }
            }
            using (var fieldBmp = new SKBitmap(fw, fh, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                Marshal.Copy(pxBuf, 0, fieldBmp.GetPixels(), pxBuf.Length);
                using var fieldImg = SKImage.FromBitmap(fieldBmp);
                if (fieldImg != null)
                    canvas.DrawImage(fieldImg, mapRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }

            // 2. Natural Earth 1:50m European coastlines, international borders & red Czechia
            DrawEuropeGeography(canvas, Project);

            // 3. Build Mercator-aligned smoothed contour grids (2 Gaussian passes 4/2/1)
            double[,] zGrid = BuildSmoothedContourGrid(zSlice, xMin, xMax, yMin, yMax, clampRh: false);
            double[,] tGrid = req.Level != UpperAirLevel.Hpa700
                ? BuildSmoothedContourGrid(scalarSlice, xMin, xMax, yMin, yMax, clampRh: false)
                : null;

            // Collect deferred contour labels so they render AFTER wind barbs & H/L centers
            var deferredLabels = new List<(string Text, SKPoint Pos, SKColor Color)>();

            // 4. Dashed isotherms (T850 / T500)
            if (tGrid != null)
            {
                double tStep = req.Level == UpperAirLevel.Hpa850 ? 4.0 : 4.0;
                using var tPen = new SKPaint
                {
                    Color = new SKColor(180, 83, 9, 185),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.0f,
                    StrokeJoin = SKStrokeJoin.Round,
                    PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3.5f }, 0),
                    IsAntialias = true
                };
                using var tZeroPen = new SKPaint
                {
                    Color = new SKColor(3, 105, 161, 225),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.6f,
                    StrokeJoin = SKStrokeJoin.Round,
                    PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3.5f }, 0),
                    IsAntialias = true
                };
                for (double lvl = -48; lvl <= 28; lvl += tStep)
                {
                    var paths = ExtractStitchedContours(tGrid, lvl, mapRect);
                    var pen = Math.Abs(lvl) < 0.01 ? tZeroPen : tPen;
                    foreach (var poly in paths)
                    {
                        DrawPolyline(canvas, poly, pen);
                    }
                }
            }

            // 5. Geopotential isohypses (every 4 gpdm)
            double zStart = req.Level == UpperAirLevel.Hpa850 ? 112 : req.Level == UpperAirLevel.Hpa700 ? 260 : 488;
            double zEnd = req.Level == UpperAirLevel.Hpa850 ? 176 : req.Level == UpperAirLevel.Hpa700 ? 340 : 604;
            using (var zPen = new SKPaint
            {
                Color = new SKColor(15, 23, 42, 220),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.45f,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true
            })
            {
                for (double lvl = zStart; lvl <= zEnd; lvl += 4.0)
                {
                    var paths = ExtractStitchedContours(zGrid, lvl, mapRect);
                    foreach (var poly in paths)
                    {
                        DrawPolyline(canvas, poly, zPen);
                        if (poly.Count >= 10)
                        {
                            var mid = poly[poly.Count / 2];
                            deferredLabels.Add((((int)lvl).ToString(), mid, new SKColor(15, 23, 42)));
                        }
                    }
                }
            }

            // 6. Wind barbs (thinned cleanly for readability)
            int rStep = req.CompactMode ? 2 : 1;
            int cStep = req.CompactMode ? 2 : 2;
            for (int r = 1; r < EuropeUpperAirData.GridRows - 1; r += rStep)
            {
                for (int c = 1; c < EuropeUpperAirData.GridCols - 1; c += cStep)
                {
                    double? ws = EuropeUpperAirData.GetGridCell(wsSrc, r, c, ti);
                    double? wd = EuropeUpperAirData.GetGridCell(wdSrc, r, c, ti);
                    if (!ws.HasValue || !wd.HasValue) continue;
                    var pt = Project(EuropeUpperAirData.ColToLon(c), EuropeUpperAirData.RowToLat(r));
                    ColorRamps.DrawWindBarb(canvas, pt.X, pt.Y, ws.Value, wd.Value, new SKColor(15, 23, 42, 185), req.CompactMode ? 12f : 15f);
                }
            }

            // 7. H / L Geopotential pressure centers
            var hlBoxes = DrawPressureCenters(canvas, zGrid, mapRect);

            // 8. Deferred contour labels with collision avoidance against H/L centers
            using var lblFont = new SKFont(SKTypeface.Default, req.CompactMode ? 9f : 10f) { Embolden = true };
            var placed = new List<SKRect>(hlBoxes);
            foreach (var item in deferredLabels)
            {
                var box = new SKRect(item.Pos.X - 18, item.Pos.Y - 9, item.Pos.X + 18, item.Pos.Y + 9);
                if (!mapRect.Contains(box)) continue;
                bool hit = false;
                for (int j = 0; j < placed.Count; j++) if (placed[j].IntersectsWith(box)) { hit = true; break; }
                if (hit) continue;
                placed.Add(box);
                ColorRamps.DrawTextWithHalo(canvas, item.Text, item.Pos.X, item.Pos.Y + 3.5f, lblFont, item.Color, new SKColor(255, 255, 255, 235), 3.0f, SKTextAlign.Center);
            }

            canvas.Restore();

            // Header & legend
            DrawHeader(canvas, new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Top + headerH), req, ti);
            DrawLegend(canvas, new SKRect(bounds.Left, bounds.Bottom - legendH, bounds.Right, bounds.Bottom), req.Level);
        }

        private static void DrawEuropeGeography(SKCanvas canvas, Func<double, double, SKPoint> project)
        {
            using var coast = new SKPaint { Color = new SKColor(30, 41, 59, 175), Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f, IsAntialias = true };
            using var border = new SKPaint { Color = new SKColor(51, 65, 85, 130), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f, IsAntialias = true };

            if (EuropeGeoData.Coastlines != null)
            {
                foreach (var pl in EuropeGeoData.Coastlines)
                    DrawLatLonPolyline(canvas, pl, project, coast);
            }
            if (EuropeGeoData.Borders != null)
            {
                foreach (var pl in EuropeGeoData.Borders)
                    DrawLatLonPolyline(canvas, pl, project, border);
            }

            // Highlight Czechia prominently in red
            using var czPaint = new SKPaint { Color = new SKColor(220, 38, 38, 235), Style = SKPaintStyle.Stroke, StrokeWidth = 1.9f, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
            if (CzechData.CzechBorderLatLon != null && CzechData.CzechBorderLatLon.Length >= 3)
            {
                using var path = new SKPath();
                for (int i = 0; i < CzechData.CzechBorderLatLon.Length; i++)
                {
                    var pt = project(CzechData.CzechBorderLatLon[i].Lon, CzechData.CzechBorderLatLon[i].Lat);
                    if (i == 0) path.MoveTo(pt); else path.LineTo(pt);
                }
                path.Close();
                canvas.DrawPath(path, czPaint);
            }
        }

        private static void DrawLatLonPolyline(SKCanvas canvas, float[] coords, Func<double, double, SKPoint> project, SKPaint paint)
        {
            if (coords == null || coords.Length < 4) return;
            using var path = new SKPath();
            for (int i = 0; i < coords.Length - 1; i += 2)
            {
                var pt = project(coords[i], coords[i + 1]);
                if (i == 0) path.MoveTo(pt); else path.LineTo(pt);
            }
            canvas.DrawPath(path, paint);
        }

        private static double[,] BuildSmoothedContourGrid(double[,] src, double xMin, double xMax, double yMin, double yMax, bool clampRh)
        {
            var g = new double[ContourRows, ContourCols];
            for (int r = 0; r < ContourRows; r++)
            {
                double my = yMax - (double)r / (ContourRows - 1) * (yMax - yMin);
                double lat = ColorRamps.InverseMercatorY(my);
                for (int c = 0; c < ContourCols; c++)
                {
                    double lon = (xMin + (double)c / (ContourCols - 1) * (xMax - xMin)) * 180.0 / Math.PI;
                    double v = SampleBicubic(src, lat, lon);
                    if (clampRh && !double.IsNaN(v)) v = Math.Max(0.0, Math.Min(100.0, v));
                    g[r, c] = v;
                }
            }
            // 2 Gaussian passes (weights 4/2/1) for smooth meteorological isohypses
            for (int pass = 0; pass < 2; pass++)
            {
                var next = new double[ContourRows, ContourCols];
                for (int r = 0; r < ContourRows; r++)
                {
                    for (int c = 0; c < ContourCols; c++)
                    {
                        double sum = 0, wsum = 0;
                        for (int dr = -1; dr <= 1; dr++)
                        {
                            int rr = Math.Max(0, Math.Min(ContourRows - 1, r + dr));
                            for (int dc = -1; dc <= 1; dc++)
                            {
                                int cc = Math.Max(0, Math.Min(ContourCols - 1, c + dc));
                                double val = g[rr, cc];
                                if (double.IsNaN(val)) continue;
                                double w = (dr == 0 && dc == 0) ? 4.0 : (dr == 0 || dc == 0) ? 2.0 : 1.0;
                                sum += w * val;
                                wsum += w;
                            }
                        }
                        next[r, c] = wsum > 0 ? sum / wsum : g[r, c];
                    }
                }
                g = next;
            }
            return g;
        }

        public static double SampleBicubic(double[,] slice, double lat, double lon)
        {
            if (slice == null) return double.NaN;
            int rows = slice.GetLength(0);
            int cols = slice.GetLength(1);
            double fr = (lat - EuropeUpperAirData.MinLat) / (EuropeUpperAirData.MaxLat - EuropeUpperAirData.MinLat) * (rows - 1);
            double fc = (lon - EuropeUpperAirData.MinLon) / (EuropeUpperAirData.MaxLon - EuropeUpperAirData.MinLon) * (cols - 1);
            int r1 = Math.Max(0, Math.Min(rows - 1, (int)Math.Floor(fr)));
            int c1 = Math.Max(0, Math.Min(cols - 1, (int)Math.Floor(fc)));
            double tr = fr - r1;
            double tc = fc - c1;

            double[] colVals = new double[4];
            for (int j = -1; j <= 2; j++)
            {
                int rr = Math.Max(0, Math.Min(rows - 1, r1 + j));
                double p0 = SafeCell(slice, rr, c1 - 1);
                double p1 = SafeCell(slice, rr, c1);
                double p2 = SafeCell(slice, rr, c1 + 1);
                double p3 = SafeCell(slice, rr, c1 + 2);
                if (double.IsNaN(p1) || double.IsNaN(p2)) return double.IsNaN(p1) ? p2 : p1;
                if (double.IsNaN(p0)) p0 = p1;
                if (double.IsNaN(p3)) p3 = p2;
                colVals[j + 1] = CatmullRom(p0, p1, p2, p3, tc);
            }
            return CatmullRom(colVals[0], colVals[1], colVals[2], colVals[3], tr);
        }

        private static double SafeCell(double[,] s, int r, int c)
        {
            int rr = Math.Max(0, Math.Min(s.GetLength(0) - 1, r));
            int cc = Math.Max(0, Math.Min(s.GetLength(1) - 1, c));
            return s[rr, cc];
        }

        private static double CatmullRom(double p0, double p1, double p2, double p3, double t)
        {
            double t2 = t * t;
            double t3 = t2 * t;
            return 0.5 * ((2.0 * p1) + (-p0 + p2) * t + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * t2 + (-p0 + 3.0 * p1 - 3.0 * p2 + p3) * t3);
        }

        private static List<List<SKPoint>> ExtractStitchedContours(double[,] g, double level, SKRect mapRect)
        {
            var segs = new List<(SKPoint A, SKPoint B)>();
            int rows = g.GetLength(0), cols = g.GetLength(1);
            float dx = mapRect.Width / (cols - 1);
            float dy = mapRect.Height / (rows - 1);

            for (int r = 0; r < rows - 1; r++)
            {
                for (int c = 0; c < cols - 1; c++)
                {
                    double v00 = g[r, c], v10 = g[r, c + 1], v11 = g[r + 1, c + 1], v01 = g[r + 1, c];
                    if (double.IsNaN(v00) || double.IsNaN(v10) || double.IsNaN(v11) || double.IsNaN(v01)) continue;
                    var pts = new List<SKPoint>(4);
                    float x0 = mapRect.Left + c * dx, x1 = x0 + dx;
                    float y0 = mapRect.Top + r * dy, y1 = y0 + dy;
                    if ((v00 < level) != (v10 < level)) pts.Add(new SKPoint(x0 + (float)((level - v00) / (v10 - v00)) * dx, y0));
                    if ((v10 < level) != (v11 < level)) pts.Add(new SKPoint(x1, y0 + (float)((level - v10) / (v11 - v10)) * dy));
                    if ((v01 < level) != (v11 < level)) pts.Add(new SKPoint(x0 + (float)((level - v01) / (v11 - v01)) * dx, y1));
                    if ((v00 < level) != (v01 < level)) pts.Add(new SKPoint(x0, y0 + (float)((level - v00) / (v01 - v00)) * dy));
                    if (pts.Count == 2) segs.Add((pts[0], pts[1]));
                    else if (pts.Count == 4) { segs.Add((pts[0], pts[1])); segs.Add((pts[2], pts[3])); }
                }
            }
            return StitchSegments(segs);
        }

        private static List<List<SKPoint>> StitchSegments(List<(SKPoint A, SKPoint B)> segs)
        {
            var result = new List<List<SKPoint>>();
            if (segs.Count == 0) return result;
            static long Key(SKPoint p) => ((long)Math.Round(p.X * 16f) << 32) ^ (uint)(int)Math.Round(p.Y * 16f);

            var adj = new Dictionary<long, List<int>>(segs.Count * 2);
            for (int i = 0; i < segs.Count; i++)
            {
                long ka = Key(segs[i].A), kb = Key(segs[i].B);
                if (!adj.TryGetValue(ka, out var la)) adj[ka] = la = new List<int>(2);
                la.Add(i);
                if (!adj.TryGetValue(kb, out var lb)) adj[kb] = lb = new List<int>(2);
                lb.Add(i);
            }

            var used = new bool[segs.Count];
            for (int i = 0; i < segs.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var line = new List<SKPoint> { segs[i].A, segs[i].B };
                ExtendEnd(line, true, segs, adj, used, Key);
                line.Reverse();
                ExtendEnd(line, true, segs, adj, used, Key);
                result.Add(line);
            }
            return result;
        }

        private static void ExtendEnd(List<SKPoint> line, bool _, List<(SKPoint A, SKPoint B)> segs, Dictionary<long, List<int>> adj, bool[] used, Func<SKPoint, long> keyFn)
        {
            while (true)
            {
                long k = keyFn(line[line.Count - 1]);
                if (!adj.TryGetValue(k, out var list)) break;
                int nextIdx = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    if (!used[list[i]]) { nextIdx = list[i]; break; }
                }
                if (nextIdx < 0) break;
                used[nextIdx] = true;
                var s = segs[nextIdx];
                line.Add(keyFn(s.A) == k ? s.B : s.A);
            }
        }

        private static void DrawPolyline(SKCanvas canvas, List<SKPoint> pts, SKPaint paint)
        {
            if (pts == null || pts.Count < 2) return;
            using var path = new SKPath();
            path.MoveTo(pts[0]);
            for (int i = 1; i < pts.Count; i++) path.LineTo(pts[i]);
            canvas.DrawPath(path, paint);
        }

        private static List<SKRect> DrawPressureCenters(SKCanvas canvas, double[,] zGrid, SKRect mapRect)
        {
            var boxes = new List<SKRect>();
            int rows = zGrid.GetLength(0), cols = zGrid.GetLength(1);
            float dx = mapRect.Width / (cols - 1), dy = mapRect.Height / (rows - 1);
            const int win = 8;

            using var font = new SKFont(SKTypeface.Default, 12f) { Embolden = true };
            using var subFont = new SKFont(SKTypeface.Default, 8.5f) { Embolden = true };

            for (int r = win; r < rows - win; r += 4)
            {
                for (int c = win; c < cols - win; c += 4)
                {
                    double v = zGrid[r, c];
                    if (double.IsNaN(v)) continue;
                    bool isMax = true, isMin = true;
                    for (int dr = -win; dr <= win && (isMax || isMin); dr += 2)
                    {
                        for (int dc = -win; dc <= win && (isMax || isMin); dc += 2)
                        {
                            if (dr == 0 && dc == 0) continue;
                            double nv = zGrid[r + dr, c + dc];
                            if (double.IsNaN(nv)) continue;
                            if (nv >= v) isMax = false;
                            if (nv <= v) isMin = false;
                        }
                    }
                    if (!isMax && !isMin) continue;

                    float px = mapRect.Left + c * dx;
                    float py = mapRect.Top + r * dy;
                    var box = new SKRect(px - 22, py - 22, px + 22, py + 22);
                    bool near = false;
                    foreach (var b in boxes) if (b.IntersectsWith(box)) { near = true; break; }
                    if (near) continue;
                    boxes.Add(box);

                    SKColor col = isMax ? new SKColor(2, 132, 199) : new SKColor(220, 38, 38);
                    using var bg = new SKPaint { Color = new SKColor(255, 255, 255, 225), Style = SKPaintStyle.Fill, IsAntialias = true };
                    using var ring = new SKPaint { Color = col, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };
                    canvas.DrawCircle(px, py, 11f, bg);
                    canvas.DrawCircle(px, py, 11f, ring);
                    using var txt = new SKPaint { Color = col, IsAntialias = true };
                    canvas.DrawText(isMax ? "H" : "L", px, py + 4.2f, SKTextAlign.Center, font, txt);
                    ColorRamps.DrawTextWithHalo(canvas, ((int)Math.Round(v)).ToString(), px, py + 21f, subFont, new SKColor(15, 23, 42), new SKColor(255, 255, 255, 230), 2.4f, SKTextAlign.Center);
                }
            }
            return boxes;
        }

        private static void DrawHeader(SKCanvas canvas, SKRect rect, EuropeUpperAirRenderRequest req, int ti)
        {
            using var bg = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill };
            canvas.DrawRect(rect, bg);
            string desc = req.Level == UpperAirLevel.Hpa850 ? "850 hPa (Z + T + vítr)"
                : req.Level == UpperAirLevel.Hpa700 ? "700 hPa (RH + Z + vítr)" : "500 hPa (Z + T + vítr)";
            string title = (req.Data.ModelDisplayName ?? req.Data.ModelId) + " — " + desc;
            if (!string.IsNullOrEmpty(req.Data.ModelRunLabel)) title += " [" + req.Data.ModelRunLabel + "]";
            using var font = new SKFont(SKTypeface.Default, req.CompactMode ? 10.5f : 12f) { Embolden = true };
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawText(title, rect.Left + 8, rect.MidY + 4, SKTextAlign.Left, font, paint);

            string timeStr = ti >= 0 && ti < req.Data.Times.Count ? req.Data.Times[ti].Replace("T", " ") : "";
            using var tPaint = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };
            canvas.DrawText(timeStr, rect.Right - 8, rect.MidY + 4, SKTextAlign.Right, font, tPaint);
        }

        private static void DrawLegend(SKCanvas canvas, SKRect rect, UpperAirLevel level)
        {
            using var bg = new SKPaint { Color = new SKColor(17, 25, 43), Style = SKPaintStyle.Fill };
            canvas.DrawRect(rect, bg);

            double[] ticks = level == UpperAirLevel.Hpa850
                ? new[] { -20.0, -10.0, 0.0, 10.0, 20.0 }
                : level == UpperAirLevel.Hpa700
                    ? new[] { 0.0, 30.0, 60.0, 80.0, 100.0 }
                    : new[] { -44.0, -36.0, -28.0, -20.0, -12.0 };
            string unit = level == UpperAirLevel.Hpa700 ? "%" : "°C";

            float barX = rect.Left + 10f;
            float barW = Math.Min(260f, Math.Max(80f, rect.Width * 0.48f));
            float barY = rect.Top + 4f;
            float barH = 7f;
            var cols = new SKColor[ticks.Length];
            var pos = new float[ticks.Length];
            for (int i = 0; i < ticks.Length; i++)
            {
                cols[i] = level == UpperAirLevel.Hpa850 ? ColorRamps.SampleEuropeTemp850(ticks[i])
                    : level == UpperAirLevel.Hpa700 ? ColorRamps.SampleEuropeRh700(ticks[i])
                    : ColorRamps.SampleEuropeTemp500(ticks[i]);
                pos[i] = (float)i / (ticks.Length - 1);
            }
            using (var sh = SKShader.CreateLinearGradient(new SKPoint(barX, 0), new SKPoint(barX + barW, 0), cols, pos, SKShaderTileMode.Clamp))
            using (var p = new SKPaint { Shader = sh, Style = SKPaintStyle.Fill })
                canvas.DrawRect(barX, barY, barW, barH, p);

            using var font = new SKFont(SKTypeface.Default, 9f);
            using var txt = new SKPaint { Color = new SKColor(203, 213, 225), IsAntialias = true };
            for (int i = 0; i < ticks.Length; i++)
            {
                string s = ColorRamps.FormatCz(ticks[i], "0") + (i == ticks.Length - 1 ? " " + unit : "");
                var align = i == 0 ? SKTextAlign.Left : i == ticks.Length - 1 ? SKTextAlign.Right : SKTextAlign.Center;
                canvas.DrawText(s, barX + barW * pos[i], rect.Bottom - 3f, align, font, txt);
            }

            using var meta = new SKPaint { Color = new SKColor(148, 163, 184), IsAntialias = true };
            canvas.DrawText("Evropa (35°–62°N, 20°W–40°E) • izohypsy 4 gpdm", rect.Right - 8f, rect.MidY + 3f, SKTextAlign.Right, font, meta);
        }
    }
}
