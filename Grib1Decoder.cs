using System;
using System.Collections.Generic;
using System.IO;

namespace MeteoSrazky
{
    public class Grib1RecordKey
    {
        public int ParamId;
        public int LevelType;
        public int LevelValue;

        public Grib1RecordKey(int paramId, int levelType, int levelValue)
        {
            ParamId = paramId;
            LevelType = levelType;
            LevelValue = levelValue;
        }
    }

    public class Grib1GridDef
    {
        public int Ni;
        public int Nj;
        public double La1Deg;
        public double Lo1Deg;
        public double DiDeg;
        public double DjDeg;
        public double SouthPoleLatDeg;
        public double SouthPoleLonDeg;
        public bool IsRotatedLatLon;
    }

    /// <summary>
    /// Pure C# (.NET 4.x) streaming GRIB1 decoder for simple grid-point packing (BDS flag 0x08/0x00)
    /// and rotated lat/lon grids (IMGW-PIB COSMO 2k8). Skips unwanted 3D hybrid levels without unpacking.
    /// </summary>
    public static class Grib1Decoder
    {
        public static Dictionary<int, float[]> DecodeMatchingRecords(
            Stream stream,
            IList<Grib1RecordKey> wantedKeys,
            out Grib1GridDef gridOut,
            out DateTime refTimeUtcOut)
        {
            gridOut = null;
            refTimeUtcOut = DateTime.MinValue;
            var results = new Dictionary<int, float[]>();
            if (stream == null || wantedKeys == null || wantedKeys.Count == 0)
                return results;

            var br = new BinaryReader(stream);
            long streamLen = stream.CanSeek ? stream.Length : long.MaxValue;

            while (stream.Position + 8 <= streamLen)
            {
                int b0 = stream.ReadByte();
                if (b0 < 0) break;
                if (b0 != 0x47) continue; // 'G'

                int b1 = stream.ReadByte();
                int b2 = stream.ReadByte();
                int b3 = stream.ReadByte();
                if (b1 != 0x52 || b2 != 0x49 || b3 != 0x42) // 'R','I','B'
                {
                    if (stream.CanSeek)
                        stream.Seek(-3, SeekOrigin.Current);
                    continue;
                }

                byte[] lenAndEd = br.ReadBytes(4);
                if (lenAndEd.Length < 4) break;
                int ed = lenAndEd[3];
                if (ed != 1)
                    continue;

                int totalLen = (lenAndEd[0] << 16) | (lenAndEd[1] << 8) | lenAndEd[2];
                if (totalLen < 32)
                    continue;

                long msgEnd = (stream.Position - 8) + totalLen;

                // Section 1: Product Definition Section (PDS)
                byte[] pdsHdr = br.ReadBytes(3);
                if (pdsHdr.Length < 3) break;
                int pdsLen = (pdsHdr[0] << 16) | (pdsHdr[1] << 8) | pdsHdr[2];
                if (pdsLen < 28)
                {
                    SeekTo(stream, msgEnd);
                    continue;
                }

                byte[] pdsBody = br.ReadBytes(pdsLen - 3);
                if (pdsBody.Length < pdsLen - 3) break;

                // Offsets in pdsBody are (section_offset - 3)
                byte flags = pdsBody[7 - 3];
                bool hasGds = (flags & 0x80) != 0;
                bool hasBms = (flags & 0x40) != 0;
                int param = pdsBody[8 - 3];
                int lvlType = pdsBody[9 - 3];
                int lvlVal = (pdsBody[10 - 3] << 8) | pdsBody[11 - 3];

                if (refTimeUtcOut == DateTime.MinValue)
                {
                    int yy = pdsBody[12 - 3];
                    int mm = pdsBody[13 - 3];
                    int dd = pdsBody[14 - 3];
                    int hh = pdsBody[15 - 3];
                    int min = pdsBody[16 - 3];
                    int cent = pdsBody[24 - 3];
                    int year = (cent > 0 ? (cent - 1) * 100 : 2000) + yy;
                    if (mm >= 1 && mm <= 12 && dd >= 1 && dd <= 31 && hh >= 0 && hh <= 23)
                    {
                        refTimeUtcOut = new DateTime(year, mm, dd, hh, min, 0, DateTimeKind.Utc);
                    }
                }

                int matchIdx = -1;
                for (int k = 0; k < wantedKeys.Count; k++)
                {
                    if (wantedKeys[k].ParamId == param &&
                        wantedKeys[k].LevelType == lvlType &&
                        (wantedKeys[k].LevelValue < 0 || wantedKeys[k].LevelValue == lvlVal))
                    {
                        matchIdx = k;
                        break;
                    }
                }

                if (matchIdx < 0 || results.ContainsKey(matchIdx))
                {
                    SeekTo(stream, msgEnd);
                    continue;
                }

                int decScaleD = ReadSigned15(pdsBody[26 - 3], pdsBody[27 - 3]);

                // Section 2: Grid Description Section (GDS)
                Grib1GridDef localGrid = gridOut;
                if (hasGds)
                {
                    byte[] gdsHdr = br.ReadBytes(3);
                    if (gdsHdr.Length < 3) break;
                    int gdsLen = (gdsHdr[0] << 16) | (gdsHdr[1] << 8) | gdsHdr[2];
                    byte[] gdsBody = br.ReadBytes(Math.Max(0, gdsLen - 3));
                    if (localGrid == null && gdsBody.Length >= 35)
                    {
                        // gdsBody[0] is 1-based octet 4 (NV), so octet N is at gdsBody[N - 4]
                        int dataRepType = gdsBody[6 - 4];
                        int ni = (gdsBody[7 - 4] << 8) | gdsBody[8 - 4];
                        int nj = (gdsBody[9 - 4] << 8) | gdsBody[10 - 4];
                        double la1 = ReadSigned23(gdsBody[11 - 4], gdsBody[12 - 4], gdsBody[13 - 4]) / 1000.0;
                        double lo1 = ReadSigned23(gdsBody[14 - 4], gdsBody[15 - 4], gdsBody[16 - 4]) / 1000.0;
                        double la2 = ReadSigned23(gdsBody[18 - 4], gdsBody[19 - 4], gdsBody[20 - 4]) / 1000.0;
                        double lo2 = ReadSigned23(gdsBody[21 - 4], gdsBody[22 - 4], gdsBody[23 - 4]) / 1000.0;
                        double di = ((gdsBody[24 - 4] << 8) | gdsBody[25 - 4]) / 1000.0;
                        double dj = ((gdsBody[26 - 4] << 8) | gdsBody[27 - 4]) / 1000.0;
                        if (di <= 0.0 && ni > 1)
                            di = Math.Abs(lo2 - lo1) / (ni - 1);
                        if (dj <= 0.0 && nj > 1)
                            dj = Math.Abs(la2 - la1) / (nj - 1);

                        double spLat = 0.0;
                        double spLon = 0.0;
                        bool isRot = (dataRepType == 10 && gdsBody.Length >= 35);
                        if (isRot)
                        {
                            spLat = ReadSigned23(gdsBody[33 - 4], gdsBody[34 - 4], gdsBody[35 - 4]) / 1000.0;
                            spLon = ReadSigned23(gdsBody[36 - 4], gdsBody[37 - 4], gdsBody[38 - 4]) / 1000.0;
                        }
                        localGrid = new Grib1GridDef
                        {
                            Ni = ni,
                            Nj = nj,
                            La1Deg = la1,
                            Lo1Deg = lo1,
                            DiDeg = di,
                            DjDeg = dj,
                            SouthPoleLatDeg = spLat,
                            SouthPoleLonDeg = spLon,
                            IsRotatedLatLon = isRot
                        };
                        gridOut = localGrid;
                    }
                }

                // Section 3: Bitmap Section (BMS), if present
                byte[] bitmap = null;
                if (hasBms)
                {
                    byte[] bmsHdr = br.ReadBytes(3);
                    if (bmsHdr.Length < 3) break;
                    int bmsLen = (bmsHdr[0] << 16) | (bmsHdr[1] << 8) | bmsHdr[2];
                    byte[] bmsBody = br.ReadBytes(Math.Max(0, bmsLen - 3));
                    if (bmsBody.Length >= 3)
                    {
                        int numFlag = (bmsBody[4 - 3] << 8) | bmsBody[5 - 3];
                        if (numFlag == 0 && bmsBody.Length > 3)
                        {
                            bitmap = bmsBody; // bit data starts at index 3 (octet 7)
                        }
                    }
                }

                // Section 4: Binary Data Section (BDS)
                byte[] bdsHdr = br.ReadBytes(3);
                if (bdsHdr.Length < 3) break;
                int bdsLen = (bdsHdr[0] << 16) | (bdsHdr[1] << 8) | bdsHdr[2];
                if (bdsLen >= 11 && localGrid != null)
                {
                    byte[] bdsBody = br.ReadBytes(bdsLen - 3);
                    if (bdsBody.Length >= 8)
                    {
                        byte bdsFlags = bdsBody[3 - 3];
                        // Support simple grid-point packing (bit 6 = 0 => simple, bit 7 = 0 => grid point)
                        if ((bdsFlags & 0xC0) == 0)
                        {
                            int binScaleE = ReadSigned15(bdsBody[4 - 3], bdsBody[5 - 3]);
                            double refR = ReadIbmFloat32(bdsBody[6 - 3], bdsBody[7 - 3], bdsBody[8 - 3], bdsBody[9 - 3]);
                            int bitsPerVal = bdsBody[10 - 3];

                            int nPts = localGrid.Ni * localGrid.Nj;
                            float[] vals = UnpackSimple(bdsBody, 8, nPts, bitsPerVal, refR, binScaleE, decScaleD, bitmap);
                            if (vals != null)
                                results[matchIdx] = vals;
                        }
                    }
                }

                SeekTo(stream, msgEnd);
                if (results.Count == wantedKeys.Count)
                    break;
            }

            return results;
        }

