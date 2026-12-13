using System;
using System.Globalization;

namespace MeteoBarbucha.Core.Models
{
    public readonly struct GeoPoint : IEquatable<GeoPoint>
    {
        public float Lon { get; }
        public float Lat { get; }

        public float X => Lon;
        public float Y => Lat;

        public GeoPoint(float lon, float lat)
        {
            Lon = lon;
            Lat = lat;
        }

        public bool Equals(GeoPoint other)
        {
            return Lon.Equals(other.Lon) && Lat.Equals(other.Lat);
        }

        public override bool Equals(object obj)
        {
            return obj is GeoPoint other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Lon, Lat);
        }

        public static bool operator ==(GeoPoint left, GeoPoint right) => left.Equals(right);
        public static bool operator !=(GeoPoint left, GeoPoint right) => !left.Equals(right);

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.####}, {1:0.####})", Lon, Lat);
        }
    }

    public readonly struct RgbaColor : IEquatable<RgbaColor>
    {
        public byte A { get; }
        public byte R { get; }
        public byte G { get; }
        public byte B { get; }

        public RgbaColor(byte a, byte r, byte g, byte b)
        {
            A = a;
            R = r;
            G = g;
            B = b;
        }

        public RgbaColor(byte r, byte g, byte b)
            : this(255, r, g, b)
        {
        }

        public static RgbaColor FromArgb(int a, int r, int g, int b)
        {
            return new RgbaColor(ClampByte(a), ClampByte(r), ClampByte(g), ClampByte(b));
        }

        public static RgbaColor FromArgb(int r, int g, int b)
        {
            return new RgbaColor(255, ClampByte(r), ClampByte(g), ClampByte(b));
        }

        private static byte ClampByte(int value)
        {
            if (value < 0) return 0;
            if (value > 255) return 255;
            return (byte)value;
        }

        public bool Equals(RgbaColor other)
        {
            return A == other.A && R == other.R && G == other.G && B == other.B;
        }

        public override bool Equals(object obj)
        {
            return obj is RgbaColor other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(A, R, G, B);
        }

        public static bool operator ==(RgbaColor left, RgbaColor right) => left.Equals(right);
        public static bool operator !=(RgbaColor left, RgbaColor right) => !left.Equals(right);

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", A, R, G, B);
        }
    }
}
