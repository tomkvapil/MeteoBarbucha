using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace MeteoSrazky
{
    public enum SeasonThemeKind
    {
        DefaultClassic = 0,
        Spring = 1,
        Summer = 2,
        Autumn = 3,
        Winter = 4
    }

    public class ThemePalette
    {
        public SeasonThemeKind Kind;
        public string SeasonDisplayName;
        public string BadgeText;
        public Color HeaderStart;
        public Color HeaderEnd;
        public Color HeaderBottomBorder;
        public Color TitleColor;
        public Color CopyrightColor;
        public Color SubtitleColor;
        public Color PrimaryAccent;
        public Color PrimaryAccentBorder;
        public Color SecondaryButtonBg;
        public Color SecondaryButtonBorder;
        public Color WorkspaceBack;
        public Color SidebarBack;
        public Color CardsPanelBack;
        public Color BadgeBack;
        public Color BadgeFore;
    }

    public static class SeasonalTheme
    {
        public static SeasonThemeKind DetectSeasonForDate(DateTime dt)
        {
            int m = dt.Month;
            if (m >= 3 && m <= 5) return SeasonThemeKind.Spring;
            if (m >= 6 && m <= 8) return SeasonThemeKind.Summer;
            if (m >= 9 && m <= 11) return SeasonThemeKind.Autumn;
            return SeasonThemeKind.Winter;
        }

        public static SeasonThemeKind ResolveActiveKind(bool autoSeasonal, int fixedThemeIndex, DateTime now)
        {
            if (autoSeasonal)
                return DetectSeasonForDate(now);

            switch (fixedThemeIndex)
            {
                case 1: return SeasonThemeKind.Spring;
                case 2: return SeasonThemeKind.Summer;
                case 3: return SeasonThemeKind.Autumn;
                case 4: return SeasonThemeKind.Winter;
                default: return SeasonThemeKind.DefaultClassic;
            }
        }

        public static ThemePalette GetPalette(SeasonThemeKind kind)
        {
            switch (kind)
            {
                case SeasonThemeKind.Spring:
                    return new ThemePalette
                    {
                        Kind = kind,
                        SeasonDisplayName = "Jaro",
                        BadgeText = "🌱 Jaro",
                        HeaderStart = Color.FromArgb(13, 56, 44),
                        HeaderEnd = Color.FromArgb(21, 98, 75),
                        HeaderBottomBorder = Color.FromArgb(52, 211, 153),
                        TitleColor = Color.White,
                        CopyrightColor = Color.FromArgb(134, 239, 172),
                        SubtitleColor = Color.FromArgb(209, 250, 229),
                        PrimaryAccent = Color.FromArgb(13, 148, 108),
                        PrimaryAccentBorder = Color.FromArgb(52, 211, 153),
                        SecondaryButtonBg = Color.FromArgb(19, 78, 62),
                        SecondaryButtonBorder = Color.FromArgb(52, 138, 112),
                        WorkspaceBack = Color.FromArgb(236, 246, 241),
                        SidebarBack = Color.FromArgb(250, 254, 252),
                        CardsPanelBack = Color.FromArgb(234, 245, 239),
                        BadgeBack = Color.FromArgb(6, 78, 59),
                        BadgeFore = Color.FromArgb(167, 243, 208)
                    };

                case SeasonThemeKind.Summer:
                    return new ThemePalette
                    {
                        Kind = kind,
                        SeasonDisplayName = "Léto",
                        BadgeText = "☀ Léto",
                        HeaderStart = Color.FromArgb(12, 56, 110),
                        HeaderEnd = Color.FromArgb(3, 105, 161),
                        HeaderBottomBorder = Color.FromArgb(251, 191, 36),
                        TitleColor = Color.White,
                        CopyrightColor = Color.FromArgb(253, 224, 71),
                        SubtitleColor = Color.FromArgb(224, 242, 254),
                        PrimaryAccent = Color.FromArgb(2, 132, 199),
                        PrimaryAccentBorder = Color.FromArgb(56, 189, 248),
                        SecondaryButtonBg = Color.FromArgb(14, 74, 130),
                        SecondaryButtonBorder = Color.FromArgb(56, 139, 198),
                        WorkspaceBack = Color.FromArgb(239, 247, 255),
                        SidebarBack = Color.FromArgb(252, 254, 255),
                        CardsPanelBack = Color.FromArgb(237, 246, 254),
                        BadgeBack = Color.FromArgb(180, 83, 9),
                        BadgeFore = Color.FromArgb(254, 243, 199)
                    };

                case SeasonThemeKind.Autumn:
                    return new ThemePalette
                    {
                        Kind = kind,
                        SeasonDisplayName = "Podzim",
                        BadgeText = "🍂 Podzim",
                        HeaderStart = Color.FromArgb(58, 28, 17),
                        HeaderEnd = Color.FromArgb(120, 48, 20),
                        HeaderBottomBorder = Color.FromArgb(245, 158, 11),
                        TitleColor = Color.White,
                        CopyrightColor = Color.FromArgb(253, 186, 116),
                        SubtitleColor = Color.FromArgb(254, 235, 218),
                        PrimaryAccent = Color.FromArgb(194, 65, 12),
                        PrimaryAccentBorder = Color.FromArgb(251, 146, 60),
                        SecondaryButtonBg = Color.FromArgb(78, 38, 24),
                        SecondaryButtonBorder = Color.FromArgb(146, 78, 48),
                        WorkspaceBack = Color.FromArgb(247, 242, 236),
                        SidebarBack = Color.FromArgb(254, 252, 249),
                        CardsPanelBack = Color.FromArgb(245, 239, 232),
                        BadgeBack = Color.FromArgb(124, 45, 18),
                        BadgeFore = Color.FromArgb(254, 215, 170)
                    };

                case SeasonThemeKind.Winter:
                    return new ThemePalette
                    {
                        Kind = kind,
                        SeasonDisplayName = "Zima",
                        BadgeText = "❄ Zima",
                        HeaderStart = Color.FromArgb(14, 29, 64),
                        HeaderEnd = Color.FromArgb(30, 64, 122),
                        HeaderBottomBorder = Color.FromArgb(125, 211, 252),
                        TitleColor = Color.White,
                        CopyrightColor = Color.FromArgb(147, 197, 253),
                        SubtitleColor = Color.FromArgb(219, 234, 254),
                        PrimaryAccent = Color.FromArgb(37, 99, 235),
                        PrimaryAccentBorder = Color.FromArgb(96, 165, 250),
                        SecondaryButtonBg = Color.FromArgb(26, 47, 88),
                        SecondaryButtonBorder = Color.FromArgb(72, 108, 168),
                        WorkspaceBack = Color.FromArgb(236, 244, 252),
                        SidebarBack = Color.FromArgb(250, 253, 255),
                        CardsPanelBack = Color.FromArgb(235, 243, 251),
                        BadgeBack = Color.FromArgb(30, 58, 138),
                        BadgeFore = Color.FromArgb(224, 242, 254)
                    };

                default:
                    return new ThemePalette
                    {
                        Kind = SeasonThemeKind.DefaultClassic,
                        SeasonDisplayName = "Výchozí",
                        BadgeText = "",
                        HeaderStart = Color.FromArgb(15, 23, 42),
                        HeaderEnd = Color.FromArgb(15, 23, 42),
                        HeaderBottomBorder = Color.FromArgb(30, 41, 59),
                        TitleColor = Color.White,
                        CopyrightColor = Color.FromArgb(96, 165, 250),
                        SubtitleColor = Color.FromArgb(148, 163, 184),
                        PrimaryAccent = Color.FromArgb(37, 99, 235),
                        PrimaryAccentBorder = Color.FromArgb(59, 130, 246),
                        SecondaryButtonBg = Color.FromArgb(30, 41, 59),
                        SecondaryButtonBorder = Color.FromArgb(71, 85, 105),
                        WorkspaceBack = Color.FromArgb(241, 245, 249),
                        SidebarBack = Color.White,
                        CardsPanelBack = Color.FromArgb(241, 245, 249),
                        BadgeBack = Color.FromArgb(30, 41, 59),
                        BadgeFore = Color.FromArgb(226, 232, 240)
                    };
            }
        }

        public static void PaintHeaderBanner(Graphics g, Rectangle rect, ThemePalette pal)
        {
            if (rect.Width <= 0 || rect.Height <= 0 || pal == null)
                return;

            using (var grad = new LinearGradientBrush(rect, pal.HeaderStart, pal.HeaderEnd, LinearGradientMode.Horizontal))
            {
                g.FillRectangle(grad, rect);
            }

            SmoothingMode oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Subtle seasonal vector accents in the header background (low alpha so text/buttons stay crisp)
            if (pal.Kind == SeasonThemeKind.Winter)
            {
                int[] xs = new int[] { 340, 430, 520, 640, 760, 890, 1040, 1180 };
                int[] ys = new int[] { 16, 48, 22, 52, 18, 46, 20, 50 };
                float[] rs = new float[] { 6f, 4.5f, 7.5f, 5f, 6.5f, 4.5f, 7f, 5f };
                using (var frostPen = new Pen(Color.FromArgb(34, 224, 242, 254), 1.3f))
                {
                    for (int i = 0; i < xs.Length; i++)
                    {
                        float cx = (xs[i] * rect.Width) / 1400f;
                        float cy = ys[i];
                        float r = rs[i];
                        g.DrawLine(frostPen, cx - r, cy, cx + r, cy);
                        g.DrawLine(frostPen, cx, cy - r, cx, cy + r);
                        float d = r * 0.7f;
                        g.DrawLine(frostPen, cx - d, cy - d, cx + d, cy + d);
                        g.DrawLine(frostPen, cx - d, cy + d, cx + d, cy - d);
                    }
                }
            }
            else if (pal.Kind == SeasonThemeKind.Summer)
            {
                float sx = rect.Width * 0.42f;
                float sy = -12f;
                using (var glow = new SolidBrush(Color.FromArgb(28, 253, 224, 71)))
                using (var rayPen = new Pen(Color.FromArgb(32, 254, 240, 138), 1.8f))
                {
                    g.FillEllipse(glow, sx - 52f, sy - 52f, 104f, 104f);
                    for (int a = 15; a <= 165; a += 25)
                    {
                        double rad = a * Math.PI / 180.0;
                        g.DrawLine(rayPen,
                            sx + (float)(Math.Cos(rad) * 32.0), sy + (float)(Math.Sin(rad) * 32.0),
                            sx + (float)(Math.Cos(rad) * 76.0), sy + (float)(Math.Sin(rad) * 76.0));
                    }
                }
            }
            else if (pal.Kind == SeasonThemeKind.Spring)
            {
                using (var leafBrush = new SolidBrush(Color.FromArgb(26, 167, 243, 208)))
                {
                    int[] lx = new int[] { 360, 490, 620, 780, 960 };
                    int[] ly = new int[] { 18, 44, 16, 46, 22 };
                    for (int i = 0; i < lx.Length; i++)
                    {
                        float cx = (lx[i] * rect.Width) / 1400f;
                        g.FillEllipse(leafBrush, cx, ly[i], 18f, 9f);
                        g.FillEllipse(leafBrush, cx + 8f, ly[i] - 5f, 9f, 16f);
                    }
                }
            }
            else if (pal.Kind == SeasonThemeKind.Autumn)
            {
                using (var amberBrush = new SolidBrush(Color.FromArgb(30, 253, 186, 116)))
                {
                    int[] ax = new int[] { 350, 470, 610, 770, 930, 1110 };
                    int[] ay = new int[] { 16, 44, 20, 46, 18, 42 };
                    for (int i = 0; i < ax.Length; i++)
                    {
                        float cx = (ax[i] * rect.Width) / 1400f;
                        PointF[] diamond = new PointF[]
                        {
                            new PointF(cx, ay[i] - 6f),
                            new PointF(cx + 10f, ay[i]),
                            new PointF(cx, ay[i] + 6f),
                            new PointF(cx - 7f, ay[i])
                        };
                        g.FillPolygon(amberBrush, diamond);
                    }
                }
            }

            g.SmoothingMode = oldSm;

            using (var borderPen = new Pen(pal.HeaderBottomBorder, 2f))
            {
                g.DrawLine(borderPen, 0, rect.Height - 1, rect.Width, rect.Height - 1);
            }
        }
    }
}