        private static void SeekTo(Stream s, long pos)
        {
            if (s.CanSeek)
            {
                if (pos > s.Length) pos = s.Length;
                s.Position = pos;
            }
        }

        private static int ReadSigned15(byte hi, byte lo)
        {
            int raw = ((hi & 0x7F) << 8) | lo;
            return (hi & 0x80) != 0 ? -raw : raw;
        }

        private static int ReadSigned23(byte b0, byte b1, byte b2)
        {
            int raw = ((b0 & 0x7F) << 16) | (b1 << 8) | b2;
            return (b0 & 0x80) != 0 ? -raw : raw;
        }

        private static double ReadIbmFloat32(byte b0, byte b1, byte b2, byte b3)
        {
            if (b0 == 0 && b1 == 0 && b2 == 0 && b3 == 0)
                return 0.0;
            int sign = (b0 & 0x80) != 0 ? -1 : 1;
            int exp = b0 & 0x7F;
            uint mant = ((uint)b1 << 16) | ((uint)b2 << 8) | b3;
            return sign * (mant / 16777216.0) * Math.Pow(16.0, exp - 64);
        }

        private static float[] UnpackSimple(
            byte[] buf,
            int dataOffset,
            int totalGridPts,
            int bitsPerVal,
            double refR,
            int binScaleE,
            int decScaleD,
            byte[] bitmapBody)
        {
            double invDec = Math.Pow(10.0, -decScaleD);
            double scale2E = Math.Pow(2.0, binScaleE);
            var arr = new float[totalGridPts];

            if (bitsPerVal == 0)
            {
                float constant = (float)(refR * invDec);
                for (int i = 0; i < totalGridPts; i++)
                {
                    arr[i] = (bitmapBody == null || IsBitmapBitSet(bitmapBody, i)) ? constant : float.NaN;
                }
                return arr;
            }

            int bitPos = dataOffset * 8;
            int maxBits = buf.Length * 8;

            for (int i = 0; i < totalGridPts; i++)
            {
                if (bitmapBody != null && !IsBitmapBitSet(bitmapBody, i))
                {
                    arr[i] = float.NaN;
                    continue;
                }

                if (bitPos + bitsPerVal > maxBits)
                {
                    arr[i] = float.NaN;
                    continue;
                }

                uint packed = ReadBits(buf, bitPos, bitsPerVal);
                bitPos += bitsPerVal;
                arr[i] = (float)((refR + packed * scale2E) * invDec);
            }

            return arr;
        }

