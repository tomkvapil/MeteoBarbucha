using System;
using System.Globalization;
using MeteoBarbucha.Core.Physics;
using MeteoBarbucha.Core.Services;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public sealed class ZeroIsothermRenderRequest
    {
        public ZeroIsothermProfileData Profile { get; set; }
        public bool ShowZeroTemp { get; set; } = true;
        public bool ShowWetBulbZero { get; set; } = true;
        public bool ShowCcl { get; set; } = true;
        public bool IsDarkTheme { get; set; } = true;
        public int? HoverStepIndex { get; set; }
        public SKPoint? HoverScreenPoint { get; set; }
    }

    /// <summary>
    /// 2D vertical-time thermal cross-section (1000–500 hPa) showing warm (>0 °C) vs freezing (<=0 °C)
    /// layers, T = 0 °C contour, psychrometric Tw = 0 °C contour, CCL curve, elevated warm-nose
    /// (freezing rain) alerts, left pressure axis (hPa), right real geopotential height axis (m n. m.),
    /// and bottom time axis with midnight dividers.
    /// </summary>
    public static class ZeroIsothermSkiaRenderer
    {
        public static SKBitmap RenderToBitmap(int width, int height, ZeroIsothermRenderRequest req)
        {
            var bmp = new SKBitmap(Math.Max(120, width), Math.Max(90, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            Render(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), req);
            return bmp;
        }

        public static void Render(SKCanvas canvas, SKRect bounds, ZeroIsothermRenderRequest req)
        {
            if (canvas == null || bounds.Width < 50 || bounds.Height < 50) return;
            bool dark = req == null || req.IsDarkTheme;
            SKColor bg = dark ? new SKColor(12, 21, 38) : SKColors.White;
            SKColor txtCol = dark ? new SKColor(148, 163, 184) : new SKColor(51, 65, 85);

            using (var bgp = new SKPaint { Color = bg, Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, bgp);

            var prof = req?.Profile;
            if (prof == null || prof.Times == null || prof.Times.Count < 2)
            {
                using var f = new SKFont(SKTypeface.Default, 13f);
                using var p = new SKPaint { Color = txtCol, IsAntialias = true };
                canvas.DrawText("Žádná výšková data pro nulovou izotermu (1000–500 hPa).", bounds.MidX, bounds.MidY, SKTextAlign.Center, f, p);
                return;
            }

            int n = prof.Times.Count;
            float padL = 62f, padR = 72f, padT = 24f, padB = 34f;
            var plot = new SKRect(bounds.Left + padL, bounds.Top + padT, bounds.Right - padR, bounds.Bottom - padB);
            if (plot.Width < 20 || plot.Height < 20) return;

            double ln1000 = Math.Log(1000.0), ln500 = Math.Log(500.0);
            float YAtP(double pHpa)
            {
                double p = Math.Max(500.0, Math.Min(1000.0, pHpa));
                double frac = (Math.Log(p) - ln500) / (ln1000 - ln500);
                return plot.Top + (float)frac * plot.Height;
            }
            float XAt(int i) => plot.Left + (float)i / (n - 1) * plot.Width;

            // 1. 2D Thermal Shading (1000..500 hPa)
            int yCells = 42;
            float cellW = Math.Max(2f, plot.Width / Math.Max(1, n - 1));
            using (var cellPaint = new SKPaint { Style = SKPaintStyle.Fill })
            {
                for (int i = 0; i < n; i++)
                {
                    float x = XAt(i);
                    for (int yc = 0; yc < yCells; yc++)
                    {
                        double f0 = (double)yc / yCells;
                        double f1 = (double)(yc + 1) / yCells;
                        double pMid = Math.Exp(ln500 + (f0 + f1) * 0.5 * (ln1000 - ln500));
                        double? temp = InterpolateLevel(prof.TempByLevel, pMid, i);
                        if (!temp.HasValue) continue;
                        double t = temp.Value;
                        if (t > 0.0)
                        {
                            double k = Math.Min(1.0, t / 12.0);
                            cellPaint.Color = new SKColor(
                                (byte)Math.Round(252 - k * 24),
                                (byte)Math.Round(218 - k * 105),
                                (byte)Math.Round(148 - k * 96));
                        }
                        else
                        {
                            double k = Math.Min(1.0, -t / 28.0);
                            cellPaint.Color = new SKColor(
                                (byte)Math.Round(212 - k * 155),
                                (byte)Math.Round(234 - k * 125),
                                (byte)Math.Round(252 - k * 55));
                        }
                        float py0 = plot.Top + (float)f0 * plot.Height;
                        float py1 = plot.Top + (float)f1 * plot.Height;
                        canvas.DrawRect(x - cellW * 0.5f, py0, cellW + 0.6f, (py1 - py0) + 0.6f, cellPaint);
                    }
                }
            }

            // 2. Left pressure axis (hPa) + Right real geopotential height axis (m n. m.)
            int[] axisLevels = { 500, 600, 700, 800, 850, 925, 1000 };
            using var axisFont = new SKFont(SKTypeface.Default, 10f) { Embolden = true };
            using var hLine = new SKPaint { Color = new SKColor(15, 23, 42, 65), StrokeWidth = 0.8f };
            using var leftTxt = new SKPaint { Color = txtCol, IsAntialias = true };
            using var rightTxt = new SKPaint { Color = new SKColor(56, 189, 248), IsAntialias = true };

            foreach (int p in axisLevels)
            {
                float y = YAtP(p);
                canvas.DrawLine(plot.Left, y, plot.Right, y, hLine);
                canvas.DrawText(p + " hPa", plot.Left - 6f, y + 3.5f, SKTextAlign.Right, axisFont, leftTxt);

                double altM = AverageGeopotential(prof, p);
                string altStr = ((int)Math.Round(altM)).ToString("N0", ColorRamps.CzCulture) + " m";
                canvas.DrawText(altStr, plot.Right + 6f, y + 3.5f, SKTextAlign.Left, axisFont, rightTxt);
            }

            // 3. Bottom time axis with midnight dividers
            using var midPen = new SKPaint { Color = new SKColor(15, 23, 42, 95), StrokeWidth = 1.1f, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0) };
            for (int i = 0; i < n; i++)
            {
                if (DateTime.TryParse(prof.Times[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt) && dt.Hour == 0)
                {
                    float x = XAt(i);
                    canvas.DrawLine(x, plot.Top, x, plot.Bottom, midPen);
                    canvas.DrawText(dt.ToString("dd.MM.", ColorRamps.CzCulture), x, plot.Bottom + 16f, SKTextAlign.Center, axisFont, leftTxt);
                }
            }

            // 4. Curves: T = 0°C, Tw = 0°C, CCL + Warm-nose alert flag
            if (prof.StepInfo != null && prof.StepInfo.Length > 0)
            {
                int m = Math.Min(n, prof.StepInfo.Length);
                if (req.ShowZeroTemp)
                {
                    DrawStepSeries(canvas, m, XAt, YAtP, i => prof.StepInfo[i]?.ZeroTempHpa, new SKColor(15, 23, 42), 2.5f, null);
                }
                if (req.ShowWetBulbZero)
                {
                    DrawStepSeries(canvas, m, XAt, YAtP, i => prof.StepInfo[i]?.WetBulbZeroHpa, new SKColor(2, 132, 199), 2.0f, new[] { 6f, 3.5f });
                }
                if (req.ShowCcl)
                {
                    DrawStepSeries(canvas, m, XAt, YAtP, i => prof.StepInfo[i]?.CclHpa, new SKColor(124, 58, 237), 2.0f, new[] { 3f, 3f });
                }

                // Highlight warm nose aloft (freezing rain risk)
                int warmNoseIdx = -1;
                for (int i = 0; i < m; i++)
                    if (prof.StepInfo[i] != null && prof.StepInfo[i].HasWarmNoseAloft) { warmNoseIdx = i; break; }
                if (warmNoseIdx >= 0)
                {
                    float wx = Math.Max(plot.Left + 85, Math.Min(plot.Right - 85, XAt(warmNoseIdx)));
                    float wy = YAtP(850);
                    using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 215), Style = SKPaintStyle.Fill, IsAntialias = true };
                    using var pillTxt = new SKPaint { Color = new SKColor(251, 191, 36), IsAntialias = true };
                    var r = new SKRect(wx - 82, wy - 12, wx + 82, wy + 10);
                    canvas.DrawRoundRect(r, 5, 5, pillBg);
                    canvas.DrawText("⚠ Teplá vrstva > 0 °C (ledovka)", r.MidX, r.MidY + 3.5f, SKTextAlign.Center, axisFont, pillTxt);
                }
            }

            // Border & header
            using (var border = new SKPaint { Color = new SKColor(71, 85, 105), Style = SKPaintStyle.Stroke, StrokeWidth = 1f })
                canvas.DrawRect(plot, border);

            using (var hf = new SKFont(SKTypeface.Default, 11f) { Embolden = true })
            using (var hp = new SKPaint { Color = dark ? SKColors.White : new SKColor(15, 23, 42), IsAntialias = true })
            {
                string hdr = "Nulová izoterma (1000–500 hPa) — " + (prof.DisplayName ?? prof.ModelKey);
                canvas.DrawText(hdr, plot.Left, bounds.Top + 16f, SKTextAlign.Left, hf, hp);
            }

            int? hoverIdx = req.HoverStepIndex;
            double? hoverPressure = null;
            if (req.HoverScreenPoint.HasValue && plot.Contains(req.HoverScreenPoint.Value))
            {
                float relX = (req.HoverScreenPoint.Value.X - plot.Left) / Math.Max(1f, plot.Width);
                hoverIdx = Math.Clamp((int)Math.Round(relX * (n - 1)), 0, n - 1);
                double relY = Math.Clamp((req.HoverScreenPoint.Value.Y - plot.Top) / Math.Max(1f, plot.Height), 0.0, 1.0);
                hoverPressure = Math.Exp(ln500 + relY * (ln1000 - ln500));
            }

            if (hoverIdx.HasValue && hoverIdx.Value >= 0 && hoverIdx.Value < n)
            {
                int idx = hoverIdx.Value;
                float hx = XAt(idx);
                using var crossPen = new SKPaint { Color = new SKColor(245, 158, 11, 220), StrokeWidth = 1.3f, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0) };
                canvas.DrawLine(hx, plot.Top, hx, plot.Bottom, crossPen);
                if (req.HoverScreenPoint.HasValue && plot.Contains(req.HoverScreenPoint.Value))
                    canvas.DrawLine(plot.Left, req.HoverScreenPoint.Value.Y, plot.Right, req.HoverScreenPoint.Value.Y, crossPen);

                var lines = new System.Collections.Generic.List<(SKColor Dot, string Text)>();
                if (hoverPressure.HasValue)
                {
                    double pH = hoverPressure.Value;
                    double? tAtCursor = InterpolateLevel(prof.TempByLevel, pH, idx);
                    double? zAtCursor = InterpolateLevel(prof.GphByLevel, pH, idx);
                    double altM = zAtCursor ?? ZeroIsothermPhysics.ApproxAltitudeMeters(pH);
                    string tStr = tAtCursor.HasValue ? ColorRamps.FormatCz(tAtCursor.Value, "0.0") + " °C" : "—";
                    lines.Add((new SKColor(245, 158, 11), $"Kurzor: {Math.Round(pH):0} hPa ({Math.Round(altM).ToString("N0", ColorRamps.CzCulture)} m) • T = {tStr}"));
                }

                var st = (prof.StepInfo != null && idx < prof.StepInfo.Length) ? prof.StepInfo[idx] : null;
                if (st != null)
                {
                    if (req.ShowZeroTemp && st.ZeroTempHpa.HasValue)
                    {
                        string zm = st.ZeroTempMeters.HasValue ? $" ({Math.Round(st.ZeroTempMeters.Value).ToString("N0", ColorRamps.CzCulture)} m)" : "";
                        lines.Add((new SKColor(148, 163, 184), $"T = 0 °C: {Math.Round(st.ZeroTempHpa.Value):0} hPa{zm}"));
                    }
                    if (req.ShowWetBulbZero && st.WetBulbZeroHpa.HasValue)
                    {
                        string zm = st.WetBulbZeroMeters.HasValue ? $" ({Math.Round(st.WetBulbZeroMeters.Value).ToString("N0", ColorRamps.CzCulture)} m)" : "";
                        lines.Add((new SKColor(56, 189, 248), $"Tw = 0 °C: {Math.Round(st.WetBulbZeroHpa.Value):0} hPa{zm}"));
                    }
                    if (req.ShowCcl && st.CclHpa.HasValue)
                    {
                        string zm = st.CclMeters.HasValue ? $" ({Math.Round(st.CclMeters.Value).ToString("N0", ColorRamps.CzCulture)} m)" : "";
                        string tc = st.ConvectiveTempC.HasValue ? $" • Tc {ColorRamps.FormatCz(st.ConvectiveTempC.Value, "0.0")} °C" : "";
                        lines.Add((new SKColor(168, 85, 247), $"CCL: {Math.Round(st.CclHpa.Value):0} hPa{zm}{tc}"));
                    }
                    if (st.HasWarmNoseAloft)
                        lines.Add((new SKColor(251, 191, 36), "⚠ Teplá vrstva > 0 °C nad mrazem (riziko ledovky)"));
                }

                string timeHdr = DateTime.TryParse(prof.Times[idx], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime hdt)
                    ? hdt.ToString("ddd dd.MM. HH:mm", ColorRamps.CzCulture)
                    : prof.Times[idx];
                MeteogramSkiaRenderer.DrawTooltipBox(canvas, plot, hx, req.HoverScreenPoint?.Y ?? (plot.Top + 16f), timeHdr, lines, dark);
            }
        }

        private static void DrawStepSeries(
            SKCanvas canvas,
            int count,
            Func<int, float> xAt,
            Func<double, float> yAtP,
            Func<int, double?> selector,
            SKColor color,
            float width,
            float[] dash)
        {
            using var pen = new SKPaint
            {
                Color = color,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = width,
                StrokeJoin = SKStrokeJoin.Round,
                PathEffect = dash != null ? SKPathEffect.CreateDash(dash, 0) : null,
                IsAntialias = true
            };
            using var path = new SKPath();
            bool seg = false;
            for (int i = 0; i < count; i++)
            {
                double? p = selector(i);
                if (!p.HasValue || p.Value < 500 || p.Value > 1000) { seg = false; continue; }
                float x = xAt(i), y = yAtP(p.Value);
                if (!seg) { path.MoveTo(x, y); seg = true; } else path.LineTo(x, y);
            }
            canvas.DrawPath(path, pen);
        }

        private static double? InterpolateLevel(System.Collections.Generic.Dictionary<int, double?[]> dict, double pTarget, int ti)
        {
            if (dict == null) return null;
            int[] lvls = ZeroIsothermPhysics.Levels;
            for (int i = 0; i < lvls.Length - 1; i++)
            {
                int pLo = lvls[i], pHi = lvls[i + 1];
                if (pTarget <= pLo && pTarget >= pHi)
                {
                    double? v1 = dict.TryGetValue(pLo, out var a1) && a1 != null && ti < a1.Length ? a1[ti] : null;
                    double? v2 = dict.TryGetValue(pHi, out var a2) && a2 != null && ti < a2.Length ? a2[ti] : null;
                    if (!v1.HasValue || !v2.HasValue) return v1 ?? v2;
                    double frac = (Math.Log(pLo) - Math.Log(pTarget)) / (Math.Log(pLo) - Math.Log(pHi));
                    return v1.Value + frac * (v2.Value - v1.Value);
                }
            }
            return null;
        }

        private static double AverageGeopotential(ZeroIsothermProfileData prof, int p)
        {
            if (prof.GphByLevel != null && prof.GphByLevel.TryGetValue(p, out var arr) && arr != null)
            {
                double sum = 0; int cnt = 0;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i].HasValue) { sum += arr[i].Value; cnt++; }
                if (cnt > 0) return sum / cnt;
            }
            return ZeroIsothermPhysics.ApproxAltitudeMeters(p);
        }
    }
}
