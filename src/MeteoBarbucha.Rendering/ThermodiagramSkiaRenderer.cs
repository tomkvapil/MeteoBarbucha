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
    }

    /// <summary>
    /// Full Skew-T / log-P multi-model thermodiagram renderer (1000–200 hPa):
    /// tilted isotherms with 0 °C highlighted, dry adiabats, left pressure axis (hPa),
    /// right real geopotential height axis (m n. m.), bottom temperature axis (°C),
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
            double ln1000 = Math.Log(1000.0), ln200 = Math.Log(200.0);
            float YAtP(double pHpa)
            {
                double p = Math.Max(200.0, Math.Min(1000.0, pHpa));
                return plot.Top + (float)((Math.Log(p) - ln200) / (ln1000 - ln200)) * plot.Height;
            }
            float SkewX(double tempC, double pHpa)
            {
                if (emagram)
                {
                    // Classic Emagram: straight vertical isotherms (-65 °C .. +35 °C)
                    return plot.Left + (float)((tempC + 65.0) / 100.0) * plot.Width;
                }
                double fracUp = (ln1000 - Math.Log(Math.Max(200.0, Math.Min(1000.0, pHpa)))) / (ln1000 - ln200);
                return plot.Left + (float)((tempC + 40.0) / 75.0) * plot.Width + (float)(fracUp * plot.Width * 0.44);
            }

            // 1. Clipped Skew-T grid: isotherms, dry adiabats, isobars
            canvas.Save();
            canvas.ClipRect(plot);

            using (var isoNormal = new SKPaint { Color = dark ? new SKColor(148, 163, 184, 34) : new SKColor(15, 23, 42, 24), StrokeWidth = 0.85f, IsAntialias = true })
            using (var isoZero = new SKPaint { Color = new SKColor(56, 189, 248, 180), StrokeWidth = 1.8f, IsAntialias = true })
            {
                for (int t = -90; t <= 40; t += 10)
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

            int[] isobars = { 1000, 925, 850, 700, 500, 300, 200 };
            using (var barPen = new SKPaint { Color = dark ? new SKColor(148, 163, 184, 48) : new SKColor(15, 23, 42, 36), StrokeWidth = 0.9f })
            {
                foreach (int p in isobars)
                {
                    float y = YAtP(p);
                    canvas.DrawLine(plot.Left, y, plot.Right, y, barPen);
                }
            }

            // 2. Multi-model T (solid) & Td (dashed) profiles
            ModelSoundingData primaryModel = null;
            int primaryTi = 0;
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
                    DrawModelProfile(canvas, m, ti, col, mi == 0 ? 2.4f : 1.8f, SkewX, YAtP);
                }
            }

            // 3. Bold Live ČHMÚ Radiosonde overlay (Praha-Libuš / Prostějov)
            if (req != null && req.ShowLiveRadiosonde && req.LiveRadiosonde?.Levels != null && req.LiveRadiosonde.Levels.Count >= 2)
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

            canvas.Restore();

            // 4. Outer axes, left pressure labels (hPa), right real geopotential heights (m n. m.), wind barbs, bottom °C
            using (var border = new SKPaint { Color = new SKColor(71, 85, 105), Style = SKPaintStyle.Stroke, StrokeWidth = 1f })
                canvas.DrawRect(plot, border);

            using var axisFont = new SKFont(SKTypeface.Default, 10f) { Embolden = true };
            using var leftPaint = new SKPaint { Color = txtCol, IsAntialias = true };
            using var altPaint = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };

            foreach (int p in isobars)
            {
                float y = YAtP(p);
                canvas.DrawText(p + " hPa", plot.Left - 6f, y + 3.5f, SKTextAlign.Right, axisFont, leftPaint);

                int altM = primaryModel != null
                    ? primaryModel.GetAltitudeMeters(p, primaryTi)
                    : (int)Math.Round(req?.LiveRadiosonde?.GetAltitudeAtPressure(p) ?? ZeroIsothermPhysics.ApproxAltitudeMeters(p));
                canvas.DrawText(altM.ToString("N0", ColorRamps.CzCulture) + " m", plot.Right + 6f, y + 3.5f, SKTextAlign.Left, axisFont, altPaint);

                // Wind barb column on far right
                double? ws = primaryModel?.GetWindMs(p, primaryTi);
                double? wd = primaryModel?.GetWindDir(p, primaryTi);
                if (ws.HasValue && wd.HasValue)
                    ColorRamps.DrawWindBarb(canvas, bounds.Right - 22f, y, ws.Value, wd.Value, dark ? new SKColor(203, 213, 225) : new SKColor(30, 41, 59), 14f);
            }

            int tMinAxis = emagram ? -60 : -30;
            int tMaxAxis = 30;
            for (int t = tMinAxis; t <= tMaxAxis; t += 10)
            {
                float x = SkewX(t, 1000);
                if (x >= plot.Left + 8 && x <= plot.Right - 8)
                    canvas.DrawText(t + " °C", x, plot.Bottom + 16f, SKTextAlign.Center, axisFont, leftPaint);
            }

            // Top title
            using var tf = new SKFont(SKTypeface.Default, 11.5f) { Embolden = true };
            using var tp = new SKPaint { Color = dark ? SKColors.White : new SKColor(15, 23, 42), IsAntialias = true };
            string modeTitle = emagram ? "Emagram (rovné izotermy) — " : "Skew-T Termodiagram — ";
            string title = modeTitle + (req?.LocationTitle ?? "Praha-Libuš");
            if (!string.IsNullOrEmpty(req?.ActiveIsoTime)) title += " (" + req.ActiveIsoTime.Replace("T", " ") + ")";
            canvas.DrawText(title, plot.Left, bounds.Top + 17f, SKTextAlign.Left, tf, tp);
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
