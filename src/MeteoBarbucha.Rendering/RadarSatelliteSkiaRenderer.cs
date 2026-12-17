using System;
using System.Collections.Generic;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    /// <summary>
    /// SkiaSharp renderers for the 3 new operational map layers:
    /// 1) Central Europe RainViewer composite radar with Natural Earth borders + red Czechia,
    /// 2) Whole-Europe EUMETSAT EPSG:3857 satellite imagery with pixel-aligned Natural Earth borders + red Czechia,
    /// 3) ČHMÚ SIVS CAP alerts & Hydrology SPA 1–3 pins over official ČÚZK topographic tiles.
    /// </summary>
    public static class RadarSatelliteSkiaRenderer
    {
        private static readonly (string Name, double Lon, double Lat)[] CentralEuropeCities =
        {
            ("Praha", 14.4378, 50.0755),
            ("Brno", 16.6068, 49.1951),
            ("Ostrava", 18.2625, 49.8209),
            ("Plzeň", 13.3776, 49.7475),
            ("Vídeň", 16.3738, 48.2082),
            ("Bratislava", 17.1077, 48.1486),
            ("Drážďany", 13.7373, 51.0504),
            ("Mnichov", 11.5820, 48.1351),
            ("Berlín", 13.4050, 52.5200),
            ("Vratislav", 17.0385, 51.1079),
            ("Krakov", 19.9450, 50.0647)
        };

        public static SKBitmap RenderCentralEuropeRadar(
            int width,
            int height,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> radarTiles,
            string timestampLabel = null,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> basemapTiles = null)
        {
            var bmp = new SKBitmap(Math.Max(120, width), Math.Max(90, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            RenderCentralEuropeRadar(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), radarTiles, timestampLabel, basemapTiles);
            return bmp;
        }

        public static void RenderCentralEuropeRadar(
            SKCanvas canvas,
            SKRect bounds,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> radarTiles,
            string timestampLabel = null,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> basemapTiles = null)
        {
            const double minLon = 5.8, maxLon = 24.2, minLat = 45.8, maxLat = 54.6;
            using (var bg = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            double xMin = minLon * Math.PI / 180.0, xMax = maxLon * Math.PI / 180.0;
            double yMin = ColorRamps.MercatorY(minLat), yMax = ColorRamps.MercatorY(maxLat);
            double conformalAspect = (xMax - xMin) / (yMax - yMin);

            // Conformal Web Mercator aspect-fit (never squashed!)
            var fitRect = ComputeAspectFitRect(conformalAspect, bounds);

            SKPoint Project(double lon, double lat) => new SKPoint(
                (float)(fitRect.Left + (lon * Math.PI / 180.0 - xMin) / (xMax - xMin) * fitRect.Width),
                (float)(fitRect.Top + (yMax - ColorRamps.MercatorY(lat)) / (yMax - yMin) * fitRect.Height));

            canvas.Save();
            canvas.ClipRect(fitRect);

            // Unified clean ČHMÚ-style vector basemap for Central Europe (no cluttered raster tiles)
            using (var sea = new SKPaint { Color = new SKColor(228, 233, 239), Style = SKPaintStyle.Fill })
                canvas.DrawRect(fitRect, sea);

            // Subtle lat/lon graticule matching CzechMapSkiaRenderer
            using (var gridPaint = new SKPaint { Color = new SKColor(148, 163, 184, 42), StrokeWidth = 0f, Style = SKPaintStyle.Stroke })
            {
                for (int lon = 6; lon <= 24; lon += 2)
                {
                    float x = Project(lon, 50.0).X;
                    canvas.DrawLine(x, fitRect.Top, x, fitRect.Bottom, gridPaint);
                }
                for (int lat = 46; lat <= 54; lat += 2)
                {
                    float y = Project(15.0, lat).Y;
                    canvas.DrawLine(fitRect.Left, y, fitRect.Right, y, gridPaint);
                }
            }

            // Bright clean Czechia fill matching Multi-view ČHMÚ style
            if (CzechGeoData.KrajePolygons != null)
            {
                using var czFill = new SKPaint { Color = new SKColor(249, 251, 253), Style = SKPaintStyle.Fill, IsAntialias = true };
                for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
                {
                    var poly = CzechGeoData.KrajePolygons[i];
                    if (poly == null || poly.Length < 6) continue;
                    using var p = new SKPath();
                    for (int k = 0; k < poly.Length - 1; k += 2)
                    {
                        var pt = Project(poly[k], poly[k + 1]);
                        if (k == 0) p.MoveTo(pt); else p.LineTo(pt);
                    }
                    p.Close();
                    canvas.DrawPath(p, czFill);
                }
            }

            // 1. RainViewer radar precipitation tiles on top of clean ČHMÚ-style vector basemap
            if (radarTiles != null)
            {
                using var tp = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(215) };
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                foreach (var kv in radarTiles)
                {
                    if (kv.Value == null || kv.Value.Handle == IntPtr.Zero) continue;
                    var tb = CuzkTileService.TileToBounds(kv.Key.Z, kv.Key.X, kv.Key.Y);
                    var tl = Project(tb.MinLon, tb.MaxLat);
                    var br = Project(tb.MaxLon, tb.MinLat);
                    var dst = new SKRect(tl.X, tl.Y, br.X, br.Y);
                    if (!dst.IntersectsWith(fitRect)) continue;
                    using var img = SKImage.FromBitmap(kv.Value);
                    if (img != null) canvas.DrawImage(img, dst, sampling, tp);
                }
            }

            // 2. Subtle blue major Czech rivers + sharp borders + bold Czechia + reference cities
            DrawCzechRiversOverlay(canvas, Project, new SKColor(59, 130, 246, 135), 1.0f);
            DrawEuropeVectorOverlay(canvas, Project, new SKColor(51, 65, 85, 200), new SKColor(71, 85, 105, 195), new SKColor(15, 23, 42, 235));
            DrawCityMarkers(canvas, fitRect, Project);

            if (!string.IsNullOrEmpty(timestampLabel))
                DrawStampBadge(canvas, fitRect, "Radar Střední Evropa • " + timestampLabel);

            canvas.Restore();
        }

        /// <summary>
        /// Renders transparent ČHMÚ CZRAD radar PNG (pacz2gmaps3, 680x460, EPSG:3857)
        /// accurately registered over the conformal ČÚZK topographic basemap + Czech 14 regions + cities.
        /// </summary>
        public static void RenderChmiCzechRadar(
            SKCanvas canvas,
            SKRect bounds,
            SKBitmap chmiRadarPng,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> cuzkTiles,
            CuzkMapStyle basemapStyle = CuzkMapStyle.GrayDesaturated,
            string timestampLabel = null)
        {
            // 1. Render crisp ČÚZK basemap + surrounding countries + Czech 14 regions.
            CzechMapSkiaRenderer.Render(canvas, bounds, new CzechMapRenderRequest
            {
                BasemapTiles = cuzkTiles,
                BasemapStyle = basemapStyle,
                ShowHeaderAndLegend = false,
                ShowChmiStations = false
            });

            // 2. Place the entire CHMI PNG canvas (including its transparent margins) against
            // the published full EPSG:3857 image extent, using the exact same map projection.
            canvas.Save();
            canvas.ClipRect(bounds);

            if (chmiRadarPng != null && chmiRadarPng.Handle != IntPtr.Zero)
            {
                var dst = GetChmiRadarImageRect(bounds);
                using var img = SKImage.FromBitmap(chmiRadarPng);
                using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(215) };
                if (img != null)
                    canvas.DrawImage(img, dst, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), paint);
            }

            // Re-draw pixel-exact Czech regional & national borders lightly over radar echoes
            // using the identical static Mercator geometry and projection (zero doubled outline).
            CzechMapSkiaRenderer.DrawCzechBorderOverlay(canvas, bounds, showRivers: false);

            if (!string.IsNullOrEmpty(timestampLabel))
                DrawStampBadge(canvas, bounds, "ČHMÚ CZRAD • " + timestampLabel);

            canvas.Restore();
        }

        internal static SKRect GetChmiRadarImageRect(SKRect bounds)
        {
            double xMinM = CzechMapSkiaRenderer.ViewMinLon * Math.PI / 180.0;
            double xMaxM = CzechMapSkiaRenderer.ViewMaxLon * Math.PI / 180.0;
            double yMinM = ColorRamps.MercatorY(CzechMapSkiaRenderer.ViewMinLat);
            double yMaxM = ColorRamps.MercatorY(CzechMapSkiaRenderer.ViewMaxLat);
            double scale = Math.Min((bounds.Width - 6.0) / (xMaxM - xMinM), (bounds.Height - 6.0) / (yMaxM - yMinM));
            double cxM = ((CzechMapSkiaRenderer.ViewMinLon + CzechMapSkiaRenderer.ViewMaxLon) * 0.5) * Math.PI / 180.0;
            double cyM = ColorRamps.MercatorY((CzechMapSkiaRenderer.ViewMinLat + CzechMapSkiaRenderer.ViewMaxLat) * 0.5);

            SKPoint Project(double lon, double lat) => new SKPoint(
                (float)(bounds.MidX + (lon * Math.PI / 180.0 - cxM) * scale),
                (float)(bounds.MidY - (ColorRamps.MercatorY(lat) - cyM) * scale));

            var topLeft = Project(RadarService.ChmiRadarMinLon, RadarService.ChmiRadarMaxLat);
            var bottomRight = Project(RadarService.ChmiRadarMaxLon, RadarService.ChmiRadarMinLat);
            return new SKRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        }

        public static SKBitmap RenderEuropeSatellite(
            int width,
            int height,
            SKBitmap satelliteImage,
            bool drawEuropeVectorBorders = true,
            string titleLabel = null)
        {
            var bmp = new SKBitmap(Math.Max(120, width), Math.Max(90, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            RenderEuropeSatellite(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), satelliteImage, drawEuropeVectorBorders, titleLabel);
            return bmp;
        }

        public static void RenderEuropeSatellite(
            SKCanvas canvas,
            SKRect bounds,
            SKBitmap satelliteImage,
            bool drawEuropeVectorBorders = true,
            string titleLabel = null)
        {
            using (var bg = new SKPaint { Color = new SKColor(7, 12, 22), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            // Preserve exact image or EPSG:3857 aspect ratio so satellite imagery is NEVER squashed!
            double xMin = EuropeUpperAirData.MinLon * Math.PI / 180.0;
            double xMax = EuropeUpperAirData.MaxLon * Math.PI / 180.0;
            double yMin = ColorRamps.MercatorY(EuropeUpperAirData.MinLat);
            double yMax = ColorRamps.MercatorY(EuropeUpperAirData.MaxLat);
            double aspect = (satelliteImage != null && satelliteImage.Width > 0 && satelliteImage.Height > 0 && !drawEuropeVectorBorders)
                ? (double)satelliteImage.Width / satelliteImage.Height
                : (xMax - xMin) / (yMax - yMin);

            var fitRect = ComputeAspectFitRect(aspect, bounds);

            canvas.Save();
            canvas.ClipRect(fitRect);

            if (satelliteImage != null && satelliteImage.Handle != IntPtr.Zero)
            {
                using var img = SKImage.FromBitmap(satelliteImage);
                if (img != null)
                    canvas.DrawImage(img, fitRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }

            if (drawEuropeVectorBorders)
            {
                SKPoint Project(double lon, double lat) => new SKPoint(
                    (float)(fitRect.Left + (lon * Math.PI / 180.0 - xMin) / (xMax - xMin) * fitRect.Width),
                    (float)(fitRect.Top + (yMax - ColorRamps.MercatorY(lat)) / (yMax - yMin) * fitRect.Height));

                DrawEuropeVectorOverlay(canvas, Project, new SKColor(255, 255, 255, 195), new SKColor(255, 255, 255, 160), new SKColor(244, 63, 94, 240));
            }

            if (!string.IsNullOrEmpty(titleLabel))
                DrawStampBadge(canvas, fitRect, titleLabel);

            canvas.Restore();
        }

        /// <summary>
        /// Renders ČHMÚ geostationary satellite imagery (1160x800, domains: cz / ce / eu)
        /// with calibrated coastline/country borders and highlighted RED Czechia outline
        /// matching the EUMETSAT satellite view.
        /// </summary>
        public static void RenderChmiSatellite(
            SKCanvas canvas,
            SKRect bounds,
            SKBitmap satelliteImage,
            string domain = "cz",
            string titleLabel = null)
        {
            using (var bg = new SKPaint { Color = new SKColor(7, 12, 22), Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bg);

            double imgW = (satelliteImage != null && satelliteImage.Width > 0) ? satelliteImage.Width : 1160.0;
            double imgH = (satelliteImage != null && satelliteImage.Height > 0) ? satelliteImage.Height : 800.0;
            var fitRect = ComputeAspectFitRect(imgW / imgH, bounds);

            canvas.Save();
            canvas.ClipRect(fitRect);

            if (satelliteImage != null && satelliteImage.Handle != IntPtr.Zero)
            {
                using var img = SKImage.FromBitmap(satelliteImage);
                if (img != null)
                    canvas.DrawImage(img, fitRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            }

            string normDom = SatelliteService.NormalizeDomain(domain);
            SKPoint Project(double lon, double lat)
            {
                var (px, py) = ProjectChmiSat1160x800(lon, lat, normDom);
                return new SKPoint(
                    (float)(fitRect.Left + (px / 1160.0) * fitRect.Width),
                    (float)(fitRect.Top + (py / 800.0) * fitRect.Height));
            }

            // Crisp coastlines, high-res 1:10m Central Europe borders (no duplicate coarse Czech lines),
            // user-configurable Czechia national outline (default black) & lighter Kraje + neighboring states.
            SKColor czOuterCol = MapBorderTheme.CzechOuterColor.WithAlpha(245);
            SKColor czRegionCol = MapBorderTheme.CzechRegionColor.WithAlpha(205);
            SKColor neighborCol = MapBorderTheme.GetNeighborBorderColor(200);

            DrawEuropeVectorOverlay(
                canvas,
                Project,
                neighborCol,
                neighborCol,
                czOuterCol,
                czRegionCol,
                useCentralEuropeHiResBorders: normDom != "eu");

            if (!string.IsNullOrEmpty(titleLabel))
                DrawStampBadge(canvas, fitRect, titleLabel);

            canvas.Restore();
        }

        /// <summary>
        /// Calibrated projection from WGS84 (lon, lat) into ČHMÚ 1160x800 GEO satellite pixel coordinates
        /// verified against live daytime vis-ir imagery (cz, ce, eu domains).
        /// </summary>
        public static (double Px, double Py) ProjectChmiSat1160x800(double lon, double lat, string domain)
        {
            string d = SatelliteService.NormalizeDomain(domain);
            if (d == "eu")
            {
                double u = (lon - 10.0) / 20.0;
                double v = (lat - 45.0) / 15.0;
                double px = 658.5657 + 259.2772 * u - 9.3044 * v + 29.0405 * u * u - 84.2538 * u * v + 18.2975 * v * v;
                double py = 474.4347 - 17.5130 * u - 205.3201 * v - 25.1013 * u * u + 14.1785 * u * v + 34.7876 * v * v;
                return (px, py);
            }

            // CE and CZ domains share Web Mercator framing (CZ is calibrated crop inside CE: x0=322, y0=203, w=562, h=387.58)
            double mx = lon * Math.PI / 180.0;
            double my = ColorRamps.MercatorY(lat);
            double ceX = 2375.0 * mx + 12.0;
            double ceY = -2142.92 * my + 2554.71;
            if (d == "ce")
                return (ceX, ceY);

            double czX = (ceX - 322.0) * (1160.0 / 562.0);
            double czY = (ceY - 203.0) * (800.0 / 387.58);
            return (czX, czY);
        }

        private static void DrawCzechRiversOverlay(SKCanvas canvas, Func<double, double, SKPoint> project, SKColor color, float width)
        {
            if (CzechRiversGeoData.MajorRivers == null) return;
            using var paint = new SKPaint { Color = color, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
            foreach (var pl in CzechRiversGeoData.MajorRivers)
                DrawPolyline(canvas, pl, project, paint);
        }

        private static SKRect ComputeAspectFitRect(double aspect, SKRect bounds)
        {
            if (aspect <= 0.05 || bounds.Width <= 1 || bounds.Height <= 1) return bounds;
            float w = bounds.Width;
            float h = (float)(w / aspect);
            if (h > bounds.Height)
            {
                h = bounds.Height;
                w = (float)(h * aspect);
            }
            float left = bounds.Left + (bounds.Width - w) * 0.5f;
            float top = bounds.Top + (bounds.Height - h) * 0.5f;
            return new SKRect(left, top, left + w, top + h);
        }

        private static void DrawCityMarkers(SKCanvas canvas, SKRect fitRect, Func<double, double, SKPoint> project)
        {
            using var font = new SKFont(SKTypeface.Default, 10f) { Embolden = true };
            using var dot = new SKPaint { Color = new SKColor(15, 23, 42), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f, IsAntialias = true };
            foreach (var c in CentralEuropeCities)
            {
                var pt = project(c.Lon, c.Lat);
                if (!fitRect.Contains(pt)) continue;
                canvas.DrawCircle(pt.X, pt.Y, 2.4f, dot);
                canvas.DrawCircle(pt.X, pt.Y, 2.4f, ring);
                ColorRamps.DrawTextWithHalo(canvas, c.Name, pt.X + 4.5f, pt.Y + 3.2f, font, new SKColor(15, 23, 42), new SKColor(255, 255, 255, 230), 2.8f);
            }
        }

        public static SKBitmap RenderSivsAlertsMap(
            int width,
            int height,
            ChmiAlertsFeed alerts,
            List<HydroStationObservation> hydroStations,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> cuzkTiles = null,
            CuzkMapStyle basemapStyle = CuzkMapStyle.GrayDesaturated)
        {
            var bmp = new SKBitmap(Math.Max(120, width), Math.Max(90, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            RenderSivsAlertsMap(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), alerts, hydroStations, cuzkTiles, basemapStyle);
            return bmp;
        }

        public static void RenderSivsAlertsMap(
            SKCanvas canvas,
            SKRect bounds,
            ChmiAlertsFeed alerts,
            List<HydroStationObservation> hydroStations,
            IReadOnlyDictionary<(int Z, int X, int Y), SKBitmap> cuzkTiles = null,
            CuzkMapStyle basemapStyle = CuzkMapStyle.GrayDesaturated)
        {
            // Render clean ČÚZK basemap + surrounding countries first
            CzechMapSkiaRenderer.Render(canvas, bounds, new CzechMapRenderRequest
            {
                BasemapTiles = cuzkTiles,
                BasemapStyle = basemapStyle,
                ShowHeaderAndLegend = false,
                ShowChmiStations = false
            });

            double xMin = CzechMapSkiaRenderer.ViewMinLon * Math.PI / 180.0;
            double xMax = CzechMapSkiaRenderer.ViewMaxLon * Math.PI / 180.0;
            double yMin = ColorRamps.MercatorY(CzechMapSkiaRenderer.ViewMinLat);
            double yMax = ColorRamps.MercatorY(CzechMapSkiaRenderer.ViewMaxLat);
            double scale = Math.Min((bounds.Width - 6.0) / (xMax - xMin), (bounds.Height - 6.0) / (yMax - yMin));
            double cxM = (xMin + xMax) * 0.5;
            double cyM = (yMin + yMax) * 0.5;

            SKPoint Project(double lon, double lat) => new SKPoint(
                (float)(bounds.MidX + (lon * Math.PI / 180.0 - cxM) * scale),
                (float)(bounds.MidY - (ColorRamps.MercatorY(lat) - cyM) * scale));

            // Map affected ORPs to max severity
            var orpSeverity = new Dictionary<string, AlertSeverityLevel>(StringComparer.OrdinalIgnoreCase);
            if (alerts?.ActiveAlerts != null)
            {
                foreach (var a in alerts.ActiveAlerts)
                {
                    foreach (var code in a.AffectedOrpCodes)
                    {
                        if (!orpSeverity.TryGetValue(code, out var prev) || a.Severity > prev)
                            orpSeverity[code] = a.Severity;
                    }
                    foreach (var name in a.AffectedOrpNames)
                    {
                        if (!orpSeverity.TryGetValue(name, out var prev) || a.Severity > prev)
                            orpSeverity[name] = a.Severity;
                    }
                }
            }

            canvas.Save();
            canvas.ClipRect(bounds);

            // Draw alert markers on affected ORP centroids
            var allOrps = OrpCatalog.GetAllOrps();
            using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
            foreach (var orp in allOrps)
            {
                AlertSeverityLevel sev = AlertSeverityLevel.None;
                if (orpSeverity.TryGetValue(orp.Name, out var sName)) sev = sName;
                if (sev == AlertSeverityLevel.None) continue;

                fill.Color = sev >= AlertSeverityLevel.Extreme ? new SKColor(185, 28, 28, 170)
                    : sev == AlertSeverityLevel.Severe ? new SKColor(234, 88, 12, 165)
                    : new SKColor(245, 158, 11, 155);
                var pt = Project(orp.CenterLon, orp.CenterLat);
                canvas.DrawCircle(pt.X, pt.Y, 9.5f, fill);
            }

            // Draw Hydrology SPA >= 1 stations prominently
            if (hydroStations != null)
            {
                using var ring = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, IsAntialias = true };
                foreach (var st in hydroStations)
                {
                    if (st.SpaLevel <= 0 && hydroStations.Count > 40) continue;
                    var pt = Project(st.Longitude, st.Latitude);
                    if (!bounds.Contains(pt)) continue;
                    fill.Color = st.SpaLevel >= 3 ? new SKColor(220, 38, 38)
                        : st.SpaLevel == 2 ? new SKColor(249, 115, 22)
                        : st.SpaLevel == 1 ? new SKColor(234, 179, 8)
                        : new SKColor(14, 165, 233);
                    float r = st.SpaLevel >= 1 ? 5.2f : 3.2f;
                    canvas.DrawCircle(pt.X, pt.Y, r, fill);
                    canvas.DrawCircle(pt.X, pt.Y, r, ring);
                }
            }

            string summary = alerts != null ? alerts.SummaryCs : "Výstrahy ČHMÚ (SIVS)";
            DrawStampBadge(canvas, bounds, summary);
            canvas.Restore();
        }

        // Indices in EuropeGeoData.Borders that trace Czechia's own 1:50m national border (CZ-DE, CZ-PL, CZ-AT, CZ-SK)
        private static readonly HashSet<int> CoarseCzechBorderIndices = new() { 7, 23, 26, 67 };

        private static void DrawEuropeVectorOverlay(
            SKCanvas canvas,
            Func<double, double, SKPoint> project,
            SKColor coastCol,
            SKColor borderCol,
            SKColor czCol,
            SKColor? czRegionCol = null,
            bool useCentralEuropeHiResBorders = false)
        {
            using var coast = new SKPaint { Color = coastCol, Style = SKPaintStyle.Stroke, StrokeWidth = 1.0f, IsAntialias = true };
            using var border = new SKPaint { Color = borderCol, Style = SKPaintStyle.Stroke, StrokeWidth = 1.05f, IsAntialias = true };

            if (EuropeGeoData.Coastlines != null)
            {
                foreach (var pl in EuropeGeoData.Coastlines) DrawPolyline(canvas, pl, project, coast);
            }

            if (useCentralEuropeHiResBorders && CentralEuropeBordersGeoData.NeighborBorders != null)
            {
                foreach (var pl in CentralEuropeBordersGeoData.NeighborBorders)
                    DrawPolyline(canvas, pl, project, border);
            }
            else if (EuropeGeoData.Borders != null)
            {
                for (int i = 0; i < EuropeGeoData.Borders.Length; i++)
                {
                    if (CoarseCzechBorderIndices.Contains(i)) continue;
                    DrawPolyline(canvas, EuropeGeoData.Borders[i], project, border);
                }
            }

            if (czRegionCol.HasValue && CzechGeoData.KrajePolygons != null)
            {
                using var regPaint = new SKPaint
                {
                    Color = czRegionCol.Value,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.85f,
                    StrokeJoin = SKStrokeJoin.Bevel,
                    IsAntialias = true
                };
                for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
                    DrawClosedPolygon(canvas, CzechGeoData.KrajePolygons[i], project, regPaint);
            }

            var outerRings = CzechMapSkiaRenderer.GetCzechOuterBorderLonLatRings();
            using var czPaint = new SKPaint { Color = czCol, Style = SKPaintStyle.Stroke, StrokeWidth = 2.0f, StrokeJoin = SKStrokeJoin.Bevel, IsAntialias = true };
            if (outerRings != null && outerRings.Count > 0)
            {
                for (int i = 0; i < outerRings.Count; i++)
                    DrawClosedPolygon(canvas, outerRings[i], project, czPaint);
            }
            else if (CzechGeoData.KrajePolygons != null)
            {
                for (int i = 0; i < CzechGeoData.KrajePolygons.Length; i++)
                    DrawClosedPolygon(canvas, CzechGeoData.KrajePolygons[i], project, czPaint);
            }
        }

        private static void DrawClosedPolygon(SKCanvas canvas, float[] poly, Func<double, double, SKPoint> project, SKPaint paint)
        {
            if (poly == null || poly.Length < 6) return;
            using var path = new SKPath();
            for (int k = 0; k < poly.Length - 1; k += 2)
            {
                var pt = project(poly[k], poly[k + 1]);
                if (k == 0) path.MoveTo(pt); else path.LineTo(pt);
            }
            path.Close();
            canvas.DrawPath(path, paint);
        }

        private static void DrawPolyline(SKCanvas canvas, float[] coords, Func<double, double, SKPoint> project, SKPaint paint)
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

        private static void DrawStampBadge(SKCanvas canvas, SKRect bounds, string text)
        {
            using var font = new SKFont(SKTypeface.Default, 11f) { Embolden = true };
            float w = Math.Min(bounds.Width - 20, font.MeasureText(text) + 18f);
            var r = new SKRect(bounds.Left + 8, bounds.Top + 8, bounds.Left + 8 + w, bounds.Top + 30);
            using var bg = new SKPaint { Color = new SKColor(15, 23, 42, 205), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var txt = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawRoundRect(r, 6, 6, bg);
            canvas.DrawText(text, r.Left + 9, r.MidY + 4, SKTextAlign.Left, font, txt);
        }
    }
}
