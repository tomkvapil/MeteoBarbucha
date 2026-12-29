using System;
using System.Collections.Generic;
using System.Globalization;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public sealed class MeteogramSeriesItem
    {
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public string RunBadge { get; set; }
        public SKColor Color { get; set; }
        public double?[] Values { get; set; }
    }

    public sealed class MeteogramRenderRequest
    {
        public string LocationTitle { get; set; }
        public CzechWeatherParameter Parameter { get; set; }
        public string Unit { get; set; }
        public List<string> TimeSteps { get; set; }
        public List<MeteogramSeriesItem> Series { get; set; }
        public double?[] ObservedChmiValues { get; set; }
        public string ChmiStationName { get; set; }
        public bool IsDarkTheme { get; set; } = true;
        public int? HoverStepIndex { get; set; }
        public SKPoint? HoverScreenPoint { get; set; }
    }

    /// <summary>
    /// High-DPI scientific Meteogram renderer with full labeled X/Y axes, midnight day dividers,
    /// ensemble min-max spread band, multi-model curves, live ČHMÚ observation dots,
    /// bar rendering for precipitation/snowfall, and strict cs-CZ decimal commas.
    /// </summary>
    public static class MeteogramSkiaRenderer
    {
        public static readonly SKColor[] Palette =
        {
            new SKColor(244, 63,  94),
            new SKColor(56,  189, 248),
            new SKColor(245, 158, 11),
            new SKColor(16,  185, 129),
            new SKColor(168, 85,  247),
            new SKColor(236, 72,  153),
            new SKColor(132, 204, 22),
            new SKColor(251, 146, 60)
        };

        public static SKBitmap RenderToBitmap(int width, int height, MeteogramRenderRequest req)
        {
            var bmp = new SKBitmap(Math.Max(100, width), Math.Max(80, height), SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);
            Render(canvas, new SKRect(0, 0, bmp.Width, bmp.Height), req);
            return bmp;
        }

        public static void Render(SKCanvas canvas, SKRect bounds, MeteogramRenderRequest req)
        {
            if (canvas == null || bounds.Width < 40 || bounds.Height < 40) return;
            bool dark = req == null || req.IsDarkTheme;
            SKColor bg = dark ? new SKColor(12, 21, 38) : SKColors.White;
            SKColor grid = dark ? new SKColor(148, 163, 184, 38) : new SKColor(15, 23, 42, 24);
            SKColor axisTxt = dark ? new SKColor(148, 163, 184) : new SKColor(51, 65, 85);
            SKColor titleTxt = dark ? new SKColor(234, 240, 250) : new SKColor(15, 23, 42);

            using (var p = new SKPaint { Color = bg, Style = SKPaintStyle.Fill })
                canvas.DrawRect(bounds, p);

            if (req == null || req.TimeSteps == null || req.TimeSteps.Count == 0 || req.Series == null || req.Series.Count == 0)
            {
                using var f = new SKFont(SKTypeface.Default, 13f);
                using var p = new SKPaint { Color = axisTxt, IsAntialias = true };
                canvas.DrawText("Žádná data meteogramu — zvolte bod nebo načtěte předpověď.", bounds.MidX, bounds.MidY, SKTextAlign.Center, f, p);
                return;
            }

            int n = req.TimeSteps.Count;
            string unit = string.IsNullOrEmpty(req.Unit) ? CzechData.GetParameterInfo(req.Parameter).Unit : req.Unit;
            bool isPrecipLike = req.Parameter == CzechWeatherParameter.TotalPrecipitation || req.Parameter == CzechWeatherParameter.Snowfall;

            // Compute value bounds
            double minV = double.MaxValue, maxV = double.MinValue;
            foreach (var s in req.Series)
            {
                if (s?.Values == null) continue;
                for (int i = 0; i < Math.Min(n, s.Values.Length); i++)
                {
                    if (!s.Values[i].HasValue) continue;
                    double v = s.Values[i].Value;
                    if (v < minV) minV = v;
                    if (v > maxV) maxV = v;
                }
            }
            if (req.ObservedChmiValues != null)
            {
                for (int i = 0; i < Math.Min(n, req.ObservedChmiValues.Length); i++)
                {
                    if (!req.ObservedChmiValues[i].HasValue) continue;
                    double v = req.ObservedChmiValues[i].Value;
                    if (v < minV) minV = v;
                    if (v > maxV) maxV = v;
                }
            }
            if (minV == double.MaxValue) { minV = 0; maxV = 10; }
            if (isPrecipLike) minV = 0.0;
            if (Math.Abs(maxV - minV) < 1e-3) { maxV += 2.0; if (!isPrecipLike) minV -= 2.0; }
            double padRange = (maxV - minV) * 0.12;
            maxV += padRange;
            if (!isPrecipLike) minV -= padRange;

            float padL = 62f, padR = 20f, padT = 30f, padB = 38f;
            var plot = new SKRect(bounds.Left + padL, bounds.Top + padT, bounds.Right - padR, bounds.Bottom - padB);
            if (plot.Width < 20 || plot.Height < 20) return;

            float XAt(int idx) => n == 1 ? plot.MidX : plot.Left + (float)idx / (n - 1) * plot.Width;
            float YAt(double v) => plot.Bottom - (float)((v - minV) / (maxV - minV)) * plot.Height;

            // Title & legend top strip
            using (var tf = new SKFont(SKTypeface.Default, 11.5f) { Embolden = true })
            using (var tp = new SKPaint { Color = titleTxt, IsAntialias = true })
            {
                string hdr = (req.LocationTitle ?? "Bod ČR") + " — " + CzechData.GetParameterInfo(req.Parameter).MapTitle + " (" + unit + ")";
                canvas.DrawText(hdr, plot.Left, bounds.Top + 18f, SKTextAlign.Left, tf, tp);
            }

            // Horizontal Y grid & labels (strict cs-CZ decimal commas!)
            int yTicks = 5;
            using var yFont = new SKFont(SKTypeface.Default, 10.5f) { Embolden = true };
            using var yTxtPaint = new SKPaint { Color = axisTxt, IsAntialias = true };
            using var gridPaint = new SKPaint { Color = grid, StrokeWidth = 0.9f, Style = SKPaintStyle.Stroke };
            for (int t = 0; t <= yTicks; t++)
            {
                double val = minV + (maxV - minV) * t / yTicks;
                float y = YAt(val);
                canvas.DrawLine(plot.Left, y, plot.Right, y, gridPaint);
                string lbl = ColorRamps.FormatCz(val, "0.0") + " " + unit;
                canvas.DrawText(lbl, plot.Left - 8f, y + 3.5f, SKTextAlign.Right, yFont, yTxtPaint);
            }

            // Highlight 0 °C reference line if in range
            if (!isPrecipLike && minV < 0.0 && maxV > 0.0)
            {
                float y0 = YAt(0.0);
                using var zeroPen = new SKPaint
                {
                    Color = new SKColor(56, 189, 248, 170),
                    StrokeWidth = 1.4f,
                    Style = SKPaintStyle.Stroke,
                    PathEffect = SKPathEffect.CreateDash(new[] { 5f, 3.5f }, 0)
                };
                canvas.DrawLine(plot.Left, y0, plot.Right, y0, zeroPen);
            }

            // Vertical X time grid + midnight day dividers
            int labelStep = Math.Max(1, n / 8);
            using var xFont = new SKFont(SKTypeface.Default, 10f);
            using var dayFont = new SKFont(SKTypeface.Default, 10.5f) { Embolden = true };
            using var midPen = new SKPaint { Color = dark ? new SKColor(56, 189, 248, 95) : new SKColor(2, 132, 199, 85), StrokeWidth = 1.2f };

            for (int i = 0; i < n; i++)
            {
                bool parsed = DateTime.TryParse(req.TimeSteps[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt);
                bool isMidnight = parsed && dt.Hour == 0;
                float x = XAt(i);
                if (isMidnight)
                {
                    canvas.DrawLine(x, plot.Top, x, plot.Bottom, midPen);
                    canvas.DrawText(dt.ToString("dd.MM.", ColorRamps.CzCulture), x, plot.Bottom + 16f, SKTextAlign.Center, dayFont, yTxtPaint);
                    canvas.DrawText("00:00", x, plot.Bottom + 29f, SKTextAlign.Center, xFont, yTxtPaint);
                }
                else if (i % labelStep == 0)
                {
                    canvas.DrawLine(x, plot.Top, x, plot.Bottom, gridPaint);
                    string lbl = parsed ? dt.ToString("HH:mm", ColorRamps.CzCulture) : req.TimeSteps[i];
                    canvas.DrawText(lbl, x, plot.Bottom + 16f, SKTextAlign.Center, xFont, yTxtPaint);
                }
            }

            // Plot border axes
            using (var axisPen = new SKPaint { Color = dark ? new SKColor(71, 85, 105) : new SKColor(148, 163, 184), StrokeWidth = 1.1f, Style = SKPaintStyle.Stroke })
                canvas.DrawRect(plot, axisPen);

            // Ensemble spread envelope (min..max across models)
            if (req.Series.Count >= 2)
            {
                using var envPath = new SKPath();
                bool started = false;
                var loPts = new List<SKPoint>(n);
                for (int i = 0; i < n; i++)
                {
                    double lo = double.MaxValue, hi = double.MinValue;
                    foreach (var s in req.Series)
                    {
                        if (s?.Values != null && i < s.Values.Length && s.Values[i].HasValue)
                        {
                            double v = s.Values[i].Value;
                            if (v < lo) lo = v;
                            if (v > hi) hi = v;
                        }
                    }
                    if (lo == double.MaxValue) continue;
                    float x = XAt(i);
                    if (!started) { envPath.MoveTo(x, YAt(hi)); started = true; } else envPath.LineTo(x, YAt(hi));
                    loPts.Add(new SKPoint(x, YAt(lo)));
                }
                for (int i = loPts.Count - 1; i >= 0; i--) envPath.LineTo(loPts[i]);
                if (started)
                {
                    envPath.Close();
                    using var envPaint = new SKPaint { Color = dark ? new SKColor(56, 189, 248, 36) : new SKColor(2, 132, 199, 28), Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawPath(envPath, envPaint);
                }
            }

            // Ensemble median precipitation bars when precip-like
            if (isPrecipLike)
            {
                float barW = Math.Max(3f, plot.Width / Math.Max(1, n) * 0.62f);
                using var barPaint = new SKPaint { Color = new SKColor(14, 165, 233, 125), Style = SKPaintStyle.Fill };
                for (int i = 0; i < n; i++)
                {
                    double sum = 0; int cnt = 0;
                    foreach (var s in req.Series)
                        if (s?.Values != null && i < s.Values.Length && s.Values[i].HasValue) { sum += s.Values[i].Value; cnt++; }
                    if (cnt == 0) continue;
                    double mean = sum / cnt;
                    if (mean <= 0.01) continue;
                    float x = XAt(i);
                    float yTop = YAt(mean);
                    canvas.DrawRect(x - barW * 0.5f, yTop, barW, plot.Bottom - yTop, barPaint);
                }
            }

            // Model curves
            for (int si = 0; si < req.Series.Count; si++)
            {
                var s = req.Series[si];
                if (s?.Values == null) continue;
                SKColor col = s.Color.Alpha > 0 ? s.Color : Palette[si % Palette.Length];
                using var linePen = new SKPaint
                {
                    Color = col,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = si == 0 ? 2.4f : 1.7f,
                    StrokeJoin = SKStrokeJoin.Round,
                    IsAntialias = true
                };
                using var path = new SKPath();
                bool seg = false;
                for (int i = 0; i < Math.Min(n, s.Values.Length); i++)
                {
                    if (!s.Values[i].HasValue) { seg = false; continue; }
                    float x = XAt(i), y = YAt(s.Values[i].Value);
                    if (!seg) { path.MoveTo(x, y); seg = true; } else path.LineTo(x, y);
                }
                canvas.DrawPath(path, linePen);
            }

            // Live ČHMÚ observed dots
            if (req.ObservedChmiValues != null)
            {
                using var fill = new SKPaint { Color = new SKColor(16, 185, 129), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var stroke = new SKPaint { Color = bg, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, IsAntialias = true };
                for (int i = 0; i < Math.Min(n, req.ObservedChmiValues.Length); i++)
                {
                    if (!req.ObservedChmiValues[i].HasValue) continue;
                    float x = XAt(i), y = YAt(req.ObservedChmiValues[i].Value);
                    canvas.DrawCircle(x, y, 4.0f, fill);
                    canvas.DrawCircle(x, y, 4.0f, stroke);
                }
            }

            // Interactive hover crosshair, curve dots, and floating multi-model tooltip
            int? hoverIdx = req.HoverStepIndex;
            if (!hoverIdx.HasValue && req.HoverScreenPoint.HasValue && plot.Contains(req.HoverScreenPoint.Value))
            {
                float relX = (req.HoverScreenPoint.Value.X - plot.Left) / Math.Max(1f, plot.Width);
                hoverIdx = Math.Clamp((int)Math.Round(relX * (n - 1)), 0, n - 1);
            }

            if (hoverIdx.HasValue && hoverIdx.Value >= 0 && hoverIdx.Value < n)
            {
                int idx = hoverIdx.Value;
                float hx = XAt(idx);
                using (var hPen = new SKPaint { Color = new SKColor(245, 158, 11, 215), StrokeWidth = 1.3f, PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0) })
                    canvas.DrawLine(hx, plot.Top, hx, plot.Bottom, hPen);

                var lines = new List<(SKColor Dot, string Text)>();
                double lo = double.MaxValue, hi = double.MinValue;
                for (int si = 0; si < req.Series.Count; si++)
                {
                    var s = req.Series[si];
                    if (s?.Values == null || idx >= s.Values.Length || !s.Values[idx].HasValue) continue;
                    double v = s.Values[idx].Value;
                    if (v < lo) lo = v;
                    if (v > hi) hi = v;
                    SKColor col = s.Color.Alpha > 0 ? s.Color : Palette[si % Palette.Length];
                    float cy = YAt(v);
                    using (var dotFill = new SKPaint { Color = col, Style = SKPaintStyle.Fill, IsAntialias = true })
                    using (var dotRing = new SKPaint { Color = bg, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true })
                    {
                        canvas.DrawCircle(hx, cy, 4.2f, dotFill);
                        canvas.DrawCircle(hx, cy, 4.2f, dotRing);
                    }
                    lines.Add((col, $"{s.DisplayName}: {ColorRamps.FormatCz(v, "0.0")} {unit}"));
                }

                if (req.ObservedChmiValues != null && idx < req.ObservedChmiValues.Length && req.ObservedChmiValues[idx].HasValue)
                {
                    double ov = req.ObservedChmiValues[idx].Value;
                    string stName = string.IsNullOrEmpty(req.ChmiStationName) ? "ČHMÚ" : "ČHMÚ " + req.ChmiStationName;
                    lines.Add((new SKColor(16, 185, 129), $"{stName}: {ColorRamps.FormatCz(ov, "0.0")} {unit}"));
                }

                string timeHdr = DateTime.TryParse(req.TimeSteps[idx], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime hdt)
                    ? hdt.ToString("ddd dd.MM. HH:mm", ColorRamps.CzCulture)
                    : req.TimeSteps[idx];
                if (req.Series.Count >= 2 && lo <= hi)
                    timeHdr += $"  (rozpětí {ColorRamps.FormatCz(lo, "0.0")} – {ColorRamps.FormatCz(hi, "0.0")} {unit})";

                DrawTooltipBox(canvas, plot, hx, req.HoverScreenPoint?.Y ?? (plot.Top + 16f), timeHdr, lines, dark);
            }
        }

        internal static void DrawTooltipBox(
            SKCanvas canvas,
            SKRect plot,
            float anchorX,
            float anchorY,
            string header,
            List<(SKColor Dot, string Text)> lines,
            bool dark)
        {
            using var hdrFont = new SKFont(SKTypeface.Default, 10.5f) { Embolden = true };
            using var rowFont = new SKFont(SKTypeface.Default, 10f);

            float maxW = hdrFont.MeasureText(header ?? "");
            for (int i = 0; i < lines.Count; i++)
            {
                float w = rowFont.MeasureText(lines[i].Text ?? "") + (lines[i].Dot.Alpha > 0 ? 14f : 0f);
                if (w > maxW) maxW = w;
            }

            const float padX = 9f, padY = 7f, rowH = 15f;
            float boxW = Math.Min(plot.Width - 16f, maxW + padX * 2f);
            float boxH = padY * 2f + 16f + lines.Count * rowH;

            float bx = anchorX + 14f;
            if (bx + boxW > plot.Right - 6f)
                bx = anchorX - boxW - 14f;
            bx = Math.Clamp(bx, plot.Left + 6f, Math.Max(plot.Left + 6f, plot.Right - boxW - 6f));

            float by = Math.Clamp(anchorY - boxH * 0.35f, plot.Top + 6f, Math.Max(plot.Top + 6f, plot.Bottom - boxH - 6f));
            var box = new SKRect(bx, by, bx + boxW, by + boxH);

            using var bgPaint = new SKPaint
            {
                Color = dark ? new SKColor(15, 23, 42, 236) : new SKColor(255, 255, 255, 242),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            using var borderPaint = new SKPaint
            {
                Color = dark ? new SKColor(56, 189, 248, 175) : new SKColor(100, 116, 139, 175),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.1f,
                IsAntialias = true
            };
            using var hdrPaint = new SKPaint { Color = dark ? SKColors.White : new SKColor(15, 23, 42), IsAntialias = true };
            using var txtPaint = new SKPaint { Color = dark ? new SKColor(226, 232, 240) : new SKColor(30, 41, 59), IsAntialias = true };

            canvas.DrawRoundRect(box, 6f, 6f, bgPaint);
            canvas.DrawRoundRect(box, 6f, 6f, borderPaint);

            float y = box.Top + padY + 11f;
            canvas.DrawText(header ?? "", box.Left + padX, y, SKTextAlign.Left, hdrFont, hdrPaint);
            y += 16f;

            for (int i = 0; i < lines.Count; i++)
            {
                float tx = box.Left + padX;
                if (lines[i].Dot.Alpha > 0)
                {
                    using var dotP = new SKPaint { Color = lines[i].Dot, Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawCircle(tx + 3.5f, y - 3.5f, 3.3f, dotP);
                    tx += 12f;
                }
                canvas.DrawText(lines[i].Text ?? "", tx, y, SKTextAlign.Left, rowFont, txtPaint);
                y += rowH;
            }
        }
    }
}
