using System;
using System.Collections.Generic;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public sealed class ThermodiagramRenderRequest
    {
        public string LocationTitle { get; set; }
        public string ActiveIsoTime { get; set; }
        public List<ModelSoundingData> Models { get; set; }
        public RadiosondeProfile LiveRadiosonde { get; set; }
        public bool ShowLiveRadiosonde { get; set; } = true;
        public bool UseEmagram { get; set; }
        public bool IsDarkTheme { get; set; } = true;
        public double ZoomLevel { get; set; } = 1.0;
        public double PanPxX { get; set; }
        public double PanPxY { get; set; }
        public SKPoint? HoverScreenPoint { get; set; }
    }

    /// <summary>
    /// Full Skew-T / log-P & Emagram multi-model thermodiagram renderer (1000–200 hPa):
    /// supports interactive zoom/pan (like MeteoBarbucha v1.5), live hover crosshair & multi-model
    /// + radiosonde readout tooltip, tilted/vertical isotherms with 0 °C highlighted, dry adiabats,
    /// left pressure axis (hPa), right real geopotential height axis (m n. m.), bottom °C axis,
    /// up to 8 color-coded models (T solid, Td dashed), bold live ČHMÚ radiosonde overlay,
    /// and right-edge wind barbs column.
    /// </summary>
    public static class ThermodiagramSkiaRenderer
    {
        public static SKBitmap RenderToBitmap(int width, int height, ThermodiagramRenderRequest req)
        {
            var bmp = new SKBitmap(Math.Max(160, width), Math.Max(140, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            Render(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), req);
            return bmp;
        }

        public static void Render(SKCanvas canvas, SKRect bounds, ThermodiagramRenderRequest req)
        {
            if (canvas == null || bounds.Width < 80 || bounds.Height < 80) return;
            bool dark = req == null || req.IsDarkTheme;
            SKColor bg = dark ? new SKColor(12, 21, 38) : SKColors.White;
            SKColor txtCol = dark ? new SKColor(148, 163, 184) : new SKColor(51, 65, 85);

            using (var p = new SKPaint { Color = bg, Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, p);

            float padL = 56f, padR = 112f, padT = 26f, padB = 30f;
            var plot = new SKRect(bounds.Left + padL, bounds.Top + padT, bounds.Right - padR, bounds.Bottom - padB);
            if (plot.Width < 40 || plot.Height < 40) return;

            bool emagram = req != null && req.UseEmagram;
            double zoom = req != null ? Math.Clamp(req.ZoomLevel, 1.0, 5.0) : 1.0;
            double panX = req?.PanPxX ?? 0.0;
            double panY = req?.PanPxY ?? 0.0;

            // Zoom/pan transform anchored at plot center so axes & curves stay 100% synchronized
            float ApplyZoomX(float baseX) => (float)(plot.MidX + (baseX - plot.MidX) * zoom + panX);
            float ApplyZoomY(float baseY) => (float)(plot.MidY + (baseY - plot.MidY) * zoom + panY);
            float UnzoomX(float screenX) => (float)(plot.MidX + (screenX - plot.MidX - panX) / zoom);
            float UnzoomY(float screenY) => (float)(plot.MidY + (screenY - plot.MidY - panY) / zoom);

            double ln1000 = Math.Log(1000.0), ln200 = Math.Log(200.0);
            float BaseYAtP(double pHpa)
            {
                double p = Math.Max(150.0, Math.Min(1050.0, pHpa));
                return plot.Top + (float)((Math.Log(p) - ln200) / (ln1000 - ln200)) * plot.Height;
            }
            float BaseSkewX(double tempC, double pHpa)
            {
                if (emagram)
                    return plot.Left + (float)((tempC + 65.0) / 100.0) * plot.Width;
                double fracUp = (ln1000 - Math.Log(Math.Max(150.0, Math.Min(1050.0, pHpa)))) / (ln1000 - ln200);
                return plot.Left + (float)((tempC + 40.0) / 75.0) * plot.Width + (float)(fracUp * plot.Width * 0.44);
            }
            float YAtP(double pHpa) => ApplyZoomY(BaseYAtP(pHpa));
            float SkewX(double tempC, double pHpa) => ApplyZoomX(BaseSkewX(tempC, pHpa));

            double ScreenYToPressure(float screenY)
            {
                double by = UnzoomY(screenY);
                double frac = (by - plot.Top) / Math.Max(1.0, plot.Height);
                return Math.Clamp(Math.Exp(ln200 + frac * (ln1000 - ln200)), 200.0, 1000.0);
            }
            double ScreenToTempC(float screenX, double pHpa)
            {
                double bx = UnzoomX(screenX);
                double rel = (bx - plot.Left) / Math.Max(1.0, plot.Width);
                if (emagram)
                    return rel * 100.0 - 65.0;
                double fracUp = (ln1000 - Math.Log(Math.Max(200.0, Math.Min(1000.0, pHpa)))) / (ln1000 - ln200);
                return (rel - fracUp * 0.44) * 75.0 - 40.0;
            }

            // 1. Clipped Skew-T / Emagram grid: isotherms, dry adiabats, isobars
            canvas.Save();
            canvas.ClipRect(plot);

            int tStep = zoom >= 2.2 ? 5 : 10;
            using (var isoNormal = new SKPaint { Color = dark ? new SKColor(148, 163, 184, 34) : new SKColor(15, 23, 42, 24), StrokeWidth = 0.85f, IsAntialias = true })
            using (var isoZero = new SKPaint { Color = new SKColor(56, 189, 248, 190), StrokeWidth = 1.9f, IsAntialias = true })
            {
                for (int t = -90; t <= 45; t += tStep)
                    canvas.DrawLine(SkewX(t, 1000), YAtP(1000), SkewX(t, 200), YAtP(200), t == 0 ? isoZero : isoNormal);
            }

            using (var adiabatPen = new SKPaint { Color = dark ? new SKColor(245, 158, 11, 34) : new SKColor(180, 83, 9, 36), StrokeWidth = 0.85f, Style = SKPaintStyle.Stroke, IsAntialias = true })
            {
                for (int theta = -30; theta <= 80; theta += 15)
                {
                    using var path = new SKPath();
                    for (int p = 1000; p >= 200; p -= 40)
                    {
                        double tC = (theta + 273.15) * Math.Pow(p / 1000.0, 0.2854) - 273.15;
                        float x = SkewX(tC, p), y = YAtP(p);
                        if (p == 1000) path.MoveTo(x, y); else path.LineTo(x, y);
                    }
                    canvas.DrawPath(path, adiabatPen);
                }
            }

            int[] isobars = zoom >= 1.8
                ? new[] { 1000, 975, 950, 925, 900, 850, 800, 750, 700, 600, 500, 400, 300, 250, 200 }
                : new[] { 1000, 925, 850, 700, 500, 300, 200 };
            using (var barPen = new SKPaint { Color = dark ? new SKColor(148, 163, 184, 48) : new SKColor(15, 23, 42, 36), StrokeWidth = 0.9f })
            {
                foreach (int p in isobars)
                {
                    float y = YAtP(p);
                    if (y >= plot.Top - 2 && y <= plot.Bottom + 2)
                        canvas.DrawLine(plot.Left, y, plot.Right, y, barPen);
                }
            }

            // 2. Multi-model T (solid) & Td (dashed) profiles
            ModelSoundingData primaryModel = null;
            int primaryTi = 0;
            var activeModels = new List<(ModelSoundingData Model, int Ti, SKColor Color)>();
            if (req?.Models != null)
            {
                for (int mi = 0; mi < req.Models.Count; mi++)
                {
                    var m = req.Models[mi];
                    if (m == null || m.Times == null || m.Times.Count == 0) continue;
                    int ti = !string.IsNullOrEmpty(req.ActiveIsoTime) ? m.GetTimeIndexForIso(req.ActiveIsoTime) : 0;
                    if (ti < 0) ti = 0;
                    if (primaryModel == null) { primaryModel = m; primaryTi = ti; }

                    SKColor col = m.LineColor.A > 0 ? ColorRamps.ToSk(m.LineColor) : MeteogramSkiaRenderer.Palette[mi % MeteogramSkiaRenderer.Palette.Length];
                    activeModels.Add((m, ti, col));
                    DrawModelProfile(canvas, m, ti, col, mi == 0 ? 2.4f : 1.8f, SkewX, YAtP);
                }
            }

            // 3. Bold Live ČHMÚ Radiosonde overlay (Praha-Libuš / Prostějov)
            bool hasSonde = req != null && req.ShowLiveRadiosonde && req.LiveRadiosonde?.Levels != null && req.LiveRadiosonde.Levels.Count >= 2;
            if (hasSonde)
            {
                SKColor sondeCol = dark ? SKColors.White : new SKColor(15, 23, 42);
                using var tPen = new SKPaint { Color = sondeCol, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
                using var tdPen = new SKPaint { Color = sondeCol.WithAlpha(185), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0), IsAntialias = true };
                using var tPath = new SKPath();
                using var tdPath = new SKPath();
                bool ts = false, tds = false;
                foreach (var lvl in req.LiveRadiosonde.Levels)
                {
                    if (lvl.PressureHpa < 200 || lvl.PressureHpa > 1020) continue;
                    float y = YAtP(lvl.PressureHpa);
                    if (!double.IsNaN(lvl.TempC))
                    {
                        float xt = SkewX(lvl.TempC, lvl.PressureHpa);
                        if (!ts) { tPath.MoveTo(xt, y); ts = true; } else tPath.LineTo(xt, y);
                    }
                    if (!double.IsNaN(lvl.DewPointC))
                    {
                        float xtd = SkewX(lvl.DewPointC, lvl.PressureHpa);
                        if (!tds) { tdPath.MoveTo(xtd, y); tds = true; } else tdPath.LineTo(xtd, y);
                    }
                }
                canvas.DrawPath(tPath, tPen);
                canvas.DrawPath(tdPath, tdPen);
            }

            // 3b. Interactive hover crosshair + interpolated markers + tooltip card
            if (req?.HoverScreenPoint.HasValue == true && plot.Contains(req.HoverScreenPoint.Value))
            {
                SKPoint hp = req.HoverScreenPoint.Value;
                double pHover = ScreenYToPressure(hp.Y);
                double tCursor = ScreenToTempC(hp.X, pHover);

                using (var crossPen = new SKPaint { Color = new SKColor(245, 158, 11, 215), StrokeWidth = 1.25f, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0) })
                {
                    canvas.DrawLine(plot.Left, hp.Y, plot.Right, hp.Y, crossPen);
                    canvas.DrawLine(hp.X, plot.Top, hp.X, plot.Bottom, crossPen);
                }

                int altM = primaryModel != null
                    ? (int)Math.Round(InterpolateModelAltitude(primaryModel, primaryTi, pHover))
                    : (int)Math.Round(req.LiveRadiosonde?.GetAltitudeAtPressure(pHover) ?? ZeroIsothermPhysics.ApproxAltitudeMeters(pHover));

                var lines = new List<(SKColor Dot, string Text)>();
                foreach (var (m, ti, col) in activeModels)
                {
                    double? tVal = InterpolateModelSeries(m, p => m.GetTemp(p, ti), pHover);
                    double? tdVal = InterpolateModelSeries(m, p => m.GetDewPoint(p, ti), pHover);
                    double? wsVal = InterpolateModelSeries(m, p => m.GetWindMs(p, ti), pHover);
                    if (!tVal.HasValue && !tdVal.HasValue) continue;

                    if (tVal.HasValue)
                    {
                        float tx = SkewX(tVal.Value, pHover);
                        using var dot = new SKPaint { Color = col, Style = SKPaintStyle.Fill, IsAntialias = true };
                        canvas.DrawCircle(tx, hp.Y, 4.0f, dot);
                    }
                    if (tdVal.HasValue)
                    {
                        float tdx = SkewX(tdVal.Value, pHover);
                        using var dot = new SKPaint { Color = col.WithAlpha(200), Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, IsAntialias = true };
                        canvas.DrawCircle(tdx, hp.Y, 3.6f, dot);
                    }

                    string tTxt = tVal.HasValue ? ColorRamps.FormatCz(tVal.Value, "0.0") : "—";
                    string tdTxt = tdVal.HasValue ? ColorRamps.FormatCz(tdVal.Value, "0.0") : "—";
                    string wTxt = wsVal.HasValue ? $" • {ColorRamps.FormatCz(wsVal.Value, "0.0")} m/s" : "";
                    lines.Add((col, $"{m.DisplayName}: T {tTxt} °C | Td {tdTxt} °C{wTxt}"));
                }

                if (hasSonde)
                {
                    double? st = InterpolateRadiosonde(req.LiveRadiosonde, pHover, l => l.TempC);
                    double? std = InterpolateRadiosonde(req.LiveRadiosonde, pHover, l => l.DewPointC);
                    if (st.HasValue || std.HasValue)
                    {
                        SKColor sCol = dark ? SKColors.White : new SKColor(15, 23, 42);
                        string tTxt = st.HasValue ? ColorRamps.FormatCz(st.Value, "0.0") : "—";
                        string tdTxt = std.HasValue ? ColorRamps.FormatCz(std.Value, "0.0") : "—";
                        lines.Add((sCol, $"Sonda {req.LiveRadiosonde.StationName}: T {tTxt} °C | Td {tdTxt} °C"));
                    }
                }

                string hdr = $"{Math.Round(pHover):0} hPa • {altM.ToString("N0", ColorRamps.CzCulture)} m n. m. (kurzor {ColorRamps.FormatCz(tCursor, "0.0")} °C)";
                MeteogramSkiaRenderer.DrawTooltipBox(canvas, plot, hp.X, hp.Y, hdr, lines, dark);
            }

            // Zoom badge inside top-right of plot when zoomed
            if (zoom > 1.05)
            {
                string zText = ColorRamps.FormatCz(zoom, "0.00") + "×";
                using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 200), Style = SKPaintStyle.Fill, IsAntialias = true };
                var pill = new SKRect(plot.Right - 56, plot.Top + 6, plot.Right - 6, plot.Top + 26);
                canvas.DrawRoundRect(pill, 5, 5, pillBg);
                using var zFont = new SKFont(SKTypeface.Default, 10.5f) { Embolden = true };
                using var zPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.DrawText(zText, pill.MidX, pill.MidY + 3.5f, SKTextAlign.Center, zFont, zPaint);
            }

            canvas.Restore();

            // 4. Outer axes, left pressure labels (hPa), right real geopotential heights (m n. m.), wind barbs, bottom °C
            using (var border = new SKPaint { Color = new SKColor(71, 85, 105), Style = SKPaintStyle.Stroke, StrokeWidth = 1f })
                canvas.DrawRect(plot, border);

            using var axisFont = new SKFont(SKTypeface.Default, 10f) { Embolden = true };
            using var leftPaint = new SKPaint { Color = txtCol, IsAntialias = true };
            using var altPaint = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };

            float lastLabelY = float.NegativeInfinity;
            foreach (int p in isobars)
            {
                float y = YAtP(p);
                if (y < plot.Top + 4 || y > plot.Bottom - 4) continue;
                if (Math.Abs(y - lastLabelY) < 16f) continue;
                lastLabelY = y;

                canvas.DrawText(p + " hPa", plot.Left - 6f, y + 3.5f, SKTextAlign.Right, axisFont, leftPaint);

                int altM = primaryModel != null
                    ? (int)Math.Round(InterpolateModelAltitude(primaryModel, primaryTi, p))
                    : (int)Math.Round(req?.LiveRadiosonde?.GetAltitudeAtPressure(p) ?? ZeroIsothermPhysics.ApproxAltitudeMeters(p));
                canvas.DrawText(altM.ToString("N0", ColorRamps.CzCulture) + " m", plot.Right + 6f, y + 3.5f, SKTextAlign.Left, axisFont, altPaint);

                // Wind barb column on far right
                double? ws = primaryModel != null ? InterpolateModelSeries(primaryModel, lvl => primaryModel.GetWindMs(lvl, primaryTi), p) : null;
                double? wd = primaryModel?.GetWindDir(p, primaryTi);
                if (ws.HasValue && wd.HasValue)
                    ColorRamps.DrawWindBarb(canvas, bounds.Right - 22f, y, ws.Value, wd.Value, dark ? new SKColor(203, 213, 225) : new SKColor(30, 41, 59), 14f);
            }

            double pBottomAxis = ScreenYToPressure(plot.Bottom);
            int tMinAxis = emagram ? -70 : -60;
            int tMaxAxis = 45;
            float lastXLabel = float.NegativeInfinity;
            for (int t = tMinAxis; t <= tMaxAxis; t += tStep)
            {
                float x = SkewX(t, pBottomAxis);
                if (x >= plot.Left + 14 && x <= plot.Right - 14 && x - lastXLabel >= 36f)
                {
                    canvas.DrawText(t + " °C", x, plot.Bottom + 16f, SKTextAlign.Center, axisFont, leftPaint);
                    lastXLabel = x;
                }
            }

            // Top title
            using var tf = new SKFont(SKTypeface.Default, 11.5f) { Embolden = true };
            using var tp = new SKPaint { Color = dark ? SKColors.White : new SKColor(15, 23, 42), IsAntialias = true };
            string modeTitle = emagram ? "Emagram (rovné izotermy) — " : "Skew-T Termodiagram — ";
            string title = modeTitle + (req?.LocationTitle ?? "Praha-Libuš");
            if (!string.IsNullOrEmpty(req?.ActiveIsoTime)) title += " (" + req.ActiveIsoTime.Replace("T", " ") + ")";
            canvas.DrawText(title, plot.Left, bounds.Top + 17f, SKTextAlign.Left, tf, tp);
        }

        private static double? InterpolateModelSeries(ModelSoundingData m, Func<int, double?> getter, double pTarget)
        {
            if (m == null) return null;
            int[] lvls = ThermodiagramDataService.Levels;
            for (int i = 0; i < lvls.Length - 1; i++)
            {
                int pLo = lvls[i], pHi = lvls[i + 1];
                if (pTarget <= pLo && pTarget >= pHi)
                {
                    double? v1 = getter(pLo);
                    double? v2 = getter(pHi);
                    if (!v1.HasValue || !v2.HasValue) return v1 ?? v2;
                    double frac = (Math.Log(pLo) - Math.Log(pTarget)) / (Math.Log(pLo) - Math.Log(pHi));
                    return v1.Value + frac * (v2.Value - v1.Value);
                }
            }
            return getter(lvls[0]);
        }

        private static double InterpolateModelAltitude(ModelSoundingData m, int ti, double pTarget)
        {
            double? v = InterpolateModelSeries(m, p => m.GetAltitudeMeters(p, ti), pTarget);
            return v ?? ZeroIsothermPhysics.ApproxAltitudeMeters(pTarget);
        }

        private static double? InterpolateRadiosonde(RadiosondeProfile prof, double pTarget, Func<RadiosondeLevel, double> selector)
        {
            if (prof?.Levels == null || prof.Levels.Count == 0) return null;
            RadiosondeLevel lower = null, upper = null;
            for (int i = 0; i < prof.Levels.Count; i++)
            {
                var l = prof.Levels[i];
                double val = selector(l);
                if (double.IsNaN(val)) continue;
                if (l.PressureHpa >= pTarget && (lower == null || l.PressureHpa < lower.PressureHpa))
                    lower = l;
                if (l.PressureHpa <= pTarget && (upper == null || l.PressureHpa > upper.PressureHpa))
                    upper = l;
            }
            if (lower != null && upper != null && Math.Abs(lower.PressureHpa - upper.PressureHpa) > 0.1)
            {
                double frac = (Math.Log(lower.PressureHpa) - Math.Log(pTarget)) / (Math.Log(lower.PressureHpa) - Math.Log(upper.PressureHpa));
                return selector(lower) + frac * (selector(upper) - selector(lower));
            }
            return lower != null ? selector(lower) : (upper != null ? selector(upper) : null);
        }

        private static void DrawModelProfile(
            SKCanvas canvas,
            ModelSoundingData m,
            int ti,
            SKColor col,
            float width,
            Func<double, double, float> skewX,
            Func<double, float> yAtP)
        {
            using var tPen = new SKPaint { Color = col, Style = SKPaintStyle.Stroke, StrokeWidth = width, StrokeJoin = SKStrokeJoin.Round, IsAntialias = true };
            using var tdPen = new SKPaint { Color = col.WithAlpha(200), Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1.2f, width - 0.5f), PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3.5f }, 0), IsAntialias = true };
            using var tPath = new SKPath();
            using var tdPath = new SKPath();
            bool ts = false, tds = false;
            foreach (int p in ThermodiagramDataService.Levels)
            {
                if (p < 200) continue;
                float y = yAtP(p);
                double? t = m.GetTemp(p, ti);
                if (t.HasValue)
                {
                    float x = skewX(t.Value, p);
                    if (!ts) { tPath.MoveTo(x, y); ts = true; } else tPath.LineTo(x, y);
                }
                double? td = m.GetDewPoint(p, ti);
                if (td.HasValue)
                {
                    float x = skewX(td.Value, p);
                    if (!tds) { tdPath.MoveTo(x, y); tds = true; } else tdPath.LineTo(x, y);
                }
            }
            canvas.DrawPath(tPath, tPen);
            canvas.DrawPath(tdPath, tdPen);
        }
    }
}
