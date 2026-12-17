using System;
using System.Globalization;
using SkiaSharp;

namespace MeteoBarbucha.Rendering
{
    /// <summary>
    /// User-configurable border color palette shared across Czech maps, Shift Overview,
    /// Radar Detail ČR, SIVS Alerts map, and ČHMÚ Satellite overlays.
    /// Defaults: bold black Czechia national outline (#0F172A), lighter slate Kraje (#475569),
    /// and a slightly lighter shade for neighboring states.
    /// </summary>
    public static class MapBorderTheme
    {
        public const string DefaultCzechOuterHex = "#0F172A";
        public const string DefaultCzechRegionHex = "#475569";

        private static readonly object Gate = new();
        private static SKColor _czechOuter = SKColor.Parse(DefaultCzechOuterHex);
        private static SKColor _czechRegion = SKColor.Parse(DefaultCzechRegionHex);

        public static SKColor CzechOuterColor
        {
            get { lock (Gate) return _czechOuter; }
        }

        public static SKColor CzechRegionColor
        {
            get { lock (Gate) return _czechRegion; }
        }

        /// <summary>
        /// Derives a clean neighboring-country border color a few shades lighter than the
        /// national Czechia outline (or darker if the user chose a very bright outline like white/yellow).
        /// </summary>
        public static SKColor GetNeighborBorderColor(byte alpha = 205)
        {
            SKColor baseCol = CzechOuterColor;
            double lum = 0.2126 * baseCol.Red + 0.7152 * baseCol.Green + 0.0722 * baseCol.Blue;
            if (lum < 160.0)
            {
                // Lighten dark outline (e.g. black #0F172A -> medium slate #526073)
                byte r = (byte)Math.Min(255, baseCol.Red + 68);
                byte g = (byte)Math.Min(255, baseCol.Green + 74);
                byte b = (byte)Math.Min(255, baseCol.Blue + 80);
                return new SKColor(r, g, b, alpha);
            }
            else
            {
                // Slightly soften bright outline (e.g. white -> light silver)
                byte r = (byte)(baseCol.Red * 0.78);
                byte g = (byte)(baseCol.Green * 0.78);
                byte b = (byte)(baseCol.Blue * 0.78);
                return new SKColor(r, g, b, alpha);
            }
        }

        public static void ApplyHexColors(string czechOuterHex, string czechRegionHex)
        {
            SKColor outer = ParseHexOrDefault(czechOuterHex, SKColor.Parse(DefaultCzechOuterHex));
            SKColor region = ParseHexOrDefault(czechRegionHex, SKColor.Parse(DefaultCzechRegionHex));
            lock (Gate)
            {
                _czechOuter = outer;
                _czechRegion = region;
            }
        }

        public static string NormalizeHexOrDefault(string hex, string fallbackHex)
        {
            SKColor fallback = SKColor.Parse(fallbackHex);
            SKColor parsed = ParseHexOrDefault(hex, fallback);
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", parsed.Red, parsed.Green, parsed.Blue);
        }

        public static SKColor ParseHexOrDefault(string hex, SKColor fallback)
        {
            if (string.IsNullOrWhiteSpace(hex))
                return fallback;

            string s = hex.Trim();
            if (!s.StartsWith("#", StringComparison.Ordinal))
                s = "#" + s;

            if (s.Length == 7 && SKColor.TryParse(s, out SKColor col))
                return new SKColor(col.Red, col.Green, col.Blue, 255);

            return fallback;
        }
    }
}
