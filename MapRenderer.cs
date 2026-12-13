using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace MeteoSrazky
{
    public static class MapRenderer
    {
        private const double MinLon = 12.00;
        private const double MaxLon = 18.95;
        private const double MinLat = 48.50;
        private const double MaxLat = 51.12;

        public static string SaveModelMapSnapshot(
            string outputFolder,
            string modelKey,
            string modelDisplayName,
            ForecastResult result,
            Dictionary<string, double?> valuesByRegion)
        {
            Directory.CreateDirectory(outputFolder);
            string safeName = SanitizeFileName(modelKey) + ".png";
            string filePath = Path.Combine(outputFolder, safeName);

            using (var bmp = RenderMapBitmap(modelKey, modelDisplayName, result, valuesByRegion))
            {
                bmp.Save(filePath, ImageFormat.Png);
            }

            return filePath;
        }

        public static Bitmap RenderMapBitmap(
            string modelDisplayName,
            ForecastResult result,
            Dictionary<string, double?> valuesByRegion)
        {
            return RenderMapBitmap(null, modelDisplayName, result, valuesByRegion);
        }

        public const int MapWidth = 1200;
        public const int MapHeight = 760;

        private static readonly object _cacheLock = new object();
        private static int _cachedGridCount = -1;
        private static int _cachedGridHash = 0;
        private static byte[] _cachedMask;
        private static int[] _cachedIdx;
        private static float[] _cachedWeights;
        private static int _cacheStartX, _cacheEndX, _cacheStartY, _cacheEndY;

        private static int ComputeGridHash(List<GeoGridPoint> gridPoints)
        {
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < gridPoints.Count; i++)
                {
                    hash = hash * 31 + (int)Math.Round(gridPoints[i].Latitude * 1000);
                    hash = hash * 31 + (int)Math.Round(gridPoints[i].Longitude * 1000);
                }
                return hash;
            }
        }

        private static void EnsureGridCache(List<GeoGridPoint> gridPoints, Rectangle projRect, GraphicsPath krajePath)
        {
            lock (_cacheLock)
            {
                int gridHash = ComputeGridHash(gridPoints);
                if (_cachedGridCount == gridPoints.Count && _cachedGridHash == gridHash && _cachedMask != null)
                    return;

                int w = MapWidth;
                int h = MapHeight;
                int nPix = w * h;
                byte[] mask = new byte[nPix];
                int[] indices = new int[nPix * 4];
                float[] weights = new float[nPix * 4];

                RectangleF bounds = krajePath.GetBounds();
                _cacheStartX = Math.Max(0, (int)Math.Floor(bounds.Left));
                _cacheEndX = Math.Min(w - 1, (int)Math.Ceiling(bounds.Right));
                _cacheStartY = Math.Max(0, (int)Math.Floor(bounds.Top));
                _cacheEndY = Math.Min(h - 1, (int)Math.Ceiling(bounds.Bottom));

                PointF[] gridScreen = new PointF[gridPoints.Count];
                for (int i = 0; i < gridPoints.Count; i++)
                    gridScreen[i] = Project(gridPoints[i].Latitude, gridPoints[i].Longitude, projRect);

                using (var maskBmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var mg = Graphics.FromImage(maskBmp))
                {
                    mg.Clear(Color.Black);
                    mg.FillPath(Brushes.White, krajePath);
                    mg.Flush();

                    BitmapData maskData = maskBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    byte[] rawMask = new byte[Math.Abs(maskData.Stride) * h];
                    Marshal.Copy(maskData.Scan0, rawMask, 0, rawMask.Length);
                    int stride = maskData.Stride;

                    for (int y = _cacheStartY; y <= _cacheEndY; y++)
                    {
                        int rowOff = y * stride;
                        int pixRow = y * w;
                        for (int x = _cacheStartX; x <= _cacheEndX; x++)
                        {
                            if (rawMask[rowOff + x * 4] <= 128) continue;
                            int pIdx = pixRow + x;
                            mask[pIdx] = 1;

                            double d0 = double.MaxValue, d1 = double.MaxValue, d2 = double.MaxValue, d3 = double.MaxValue;
                            int i0 = 0, i1 = 0, i2 = 0, i3 = 0;
                            double px = x + 0.5, py = y + 0.5;

                            for (int g = 0; g < gridScreen.Length; g++)
                            {
                                double dx = px - gridScreen[g].X;
                                double dy = py - gridScreen[g].Y;
                                double dist2 = dx * dx + dy * dy;
                                if (dist2 < d0)
                                {
                                    d3 = d2; i3 = i2;
                                    d2 = d1; i2 = i1;
                                    d1 = d0; i1 = i0;
                                    d0 = dist2; i0 = g;
                                }
                                else if (dist2 < d1)
                                {
                                    d3 = d2; i3 = i2;
                                    d2 = d1; i2 = i1;
                                    d1 = dist2; i1 = g;
                                }
                                else if (dist2 < d2)
                                {
                                    d3 = d2; i3 = i2;
                                    d2 = dist2; i2 = g;
                                }
                                else if (dist2 < d3)
                                {
                                    d3 = dist2; i3 = g;
                                }
                            }

                            int base4 = pIdx * 4;
                            indices[base4] = i0;
                            indices[base4 + 1] = i1;
                            indices[base4 + 2] = i2;
                            indices[base4 + 3] = i3;

                            if (d0 < 0.5)
                            {
                                weights[base4] = 1f;
                            }
                            else
                            {
                                double w0 = 1.0 / d0;
                                double w1 = 1.0 / d1;
                                double w2 = 1.0 / d2;
                                double w3 = 1.0 / d3;
                                double wSum = w0 + w1 + w2 + w3;
                                weights[base4] = (float)(w0 / wSum);
                                weights[base4 + 1] = (float)(w1 / wSum);
                                weights[base4 + 2] = (float)(w2 / wSum);
                                weights[base4 + 3] = (float)(w3 / wSum);
                            }
                        }
                    }

                    maskBmp.UnlockBits(maskData);
                }

                _cachedMask = mask;
                _cachedIdx = indices;
                _cachedWeights = weights;
                _cachedGridCount = gridPoints.Count;
                _cachedGridHash = gridHash;
            }
        }

        public static bool TryImagePixelToLatLon(PointF imgPt, out double lat, out double lon)
        {
            Rectangle mapRect = new Rectangle(30, 96, MapWidth - 60, MapHeight - 185);
            Rectangle projRect = FitProjectionRect(mapRect, 24);
            if (!projRect.Contains((int)imgPt.X, (int)imgPt.Y))
            {
                lat = 0;
                lon = 0;
                return false;
            }
            lon = MinLon + ((imgPt.X - projRect.Left) / projRect.Width) * (MaxLon - MinLon);
            lat = MaxLat - ((imgPt.Y - projRect.Top) / projRect.Height) * (MaxLat - MinLat);
            return true;
        }

        public static Color GetIdealTextColor(Color bg)
        {
            double lum = 0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B;
            return lum < 140.0 ? Color.White : Color.FromArgb(15, 23, 42);
        }

        public static Color GetAgreementColor(double pct)
        {
            if (pct <= 0.1) return Color.FromArgb(241, 245, 249);
            if (pct < 20.0) return Color.FromArgb(219, 234, 254);
            if (pct < 40.0) return Color.FromArgb(125, 211, 252);
            if (pct < 60.0) return Color.FromArgb(253, 224, 71);
            if (pct < 80.0) return Color.FromArgb(251, 146, 60);
            if (pct < 95.0) return Color.FromArgb(239, 68, 68);
            return Color.FromArgb(153, 27, 27);
        }

        public static Bitmap RenderMapBitmap(
            string modelKey,
            string modelDisplayName,
            ForecastResult result,
            Dictionary<string, double?> valuesByRegion)
        {
            int width = MapWidth;
            int height = MapHeight;
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            var paramInfo = CzechData.GetParameterInfo(result.Parameter);
            bool isAgreementMap = (modelKey == EnsembleStats.KeyAgreement);
            bool isDeltaMode = (result.ActiveComparisonMode != ComparisonMode.StandardValues) &&
                               !isAgreementMap &&
                               modelKey != EnsembleStats.KeySpread;
            bool isRegionalOnlyModel = !string.IsNullOrEmpty(modelKey) && modelKey.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase);

            string unit = isAgreementMap ? "%" : (string.IsNullOrEmpty(result.Unit) ? paramInfo.Unit : result.Unit);
            string paramTitle = paramInfo.MapTitle;
            if (result.ActiveComparisonMode == ComparisonMode.DiffFromReferenceModel)
            {
                string refName = result.ReferenceModelId ?? "";
                foreach (var m in result.Models)
                    if (m.Id == result.ReferenceModelId) { refName = m.DisplayName; break; }
                paramTitle = "Δ Odchylka (" + paramInfo.FilePrefix.ToUpperInvariant() + ") vs. " + refName;
            }
            else if (result.ActiveComparisonMode == ComparisonMode.RunToRunTrend)
            {
                paramTitle = "Δ Změna oproti min. běhu — " + paramInfo.MapTitle;
            }
            else if (result.RollingWindowHours > 0 && result.SelectedTimeStepIndex < 0)
            {
                paramTitle = paramTitle + " (Max " + result.RollingWindowHours + "h okno)";
            }

            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(245, 248, 252));

                // Top header bar (gray for calculated summary quantities, dark navy for weather models)
                bool isSummary = EnsembleStats.IsSummaryMapKey(modelKey);
                Color headerCol = isSummary ? Color.FromArgb(71, 85, 105) : Color.FromArgb(15, 23, 42);
                using (var headerBrush = new SolidBrush(headerCol))
                {
                    g.FillRectangle(headerBrush, 0, 0, width, 78);
                }

                using (var titleFont = new Font("Segoe UI", 17.5f, FontStyle.Bold))
                using (var subFont = new Font("Segoe UI", 10f, FontStyle.Regular))
                using (var badgeFont = new Font("Segoe UI", 9.5f, FontStyle.Bold))
                using (var whiteBrush = new SolidBrush(Color.White))
                using (var mutedBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
                {
                    g.DrawString(paramTitle + " — " + modelDisplayName, titleFont, whiteBrush, 24, 13);

                    string dateSpan;
                    if (result.SelectedTimeStepIndex >= 0 && result.TimeSteps != null && result.SelectedTimeStepIndex < result.TimeSteps.Count)
                    {
                        dateSpan = "Krok: " + result.TimeSteps[result.SelectedTimeStepIndex].Replace("T", " ");
                    }
                    else
                    {
                        dateSpan = !string.IsNullOrEmpty(result.PeriodDescription)
                            ? result.PeriodDescription
                            : result.ForecastDays + " dny";
                    }

                    string runInfo = "";
                    if (!string.IsNullOrEmpty(modelKey) && result.ModelRunTimes != null)
                    {
                        string rt;
                        if (result.ModelRunTimes.TryGetValue(modelKey, out rt) && !string.IsNullOrEmpty(rt))
                        {
                            runInfo = "   |   Běh: " + rt;
                            string prevRt;
                            if (result.ActiveComparisonMode == ComparisonMode.RunToRunTrend &&
                                result.PreviousModelRunLabels != null &&
                                result.PreviousModelRunLabels.TryGetValue(modelKey, out prevRt) &&
                                !string.IsNullOrEmpty(prevRt))
                            {
                                runInfo += " vs. " + prevRt;
                            }
                        }
                        else if (EnsembleStats.IsSummaryMapKey(modelKey))
                        {
                            foreach (var m in result.Models)
                            {
                                if (result.ModelRunTimes.TryGetValue(m.Id, out rt) && !string.IsNullOrEmpty(rt))
                                {
                                    runInfo = "   |   Běh modelů: " + rt;
                                    break;
                                }
                            }
                        }
                    }

                    string notePart = "";
                    if (!string.IsNullOrEmpty(modelKey) && result.ModelNotes != null && result.ModelNotes.ContainsKey(modelKey))
                    {
                        notePart = "   |   Pozn.: " + result.ModelNotes[modelKey];
                    }

                    string chmiNote = "";
                    if (!isDeltaMode && result.ShowChmiStations && result.ChmiStations != null && result.ChmiStations.Count > 0)
                    {
                        DateTime maxObsDt = DateTime.MinValue;
                        foreach (var st in result.ChmiStations)
                            if (st.ObservedAtLocal > maxObsDt) maxObsDt = st.ObservedAtLocal;
                        if (maxObsDt != DateTime.MinValue)
                            chmiNote += "   |   ● ČHMÚ: " + maxObsDt.ToString("HH:mm", CultureInfo.InvariantCulture);
                    }

                    string upperNote = (!isAgreementMap && !isDeltaMode && CzechData.IsUpperAirAnalysis(result.Parameter))
                        ? "   |   Izohypsy: geopotenciál (gpdm) + vítr (praporky)"
                        : "";
                    string subtitle = "Období: " + dateSpan + runInfo + chmiNote + upperNote + notePart + "   |   Vygenerováno: " + result.FetchedAt.ToString("dd.MM.yyyy HH:mm");
                    g.DrawString(subtitle, subFont, mutedBrush, 26, 48);

                    // Right-aligned warning pills in header (Offline fallback or Stale run > 12h)
                    string warnBanner = null;
                    if (result.IsOfflineFallback)
                    {
                        warnBanner = "⚠ OFFLINE ZÁLOHA (" + result.OfflineCachedAt.ToString("dd.MM. HH:mm") + ")";
                    }
                    else if (!string.IsNullOrEmpty(modelKey) && EnsembleStats.IsModelRunStale(result, modelKey))
                    {
                        double? age = EnsembleStats.GetModelRunAgeHours(result, modelKey);
                        warnBanner = "⚠ STARŠÍ BĚH (" + Math.Round(age ?? 13.0, 0).ToString(CultureInfo.InvariantCulture) + " h)";
                    }

                    if (!string.IsNullOrEmpty(warnBanner))
                    {
                        SizeF bsz = g.MeasureString(warnBanner, badgeFont);
                        RectangleF bRect = new RectangleF(width - bsz.Width - 36, 15, bsz.Width + 16, bsz.Height + 6);
                        using (var bBg = new SolidBrush(Color.FromArgb(217, 119, 6)))
                        {
                            g.FillRectangle(bBg, bRect);
                            g.DrawString(warnBanner, badgeFont, whiteBrush, bRect.X + 8, bRect.Y + 3);
                        }
                    }
                }

                // Map area rectangle
                Rectangle mapRect = new Rectangle(30, 96, width - 60, height - 185);
                using (var cardBrush = new SolidBrush(Color.White))
                using (var borderPen = new Pen(Color.FromArgb(203, 213, 225), 1.5f))
                {
                    g.FillRectangle(cardBrush, mapRect);
                    g.DrawRectangle(borderPen, mapRect);
                }

                Rectangle projRect = FitProjectionRect(mapRect, 24);

                using (var krajePath = BuildPathFromRings(CzechGeoData.KrajePolygons, projRect))
                using (var orpPath = BuildPathFromRings(CzechGeoData.OrpPolygons, projRect))
                {
                    double sumAll = 0;
                    int countAll = 0;
                    double minVal = double.MaxValue;
                    double maxVal = double.MinValue;

                    foreach (var r in CzechData.Regions)
                    {
                        double? val;
                        valuesByRegion.TryGetValue(r.Code, out val);
                        if (val.HasValue)
                        {
                            sumAll += val.Value;
                            countAll++;
                            if (val.Value < minVal) minVal = val.Value;
                            if (val.Value > maxVal) maxVal = val.Value;
                        }
                    }

                    bool canUseGridCache = !isRegionalOnlyModel &&
                                           !string.IsNullOrEmpty(modelKey) &&
                                           result.GridPoints != null &&
                                           result.GridPoints.Count > 20;
                    double?[] gridVals = canUseGridCache ? new double?[result.GridPoints.Count] : null;
                    int validGridCount = 0;

                    if (canUseGridCache)
                    {
                        var tempList = new List<double>(result.Models.Count);
                        for (int gi = 0; gi < result.GridPoints.Count; gi++)
                        {
                            var gp = result.GridPoints[gi];
                            double? gVal = null;
                            if (EnsembleStats.IsSummaryMapKey(modelKey))
                            {
                                tempList.Clear();
                                    foreach (var m in result.Models)
                                    {
                                        double? mv = WeatherService.GetEffectiveGridPointValue(result, gp, m.Id, result.SelectedTimeStepIndex);
                                        if (mv.HasValue)
                                            tempList.Add(mv.Value);
                                    }
                                    int hits, tot;
                                    gVal = EnsembleStats.ComputeSummaryFromValues(
                                        tempList, modelKey, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot);
                                }
                                else
                                {
                                    gVal = WeatherService.GetEffectiveGridPointValue(result, gp, modelKey, result.SelectedTimeStepIndex);
                                }

                            gridVals[gi] = gVal;
                            if (gVal.HasValue) validGridCount++;
                        }
                    }

                    // 1. Clipped 1x1 px field via Precomputed 4-Neighbor IDW Cache + LockBits
                    if (canUseGridCache && validGridCount > 0)
                    {
                        g.Flush();
                        EnsureGridCache(result.GridPoints, projRect, krajePath);
                        bool categorical = (!isAgreementMap && !isDeltaMode &&
                            (result.Parameter == WeatherParameter.SignificantWeather || result.Parameter == WeatherParameter.WinterRoadIndex));

                        BitmapData bmpData = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                        int totalBytes = Math.Abs(bmpData.Stride) * height;
                        byte[] pixels = new byte[totalBytes];
                        Marshal.Copy(bmpData.Scan0, pixels, 0, totalBytes);
                        int stride = bmpData.Stride;

                        for (int y = _cacheStartY; y <= _cacheEndY; y++)
                        {
                            int rowOff = y * stride;
                            int pixRow = y * width;
                            for (int x = _cacheStartX; x <= _cacheEndX; x++)
                            {
                                int pIdx = pixRow + x;
                                if (_cachedMask[pIdx] == 0) continue;

                                int base4 = pIdx * 4;
                                Color c;
                                double warnVal;

                                if (categorical)
                                {
                                    double rSum = 0, gSum = 0, bSum = 0, wSum = 0;
                                    double? v0 = gridVals[_cachedIdx[base4]];
                                    warnVal = v0 ?? 0.0;
                                    for (int k = 0; k < 4; k++)
                                    {
                                        double? vk = gridVals[_cachedIdx[base4 + k]];
                                        if (vk.HasValue)
                                        {
                                            float wk = _cachedWeights[base4 + k];
                                            Color ck = GetValueColor(vk.Value, result.Parameter);
                                            rSum += ck.R * wk;
                                            gSum += ck.G * wk;
                                            bSum += ck.B * wk;
                                            wSum += wk;
                                        }
                                    }
                                    c = wSum > 0
                                        ? Color.FromArgb((int)(rSum / wSum), (int)(gSum / wSum), (int)(bSum / wSum))
                                        : Color.FromArgb(241, 245, 249);
                                }
                                else
                                {
                                    double sum = 0;
                                    double wSum = 0;
                                    for (int k = 0; k < 4; k++)
                                    {
                                        double? vk = gridVals[_cachedIdx[base4 + k]];
                                        if (vk.HasValue)
                                        {
                                            float wk = _cachedWeights[base4 + k];
                                            sum += vk.Value * wk;
                                            wSum += wk;
                                        }
                                    }
                                    warnVal = wSum > 0 ? (sum / wSum) : 0.0;
                                    c = isAgreementMap
                                        ? GetAgreementColor(warnVal)
                                        : (isDeltaMode
                                            ? GetAnomalyColor(warnVal, result.Parameter, result.WindInMs)
                                            : GetValueColor(warnVal, result.Parameter, result.WindInMs));
                                }

                                if (!isAgreementMap && !isDeltaMode &&
                                    result.WarningThreshold.HasValue &&
                                    EnsembleStats.ExceedsThreshold(warnVal, result.WarningThreshold.Value, result.Parameter) &&
                                    ((x + y) % 7 < 2))
                                {
                                    c = Color.FromArgb(220, 38, 38);
                                }

                                int idx = rowOff + x * 4;
                                pixels[idx] = c.B;
                                pixels[idx + 1] = c.G;
                                pixels[idx + 2] = c.R;
                                pixels[idx + 3] = 255;
                            }
                        }

                        Marshal.Copy(pixels, 0, bmpData.Scan0, totalBytes);
                        bmp.UnlockBits(bmpData);
                    }
                    else if (countAll > 0)
                    {
                        // Honest discrete Kraje polygon rendering when only 14 regional points exist (e.g. Meteologix API)
                        for (int ri = 0; ri < CzechGeoData.KrajePolygons.Length; ri++)
                        {
                            float[] ring = CzechGeoData.KrajePolygons[ri];
                            int n = ring.Length / 2;
                            if (n < 3) continue;

                            PointF[] polyPts = new PointF[n];
                            double sumLon = 0, sumLat = 0;
                            for (int k = 0; k < n; k++)
                            {
                                sumLon += ring[k * 2];
                                sumLat += ring[k * 2 + 1];
                                polyPts[k] = Project(ring[k * 2 + 1], ring[k * 2], projRect);
                            }

                            string regCode = CzechData.FindRegionCode(sumLat / n, sumLon / n);
                            // Special check for Prague (polygon 0) inside Central Bohemia
                            if (ri == 0) regCode = "PH";

                            double? rVal = null;
                            if (!string.IsNullOrEmpty(regCode))
                                valuesByRegion.TryGetValue(regCode, out rVal);

                            Color fillCol = rVal.HasValue
                                ? (isAgreementMap
                                    ? GetAgreementColor(rVal.Value)
                                    : (isDeltaMode
                                        ? GetAnomalyColor(rVal.Value, result.Parameter, result.WindInMs)
                                        : GetValueColor(rVal.Value, result.Parameter, result.WindInMs)))
                                : Color.FromArgb(226, 232, 240);

                            using (var regBrush = new SolidBrush(fillCol))
                            {
                                g.FillPolygon(regBrush, polyPts);
                            }
                        }
                    }
                    else
                    {
                        using (var emptyBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
                        {
                            g.FillPath(emptyBrush, krajePath);
                        }
                    }

                    // 2. Light-gray ORP underlay boundaries
                    using (var orpPen = new Pen(Color.FromArgb(135, 148, 163, 184), 0.85f))
                    {
                        orpPen.LineJoin = LineJoin.Round;
                        g.DrawPath(orpPen, orpPath);
                    }

                    // 3. Distinct Kraje & Czech Republic borders
                    using (var krajePen = new Pen(Color.FromArgb(30, 41, 59), 1.85f))
                    {
                        krajePen.LineJoin = LineJoin.Round;
                        g.DrawPath(krajePen, krajePath);
                    }

                    // 3.5 Upper-air geopotential isohypses + wind barbs, or surface wind barbs / solar symbols
                    if (!isAgreementMap && !isDeltaMode && CzechData.IsUpperAirAnalysis(result.Parameter))
                    {
                        DrawGeopotentialContoursOverlay(g, result, modelKey, projRect, krajePath);
                        DrawWindBarbsOverlay(g, result, modelKey, projRect);
                    }
                    else if (!isAgreementMap && (result.Parameter == WeatherParameter.WindSpeed10m || result.Parameter == WeatherParameter.WindGusts10m))
                    {
                        DrawWindBarbsOverlay(g, result, modelKey, projRect);
                    }
                    else if (!isAgreementMap && !isDeltaMode && result.Parameter == WeatherParameter.SunshineDuration)
                    {
                        DrawSunshineSymbolsOverlay(g, result, modelKey, projRect);
                    }

                    // 4. Regional capital cities & value pills
                    using (var valFont = new Font("Segoe UI", 9f, FontStyle.Bold))
                    using (var cityFont = new Font("Segoe UI", 8f, FontStyle.Regular))
                    using (var pillBg = new SolidBrush(Color.FromArgb(232, 255, 255, 255)))
                    using (var pillBorder = new Pen(Color.FromArgb(100, 116, 139), 1f))
                    using (var textBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
                    using (var cityBrush = new SolidBrush(Color.FromArgb(220, 38, 38)))
                    using (var whitePen = new Pen(Color.White, 1.5f))
                    {
                        foreach (var r in CzechData.Regions)
                        {
                            PointF p = Project(r.Latitude, r.Longitude, projRect);
                            float offsetY = r.Code == "SC" ? 18f : -27f;

                            if (!string.IsNullOrEmpty(r.CapitalCity))
                            {
                                g.FillEllipse(cityBrush, p.X - 4f, p.Y - 4f, 8f, 8f);
                                g.DrawEllipse(whitePen, p.X - 4f, p.Y - 4f, 8f, 8f);
                                SizeF csz = g.MeasureString(r.CapitalCity, cityFont);
                                g.DrawString(r.CapitalCity, cityFont, textBrush, p.X - csz.Width / 2f, p.Y + 5f);
                            }

                            double? val;
                            valuesByRegion.TryGetValue(r.Code, out val);
                            bool isWarn = !isAgreementMap && !isDeltaMode &&
                                          result.WarningThreshold.HasValue &&
                                          val.HasValue &&
                                          EnsembleStats.ExceedsThreshold(val.Value, result.WarningThreshold.Value, result.Parameter);

                            string valStr;
                            if (!val.HasValue)
                            {
                                valStr = "N/A";
                            }
                            else if (isAgreementMap)
                            {
                                valStr = val.Value.ToString("0", CultureInfo.InvariantCulture) + " %";
                            }
                            else if (isDeltaMode)
                            {
                                string sign = val.Value > 0.005 ? "+" : "";
                                valStr = sign + val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " " + unit;
                            }
                            else if (result.Parameter == WeatherParameter.SignificantWeather)
                            {
                                valStr = CzechData.GetWmoShortLabel(val.Value);
                            }
                            else if (result.Parameter == WeatherParameter.WinterRoadIndex)
                            {
                                valStr = WinterRoadCalculator.GetShortLabel(val.Value);
                            }
                            else if (result.Parameter == WeatherParameter.SunshineDuration)
                            {
                                valStr = (val.Value >= 50.0 ? "☀ " : "") + val.Value.ToString("0", CultureInfo.InvariantCulture) + " %";
                            }
                            else
                            {
                                valStr = val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " " + unit;
                            }

                            string label = (isWarn ? "⚠ " : "") + r.Code + ": " + valStr;
                            SizeF sz = g.MeasureString(label, valFont);

                            RectangleF pill = new RectangleF(p.X - sz.Width / 2f - 5f, p.Y + offsetY, sz.Width + 10f, sz.Height + 2f);
                            if (isWarn)
                            {
                                using (var warnBg = new SolidBrush(Color.FromArgb(245, 254, 226, 226)))
                                using (var warnPen = new Pen(Color.FromArgb(220, 38, 38), 1.8f))
                                {
                                    g.FillRectangle(warnBg, pill);
                                    g.DrawRectangle(warnPen, pill.X, pill.Y, pill.Width, pill.Height);
                                }
                            }
                            else
                            {
                                g.FillRectangle(pillBg, pill);
                                g.DrawRectangle(pillBorder, pill.X, pill.Y, pill.Width, pill.Height);
                            }
                            g.DrawString(label, valFont, textBrush, pill.X + 5f, pill.Y + 1f);
                        }
                    }

                    // 4.5 Live ČHMÚ station observations overlay
                    if (!isDeltaMode)
                    {
                        var stOccupied = new List<RectangleF>();
                        if (result.ShowChmiStations && result.ChmiStations != null && result.ChmiStations.Count > 0)
                            DrawStationLayer(g, result, result.ChmiStations, projRect, Color.FromArgb(235, 6, 95, 70), false, stOccupied);
                    }

                    string legendTitle = paramInfo.LegendTitle;
                    if (isDeltaMode)
                        legendTitle = "Odchylka Δ (" + unit + "):";
                    else if (result.Parameter == WeatherParameter.WindGusts10m)
                        legendTitle = "Nárazy (" + unit + "):";
                    else if (result.Parameter == WeatherParameter.WindSpeed10m)
                        legendTitle = "Vítr (" + unit + "):";

                    DrawLegendAndSummary(g, width, height, result, isAgreementMap, isDeltaMode, legendTitle, unit,
                        countAll > 0 ? (double?)(sumAll / countAll) : null,
                        countAll > 0 ? (double?)minVal : null,
                        countAll > 0 ? (double?)maxVal : null);

                    // Draw prominent red crossed circle if this model has no data for the selected parameter
                    if (validGridCount == 0 && countAll == 0)
                    {
                        float cx = mapRect.Left + mapRect.Width / 2f;
                        float cy = mapRect.Top + mapRect.Height / 2f;
                        float r = 95f;
                        using (var bgBrush = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
                        using (var redPen = new Pen(Color.FromArgb(220, 38, 38), 10f))
                        using (var noDataFont = new Font("Segoe UI", 12f, FontStyle.Bold))
                        using (var redBrush = new SolidBrush(Color.FromArgb(185, 28, 28)))
                        {
                            g.FillEllipse(bgBrush, cx - r, cy - r, r * 2f, r * 2f);
                            g.DrawEllipse(redPen, cx - r, cy - r, r * 2f, r * 2f);
                            float d = (float)(r * 0.7071);
                            g.DrawLine(redPen, cx - d, cy - d, cx + d, cy + d);

                            string msg = "Model neobsahuje data pro tento parametr";
                            SizeF msz = g.MeasureString(msg, noDataFont);
                            RectangleF msgRect = new RectangleF(cx - msz.Width / 2f - 10f, cy + r + 12f, msz.Width + 20f, msz.Height + 6f);
                            g.FillRectangle(bgBrush, msgRect);
                            g.DrawString(msg, noDataFont, redBrush, msgRect.X + 10f, msgRect.Y + 3f);
                        }
                    }
                }
            }

            return bmp;
        }

        private static GraphicsPath BuildPathFromRings(float[][] rings, Rectangle projRect)
        {
            var path = new GraphicsPath(FillMode.Winding);
            for (int r = 0; r < rings.Length; r++)
            {
                float[] coords = rings[r];
                int n = coords.Length / 2;
                if (n < 3) continue;
                PointF[] pts = new PointF[n];
                for (int i = 0; i < n; i++)
                {
                    pts[i] = Project(coords[i * 2 + 1], coords[i * 2], projRect);
                }
                path.AddPolygon(pts);
            }
            return path;
        }

        private static void DrawLegendAndSummary(
            Graphics g,
            int width,
            int height,
            ForecastResult result,
            bool isAgreementMap,
            bool isDeltaMode,
            string legendTitle,
            string unit,
            double? avg,
            double? min,
            double? max)
        {
            int barY = height - 74;
            using (var labelFont = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            using (var smallFont = new Font("Segoe UI", 8.5f, FontStyle.Regular))
            using (var textBrush = new SolidBrush(Color.FromArgb(30, 41, 59)))
            {
                if (isAgreementMap)
                {
                    string op = EnsembleStats.IsBelowThresholdWarning(result.Parameter) ? "≤" : "≥";
                    string pUnit = string.IsNullOrEmpty(result.Unit) ? "" : (" " + result.Unit);
                    g.DrawString("Shoda " + op + " " + result.EffectiveAgreementThreshold.ToString("0.#", CultureInfo.InvariantCulture) + pUnit + ":", labelFont, textBrush, 30, barY + 6);

                    double[] agStops = new double[] { 0, 15, 30, 50, 70, 85, 100 };
                    int ax = 200;
                    for (int i = 0; i < agStops.Length; i++)
                    {
                        Color c = GetAgreementColor(agStops[i]);
                        using (var b = new SolidBrush(c))
                        using (var p = new Pen(Color.FromArgb(148, 163, 184), 1f))
                        {
                            g.FillRectangle(b, ax, barY + 5, 38, 18);
                            g.DrawRectangle(p, ax, barY + 5, 38, 18);
                        }
                        g.DrawString(agStops[i].ToString("0", CultureInfo.InvariantCulture) + "%", smallFont, textBrush, ax + 2, barY + 26);
                        ax += 44;
                    }

                    string agStats = avg.HasValue
                        ? string.Format(CultureInfo.InvariantCulture, "Průměrná shoda ČR: {0:0} %   |   Max kraj: {1:0} %", avg.Value, max.Value)
                        : "Data nejsou k dispozici.";
                    SizeF agSz = g.MeasureString(agStats, labelFont);
                    g.DrawString(agStats, labelFont, textBrush, width - 30 - agSz.Width, barY + 12);
                    return;
                }

                g.DrawString(legendTitle, labelFont, textBrush, 30, barY + 6);

                if (isDeltaMode)
                {
                    double[] dStops = GetAnomalyStops(result.Parameter, result.WindInMs);
                    int dx = 185;
                    for (int i = 0; i < dStops.Length; i++)
                    {
                        Color c = GetAnomalyColor(dStops[i], result.Parameter, result.WindInMs);
                        using (var b = new SolidBrush(c))
                        using (var p = new Pen(Color.FromArgb(148, 163, 184), 1f))
                        {
                            g.FillRectangle(b, dx, barY + 5, 36, 18);
                            g.DrawRectangle(p, dx, barY + 5, 36, 18);
                        }
                        string sLbl = (dStops[i] > 0 ? "+" : "") + dStops[i].ToString("0.#", CultureInfo.InvariantCulture);
                        g.DrawString(sLbl, smallFont, textBrush, dx, barY + 26);
                        dx += 41;
                    }
                    string dStats = avg.HasValue
                        ? string.Format(CultureInfo.InvariantCulture, "Průměr Δ ČR: {0:+0.0;-0.0;0.0} {3}   |   Min: {1:+0.0;-0.0;0.0} {3}   |   Max: {2:+0.0;-0.0;0.0} {3}", avg.Value, min.Value, max.Value, unit)
                        : "Předchozí běh nebo ref. model není k dispozici.";
                    SizeF dSz = g.MeasureString(dStats, labelFont);
                    g.DrawString(dStats, labelFont, textBrush, width - 30 - dSz.Width, barY + 12);
                    return;
                }

                if (result.Parameter == WeatherParameter.WinterRoadIndex)
                {
                    var wrStops = new[]
                    {
                        Tuple.Create(0.0, "Bez jevů"),
                        Tuple.Create(1.0, "Déšť"),
                        Tuple.Create(2.0, "Déšť+sn."),
                        Tuple.Create(3.0, "Sněžení"),
                        Tuple.Create(4.0, "Náledí"),
                        Tuple.Create(5.0, "Ledovka!")
                    };
                    int wx = 135;
                    foreach (var st in wrStops)
                    {
                        Color c = GetValueColor(st.Item1, result.Parameter);
                        using (var b = new SolidBrush(c))
                        using (var p = new Pen(Color.FromArgb(148, 163, 184), 1f))
                        {
                            g.FillRectangle(b, wx, barY + 5, 56, 18);
                            g.DrawRectangle(p, wx, barY + 5, 56, 18);
                        }
                        g.DrawString(st.Item2, smallFont, textBrush, wx + 1, barY + 26);
                        wx += 62;
                    }
                    string wrStats = max.HasValue
                        ? "Max. silniční riziko v ČR: " + WinterRoadCalculator.GetFullLabel(max.Value)
                        : "Data nejsou pro tento model k dispozici.";
                    SizeF wrSize = g.MeasureString(wrStats, labelFont);
                    g.DrawString(wrStats, labelFont, textBrush, width - 30 - wrSize.Width, barY + 12);
                    return;
                }

                if (result.Parameter == WeatherParameter.SignificantWeather)
                {
                    var sigStops = new[] {
                        Tuple.Create(0.0, "Jasno"),
                        Tuple.Create(3.0, "Oblačno"),
                        Tuple.Create(45.0, "Mlha"),
                        Tuple.Create(53.0, "Mrhol."),
                        Tuple.Create(63.0, "Déšť"),
                        Tuple.Create(73.0, "Sníh"),
                        Tuple.Create(81.0, "Přeh."),
                        Tuple.Create(95.0, "Bouřka")
                    };
                    int sx = 120;
                    foreach (var st in sigStops)
                    {
                        Color c = GetValueColor(st.Item1, result.Parameter);
                        using (var b = new SolidBrush(c))
                        using (var p = new Pen(Color.FromArgb(148, 163, 184), 1f))
                        {
                            g.FillRectangle(b, sx, barY + 5, 42, 18);
                            g.DrawRectangle(p, sx, barY + 5, 42, 18);
                        }
                        g.DrawString(st.Item2, smallFont, textBrush, sx + 1, barY + 26);
                        sx += 48;
                    }
                    string sigStats = max.HasValue
                        ? "Nejvýraznější jev v ČR: " + CzechData.GetWmoShortLabel(max.Value) + " (WMO " + ((int)Math.Round(max.Value)) + ")"
                        : "Data nejsou pro tento model k dispozici.";
                    SizeF sigSize = g.MeasureString(sigStats, labelFont);
                    g.DrawString(sigStats, labelFont, textBrush, width - 30 - sigSize.Width, barY + 12);
                    return;
                }

                double[] stops = GetLegendStops(result.Parameter, result.WindInMs);
                int x = 185;
                for (int i = 0; i < stops.Length; i++)
                {
                    Color c = GetValueColor(stops[i], result.Parameter, result.WindInMs);
                    using (var b = new SolidBrush(c))
                    using (var p = new Pen(Color.FromArgb(148, 163, 184), 1f))
                    {
                        g.FillRectangle(b, x, barY + 5, 32, 18);
                        g.DrawRectangle(p, x, barY + 5, 32, 18);
                    }
                    string lbl = i == stops.Length - 1 ? stops[i].ToString(CultureInfo.InvariantCulture) + "+" : stops[i].ToString(CultureInfo.InvariantCulture);
                    g.DrawString(lbl, smallFont, textBrush, x + 2, barY + 26);
                    x += 36;
                }

                double statsVal = avg.HasValue ? avg.Value : 0.0;
                string stats = avg.HasValue
                    ? (result.Parameter == WeatherParameter.SunshineDuration
                        ? string.Format(CultureInfo.InvariantCulture, "Průměrný svit ČR: {0:0.0} %   |   Min kraj: {1:0.0} %   |   Max kraj: {2:0.0} %", statsVal, min.Value, max.Value)
                        : string.Format(CultureInfo.InvariantCulture, "Průměr ČR: {0:0.0} {3}   |   Min kraj: {1:0.0} {3}   |   Max kraj: {2:0.0} {3}", statsVal, min.Value, max.Value, unit))
                    : "Data nejsou pro tento model k dispozici.";

                SizeF statsSize = g.MeasureString(stats, labelFont);
                g.DrawString(stats, labelFont, textBrush, width - 30 - statsSize.Width, barY + 12);
            }
        }

        private static void DrawGeopotentialContoursOverlay(
            Graphics g,
            ForecastResult result,
            string modelKey,
            Rectangle projRect,
            GraphicsPath krajePath)
        {
            if (result == null || result.GridPoints == null || result.GridPoints.Count < 10)
                return;

            var validPts = new List<Tuple<double, double, double>>();
            for (int i = 0; i < result.GridPoints.Count; i++)
            {
                var gp = result.GridPoints[i];
                double? gph = null;
                if (EnsembleStats.IsSummaryMapKey(modelKey))
                {
                    double sum = 0;
                    int cnt = 0;
                    foreach (var m in result.Models)
                    {
                        double? v = WeatherService.GetGridPointGeopotential(gp, m.Id, result.SelectedTimeStepIndex);
                        if (v.HasValue) { sum += v.Value; cnt++; }
                    }
                    if (cnt > 0) gph = sum / cnt;
                }
                else if (!string.IsNullOrEmpty(modelKey))
                {
                    gph = WeatherService.GetGridPointGeopotential(gp, modelKey, result.SelectedTimeStepIndex);
                }

                if (gph.HasValue)
                    validPts.Add(Tuple.Create(gp.Latitude, gp.Longitude, gph.Value / 10.0)); // gpdm
            }
            if (validPts.Count < 10)
                return;

            const int cols = 36;
            const int rows = 22;
            const double minLat = 48.50, maxLat = 51.10;
            const double minLon = 12.05, maxLon = 18.90;

            var field = new double[rows, cols];
            double minG = double.MaxValue;
            double maxG = double.MinValue;

            for (int r = 0; r < rows; r++)
            {
                double lat = minLat + (maxLat - minLat) * r / (rows - 1);
                for (int c = 0; c < cols; c++)
                {
                    double lon = minLon + (maxLon - minLon) * c / (cols - 1);
                    double wSum = 0, vSum = 0;
                    for (int k = 0; k < validPts.Count; k++)
                    {
                        double dLat = lat - validPts[k].Item1;
                        double dLon = (lon - validPts[k].Item2) * 0.65;
                        double d2 = dLat * dLat + dLon * dLon;
                        if (d2 < 1e-6) { vSum = validPts[k].Item3; wSum = 1.0; break; }
                        double w = 1.0 / (d2 * d2);
                        wSum += w;
                        vSum += w * validPts[k].Item3;
                    }
                    double val = wSum > 0 ? (vSum / wSum) : 0.0;
                    field[r, c] = val;
                    if (val < minG) minG = val;
                    if (val > maxG) maxG = val;
                }
            }

            double span = maxG - minG;
            if (span < 0.05) return;

            double step;
            if (result.Parameter == WeatherParameter.UpperAir500hPa)
                step = span >= 8.0 ? 4.0 : (span >= 3.0 ? 2.0 : 1.0);
            else
                step = span >= 4.0 ? 2.0 : (span >= 1.5 ? 1.0 : 0.5);

            double firstLvl = Math.Ceiling(minG / step) * step;

            Region prevClip = g.Clip;
            g.SetClip(krajePath);

            var drawnLabels = new List<PointF>();
            using (var haloPen = new Pen(Color.FromArgb(200, 255, 255, 255), 3.4f))
            using (var linePen = new Pen(Color.FromArgb(225, 15, 23, 42), 1.65f))
            using (var lblFont = new Font("Segoe UI", 8.2f, FontStyle.Bold))
            using (var lblBg = new SolidBrush(Color.FromArgb(225, 255, 255, 255)))
            using (var lblBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            {
                var pts = new List<PointF>(4);
                for (double lvl = firstLvl; lvl <= maxG; lvl += step)
                {
                    var levelMids = new List<PointF>();
                    for (int r = 0; r < rows - 1; r++)
                    {
                        double lat0 = minLat + (maxLat - minLat) * r / (rows - 1);
                        double lat1 = minLat + (maxLat - minLat) * (r + 1) / (rows - 1);
                        for (int c = 0; c < cols - 1; c++)
                        {
                            double lon0 = minLon + (maxLon - minLon) * c / (cols - 1);
                            double lon1 = minLon + (maxLon - minLon) * (c + 1) / (cols - 1);

                            double v00 = field[r, c] - lvl;
                            double v10 = field[r, c + 1] - lvl;
                            double v11 = field[r + 1, c + 1] - lvl;
                            double v01 = field[r + 1, c] - lvl;

                            PointF p00 = Project(lat0, lon0, projRect);
                            PointF p10 = Project(lat0, lon1, projRect);
                            PointF p11 = Project(lat1, lon1, projRect);
                            PointF p01 = Project(lat1, lon0, projRect);

                            pts.Clear();
                            AddContourCrossing(pts, p00, v00, p10, v10);
                            AddContourCrossing(pts, p10, v10, p11, v11);
                            AddContourCrossing(pts, p11, v11, p01, v01);
                            AddContourCrossing(pts, p01, v01, p00, v00);

                            if (pts.Count == 2)
                            {
                                g.DrawLine(haloPen, pts[0], pts[1]);
                                g.DrawLine(linePen, pts[0], pts[1]);
                                levelMids.Add(new PointF(0.5f * (pts[0].X + pts[1].X), 0.5f * (pts[0].Y + pts[1].Y)));
                            }
                            else if (pts.Count == 4)
                            {
                                g.DrawLine(haloPen, pts[0], pts[1]);
                                g.DrawLine(linePen, pts[0], pts[1]);
                                g.DrawLine(haloPen, pts[2], pts[3]);
                                g.DrawLine(linePen, pts[2], pts[3]);
                            }
                        }
                    }

                    if (levelMids.Count > 0)
                    {
                        string lbl = step < 1.0
                            ? lvl.ToString("0.0", CultureInfo.InvariantCulture)
                            : lvl.ToString("0", CultureInfo.InvariantCulture);
                        PointF mid = levelMids[levelMids.Count / 2];
                        bool tooClose = false;
                        for (int j = 0; j < drawnLabels.Count; j++)
                        {
                            float dx = mid.X - drawnLabels[j].X;
                            float dy = mid.Y - drawnLabels[j].Y;
                            if (dx * dx + dy * dy < 54f * 54f) { tooClose = true; break; }
                        }
                        if (!tooClose)
                        {
                            drawnLabels.Add(mid);
                            SizeF sz = g.MeasureString(lbl, lblFont);
                            RectangleF box = new RectangleF(mid.X - sz.Width / 2f - 2f, mid.Y - sz.Height / 2f - 1f, sz.Width + 4f, sz.Height + 1f);
                            g.FillRectangle(lblBg, box);
                            g.DrawString(lbl, lblFont, lblBrush, box.X + 2f, box.Y + 0.5f);
                        }
                    }
                }
            }

            g.Clip = prevClip;
        }

        private static void AddContourCrossing(List<PointF> pts, PointF a, double va, PointF b, double vb)
        {
            if ((va > 0.0 && vb <= 0.0) || (va <= 0.0 && vb > 0.0))
            {
                double t = va / (va - vb);
                pts.Add(new PointF(a.X + (float)(t * (b.X - a.X)), a.Y + (float)(t * (b.Y - a.Y))));
            }
        }

        private static void DrawWindBarbsOverlay(Graphics g, ForecastResult result, string modelKey, Rectangle projRect)
        {
            if (result == null || result.GridPoints == null || result.GridPoints.Count == 0)
                return;

            bool isUpperAir = CzechData.IsUpperAirAnalysis(result.Parameter);
            var drawnScreen = new List<PointF>();
            using (var barbPen = new Pen(Color.FromArgb(205, 15, 23, 42), 1.6f))
            using (var haloPen = new Pen(Color.FromArgb(180, 255, 255, 255), 3.2f))
            using (var barbBrush = new SolidBrush(Color.FromArgb(205, 15, 23, 42)))
            {
                barbPen.StartCap = LineCap.Round;
                barbPen.EndCap = LineCap.Round;
                haloPen.StartCap = LineCap.Round;
                haloPen.EndCap = LineCap.Round;

                for (int i = 0; i < result.GridPoints.Count; i++)
                {
                    var gp = result.GridPoints[i];
                    if (string.IsNullOrEmpty(gp.RegionCode))
                        continue;

                    double? spd = null;
                    double? dir = null;

                    if (EnsembleStats.IsSummaryMapKey(modelKey))
                    {
                        double sSum = 0, sinSum = 0, cosSum = 0;
                        int sCnt = 0, dCnt = 0;
                        foreach (var m in result.Models)
                        {
                            double? mv = isUpperAir
                                ? WeatherService.GetGridPointUpperWindMs(gp, m.Id, result.SelectedTimeStepIndex)
                                : WeatherService.GetGridPointValue(gp, m.Id, result.SelectedTimeStepIndex);
                            double? md = WeatherService.GetGridPointWindDirection(gp, m.Id, result.SelectedTimeStepIndex);
                            if (mv.HasValue) { sSum += mv.Value; sCnt++; }
                            if (md.HasValue)
                            {
                                double rad = md.Value * Math.PI / 180.0;
                                sinSum += Math.Sin(rad);
                                cosSum += Math.Cos(rad);
                                dCnt++;
                            }
                        }
                        if (sCnt > 0) spd = sSum / sCnt;
                        if (dCnt > 0) dir = (Math.Atan2(sinSum, cosSum) * 180.0 / Math.PI + 360.0) % 360.0;
                    }
                    else if (!string.IsNullOrEmpty(modelKey))
                    {
                        spd = isUpperAir
                            ? WeatherService.GetGridPointUpperWindMs(gp, modelKey, result.SelectedTimeStepIndex)
                            : WeatherService.GetGridPointValue(gp, modelKey, result.SelectedTimeStepIndex);
                        dir = WeatherService.GetGridPointWindDirection(gp, modelKey, result.SelectedTimeStepIndex);
                    }

                    if (!spd.HasValue || !dir.HasValue)
                        continue;

                    PointF pt = Project(gp.Latitude, gp.Longitude, projRect);

                    // Keep >= 72 px spacing between wind barbs so map stays readable
                    bool tooClose = false;
                    for (int j = 0; j < drawnScreen.Count; j++)
                    {
                        float dx = pt.X - drawnScreen[j].X;
                        float dy = pt.Y - drawnScreen[j].Y;
                        if (dx * dx + dy * dy < 72f * 72f) { tooClose = true; break; }
                    }
                    if (tooClose) continue;
                    drawnScreen.Add(pt);

                    double speedMs = (isUpperAir || result.WindInMs) ? spd.Value : (spd.Value / 3.6);
                    DrawSingleWindBarb(g, pt, speedMs, dir.Value, haloPen, barbPen, barbBrush);
                }
            }
        }

        private static void DrawSingleWindBarb(Graphics g, PointF origin, double speedMs, double dirDeg, Pen haloPen, Pen pen, Brush brush)
        {
            double knots = speedMs * 1.94384;
            int roundedKt = (int)(Math.Round(knots / 5.0) * 5);

            double rad = dirDeg * Math.PI / 180.0;
            // Meteorological direction: 0° = North (up), 90° = East (right)
            float ux = (float)Math.Sin(rad);
            float uy = -(float)Math.Cos(rad);
            // Perpendicular vector to the right of the staff (Northern Hemisphere convention)
            float px = (float)Math.Cos(rad);
            float py = (float)Math.Sin(rad);

            float staffLen = 28f;
            PointF tip = new PointF(origin.X + ux * staffLen, origin.Y + uy * staffLen);

            if (roundedKt < 3)
            {
                g.DrawEllipse(haloPen, origin.X - 4f, origin.Y - 4f, 8f, 8f);
                g.DrawEllipse(pen, origin.X - 4f, origin.Y - 4f, 8f, 8f);
                return;
            }

            g.DrawLine(haloPen, origin, tip);
            g.DrawLine(pen, origin, tip);
            g.FillEllipse(brush, origin.X - 2.3f, origin.Y - 2.3f, 4.6f, 4.6f);

            int rem = roundedKt;
            float pos = staffLen;

            // 50 kt pennants
            while (rem >= 50 && pos > 6f)
            {
                PointF p1 = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF p2 = new PointF(origin.X + ux * (pos - 6f), origin.Y + uy * (pos - 6f));
                PointF pApex = new PointF(p1.X + px * 11f, p1.Y + py * 11f);
                g.FillPolygon(brush, new PointF[] { p1, p2, pApex });
                rem -= 50;
                pos -= 8f;
            }

            // 10 kt long barbs
            while (rem >= 10 && pos > 4f)
            {
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 10.5f + ux * 2.5f, pBase.Y + py * 10.5f + uy * 2.5f);
                g.DrawLine(haloPen, pBase, pEnd);
                g.DrawLine(pen, pBase, pEnd);
                rem -= 10;
                pos -= 4.5f;
            }

            // 5 kt half-barb
            if (rem >= 5 && pos > 2f)
            {
                if (roundedKt == 5)
                    pos = staffLen - 4.5f;
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 5.8f + ux * 1.4f, pBase.Y + py * 5.8f + uy * 1.4f);
                g.DrawLine(haloPen, pBase, pEnd);
                g.DrawLine(pen, pBase, pEnd);
            }
        }

        private static void DrawSunshineSymbolsOverlay(Graphics g, ForecastResult result, string modelKey, Rectangle projRect)
        {
            if (result == null || result.GridPoints == null || result.GridPoints.Count == 0)
                return;

            var regionCenters = new List<PointF>();
            foreach (var r in CzechData.Regions)
                regionCenters.Add(Project(r.Latitude, r.Longitude, projRect));

            var drawnScreen = new List<PointF>();
            var tempList = new List<double>(result.Models.Count);

            using (var sunCoreBrush = new SolidBrush(Color.FromArgb(235, 245, 158, 11)))
            using (var sunBrightBrush = new SolidBrush(Color.FromArgb(245, 253, 224, 71)))
            using (var sunRayPen = new Pen(Color.FromArgb(225, 217, 119, 6), 1.7f))
            using (var haloPen = new Pen(Color.FromArgb(190, 255, 255, 255), 3.0f))
            using (var cloudLightBrush = new SolidBrush(Color.FromArgb(225, 248, 250, 252)))
            using (var cloudDarkBrush = new SolidBrush(Color.FromArgb(210, 71, 85, 105)))
            using (var cloudBorderPen = new Pen(Color.FromArgb(190, 51, 65, 85), 1.2f))
            {
                for (int i = 0; i < result.GridPoints.Count; i++)
                {
                    var gp = result.GridPoints[i];
                    if (string.IsNullOrEmpty(gp.RegionCode))
                        continue;

                    double? val = null;
                    if (EnsembleStats.IsSummaryMapKey(modelKey))
                    {
                        tempList.Clear();
                        foreach (var m in result.Models)
                        {
                            double? mv = WeatherService.GetEffectiveGridPointValue(result, gp, m.Id, result.SelectedTimeStepIndex);
                            if (mv.HasValue) tempList.Add(mv.Value);
                        }
                        int hits, tot;
                        val = EnsembleStats.ComputeSummaryFromValues(tempList, modelKey, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot);
                    }
                    else if (!string.IsNullOrEmpty(modelKey))
                    {
                        val = WeatherService.GetEffectiveGridPointValue(result, gp, modelKey, result.SelectedTimeStepIndex);
                    }

                    if (!val.HasValue) continue;

                    PointF pt = Project(gp.Latitude, gp.Longitude, projRect);

                    // Keep clear of regional capital pills
                    bool nearCap = false;
                    for (int rc = 0; rc < regionCenters.Count; rc++)
                    {
                        float rx = pt.X - regionCenters[rc].X;
                        float ry = pt.Y - (regionCenters[rc].Y - 12f);
                        if (Math.Abs(rx) < 52f && Math.Abs(ry) < 30f) { nearCap = true; break; }
                    }
                    if (nearCap) continue;

                    bool tooClose = false;
                    for (int j = 0; j < drawnScreen.Count; j++)
                    {
                        float dx = pt.X - drawnScreen[j].X;
                        float dy = pt.Y - drawnScreen[j].Y;
                        if (dx * dx + dy * dy < 88f * 88f) { tooClose = true; break; }
                    }
                    if (tooClose) continue;
                    drawnScreen.Add(pt);

                    double pct = val.Value;
                    if (pct >= 55.0)
                    {
                        // Radiant sun glyph
                        float r = pct >= 80.0 ? 6.2f : 5.2f;
                        float rayOuter = r + 4.4f;
                        for (int k = 0; k < 8; k++)
                        {
                            double ang = k * (Math.PI / 4.0);
                            float x1 = pt.X + (float)(Math.Cos(ang) * (r + 1.2f));
                            float y1 = pt.Y + (float)(Math.Sin(ang) * (r + 1.2f));
                            float x2 = pt.X + (float)(Math.Cos(ang) * rayOuter);
                            float y2 = pt.Y + (float)(Math.Sin(ang) * rayOuter);
                            g.DrawLine(haloPen, x1, y1, x2, y2);
                            g.DrawLine(sunRayPen, x1, y1, x2, y2);
                        }
                        g.FillEllipse(Brushes.White, pt.X - r - 1.2f, pt.Y - r - 1.2f, (r + 1.2f) * 2f, (r + 1.2f) * 2f);
                        g.FillEllipse(sunBrightBrush, pt.X - r, pt.Y - r, r * 2f, r * 2f);
                        g.DrawEllipse(sunRayPen, pt.X - r, pt.Y - r, r * 2f, r * 2f);
                    }
                    else if (pct >= 18.0)
                    {
                        // Partly sunny (sun peeking behind small cloud)
                        float sx = pt.X - 3.5f;
                        float sy = pt.Y - 3.0f;
                        g.FillEllipse(sunCoreBrush, sx - 4.8f, sy - 4.8f, 9.6f, 9.6f);
                        g.DrawEllipse(Pens.White, sx - 4.8f, sy - 4.8f, 9.6f, 9.6f);

                        RectangleF c1 = new RectangleF(pt.X - 5.5f, pt.Y - 1.5f, 13f, 7.5f);
                        RectangleF c2 = new RectangleF(pt.X - 2.5f, pt.Y - 4.2f, 7.5f, 7.5f);
                        g.FillEllipse(cloudLightBrush, c2);
                        g.FillRectangle(cloudLightBrush, c1);
                        g.DrawArc(cloudBorderPen, c2, 190f, 170f);
                        g.DrawLine(cloudBorderPen, c1.Left, c1.Bottom, c1.Right, c1.Bottom);
                    }
                    else
                    {
                        // Overcast / low stratus (< 18 % sunshine)
                        RectangleF cBase = new RectangleF(pt.X - 6.5f, pt.Y - 1.5f, 13f, 6.5f);
                        RectangleF cTop = new RectangleF(pt.X - 3.5f, pt.Y - 4.5f, 7.5f, 7.0f);
                        g.FillEllipse(cloudDarkBrush, cTop);
                        g.FillRectangle(cloudDarkBrush, cBase);
                        g.DrawEllipse(Pens.White, cTop.X, cTop.Y, cTop.Width, cTop.Height);
                    }
                }
            }
        }

        public static Color GetPrecipColor(double mm)
        {
            return GetValueColor(mm, WeatherParameter.TotalPrecipitation, false);
        }

        public static double[] GetLegendStops(WeatherParameter param, bool windInMs = false)
        {
            switch (param)
            {
                case WeatherParameter.Snowfall:
                    return new double[] { 0, 0.1, 0.5, 1, 2, 5, 10, 15, 20, 35 };
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                case WeatherParameter.Temperature850hPa:
                case WeatherParameter.UpperAir850hPa:
                case WeatherParameter.DewPoint2m:
                    return new double[] { -15, -10, -5, 0, 5, 10, 15, 20, 25, 30 };
                case WeatherParameter.UpperAir700hPa:
                    return new double[] { 10, 25, 40, 55, 70, 80, 90, 95 };
                case WeatherParameter.UpperAir500hPa:
                    return new double[] { -44, -40, -36, -32, -28, -24, -20, -16, -12, -8 };
                case WeatherParameter.CloudCover:
                case WeatherParameter.SunshineDuration:
                    return new double[] { 0, 10, 25, 40, 55, 70, 85, 95 };
                case WeatherParameter.WindGusts10m:
                case WeatherParameter.WindSpeed10m:
                    return windInMs
                        ? new double[] { 3, 6, 9, 12, 15, 18, 22, 28 }
                        : new double[] { 10, 20, 30, 40, 50, 65, 80, 100 };
                case WeatherParameter.Cape:
                    return new double[] { 0, 100, 300, 600, 1000, 1500, 2200, 3000 };
                case WeatherParameter.FreezingLevelHeight:
                    return new double[] { 0, 500, 1000, 1500, 2200, 3000, 3800, 4500 };
                case WeatherParameter.UtciMax:
                    return new double[] { -13, 0, 9, 20, 26, 32, 38, 46 };
                case WeatherParameter.UtciMin:
                    return new double[] { -27, -13, 0, 9, 18, 26, 32 };
                default:
                    return new double[] { 0, 0.1, 0.5, 1, 2, 5, 10, 15, 20, 30, 50 };
            }
        }

        public static Color GetValueColor(double val, WeatherParameter param, bool windInMs = false)
        {
            switch (param)
            {
                case WeatherParameter.Snowfall:
                    if (val <= 0.05) return Color.FromArgb(241, 245, 249);
                    if (val < 0.5) return Color.FromArgb(224, 242, 254);
                    if (val < 1.0) return Color.FromArgb(186, 230, 253);
                    if (val < 2.0) return Color.FromArgb(125, 211, 252);
                    if (val < 5.0) return Color.FromArgb(147, 197, 253);
                    if (val < 10.0) return Color.FromArgb(165, 180, 252);
                    if (val < 15.0) return Color.FromArgb(192, 132, 252);
                    if (val < 20.0) return Color.FromArgb(217, 70, 239);
                    if (val < 35.0) return Color.FromArgb(232, 121, 249);
                    return Color.FromArgb(162, 28, 175);

                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                case WeatherParameter.Temperature850hPa:
                case WeatherParameter.UpperAir850hPa:
                case WeatherParameter.DewPoint2m:
                    if (val < -10.0) return Color.FromArgb(30, 58, 138);
                    if (val < -5.0) return Color.FromArgb(59, 130, 246);
                    if (val < 0.0) return Color.FromArgb(147, 197, 253);
                    if (val < 5.0) return Color.FromArgb(103, 232, 249);
                    if (val < 10.0) return Color.FromArgb(110, 231, 183);
                    if (val < 15.0) return Color.FromArgb(253, 224, 71);
                    if (val < 20.0) return Color.FromArgb(251, 191, 36);
                    if (val < 25.0) return Color.FromArgb(249, 115, 22);
                    if (val < 30.0) return Color.FromArgb(239, 68, 68);
                    return Color.FromArgb(185, 28, 28);

                case WeatherParameter.UpperAir700hPa:
                    if (val < 20.0) return Color.FromArgb(254, 243, 199);
                    if (val < 35.0) return Color.FromArgb(245, 245, 244);
                    if (val < 50.0) return Color.FromArgb(226, 232, 240);
                    if (val < 65.0) return Color.FromArgb(167, 243, 208);
                    if (val < 78.0) return Color.FromArgb(52, 211, 153);
                    if (val < 88.0) return Color.FromArgb(16, 185, 129);
                    if (val < 94.0) return Color.FromArgb(14, 165, 233);
                    return Color.FromArgb(29, 78, 216);

                case WeatherParameter.UpperAir500hPa:
                    if (val < -42.0) return Color.FromArgb(49, 46, 129);
                    if (val < -38.0) return Color.FromArgb(67, 56, 202);
                    if (val < -34.0) return Color.FromArgb(37, 99, 235);
                    if (val < -30.0) return Color.FromArgb(59, 130, 246);
                    if (val < -26.0) return Color.FromArgb(56, 189, 248);
                    if (val < -22.0) return Color.FromArgb(103, 232, 249);
                    if (val < -18.0) return Color.FromArgb(110, 231, 183);
                    if (val < -14.0) return Color.FromArgb(253, 224, 71);
                    if (val < -10.0) return Color.FromArgb(251, 146, 60);
                    return Color.FromArgb(239, 68, 68);

                case WeatherParameter.CloudCover:
                    if (val < 15.0) return Color.FromArgb(186, 230, 253);
                    if (val < 35.0) return Color.FromArgb(226, 232, 240);
                    if (val < 55.0) return Color.FromArgb(203, 213, 225);
                    if (val < 75.0) return Color.FromArgb(148, 163, 184);
                    if (val < 90.0) return Color.FromArgb(100, 116, 139);
                    return Color.FromArgb(71, 85, 105);

                case WeatherParameter.SunshineDuration:
                    if (val < 5.0) return Color.FromArgb(100, 116, 139);
                    if (val < 15.0) return Color.FromArgb(148, 163, 184);
                    if (val < 30.0) return Color.FromArgb(191, 219, 254);
                    if (val < 45.0) return Color.FromArgb(254, 249, 195);
                    if (val < 60.0) return Color.FromArgb(254, 240, 138);
                    if (val < 75.0) return Color.FromArgb(253, 224, 71);
                    if (val < 90.0) return Color.FromArgb(251, 191, 36);
                    return Color.FromArgb(245, 158, 11);

                case WeatherParameter.WindGusts10m:
                case WeatherParameter.WindSpeed10m:
                    double kmh = windInMs ? (val * 3.6) : val;
                    if (kmh < 20.0) return Color.FromArgb(220, 252, 231);
                    if (kmh < 35.0) return Color.FromArgb(134, 239, 172);
                    if (kmh < 50.0) return Color.FromArgb(253, 224, 71);
                    if (kmh < 65.0) return Color.FromArgb(251, 146, 60);
                    if (kmh < 80.0) return Color.FromArgb(239, 68, 68);
                    if (kmh < 100.0) return Color.FromArgb(192, 38, 211);
                    return Color.FromArgb(126, 34, 206);

                case WeatherParameter.Cape:
                    if (val < 50.0) return Color.FromArgb(241, 245, 249);
                    if (val < 200.0) return Color.FromArgb(220, 252, 231);
                    if (val < 500.0) return Color.FromArgb(134, 239, 172);
                    if (val < 1000.0) return Color.FromArgb(253, 224, 71);
                    if (val < 1600.0) return Color.FromArgb(251, 146, 60);
                    if (val < 2400.0) return Color.FromArgb(239, 68, 68);
                    return Color.FromArgb(162, 28, 175);

                case WeatherParameter.FreezingLevelHeight:
                    if (val < 400.0) return Color.FromArgb(30, 58, 138);
                    if (val < 900.0) return Color.FromArgb(59, 130, 246);
                    if (val < 1400.0) return Color.FromArgb(125, 211, 252);
                    if (val < 2000.0) return Color.FromArgb(110, 231, 183);
                    if (val < 2800.0) return Color.FromArgb(253, 224, 71);
                    if (val < 3600.0) return Color.FromArgb(251, 146, 60);
                    return Color.FromArgb(239, 68, 68);

                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    if (val < -27.0) return Color.FromArgb(30, 27, 75);
                    if (val < -13.0) return Color.FromArgb(30, 58, 138);
                    if (val < 0.0) return Color.FromArgb(59, 130, 246);
                    if (val < 9.0) return Color.FromArgb(147, 197, 253);
                    if (val < 26.0) return Color.FromArgb(134, 239, 172);
                    if (val < 32.0) return Color.FromArgb(253, 224, 71);
                    if (val < 38.0) return Color.FromArgb(249, 115, 22);
                    if (val < 46.0) return Color.FromArgb(220, 38, 38);
                    return Color.FromArgb(153, 27, 27);

                case WeatherParameter.WinterRoadIndex:
                    int wri = (int)Math.Round(val);
                    if (wri <= 0) return Color.FromArgb(226, 232, 240);
                    if (wri == 1) return Color.FromArgb(56, 189, 248);
                    if (wri == 2) return Color.FromArgb(45, 212, 191);
                    if (wri == 3) return Color.FromArgb(168, 85, 247);
                    if (wri == 4) return Color.FromArgb(249, 115, 22);
                    return Color.FromArgb(220, 38, 38);

                case WeatherParameter.SignificantWeather:
                    int wmo = (int)Math.Round(val);
                    if (wmo <= 1) return Color.FromArgb(254, 249, 195);
                    if (wmo <= 3) return Color.FromArgb(203, 213, 225);
                    if (wmo <= 48) return Color.FromArgb(253, 230, 138);
                    if (wmo <= 57) return Color.FromArgb(167, 243, 208);
                    if (wmo <= 67) return Color.FromArgb(56, 189, 248);
                    if (wmo <= 77) return Color.FromArgb(192, 132, 252);
                    if (wmo <= 86) return Color.FromArgb(168, 85, 247);
                    return Color.FromArgb(239, 68, 68);

                default:
                    if (val <= 0.05) return Color.FromArgb(241, 245, 249);
                    if (val < 0.5) return Color.FromArgb(226, 240, 254);
                    if (val < 1.0) return Color.FromArgb(191, 219, 254);
                    if (val < 2.0) return Color.FromArgb(147, 197, 253);
                    if (val < 5.0) return Color.FromArgb(96, 165, 250);
                    if (val < 10.0) return Color.FromArgb(56, 189, 248);
                    if (val < 15.0) return Color.FromArgb(45, 212, 191);
                    if (val < 20.0) return Color.FromArgb(52, 211, 153);
                    if (val < 30.0) return Color.FromArgb(250, 204, 21);
                    if (val < 50.0) return Color.FromArgb(249, 115, 22);
                    return Color.FromArgb(225, 29, 72);
            }
        }

        private static Rectangle FitProjectionRect(Rectangle outer, int pad)
        {
            int w = outer.Width - pad * 2;
            int h = outer.Height - pad * 2;
            double lonSpan = MaxLon - MinLon;
            double latSpan = MaxLat - MinLat;
            double cosLat = Math.Cos(49.8 * Math.PI / 180.0);
            double desiredAspect = (lonSpan * cosLat) / latSpan;
            double actualAspect = (double)w / h;

            if (actualAspect > desiredAspect)
            {
                int newW = (int)(h * desiredAspect);
                return new Rectangle(outer.Left + pad + (w - newW) / 2, outer.Top + pad, newW, h);
            }
            else
            {
                int newH = (int)(w / desiredAspect);
                return new Rectangle(outer.Left + pad, outer.Top + pad + (h - newH) / 2, w, newH);
            }
        }

        private static PointF Project(double lat, double lon, Rectangle rect)
        {
            float x = (float)(rect.Left + ((lon - MinLon) / (MaxLon - MinLon)) * rect.Width);
            float y = (float)(rect.Bottom - ((lat - MinLat) / (MaxLat - MinLat)) * rect.Height);
            return new PointF(x, y);
        }

        public static PointF LatLonToMapPixel(double lat, double lon)
        {
            Rectangle mapRect = new Rectangle(30, 96, MapWidth - 60, MapHeight - 185);
            Rectangle projRect = FitProjectionRect(mapRect, 24);
            return Project(lat, lon, projRect);
        }

        public static Rectangle GetMapInnerRect()
        {
            return new Rectangle(30, 96, MapWidth - 60, MapHeight - 185);
        }

        public static double[] GetAnomalyStops(WeatherParameter param, bool windInMs = false)
        {
            switch (param)
            {
                case WeatherParameter.Temperature2mMax:
                case WeatherParameter.Temperature2mMin:
                case WeatherParameter.Temperature850hPa:
                case WeatherParameter.UpperAir850hPa:
                case WeatherParameter.UpperAir500hPa:
                case WeatherParameter.DewPoint2m:
                case WeatherParameter.UtciMax:
                case WeatherParameter.UtciMin:
                    return new double[] { -6, -4, -2, -0.5, 0, 0.5, 2, 4, 6 };
                case WeatherParameter.WindGusts10m:
                case WeatherParameter.WindSpeed10m:
                    return windInMs
                        ? new double[] { -8, -5, -2, -0.5, 0, 0.5, 2, 5, 8 }
                        : new double[] { -30, -18, -8, -2, 0, 2, 8, 18, 30 };
                case WeatherParameter.Cape:
                    return new double[] { -800, -400, -150, -30, 0, 30, 150, 400, 800 };
                case WeatherParameter.FreezingLevelHeight:
                    return new double[] { -600, -300, -100, -25, 0, 25, 100, 300, 600 };
                case WeatherParameter.CloudCover:
                case WeatherParameter.SunshineDuration:
                case WeatherParameter.UpperAir700hPa:
                    return new double[] { -50, -30, -15, -5, 0, 5, 15, 30, 50 };
                case WeatherParameter.WinterRoadIndex:
                    return new double[] { -3, -2, -1, 0, 1, 2, 3 };
                default:
                    return new double[] { -15, -8, -3, -0.5, 0, 0.5, 3, 8, 15 };
            }
        }

        public static Color GetAnomalyColor(double delta, WeatherParameter param, bool windInMs = false)
        {
            double[] stops = GetAnomalyStops(param, windInMs);
            double maxAbs = Math.Abs(stops[stops.Length - 1]);
            if (maxAbs <= 1e-6) maxAbs = 5.0;
            double norm = Math.Max(-1.0, Math.Min(1.0, delta / maxAbs));

            if (Math.Abs(norm) < 0.06)
                return Color.FromArgb(248, 250, 252);

            if (norm < 0)
            {
                double t = Math.Min(1.0, -norm);
                int r = (int)Math.Round(219 - t * (219 - 29));
                int g = (int)Math.Round(234 - t * (234 - 78));
                int b = (int)Math.Round(254 - t * (254 - 216));
                return Color.FromArgb(r, g, b);
            }
            else
            {
                double t = Math.Min(1.0, norm);
                int r = (int)Math.Round(254 - t * (254 - 185));
                int g = (int)Math.Round(226 - t * (226 - 28));
                int b = (int)Math.Round(226 - t * (226 - 28));
                return Color.FromArgb(r, g, b);
            }
        }

        public static ChmiStationObservation FindNearestChmiStation(ForecastResult result, PointF imgPt, double maxPixelDist = 26.0)
        {
            if (result == null) return null;

            Rectangle mapRect = new Rectangle(30, 96, MapWidth - 60, MapHeight - 185);
            Rectangle projRect = FitProjectionRect(mapRect, 24);
            double bestD2 = maxPixelDist * maxPixelDist;
            ChmiStationObservation best = null;

            if (result.ShowChmiStations && result.ChmiStations != null)
            {
                foreach (var st in result.ChmiStations)
                {
                    PointF sp = Project(st.Latitude, st.Longitude, projRect);
                    double dx = sp.X - imgPt.X;
                    double dy = sp.Y - imgPt.Y;
                    double d2 = dx * dx + dy * dy;
                    if (d2 <= bestD2)
                    {
                        bestD2 = d2;
                        best = st;
                    }
                }
            }

            return best;
        }

        private static void DrawStationLayer(
            Graphics g,
            ForecastResult result,
            List<ChmiStationObservation> stations,
            Rectangle projRect,
            Color badgeColor,
            bool isCirclePin,
            List<RectangleF> placedBadges)
        {
            string activeTs = (result.SelectedTimeStepIndex >= 0 && result.TimeSteps != null && result.SelectedTimeStepIndex < result.TimeSteps.Count)
                ? result.TimeSteps[result.SelectedTimeStepIndex]
                : null;

            DateTime activeDt = DateTime.MinValue;
            if (!string.IsNullOrEmpty(activeTs))
                DateTime.TryParse(activeTs, CultureInfo.InvariantCulture, DateTimeStyles.None, out activeDt);

            var regionCenters = new List<PointF>();
            foreach (var r in CzechData.Regions)
                regionCenters.Add(Project(r.Latitude, r.Longitude, projRect));

            var czCulture = CultureInfo.GetCultureInfo("cs-CZ");
            bool isUtci = (result.Parameter == WeatherParameter.UtciMax || result.Parameter == WeatherParameter.UtciMin);

            using (var stFont = new Font("Segoe UI", 10.0f, FontStyle.Bold))
            using (var pinBg = new SolidBrush(badgeColor))
            using (var pinBorder = new Pen(Color.White, 1.4f))
            using (var whiteBrush = new SolidBrush(Color.White))
            {
                foreach (var st in stations)
                {
                    double? obsVal = st.CurrentValue;
                    if (!string.IsNullOrEmpty(activeTs) && st.HourlyValues != null)
                    {
                        double? hv;
                        if (st.HourlyValues.TryGetValue(activeTs, out hv))
                            obsVal = hv;
                        else if (activeDt != DateTime.MinValue && activeDt < st.ObservedAtLocal.AddMinutes(-90))
                            continue;
                    }
                    if (!obsVal.HasValue) continue;

                    double drawVal = obsVal.Value;
                    if ((result.Parameter == WeatherParameter.WindSpeed10m || result.Parameter == WeatherParameter.WindGusts10m) && !result.WindInMs)
                        drawVal = Math.Round(drawVal * 3.6, 1);

                    PointF p = Project(st.Latitude, st.Longitude, projRect);

                    if (isCirclePin)
                    {
                        g.FillEllipse(pinBg, p.X - 4.2f, p.Y - 4.2f, 8.4f, 8.4f);
                        g.DrawEllipse(pinBorder, p.X - 4.2f, p.Y - 4.2f, 8.4f, 8.4f);
                    }
                    else
                    {
                        PointF[] diamond = new PointF[]
                        {
                            new PointF(p.X, p.Y - 4.8f),
                            new PointF(p.X + 4.8f, p.Y),
                            new PointF(p.X, p.Y + 4.8f),
                            new PointF(p.X - 4.8f, p.Y)
                        };
                        g.FillPolygon(pinBg, diamond);
                        g.DrawPolygon(pinBorder, diamond);
                    }

                    // Format crisp badge text; clarify UTCI vs raw air temperature when UTCI is active
                    string txt;
                    if (result.Parameter == WeatherParameter.WinterRoadIndex)
                        txt = WinterRoadCalculator.GetShortLabel(drawVal);
                    else if (isUtci && st.CurrentTempC.HasValue)
                        txt = drawVal.ToString("0.0", czCulture) + " (T " + st.CurrentTempC.Value.ToString("0.0", czCulture) + ")";
                    else
                        txt = drawVal.ToString("0.0", czCulture);

                    SizeF sz = g.MeasureString(txt, stFont);
                    float bw = sz.Width + 8f;
                    float bh = sz.Height + 2f;

                    // Try candidate positions around pin so major cities (Praha, Brno, Plzeň) are NOT dropped behind regional pills
                    var candidates = new PointF[]
                    {
                        new PointF(p.X + 7f, p.Y - bh / 2f),
                        new PointF(p.X - bw - 7f, p.Y - bh / 2f),
                        new PointF(p.X - bw / 2f, p.Y + 8f),
                        new PointF(p.X - bw / 2f, p.Y - bh - 8f)
                    };

                    RectangleF chosen = RectangleF.Empty;
                    foreach (var cand in candidates)
                    {
                        var rCand = new RectangleF(cand.X, cand.Y, bw, bh);
                        bool overlaps = false;
                        foreach (var pb in placedBadges)
                        {
                            if (rCand.IntersectsWith(pb)) { overlaps = true; break; }
                        }
                        if (!overlaps)
                        {
                            // Avoid direct hit on regional pill rectangle around centroid
                            foreach (var rc in regionCenters)
                            {
                                var regRect = new RectangleF(rc.X - 44f, rc.Y - 29f, 88f, 44f);
                                if (rCand.IntersectsWith(regRect)) { overlaps = true; break; }
                            }
                        }
                        if (!overlaps) { chosen = rCand; break; }
                    }

                    if (chosen == RectangleF.Empty) continue;
                    placedBadges.Add(chosen);

                    g.FillRectangle(pinBg, chosen);
                    g.DrawRectangle(pinBorder, chosen.X, chosen.Y, chosen.Width, chosen.Height);
                    g.DrawString(txt, stFont, whiteBrush, chosen.X + 4f, chosen.Y + 1f);
                }
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }
    }
}