        private static bool IsBitmapBitSet(byte[] bitmapBody, int idx)
        {
            int byteIdx = 3 + (idx >> 3);
            if (byteIdx >= bitmapBody.Length) return false;
            int mask = 1 << (7 - (idx & 7));
            return (bitmapBody[byteIdx] & mask) != 0;
        }

        private static uint ReadBits(byte[] buf, int bitOffset, int bitCount)
        {
            uint val = 0;
            int byteIdx = bitOffset >> 3;
            int bitInByte = bitOffset & 7;
            int rem = bitCount;

            while (rem > 0)
            {
                int avail = 8 - bitInByte;
                int take = rem < avail ? rem : avail;
                int shift = avail - take;
                uint chunk = (uint)((buf[byteIdx] >> shift) & ((1 << take) - 1));
                val = (val << take) | chunk;
                rem -= take;
                byteIdx++;
                bitInByte = 0;
            }
            return val;
        }

        /// <summary>
        /// Samples a decoded GRIB1 grid at geographical (latDeg, lonDeg) using bilinear interpolation
        /// in rotated lat/lon coordinates (WMO GRIB1 convention).
        /// </summary>
        public static double? SampleBilinear(float[] field, Grib1GridDef grid, double latDeg, double lonDeg)
        {
            if (field == null || grid == null || grid.Ni <= 1 || grid.Nj <= 1)
                return null;

            double rLat, rLon;
            if (grid.IsRotatedLatLon)
                GeoToRotated(latDeg, lonDeg, grid.SouthPoleLatDeg, grid.SouthPoleLonDeg, out rLat, out rLon);
            else
            {
                rLat = latDeg;
                rLon = lonDeg;
            }

            double fi = (rLon - grid.Lo1Deg) / grid.DiDeg;
            double fj = (rLat - grid.La1Deg) / grid.DjDeg;
            if (fi < 0 || fj < 0 || fi >= grid.Ni - 1 || fj >= grid.Nj - 1)
                return null;

            int i0 = (int)Math.Floor(fi);
            int j0 = (int)Math.Floor(fj);
            double tx = fi - i0;
            double ty = fj - j0;

            float v00 = field[j0 * grid.Ni + i0];
            float v10 = field[j0 * grid.Ni + (i0 + 1)];
            float v01 = field[(j0 + 1) * grid.Ni + i0];
            float v11 = field[(j0 + 1) * grid.Ni + (i0 + 1)];

            if (float.IsNaN(v00) || float.IsNaN(v10) || float.IsNaN(v01) || float.IsNaN(v11))
            {
                int ni = Math.Max(0, Math.Min(grid.Ni - 1, (int)Math.Round(fi)));
                int nj = Math.Max(0, Math.Min(grid.Nj - 1, (int)Math.Round(fj)));
                float vn = field[nj * grid.Ni + ni];
                return float.IsNaN(vn) ? (double?)null : vn;
            }

            double top = v00 * (1.0 - tx) + v10 * tx;
            double bot = v01 * (1.0 - tx) + v11 * tx;
            return top * (1.0 - ty) + bot * ty;
        }

        private static void GeoToRotated(double latDeg, double lonDeg, double spLatDeg, double spLonDeg, out double rotLatDeg, out double rotLonDeg)
        {
            const double d2r = Math.PI / 180.0;
            double theta = (90.0 + spLatDeg) * d2r;
            double phi = spLonDeg * d2r;
            double lat = latDeg * d2r;
            double lon = lonDeg * d2r;

            double x = Math.Cos(lon) * Math.Cos(lat);
            double y = Math.Sin(lon) * Math.Cos(lat);
            double z = Math.Sin(lat);

            double xRot = Math.Cos(theta) * Math.Cos(phi) * x + Math.Cos(theta) * Math.Sin(phi) * y + Math.Sin(theta) * z;
            double yRot = -Math.Sin(phi) * x + Math.Cos(phi) * y;
            double zRot = -Math.Sin(theta) * Math.Cos(phi) * x - Math.Sin(theta) * Math.Sin(phi) * y + Math.Cos(theta) * z;

            rotLatDeg = Math.Asin(Math.Max(-1.0, Math.Min(1.0, zRot))) / d2r;
            rotLonDeg = Math.Atan2(yRot, xRot) / d2r;
        }
    }
}
