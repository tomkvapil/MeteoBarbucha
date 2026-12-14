using System;
using System.Globalization;
using MeteoBarbucha.Core.Models;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    public enum CuzkMapStyle
    {
        GrayDesaturated = 0,
        ColorTopographic = 1,
        Ortofoto = 2
    }

    public static class ColorRamps
    {
        public static readonly CultureInfo CzCulture = CultureInfo.GetCultureInfo("cs-CZ");

        public static SKColor ToSk(RgbaColor c) => new SKColor(c.R, c.G, c.B, c.A);

        public static double MercatorY(double latDeg)
        {
            double clamped = Math.Max(-85.05112878, Math.Min(85.05112878, latDeg));
            double rad = clamped * Math.PI / 180.0;
            return Math.Log(Math.Tan(Math.PI / 4.0 + rad / 2.0));
        }

        public static double InverseMercatorY(double mercY)
        {
            return (2.0 * Math.Atan(Math.Exp(mercY)) - Math.PI / 2.0) * 180.0 / Math.PI;
        }

        public static SKColor SampleParameterColor(CzechWeatherParameter param, double value, bool windInMs = true)
        {
            switch (param)
            {
                case CzechWeatherParameter.TotalPrecipitation:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,  new SKColor(246, 250, 252)),
                        (0.5,  new SKColor(214, 238, 252)),
                        (2.0,  new SKColor(125, 200, 245)),
                        (6.0,  new SKColor(52,  148, 224)),
                        (15.0, new SKColor(46,  184, 134)),
                        (30.0, new SKColor(244, 194, 48)),
                        (55.0, new SKColor(228, 72,  62)),
                        (90.0, new SKColor(154, 46,  178))
                    });

                case CzechWeatherParameter.Snowfall:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,  new SKColor(247, 250, 252)),
                        (1.0,  new SKColor(216, 236, 254)),
                        (5.0,  new SKColor(147, 197, 253)),
                        (15.0, new SKColor(96,  148, 240)),
                        (30.0, new SKColor(129, 98,  224)),
                        (60.0, new SKColor(192, 68,  196))
                    });

                case CzechWeatherParameter.Temperature2mMax:
                case CzechWeatherParameter.Temperature2mMin:
                case CzechWeatherParameter.DewPoint2m:
                case CzechWeatherParameter.UtciMax:
                case CzechWeatherParameter.UtciMin:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (-20.0, new SKColor(72,  62,  178)),
                        (-10.0, new SKColor(56,  122, 224)),
                        (-2.0,  new SKColor(125, 196, 245)),
                        (0.0,   new SKColor(186, 230, 250)),
                        (6.0,   new SKColor(196, 238, 192)),
                        (14.0,  new SKColor(248, 228, 136)),
                        (22.0,  new SKColor(250, 174, 86)),
                        (30.0,  new SKColor(232, 92,  72)),
                        (38.0,  new SKColor(168, 32,  68))
                    });

                case CzechWeatherParameter.Temperature850hPa:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (-20.0, new SKColor(68,  58,  176)),
                        (-10.0, new SKColor(52,  124, 224)),
                        (0.0,   new SKColor(172, 228, 250)),
                        (6.0,   new SKColor(192, 238, 180)),
                        (14.0,  new SKColor(250, 194, 96)),
                        (22.0,  new SKColor(224, 78,  66))
                    });

                case CzechWeatherParameter.CloudCover:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,   new SKColor(254, 249, 195)),
                        (30.0,  new SKColor(224, 242, 254)),
                        (65.0,  new SKColor(186, 204, 222)),
                        (100.0, new SKColor(100, 116, 139))
                    });

                case CzechWeatherParameter.SunshineDuration:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,   new SKColor(148, 163, 184)),
                        (25.0,  new SKColor(214, 228, 240)),
                        (55.0,  new SKColor(254, 240, 138)),
                        (85.0,  new SKColor(250, 204, 21)),
                        (100.0, new SKColor(245, 158, 11))
                    });

                case CzechWeatherParameter.WindGusts10m:
                case CzechWeatherParameter.WindSpeed10m:
                    {
                        double vMs = windInMs ? value : value / 3.6;
                        return LerpStops(vMs, new (double, SKColor)[]
                        {
                            (0.0,  new SKColor(238, 248, 240)),
                            (6.0,  new SKColor(166, 228, 182)),
                            (12.0, new SKColor(250, 218, 112)),
                            (18.0, new SKColor(246, 148, 72)),
                            (25.0, new SKColor(226, 68,  68)),
                            (35.0, new SKColor(154, 42,  168))
                        });
                    }

                case CzechWeatherParameter.Cape:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,    new SKColor(244, 248, 252)),
                        (200.0,  new SKColor(196, 236, 202)),
                        (600.0,  new SKColor(252, 224, 112)),
                        (1200.0, new SKColor(248, 142, 66)),
                        (2500.0, new SKColor(216, 54,  68))
                    });

                case CzechWeatherParameter.FreezingLevelHeight:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0,    new SKColor(110, 168, 242)),
                        (800.0,  new SKColor(186, 228, 252)),
                        (1600.0, new SKColor(202, 240, 198)),
                        (2600.0, new SKColor(252, 222, 132)),
                        (4000.0, new SKColor(242, 138, 92))
                    });

                case CzechWeatherParameter.WinterRoadIndex:
                    return LerpStops(value, new (double, SKColor)[]
                    {
                        (0.0, new SKColor(220, 246, 228)),
                        (1.0, new SKColor(254, 240, 138)),
                        (2.0, new SKColor(251, 168, 72)),
                        (3.0, new SKColor(226, 68,  72)),
                        (4.0, new SKColor(162, 48,  178))
                    });

                case CzechWeatherParameter.SignificantWeather:
                    {
                        int code = (int)Math.Round(value);
                        if (code >= 95) return new SKColor(168, 52, 196);
                        if (code >= 71 && code <= 86) return new SKColor(138, 190, 246);
                        if (code >= 51 && code <= 67) return new SKColor(72, 164, 232);
                        if (code == 45 || code == 48) return new SKColor(216, 204, 168);
                        if (code >= 2) return new SKColor(196, 208, 220);
                        return new SKColor(252, 242, 184);
                    }

                default:
                    return new SKColor(186, 218, 244);
            }
        }

        public static SKColor SampleDeltaColor(double delta, double maxAbs = 10.0)
        {
            double clamped = Math.Max(-maxAbs, Math.Min(maxAbs, delta)) / Math.Max(0.1, maxAbs);
            return LerpStops(clamped, new (double, SKColor)[]
            {
                (-1.0, new SKColor(29,  78,  216)),
                (-0.4, new SKColor(125, 196, 248)),
                (0.0,  new SKColor(248, 250, 252)),
                (0.4,  new SKColor(252, 184, 132)),
                (1.0,  new SKColor(220, 38,  38))
            });
        }

        public static SKColor SampleAgreementColor(double pct)
        {
            return LerpStops(Math.Max(0.0, Math.Min(100.0, pct)), new (double, SKColor)[]
            {
                (0.0,   new SKColor(241, 245, 249)),
                (20.0,  new SKColor(219, 234, 254)),
                (40.0,  new SKColor(125, 211, 252)),
                (60.0,  new SKColor(253, 224, 71)),
                (80.0,  new SKColor(251, 146, 60)),
                (100.0, new SKColor(220, 38,  38))
            });
        }

        public static SKColor SampleEuropeTemp850(double tC)
        {
            return LerpStops(tC, new (double, SKColor)[]
            {
                (-24.0, new SKColor(76,  29,  149)),
                (-16.0, new SKColor(37,  99,  235)),
                (-8.0,  new SKColor(56,  189, 248)),
                (0.0,   new SKColor(204, 242, 252)),
                (4.0,   new SKColor(134, 239, 172)),
                (12.0,  new SKColor(250, 204, 21)),
                (20.0,  new SKColor(249, 115, 22)),
                (28.0,  new SKColor(220, 38,  38))
            });
        }

        public static SKColor SampleEuropeRh700(double rhPct)
        {
            double clamped = Math.Max(0.0, Math.Min(100.0, rhPct));
            return LerpStops(clamped, new (double, SKColor)[]
            {
                (0.0,   new SKColor(248, 242, 224)),
                (30.0,  new SKColor(242, 232, 202)),
                (55.0,  new SKColor(204, 238, 218)),
                (75.0,  new SKColor(104, 206, 168)),
                (90.0,  new SKColor(28,  156, 126)),
                (100.0, new SKColor(12,  102, 86))
            });
        }

        public static SKColor SampleEuropeTemp500(double tC)
        {
            return LerpStops(tC, new (double, SKColor)[]
            {
                (-46.0, new SKColor(88,  28,  135)),
                (-38.0, new SKColor(59,  130, 246)),
                (-30.0, new SKColor(56,  189, 248)),
                (-22.0, new SKColor(167, 243, 208)),
                (-14.0, new SKColor(253, 224, 71)),
                (-6.0,  new SKColor(249, 115, 22))
            });
        }

        public static SKColor LerpStops(double value, (double Pos, SKColor Color)[] stops)
        {
            if (stops == null || stops.Length == 0) return SKColors.Transparent;
            if (value <= stops[0].Pos) return stops[0].Color;
            if (value >= stops[stops.Length - 1].Pos) return stops[stops.Length - 1].Color;

            for (int i = 0; i < stops.Length - 1; i++)
            {
                if (value >= stops[i].Pos && value <= stops[i + 1].Pos)
                {
                    double span = stops[i + 1].Pos - stops[i].Pos;
                    double f = span > 1e-9 ? (value - stops[i].Pos) / span : 0.0;
                    var a = stops[i].Color;
                    var b = stops[i + 1].Color;
                    return new SKColor(
                        (byte)Math.Round(a.Red + (b.Red - a.Red) * f),
                        (byte)Math.Round(a.Green + (b.Green - a.Green) * f),
                        (byte)Math.Round(a.Blue + (b.Blue - a.Blue) * f),
                        (byte)Math.Round(a.Alpha + (b.Alpha - a.Alpha) * f));
                }
            }
            return stops[stops.Length - 1].Color;
        }

        public static string FormatCz(double value, string format = "0.0")
        {
            return value.ToString(format, CzCulture);
        }

        public static void DrawTextWithHalo(
            SKCanvas canvas,
            string text,
            float x,
            float y,
            SKFont font,
            SKColor fill,
            SKColor halo,
            float haloWidth = 3.0f,
            SKTextAlign align = SKTextAlign.Left)
        {
            if (string.IsNullOrEmpty(text)) return;
            using var haloPaint = new SKPaint
            {
                Color = halo,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = haloWidth,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true
            };
            using var fillPaint = new SKPaint
            {
                Color = fill,
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            };
            canvas.DrawText(text, x, y, align, font, haloPaint);
            canvas.DrawText(text, x, y, align, font, fillPaint);
        }

        public static void DrawWindBarb(
            SKCanvas canvas,
            float cx,
            float cy,
            double speedMs,
            double dirFromDeg,
            SKColor color,
            float staffLen = 17f)
        {
            if (double.IsNaN(speedMs) || double.IsNaN(dirFromDeg)) return;
            using var paint = new SKPaint
            {
                Color = color,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.35f,
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                IsAntialias = true
            };

            double knots = speedMs * 1.94384;
            if (knots < 2.5)
            {
                canvas.DrawCircle(cx, cy, 3.0f, paint);
                return;
            }

            double rad = (dirFromDeg - 90.0) * Math.PI / 180.0;
            float dx = (float)Math.Cos(rad);
            float dy = (float)Math.Sin(rad);
            // Perpendicular pointing left of wind vector (Northern Hemisphere standard)
            float px = -dy;
            float py = dx;

            float tipX = cx + dx * staffLen;
            float tipY = cy + dy * staffLen;
            canvas.DrawLine(cx, cy, tipX, tipY, paint);

            int rem = (int)Math.Round(knots / 5.0) * 5;
            float pos = staffLen;
            float barbLen = 6.5f;

            using var fillPaint = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };

            while (rem >= 50 && pos > 4f)
            {
                float bx1 = cx + dx * pos;
                float by1 = cy + dy * pos;
                float bx2 = cx + dx * (pos - 4.2f);
                float by2 = cy + dy * (pos - 4.2f);
                using var path = new SKPath();
                path.MoveTo(bx1, by1);
                path.LineTo(bx1 + px * barbLen, by1 + py * barbLen);
                path.LineTo(bx2, by2);
                path.Close();
                canvas.DrawPath(path, fillPaint);
                pos -= 5.2f;
                rem -= 50;
            }
            while (rem >= 10 && pos > 2.5f)
            {
                float bx = cx + dx * pos;
                float by = cy + dy * pos;
                canvas.DrawLine(bx, by, bx + px * barbLen + dx * 1.6f, by + py * barbLen + dy * 1.6f, paint);
                pos -= 3.2f;
                rem -= 10;
            }
            if (rem >= 5)
            {
                float pHalf = Math.Min(pos, staffLen - 3.0f);
                float bx = cx + dx * pHalf;
                float by = cy + dy * pHalf;
                canvas.DrawLine(bx, by, bx + px * (barbLen * 0.55f) + dx * 0.9f, by + py * (barbLen * 0.55f) + dy * 0.9f, paint);
            }
        }
    }
}
