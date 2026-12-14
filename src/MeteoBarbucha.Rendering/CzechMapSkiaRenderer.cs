using System;
using System.Collections.Generic;
using System.Globalization;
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

        private static readonly SKColorFilter DesaturateFilter = SKColorFilter.CreateColorMatrix(new float[]
        {
            0.34f, 0.56f, 0.10f, 0f, 0.04f,
            0.24f, 0.66f, 0.10f, 0f, 0.04f,
            0.24f, 0.56f, 0.20f, 0f, 0.04f,
            0f,    0f,    0f,    1f, 0f
        });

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

            // Natural cartographic parchment base (#EDF0EA)
            using (var bg = new SKPaint { Color = new SKColor(237, 240, 234), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            // Web Mercator projection matching official ČÚZK ZTM_WM tiles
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

            SKPoint Project(double lon, double lat)
            {
                float px = (float)(mapRect.MidX + (lon * Math.PI / 180.0 - cxM) * scale);
                float py = (float)(mapRect.MidY - (ColorRamps.MercatorY(lat) - cyM) * scale);
                return new SKPoint(px, py);
            }

            (double Lon, double Lat) Unproject(float px, float py)
            {
                double lon = ((px - mapRect.MidX) / scale + cxM) * 180.0 / Math.PI;
                double my = cyM - (py - mapRect.MidY) / scale;
                double lat = ColorRamps.InverseMercatorY(my);
                return (lon, lat);
            }

            canvas.Save();
            canvas.ClipRect(mapRect);

            // 1. Official ČÚZK ZTM_WM / ORTOFOTO_WM basemap tiles (when provided)
            bool drewTiles = false;
            if (req.BasemapTiles != null && req.BasemapTiles.Count > 0)
            {
                using var tilePaint = new SKPaint
                {
                    IsAntialias = true,
                    ColorFilter = req.BasemapStyle == CuzkMapStyle.GrayDesaturated ? DesaturateFilter : null
                };
                foreach (var kv in req.BasemapTiles)
                {
                    var tileBmp = kv.Value;
                    if (tileBmp == null || tileBmp.Handle == IntPtr.Zero || tileBmp.Width <= 0) continue;
                    var tb = CuzkTileService.TileToBounds(kv.Key.Z, kv.Key.X, kv.Key.Y);
                    var tl = Project(tb.MinLon, tb.MaxLat);
                    var br = Project(tb.MaxLon, tb.MinLat);
                    var dst = new SKRect(tl.X, tl.Y, br.X, br.Y);
                    if (!dst.IntersectsWith(mapRect)) continue;
                    canvas.DrawBitmap(tileBmp, dst, tilePaint);
                    drewTiles = true;
                }
            }

            // Subtle lat/lon graticule when no tiles loaded
            if (!drewTiles)
            {
                using var gridPaint = new SKPaint { Color = new SKColor(100, 116, 139, 36), StrokeWidth = 0.8f, Style = SKPaintStyle.Stroke };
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

            // 2. Surrounding countries borders & subtle labels (Natural Earth 1:50m)
            DrawSurroundingCountries(canvas, mapRect, Project);

            // 3. Build Czechia 14 Kraje paths
            var krajePaths = BuildKrajePaths(Project);

            // Soft white under-fill if offline (no ČÚZK tiles)
            if (!drewTiles)
            {
                using var czBase = new SKPaint { Color = new SKColor(250, 252, 254), Style = SKPaintStyle.Fill, IsAntialias = true };
                foreach (var p in krajePaths) canvas.DrawPath(p, czBase);
            }

            // 4. Translucent smooth IDW meteorological field clipped inside Czechia
            if (req.Forecast != null && !string.IsNullOrEmpty(req.ModelKey))
            {
                DrawMeteorologicalField(canvas, mapRect, krajePaths, req, Unproject, drewTiles);
            }

            // 5. Progressive ORP vector borders when zoomed >= 1.6x
            if (zoom >= 1.6 && CzechGeoData.OrpPolygons != null)
            {
                using var orpBorder = new SKPaint
                {
                    Color = new SKColor(51, 65, 85, zoom >= 2.2 ? (byte)110 : (byte)75),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.75f,
                    IsAntialias = true
                };
                for (int i = 0; i < CzechGeoData.OrpPolygons.Length; i++)
                {
                    var poly = CzechGeoData.OrpPolygons[i];
                    if (poly == null || poly.Length < 6) continue;
                    using var path = new SKPath();
                    for (int k = 0; k < poly.Length - 1; k += 2)
                    {
                        var pt = Project(poly[k], poly[k + 1]);
                        if (k == 0) path.MoveTo(pt); else path.LineTo(pt);
                    }
                    path.Close();
                    canvas.DrawPath(path, orpBorder);
                }
            }

            // 6. Crisp 14 Kraje borders
            using (var krajStroke = new SKPaint
            {
                Color = new SKColor(30, 41, 59, 165),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.25f,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true
            })
            {
                foreach (var p in krajePaths) canvas.DrawPath(p, krajStroke);
            }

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
                using var zFont = new SKFont(SKTypeface.Default, 11f) { Embolden = true };
                using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 195), Style = SKPaintStyle.Fill, IsAntialias = true };
                var pill = new SKRect(mapRect.Right - 58, mapRect.Top + 6, mapRect.Right - 8, mapRect.Top + 26);
                canvas.DrawRoundRect(pill, 5, 5, pillBg);
                using var zPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.DrawText(zText, pill.MidX, pill.MidY + 4, SKTextAlign.Center, zFont, zPaint);
            }

            canvas.Restore(); // end mapRect clip
            foreach (var p in krajePaths) p.Dispose();

            // 9. Optional header & calibrated colorbar legend
            if (req.ShowHeaderAndLegend)
            {
                DrawHeader(canvas, new SKRect(bounds.Left, bounds.Top, bounds.Right, bounds.Top + headerH), req);
                DrawColorbar(canvas, new SKRect(bounds.Left, bounds.Bottom - legendH, bounds.Right, bounds.Bottom), req);
            }
        }

        private static List<SKPath> BuildKrajePaths(Func<double, double, SKPoint> project)
        {
            var list = new List<SKPath>(CzechGeoData.KrajePolygons.Length);
            for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
            {
                var poly = CzechGeoData.KrajePolygons[i];
                var path = new SKPath();
                if (poly != null && poly.Length >= 6)
                {
                    for (int k = 0; k < poly.Length - 1; k += 2)
                    {
                        var pt = project(poly[k], poly[k + 1]);
                        if (k == 0) path.MoveTo(pt); else path.LineTo(pt);
                    }
                    path.Close();
                }
                list.Add(path);
            }
            return list;
        }

        private static void DrawSurroundingCountries(SKCanvas canvas, SKRect mapRect, Func<double, double, SKPoint> project)
        {
            using var borderPaint = new SKPaint
            {
                Color = new SKColor(71, 85, 105, 130),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.1f,
                PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3.5f }, 0),
                IsAntialias = true
            };

            if (EuropeGeoData.Borders != null)
            {
                for (int i = 0; i < EuropeGeoData.Borders.Length; i++)
                {
                    var line = EuropeGeoData.Borders[i];
                    if (line == null || line.Length < 4) continue;
                    using var path = new SKPath();
                    bool anyInView = false;
                    for (int k = 0; k < line.Length - 1; k += 2)
                    {
                        double lon = line[k];
                        double lat = line[k + 1];
                        if (lon >= 9.5 && lon <= 21.5 && lat >= 46.8 && lat <= 52.8) anyInView = true;
                        var pt = project(lon, lat);
                        if (k == 0) path.MoveTo(pt); else path.LineTo(pt);
                    }
                    if (anyInView) canvas.DrawPath(path, borderPaint);
                }
            }

            using var countryFont = new SKFont(SKTypeface.Default, 10f) { Embolden = true };
            using var cityFont = new SKFont(SKTypeface.Default, 9.5f);
            using var dotPaint = new SKPaint { Color = new SKColor(71, 85, 105, 165), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var cPaint = new SKPaint { Color = new SKColor(71, 85, 105, 155), IsAntialias = true };
            using var tPaint = new SKPaint { Color = new SKColor(51, 65, 85, 180), IsAntialias = true };

            foreach (var nl in NeighborLabels)
            {
                var pt = project(nl.Lon, nl.Lat);
                if (!mapRect.Contains(pt)) continue;
                if (nl.IsCountry)
                {
                    canvas.DrawText(nl.Name, pt.X, pt.Y, SKTextAlign.Left, countryFont, cPaint);
                }
                else
                {
                    canvas.DrawCircle(pt.X, pt.Y, 2.0f, dotPaint);
                    canvas.DrawText(nl.Name, pt.X + 4.5f, pt.Y + 3.2f, SKTextAlign.Left, cityFont, tPaint);
                }
            }
        }

        private static void DrawMeteorologicalField(
            SKCanvas canvas,
            SKRect mapRect,
            List<SKPath> krajePaths,
            CzechMapRenderRequest req,
            Func<float, float, (double Lon, double Lat)> unproject,
            bool hasCuzkBasemap)
        {
            var f = req.Forecast;
            var pts = f.GridPoints;
            if (pts == null || pts.Count == 0) return;

            bool isAgreement = req.ModelKey == EnsembleStats.KeyAgreement;
            bool isDelta = f.ActiveComparisonMode != ComparisonMode.StandardValues &&
                           !isAgreement &&
                           req.ModelKey != EnsembleStats.KeySpread;

            // Pre-extract valid (lon, lat, val) points
            var samples = new List<(double Lon, double Lat, double Val)>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                double? v = WeatherService.GetEffectiveGridPointValue(f, pts[i], req.ModelKey, f.SelectedTimeStepIndex);
                if (v.HasValue && !double.IsNaN(v.Value))
                    samples.Add((pts[i].Longitude, pts[i].Latitude, v.Value));
            }
            if (samples.Count == 0) return;

            using var clipPath = new SKPath();
            foreach (var p in krajePaths) clipPath.AddPath(p);

            canvas.Save();
            canvas.ClipPath(clipPath, antialias: true);

            int step = Math.Max(3, (int)Math.Round(Math.Min(mapRect.Width, mapRect.Height) / 140.0));
            byte alpha = hasCuzkBasemap ? (byte)155 : (byte)228;
            using var cellPaint = new SKPaint
            {
                Style = SKPaintStyle.Fill,
                BlendMode = hasCuzkBasemap ? SKBlendMode.Multiply : SKBlendMode.SrcOver
            };

            bool isCategorical = f.Parameter == CzechWeatherParameter.SignificantWeather ||
                                 f.Parameter == CzechWeatherParameter.WinterRoadIndex;

            for (float py = mapRect.Top; py < mapRect.Bottom; py += step)
            {
                for (float px = mapRect.Left; px < mapRect.Right; px += step)
                {
                    var (lon, lat) = unproject(px + step * 0.5f, py + step * 0.5f);
                    if (lon < 11.95 || lon > 19.00 || lat < 48.45 || lat > 51.12) continue;

                    double num = 0, den = 0;
                    double bestD2 = double.MaxValue;
                    double nearestVal = 0;
                    for (int i = 0; i < samples.Count; i++)
                    {
                        double dLon = (lon - samples[i].Lon) * 0.646;
                        double dLat = lat - samples[i].Lat;
                        double d2 = dLon * dLon + dLat * dLat;
                        if (d2 < bestD2) { bestD2 = d2; nearestVal = samples[i].Val; }
                        if (d2 < 1e-6) { num = samples[i].Val; den = 1.0; break; }
                        double w = 1.0 / (d2 * d2);
                        num += w * samples[i].Val;
                        den += w;
                    }
                    double val = (isCategorical || den <= 0) ? nearestVal : num / den;

                    SKColor c = isAgreement
                        ? ColorRamps.SampleAgreementColor(val)
                        : isDelta
                            ? ColorRamps.SampleDeltaColor(val)
                            : ColorRamps.SampleParameterColor(f.Parameter, val, f.WindInMs);

                    cellPaint.Color = c.WithAlpha(alpha);
                    canvas.DrawRect(px, py, step + 0.6f, step + 0.6f, cellPaint);
                }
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
            using var cityFont = new SKFont(SKTypeface.Default, 10.5f) { Embolden = true };
            using var distFont = new SKFont(SKTypeface.Default, 9.5f);
            using var dotFill = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var dotRing = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.1f, IsAntialias = true };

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

                canvas.DrawCircle(pt.X, pt.Y, 2.6f, dotFill);
                canvas.DrawCircle(pt.X, pt.Y, 2.6f, dotRing);
                ColorRamps.DrawTextWithHalo(canvas, lbl, pt.X + 5f, pt.Y + 3.5f, cityFont, new SKColor(15, 23, 42), new SKColor(255, 255, 255, 235), 3.2f);
                placed.Add(new SKRect(pt.X - 2, pt.Y - 9, pt.X + 6 + lbl.Length * 5.8f, pt.Y + 6));
            }

            // Progressive 59 District towns at zoom >= 1.35x
            if (zoom >= 1.35)
            {
                DrawTownTier(canvas, mapRect, OrpCatalog.DistrictTowns, project, placed, distFont, 2.0f, new SKColor(30, 41, 59));
            }

            // Progressive 134 secondary ORP towns at zoom >= 2.25x
            if (zoom >= 2.25)
            {
                using var orpFont = new SKFont(SKTypeface.Default, 8.8f);
                DrawTownTier(canvas, mapRect, OrpCatalog.SecondaryOrpTowns, project, placed, orpFont, 1.6f, new SKColor(51, 65, 85));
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
                ColorRamps.DrawTextWithHalo(canvas, t.Name, pt.X + 4.5f, pt.Y + 3f, font, textColor, new SKColor(255, 255, 255, 230), 2.6f);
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

            string right = req.Forecast != null ? (CzechData.GetParameterInfo(req.Forecast.Parameter).MapTitle + " • ČÚZK") : "ČÚZK";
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
