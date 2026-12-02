using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class ThermodiagramDialog : Form
    {
        private static readonly int[] Levels = { 1000, 975, 950, 925, 900, 850, 800, 700, 600, 500, 400, 300, 200 };
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(22) };

        private readonly double _lat;
        private readonly double _lon;
        private readonly string _regionCode;
        private readonly string _modelName;
        private readonly string _apiModelId;
        private readonly string _proxySourceNote;
        private readonly int _forecastDays;

        private readonly List<string> _times = new List<string>();
        private readonly Dictionary<int, double?[]> _tempByLevel = new Dictionary<int, double?[]>();
        private readonly Dictionary<int, double?[]> _rhByLevel = new Dictionary<int, double?[]>();
        private readonly Dictionary<int, double?[]> _windByLevel = new Dictionary<int, double?[]>();
        private readonly Dictionary<int, double?[]> _windDirByLevel = new Dictionary<int, double?[]>();
        private double?[] _capeSeries;
        private double?[] _cinSeries;
        private double?[] _freezingSeries;

        private readonly Panel _canvas;
        private readonly TrackBar _trkTime;
        private readonly Label _lblTime;
        private readonly CheckBox _chkEmagram;
        private readonly CheckBox _chkParcel;
        private string _statusText = "Stahuji rozšířený vertikální profil (13 hladin, vítr, střih, inverze)...";

        public class ParcelProfileResult
        {
            public List<KeyValuePair<double, double>> ParcelCurvePT = new List<KeyValuePair<double, double>>();
            public double? LclMeters;
            public double? LclHpa;
            public double? LfcHpa;
            public double? ElHpa;
            public double ProfileCape;
            public double ProfileCin;
        }

        public class InversionLayer
        {
            public int BaseHpa;
            public int TopHpa;
            public double BaseTempC;
            public double TopTempC;
            public double DeltaTC { get { return TopTempC - BaseTempC; } }
        }

        public ThermodiagramDialog(ForecastResult result, GeoGridPoint point, string regionCode, string modelName, string modelKey)
        {
            _lat = point.Latitude;
            _lon = point.Longitude;
            _regionCode = regionCode;
            _modelName = modelName ?? "Model";
            _forecastDays = Math.Max(1, Math.Min(4, result != null ? result.ForecastDays : 3));

            if (modelKey == "chmi_aladin_cz_1km")
            {
                _apiModelId = "chmi_aladin_central_europe_2km";
                _proxySourceNote = "Zdroj výškových hladin: ALADIN Central Europe 2 km";
            }
            else if (modelKey == "brightsky_dwd")
            {
                _apiModelId = "icon_eu";
                _proxySourceNote = "Zástupný výškový profil: DWD ICON-EU (Bright Sky neobsahuje tlakové hladiny)";
            }
            else if (modelKey == "metno_seamless")
            {
                _apiModelId = "ecmwf_ifs025";
                _proxySourceNote = "Zástupný výškový profil: ECMWF IFS 0.25° (MET Norway API je pouze přízemní)";
            }
            else if (string.IsNullOrEmpty(modelKey) || modelKey.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase) || EnsembleStats.IsSummaryMapKey(modelKey))
            {
                _apiModelId = "ecmwf_ifs025";
                _proxySourceNote = "Zástupný výškový profil: ECMWF IFS 0.25°";
            }
            else
            {
                _apiModelId = modelKey;
                _proxySourceNote = null;
            }

            Text = string.Format(
                CultureInfo.InvariantCulture,
                "Předpovědní termodiagram — {0} | {1:0.00}° N, {2:0.00}° E ({3})",
                _modelName, _lat, _lon, regionCode);
            Size = new Size(1160, 770);
            MinimumSize = new Size(920, 620);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var topBar = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(12, 6, 12, 6) };
            var lblTitle = new Label { Text = "Čas sondáže:", Font = new Font("Segoe UI", 9f, FontStyle.Bold), Location = new Point(12, 13), AutoSize = true };
            _trkTime = new TrackBar { Location = new Point(106, 6), Width = 350, Minimum = 0, Maximum = 0, TickStyle = TickStyle.None, Enabled = false };
            _lblTime = new Label { Text = "Načítám...", Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Color.FromArgb(37, 99, 235), Location = new Point(464, 13), AutoSize = true };

            _chkEmagram = new CheckBox
            {
                Text = "Emagram (rovné izotermy)",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(635, 12),
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkEmagram.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkParcel = new CheckBox
            {
                Text = "Křivka částice (CAPE/CIN)",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(825, 12),
                Checked = true,
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkParcel.CheckedChanged += (s, e) => _canvas.Invalidate();

            _trkTime.ValueChanged += (s, e) =>
            {
                if (_trkTime.Value >= 0 && _trkTime.Value < _times.Count)
                    _lblTime.Text = _times[_trkTime.Value].Replace("T", " ");
                _canvas.Invalidate();
            };

            topBar.Controls.AddRange(new Control[] { lblTitle, _trkTime, _lblTime, _chkEmagram, _chkParcel });

            _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _canvas, new object[] { true });
            _canvas.Paint += OnCanvasPaint;
            _canvas.Resize += (s, e) => _canvas.Invalidate();

            Controls.Add(_canvas);
            Controls.Add(topBar);

            Shown += async (s, e) => await LoadSoundingAsync(result);
        }

        private async Task LoadSoundingAsync(ForecastResult result)
        {
            try
            {
                var vars = new List<string> { "cape", "convective_inhibition", "freezing_level_height" };
                foreach (int p in Levels)
                {
                    vars.Add("temperature_" + p + "hPa");
                    vars.Add("relative_humidity_" + p + "hPa");
                    vars.Add("wind_speed_" + p + "hPa");
                    vars.Add("wind_direction_" + p + "hPa");
                }

                string query = string.Format(
                    CultureInfo.InvariantCulture,
                    "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                    _lat, _lon, string.Join(",", vars), _apiModelId, _forecastDays);
                var saved = SettingsManager.Load();
                string url = WeatherService.BuildOpenMeteoForecastUrl(query, saved != null ? saved.OpenMeteoCustomKeyOrUrl : null);

                string json = DiskCache.TryGet(url);
                if (string.IsNullOrEmpty(json))
                {
                    try
                    {
                        json = await _http.GetStringAsync(url);
                        DiskCache.Put(url, json);
                    }
                    catch
                    {
                        DateTime staleAt;
                        json = DiskCache.TryGetStale(url, out staleAt);
                        if (string.IsNullOrEmpty(json))
                            throw;
                    }
                }

                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var root = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("hourly"))
                    throw new Exception("Model neposkytuje výškové hladiny.");

                var hourly = root["hourly"] as Dictionary<string, object>;
                var timeArr = hourly["time"] as object[];
                if (timeArr == null || timeArr.Length == 0)
                    throw new Exception("Chybí časová osa sondáže.");

                _times.Clear();
                foreach (var t in timeArr)
                    _times.Add(Convert.ToString(t, CultureInfo.InvariantCulture));

                _capeSeries = ParseArray(hourly, "cape", _apiModelId);
                _cinSeries = ParseArray(hourly, "convective_inhibition", _apiModelId);
                _freezingSeries = ParseArray(hourly, "freezing_level_height", _apiModelId);

                foreach (int p in Levels)
                {
                    _tempByLevel[p] = ParseArray(hourly, "temperature_" + p + "hPa", _apiModelId);
                    _rhByLevel[p] = ParseArray(hourly, "relative_humidity_" + p + "hPa", _apiModelId);
                    _windByLevel[p] = ParseArray(hourly, "wind_speed_" + p + "hPa", _apiModelId);
                    _windDirByLevel[p] = ParseArray(hourly, "wind_direction_" + p + "hPa", _apiModelId);
                }

                _statusText = null;
                _trkTime.Maximum = Math.Max(0, _times.Count - 1);

                // Match active timeline step if selected
                int initIdx = Math.Min(12, _trkTime.Maximum);
                if (result != null && result.SelectedTimeStepIndex >= 0 && result.TimeSteps != null && result.SelectedTimeStepIndex < result.TimeSteps.Count)
                {
                    string activeTs = result.TimeSteps[result.SelectedTimeStepIndex];
                    int found = _times.IndexOf(activeTs);
                    if (found >= 0) initIdx = found;
                }
                _trkTime.Value = initIdx;
                _trkTime.Enabled = _times.Count > 1;
                _lblTime.Text = _times[_trkTime.Value].Replace("T", " ");
                _canvas.Invalidate();
            }
            catch (Exception ex)
            {
                _statusText = "Termodiagram nelze načíst: " + ex.Message;
                _lblTime.Text = "Nedostupné";
                _canvas.Invalidate();
            }
        }

        private static double?[] ParseArray(Dictionary<string, object> hourly, string varName, string modelId)
        {
            string key = varName + "_" + modelId;
            if (!hourly.ContainsKey(key) && hourly.ContainsKey(varName))
                key = varName;
            if (!hourly.ContainsKey(key))
                return null;

            var raw = hourly[key] as object[];
            if (raw == null) return null;
            var arr = new double?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != null)
                    arr[i] = Convert.ToDouble(raw[i], CultureInfo.InvariantCulture);
            }
            return arr;
        }

        public static double ComputeDewPoint(double tC, double rh)
        {
            double clampedRh = Math.Max(1.0, Math.Min(100.0, rh));
            const double a = 17.625;
            const double b = 243.04;
            double alpha = Math.Log(clampedRh / 100.0) + (a * tC) / (b + tC);
            return (b * alpha) / (a - alpha);
        }

        private double? GetLevelTemp(int p, int ti)
        {
            double?[] arr;
            if (_tempByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length)
                return arr[ti];
            return null;
        }

        private double? GetLevelDewPoint(int p, int ti)
        {
            double? t = GetLevelTemp(p, ti);
            double?[] rhArr;
            if (t.HasValue && _rhByLevel.TryGetValue(p, out rhArr) && rhArr != null && ti < rhArr.Length && rhArr[ti].HasValue)
                return ComputeDewPoint(t.Value, rhArr[ti].Value);
            return null;
        }

        private double? GetLevelWindMs(int p, int ti)
        {
            double?[] arr;
            if (_windByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length && arr[ti].HasValue)
                return arr[ti].Value / 3.6; // Open-Meteo default wind_speed is km/h -> convert to m/s
            return null;
        }

        private double? GetLevelWindDir(int p, int ti)
        {
            double?[] arr;
            if (_windDirByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length)
                return arr[ti];
            return null;
        }

        private double? InterpolateEnvTemp(double pTarget, int ti)
        {
            for (int i = 0; i < Levels.Length - 1; i++)
            {
                int pLow = Levels[i];     // higher pressure (lower altitude)
                int pHigh = Levels[i + 1]; // lower pressure (higher altitude)
                if (pTarget <= pLow && pTarget >= pHigh)
                {
                    double? t1 = GetLevelTemp(pLow, ti);
                    double? t2 = GetLevelTemp(pHigh, ti);
                    if (!t1.HasValue || !t2.HasValue) return t1 ?? t2;
                    double frac = (Math.Log(pLow) - Math.Log(pTarget)) / (Math.Log(pLow) - Math.Log(pHigh));
                    return t1.Value + frac * (t2.Value - t1.Value);
                }
            }
            return null;
        }

        public static ParcelProfileResult ComputeParcelProfile(
            int baseP,
            double tBaseC,
            double tdBaseC,
            Func<double, double?> envTempAtPressure)
        {
            var res = new ParcelProfileResult();
            double spread = Math.Max(0.0, tBaseC - tdBaseC);
            double lclMeters = 125.0 * spread;
            double tLclC = tBaseC - 0.0098 * lclMeters;
            double pLcl = baseP * Math.Pow((tLclC + 273.15) / (tBaseC + 273.15), 3.5);
            pLcl = Math.Max(250.0, Math.Min(baseP, pLcl));

            res.LclMeters = Math.Round(lclMeters);
            res.LclHpa = Math.Round(pLcl);

            const double Rd = 287.05;
            const double Cp = 1004.0;
            const double Lv = 2.501e6;
            const double Eps = 0.622;

            double pCur = baseP;
            double tParcelC = tBaseC;
            res.ParcelCurvePT.Add(new KeyValuePair<double, double>(pCur, tParcelC));

            double dp = 10.0;
            double posCape = 0.0;
            double negCin = 0.0;
            double accumNeg = 0.0;
            bool foundLfc = false;
            double prevDiff = -999.0;

            while (pCur - dp >= 200.0)
            {
                double pNext = pCur - dp;
                double pMid = 0.5 * (pCur + pNext);
                double tParcelNextC;

                if (pNext >= pLcl)
                {
                    // Dry adiabatic ascent
                    tParcelNextC = (tBaseC + 273.15) * Math.Pow(pNext / baseP, 0.2857) - 273.15;
                }
                else
                {
                    double pStartMoist = Math.Min(pCur, pLcl);
                    double tStartC = (pCur > pLcl) ? tLclC : tParcelC;
                    double tK = tStartC + 273.15;
                    // Saturation vapor pressure (hPa) & mixing ratio
                    double es = 6.112 * Math.Exp((17.67 * tStartC) / (tStartC + 243.5));
                    double rs = Eps * es / Math.Max(10.0, pStartMoist - es);
                    // Moist adiabatic dT/dlnp
                    double numer = (Rd * tK + Lv * rs) / Cp;
                    double denom = 1.0 + (Lv * Lv * rs * Eps) / (Cp * Rd * tK * tK);
                    double dTdLnP = numer / denom;
                    double dLnP = Math.Log(pNext / pStartMoist); // negative
                    tParcelNextC = tStartC + dTdLnP * dLnP;
                }

                double tParcelMidC = 0.5 * (tParcelC + tParcelNextC);
                double? tEnvMidC = envTempAtPressure(pMid);
                if (tEnvMidC.HasValue)
                {
                    double diff = tParcelMidC - tEnvMidC.Value;
                    double dLnP = Math.Log(pCur / pNext); // positive
                    double dEnergy = Rd * diff * dLnP;

                    if (pMid <= pLcl + 5.0 && diff > 0.0)
                    {
                        if (!foundLfc)
                        {
                            foundLfc = true;
                            res.LfcHpa = Math.Round(pMid);
                            negCin = accumNeg; // CIN accumulated from surface up to LFC
                        }
                        posCape += dEnergy;
                    }
                    else if (!foundLfc && diff < 0.0)
                    {
                        accumNeg += dEnergy; // negative value
                    }

                    if (foundLfc && prevDiff > 0.0 && diff <= 0.0)
                    {
                        res.ElHpa = Math.Round(pMid);
                    }
                    prevDiff = diff;
                }

                pCur = pNext;
                tParcelC = tParcelNextC;
                res.ParcelCurvePT.Add(new KeyValuePair<double, double>(pCur, tParcelC));
            }

            if (foundLfc && !res.ElHpa.HasValue && prevDiff > 0.0)
                res.ElHpa = 200.0;

            res.ProfileCape = Math.Round(Math.Max(0.0, posCape), 0);
            res.ProfileCin = Math.Round(foundLfc ? negCin : accumNeg, 0);
            return res;
        }

        public static List<InversionLayer> DetectInversions(Func<int, double?> getTempAtLevel)
        {
            var list = new List<InversionLayer>();
            int i = 0;
            // Check from 1000 hPa up to 700 hPa (boundary-layer & subsidence inversions)
            while (i < Levels.Length - 1 && Levels[i] >= 700)
            {
                double? t1 = getTempAtLevel(Levels[i]);
                double? t2 = getTempAtLevel(Levels[i + 1]);
                if (t1.HasValue && t2.HasValue && t2.Value > t1.Value + 0.25)
                {
                    int baseP = Levels[i];
                    double baseT = t1.Value;
                    int topIdx = i + 1;
                    while (topIdx < Levels.Length - 1 && Levels[topIdx] >= 650)
                    {
                        double? tCur = getTempAtLevel(Levels[topIdx]);
                        double? tNext = getTempAtLevel(Levels[topIdx + 1]);
                        if (tCur.HasValue && tNext.HasValue && tNext.Value >= tCur.Value)
                            topIdx++;
                        else
                            break;
                    }
                    double topT = getTempAtLevel(Levels[topIdx]).Value;
                    list.Add(new InversionLayer
                    {
                        BaseHpa = baseP,
                        TopHpa = Levels[topIdx],
                        BaseTempC = baseT,
                        TopTempC = topT
                    });
                    i = topIdx;
                }
                else
                {
                    i++;
                }
            }
            return list;
        }

        public static double? ComputeVectorBulkShearMs(double? spdLowMs, double? dirLowDeg, double? spdHighMs, double? dirHighDeg)
        {
            if (!spdLowMs.HasValue || !spdHighMs.HasValue)
                return null;
            if (!dirLowDeg.HasValue || !dirHighDeg.HasValue)
                return Math.Abs(spdHighMs.Value - spdLowMs.Value);

            double r1 = dirLowDeg.Value * Math.PI / 180.0;
            double r2 = dirHighDeg.Value * Math.PI / 180.0;
            double u1 = -spdLowMs.Value * Math.Sin(r1);
            double v1 = -spdLowMs.Value * Math.Cos(r1);
            double u2 = -spdHighMs.Value * Math.Sin(r2);
            double v2 = -spdHighMs.Value * Math.Cos(r2);
            double du = u2 - u1;
            double dv = v2 - v1;
            return Math.Round(Math.Sqrt(du * du + dv * dv), 1);
        }

        private static int ApproxAltitudeMeters(double hpa)
        {
            return (int)Math.Round(44330.0 * (1.0 - Math.Pow(hpa / 1013.25, 0.1903)));
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            int w = _canvas.Width;
            int h = _canvas.Height;

            using (var titleFont = new Font("Segoe UI", 11.2f, FontStyle.Bold))
            using (var subNoteFont = new Font("Segoe UI", 8.8f, FontStyle.Bold))
            using (var axisFont = new Font("Segoe UI", 8.1f))
            using (var boxHeadFont = new Font("Segoe UI", 9.0f, FontStyle.Bold))
            using (var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var warnBrush = new SolidBrush(Color.FromArgb(180, 83, 9)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            {
                bool isEmagram = _chkEmagram.Checked;
                string diagType = isEmagram ? "Emagram" : "Skew-T / Log-P";
                string header = string.Format(
                    CultureInfo.InvariantCulture,
                    "Předpovědní termodiagram ({4}) — {0}  |  {1:0.00}° N, {2:0.00}° E ({3})",
                    _modelName, _lat, _lon, _regionCode, diagType);
                g.DrawString(header, titleFont, darkBrush, 20, 8);

                int topMargin = 40;
                if (!string.IsNullOrEmpty(_proxySourceNote))
                {
                    g.DrawString("ℹ " + _proxySourceNote, subNoteFont, warnBrush, 22, 29);
                    topMargin = 52;
                }

                if (!string.IsNullOrEmpty(_statusText) || _times.Count == 0)
                {
                    g.DrawString(_statusText ?? "Načítám...", titleFont, mutedBrush, 24, topMargin + 12);
                    return;
                }

                int windStaffWidth = 96;
                int rightPanelWidth = 305;
                Rectangle plot = new Rectangle(64, topMargin, w - 64 - windStaffWidth - rightPanelWidth - 18, h - topMargin - 48);
                if (plot.Width < 160 || plot.Height < 160) return;

                double logPMax = Math.Log10(1000.0);
                double logPMin = Math.Log10(200.0);
                float SkewFactor = isEmagram ? 0.0f : (0.55f * plot.Width / plot.Height);
                double minTempAxis = isEmagram ? -70.0 : -50.0;
                double maxTempAxis = 35.0;

                Func<double, float> pToY = p =>
                {
                    double frac = (logPMax - Math.Log10(p)) / (logPMax - logPMin);
                    return plot.Bottom - (float)(frac * plot.Height);
                };

                Func<double, float, float> tToX = (tempC, py) =>
                {
                    double baseFrac = (tempC - minTempAxis) / (maxTempAxis - minTempAxis);
                    float skewOffset = (plot.Bottom - py) * SkewFactor;
                    return plot.Left + (float)(baseFrac * plot.Width) + skewOffset;
                };

                int ti = Math.Max(0, Math.Min(_times.Count - 1, _trkTime.Value));
                var inversions = DetectInversions(p => GetLevelTemp(p, ti));

                int baseP = GetLevelTemp(975, ti).HasValue ? 975 : 1000;
                double? tLow = GetLevelTemp(baseP, ti);
                double? tdLow = GetLevelDewPoint(baseP, ti);
                ParcelProfileResult parcelRes = null;
                if (tLow.HasValue && tdLow.HasValue)
                {
                    parcelRes = ComputeParcelProfile(baseP, tLow.Value, tdLow.Value, p => InterpolateEnvTemp(p, ti));
                }

                Region prevClip = g.Clip;
                g.SetClip(plot);

                // Highlight detected inversion layers with warm amber band
                if (inversions.Count > 0)
                {
                    using (var invBrush = new SolidBrush(Color.FromArgb(46, 245, 158, 11)))
                    using (var invBorder = new Pen(Color.FromArgb(140, 217, 119, 6), 1f) { DashStyle = DashStyle.Dot })
                    {
                        foreach (var inv in inversions)
                        {
                            float yBase = pToY(inv.BaseHpa);
                            float yTop = pToY(inv.TopHpa);
                            RectangleF invRect = new RectangleF(plot.Left, yTop, plot.Width, Math.Max(2f, yBase - yTop));
                            g.FillRectangle(invBrush, invRect);
                            g.DrawLine(invBorder, plot.Left, yTop, plot.Right, yTop);
                            g.DrawString(
                                string.Format(CultureInfo.InvariantCulture, "Inverze +{0:0.0} °C", inv.DeltaTC),
                                axisFont, warnBrush, plot.Left + 6, yTop + 2);
                        }
                    }
                }

                // Dry adiabats background lines
                using (var adiabatPen = new Pen(Color.FromArgb(241, 245, 249), 1f) { DashStyle = DashStyle.Dot })
                {
                    for (int thetaC = -30; thetaC <= 80; thetaC += 15)
                    {
                        double thetaK = thetaC + 273.15;
                        var adPts = new List<PointF>();
                        for (int p = 1000; p >= 200; p -= 50)
                        {
                            double tK = thetaK * Math.Pow(p / 1000.0, 0.286);
                            float py = pToY(p);
                            adPts.Add(new PointF(tToX(tK - 273.15, py), py));
                        }
                        if (adPts.Count >= 2)
                            g.DrawLines(adiabatPen, adPts.ToArray());
                    }
                }

                // Skewed / straight isotherms
                using (var isoPen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                using (var zeroPen = new Pen(Color.FromArgb(59, 130, 246), 1.6f) { DashStyle = DashStyle.Dash })
                {
                    for (int t = -80; t <= 40; t += 10)
                    {
                        float xBot = tToX(t, plot.Bottom);
                        float xTop = tToX(t, plot.Top);
                        g.DrawLine(t == 0 ? zeroPen : isoPen, xBot, plot.Bottom, xTop, plot.Top);
                    }
                }

                // Horizontal isobars
                using (var barPen = new Pen(Color.FromArgb(203, 213, 225), 1f))
                {
                    foreach (int p in Levels)
                    {
                        float py = pToY(p);
                        g.DrawLine(barPen, plot.Left, py, plot.Right, py);
                    }
                }

                // Draw LCL / LFC / EL horizontal markers & Parcel curve
                if (_chkParcel.Checked && parcelRes != null && parcelRes.ParcelCurvePT.Count >= 2)
                {
                    var pPts = new List<PointF>(parcelRes.ParcelCurvePT.Count);
                    foreach (var kv in parcelRes.ParcelCurvePT)
                    {
                        float py = pToY(kv.Key);
                        pPts.Add(new PointF(tToX(kv.Value, py), py));
                    }
                    using (var parcelPen = new Pen(Color.FromArgb(147, 51, 234), 2.0f) { DashStyle = DashStyle.Dash })
                    {
                        g.DrawLines(parcelPen, pPts.ToArray());
                    }

                    DrawLevelTag(g, plot, pToY, parcelRes.LclHpa, "LCL", Color.FromArgb(37, 99, 235), axisFont);
                    DrawLevelTag(g, plot, pToY, parcelRes.LfcHpa, "LFC", Color.FromArgb(217, 119, 6), axisFont);
                    DrawLevelTag(g, plot, pToY, parcelRes.ElHpa, "EL", Color.FromArgb(147, 51, 234), axisFont);
                }

                var tPts = new List<PointF>();
                var tdPts = new List<PointF>();

                foreach (int p in Levels)
                {
                    double? temp = GetLevelTemp(p, ti);
                    if (!temp.HasValue) continue;

                    float py = pToY(p);
                    tPts.Add(new PointF(tToX(temp.Value, py), py));

                    double? td = GetLevelDewPoint(p, ti);
                    if (td.HasValue)
                        tdPts.Add(new PointF(tToX(td.Value, py), py));
                }

                if (tdPts.Count >= 2)
                {
                    using (var tdPen = new Pen(Color.FromArgb(16, 185, 129), 2.5f))
                        g.DrawLines(tdPen, tdPts.ToArray());
                }
                if (tPts.Count >= 2)
                {
                    using (var tPen = new Pen(Color.FromArgb(220, 38, 38), 2.6f))
                        g.DrawLines(tPen, tPts.ToArray());
                }

                g.Clip = prevClip;

                using (var borderPen = new Pen(Color.FromArgb(100, 116, 139), 1.2f))
                    g.DrawRectangle(borderPen, plot);

                // Pressure labels + vertical wind barb staff
                int[] labeledLevels = { 1000, 950, 900, 850, 800, 700, 600, 500, 400, 300, 200 };
                var labelSet = new HashSet<int>(labeledLevels);
                float barbAxisX = plot.Right + 32f;
                g.DrawString("Vítr (m/s)", axisFont, darkBrush, plot.Right + 8, plot.Top - 16);

                using (var staffGuidePen = new Pen(Color.FromArgb(226, 232, 240), 1f))
                using (var barbPen = new Pen(Color.FromArgb(30, 41, 59), 1.4f))
                using (var barbBrush = new SolidBrush(Color.FromArgb(30, 41, 59)))
                {
                    g.DrawLine(staffGuidePen, barbAxisX, plot.Top, barbAxisX, plot.Bottom);

                    foreach (int p in Levels)
                    {
                        if (!labelSet.Contains(p)) continue;
                        float py = pToY(p);
                        string pLbl = p + " hPa";
                        SizeF sz = g.MeasureString(pLbl, axisFont);
                        g.DrawString(pLbl, axisFont, mutedBrush, plot.Left - sz.Width - 6, py - sz.Height / 2f);

                        double? wMs = GetLevelWindMs(p, ti);
                        double? wDir = GetLevelWindDir(p, ti);
                        if (wMs.HasValue)
                        {
                            if (wDir.HasValue)
                                DrawMiniWindBarb(g, new PointF(barbAxisX, py), wMs.Value, wDir.Value, barbPen, barbBrush);
                            g.DrawString(
                                wMs.Value.ToString("0", CultureInfo.InvariantCulture),
                                axisFont, darkBrush, barbAxisX + 26f, py - sz.Height / 2f);
                        }
                    }
                }

                // Bottom temperature labels
                for (int t = -70; t <= 30; t += 10)
                {
                    float xBot = tToX(t, plot.Bottom);
                    if (xBot >= plot.Left && xBot <= plot.Right)
                        g.DrawString(t + "°C", axisFont, mutedBrush, xBot - 12, plot.Bottom + 4);
                }

                // Legend under diagram
                using (var redB = new SolidBrush(Color.FromArgb(220, 38, 38)))
                using (var greenB = new SolidBrush(Color.FromArgb(16, 185, 129)))
                using (var purpleB = new SolidBrush(Color.FromArgb(147, 51, 234)))
                {
                    int ly = plot.Bottom + 23;
                    g.FillRectangle(redB, plot.Left, ly + 5, 15, 4);
                    g.DrawString("T (°C)", axisFont, darkBrush, plot.Left + 19, ly);
                    g.FillRectangle(greenB, plot.Left + 74, ly + 5, 15, 4);
                    g.DrawString("Td (°C)", axisFont, darkBrush, plot.Left + 93, ly);
                    g.FillRectangle(purpleB, plot.Left + 152, ly + 5, 15, 4);
                    g.DrawString("Částice   |   Modrá: 0 °C   |   Žlutý pás: inverze", axisFont, darkBrush, plot.Left + 171, ly);
                }

                // Right-side Meteorological Indices Panel
                Rectangle idxRect = new Rectangle(plot.Right + windStaffWidth + 6, plot.Top, rightPanelWidth, plot.Height);
                DrawIndicesPanel(g, idxRect, ti, baseP, parcelRes, inversions, boxHeadFont, axisFont, darkBrush, mutedBrush);
            }
        }

        private static void DrawLevelTag(Graphics g, Rectangle plot, Func<double, float> pToY, double? hpa, string tag, Color color, Font font)
        {
            if (!hpa.HasValue || hpa.Value < 200 || hpa.Value > 1000) return;
            float py = pToY(hpa.Value);
            using (var pen = new Pen(Color.FromArgb(170, color), 1.1f) { DashStyle = DashStyle.DashDot })
            using (var br = new SolidBrush(color))
            {
                g.DrawLine(pen, plot.Right - 65, py, plot.Right, py);
                g.DrawString(tag, font, br, plot.Right - 36, py - 14);
            }
        }

        private static void DrawMiniWindBarb(Graphics g, PointF origin, double speedMs, double dirDeg, Pen pen, Brush brush)
        {
            double knots = speedMs * 1.94384;
            int roundedKt = (int)(Math.Round(knots / 5.0) * 5);
            if (roundedKt < 3)
            {
                g.DrawEllipse(pen, origin.X - 3f, origin.Y - 3f, 6f, 6f);
                return;
            }

            double rad = dirDeg * Math.PI / 180.0;
            float ux = (float)Math.Sin(rad);
            float uy = -(float)Math.Cos(rad);
            float px = (float)Math.Cos(rad);
            float py = (float)Math.Sin(rad);

            float staffLen = 20f;
            PointF tip = new PointF(origin.X + ux * staffLen, origin.Y + uy * staffLen);
            g.DrawLine(pen, origin, tip);
            g.FillEllipse(brush, origin.X - 2f, origin.Y - 2f, 4f, 4f);

            int rem = roundedKt;
            float pos = staffLen;
            while (rem >= 50 && pos > 5f)
            {
                PointF p1 = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF p2 = new PointF(origin.X + ux * (pos - 5f), origin.Y + uy * (pos - 5f));
                PointF pApex = new PointF(p1.X + px * 8f, p1.Y + py * 8f);
                g.FillPolygon(brush, new PointF[] { p1, p2, pApex });
                rem -= 50;
                pos -= 6f;
            }
            while (rem >= 10 && pos > 3f)
            {
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 7.5f + ux * 1.8f, pBase.Y + py * 7.5f + uy * 1.8f);
                g.DrawLine(pen, pBase, pEnd);
                rem -= 10;
                pos -= 3.5f;
            }
            if (rem >= 5 && pos > 2f)
            {
                if (roundedKt == 5) pos = staffLen - 3.5f;
                PointF pBase = new PointF(origin.X + ux * pos, origin.Y + uy * pos);
                PointF pEnd = new PointF(pBase.X + px * 4.2f + ux * 1.0f, pBase.Y + py * 4.2f + uy * 1.0f);
                g.DrawLine(pen, pBase, pEnd);
            }
        }

        private void DrawIndicesPanel(
            Graphics g,
            Rectangle rect,
            int ti,
            int baseP,
            ParcelProfileResult parcelRes,
            List<InversionLayer> inversions,
            Font headFont,
            Font bodyFont,
            Brush darkBrush,
            Brush mutedBrush)
        {
            if (rect.Width < 140) return;

            using (var panelBg = new SolidBrush(Color.FromArgb(248, 250, 252)))
            using (var panelBorder = new Pen(Color.FromArgb(203, 213, 225), 1f))
            {
                g.FillRectangle(panelBg, rect);
                g.DrawRectangle(panelBorder, rect);
            }

            int x = rect.Left + 10;
            int y = rect.Top + 8;
            g.DrawString("Konvekce, střih větru a inverze", headFont, darkBrush, x, y);
            y += 22;

            double? t850 = GetLevelTemp(850, ti);
            double? td850 = GetLevelDewPoint(850, ti);
            double? t700 = GetLevelTemp(700, ti);
            double? td700 = GetLevelDewPoint(700, ti);
            double? t500 = GetLevelTemp(500, ti);

            // 1. CAPE + CIN
            double? modelCape = (_capeSeries != null && ti < _capeSeries.Length) ? _capeSeries[ti] : null;
            double? modelCin = (_cinSeries != null && ti < _cinSeries.Length) ? _cinSeries[ti] : null;
            double effCape = modelCape ?? (parcelRes != null ? parcelRes.ProfileCape : 0.0);
            double? effCin = modelCin ?? (parcelRes != null ? (double?)parcelRes.ProfileCin : null);

            string capeCinVal = string.Format(
                CultureInfo.InvariantCulture,
                "{0:0} / {1} J/kg",
                effCape,
                effCin.HasValue ? effCin.Value.ToString("0", CultureInfo.InvariantCulture) : "—");
            string capeCinDesc = effCin.HasValue && effCin.Value < -100
                ? "Silná zádržná vrstva (CIN < −100)"
                : (effCape >= 1000 ? "Výrazná konvekční energie" : "Model / profil CAPE a CIN");
            DrawIndexRow(g, x, ref y, "CAPE / CIN:", capeCinVal, capeCinDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 2. LCL / LFC / EL
            string lclStr = (parcelRes != null && parcelRes.LclHpa.HasValue)
                ? string.Format(CultureInfo.InvariantCulture, "{0:0} hPa (~{1:0} m)", parcelRes.LclHpa.Value, parcelRes.LclMeters ?? 0)
                : "N/A";
            string lfcElDesc = (parcelRes != null && parcelRes.LfcHpa.HasValue)
                ? string.Format(
                    CultureInfo.InvariantCulture,
                    "LFC: {0:0} hPa  |  EL: {1}",
                    parcelRes.LfcHpa.Value,
                    parcelRes.ElHpa.HasValue ? (parcelRes.ElHpa.Value.ToString("0", CultureInfo.InvariantCulture) + " hPa") : "—")
                : "Bez hladiny volné konvekce (LFC)";
            DrawIndexRow(g, x, ref y, "Hladina LCL:", lclStr, lfcElDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 3. Wind Shear 0-1 km & 0-6 km
            int p1km = GetLevelWindMs(850, ti).HasValue ? 850 : 900;
            double? shear01 = ComputeVectorBulkShearMs(
                GetLevelWindMs(baseP, ti), GetLevelWindDir(baseP, ti),
                GetLevelWindMs(p1km, ti), GetLevelWindDir(p1km, ti));
            double? shear06 = ComputeVectorBulkShearMs(
                GetLevelWindMs(baseP, ti), GetLevelWindDir(baseP, ti),
                GetLevelWindMs(500, ti), GetLevelWindDir(500, ti));

            string shearVal = string.Format(
                CultureInfo.InvariantCulture,
                "{0} / {1} m/s",
                shear01.HasValue ? shear01.Value.ToString("0.0", CultureInfo.InvariantCulture) : "—",
                shear06.HasValue ? shear06.Value.ToString("0.0", CultureInfo.InvariantCulture) : "—");
            string shearDesc = "Vektorový střih přízemí–850 / 500 hPa";
            if (shear06.HasValue)
            {
                if (shear06.Value >= 20.0) shearDesc = "Silný střih (≥20 m/s — riziko supercel)";
                else if (shear06.Value >= 12.0) shearDesc = "Střední střih (12–20 m/s — multicely)";
                else shearDesc = "Slabý střih (<12 m/s — pulzní bouřky)";
            }
            DrawIndexRow(g, x, ref y, "Střih 0–1 / 0–6 km:", shearVal, shearDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 4. Temperature Inversion
            string invVal = "Žádná";
            string invDesc = "Klesající teplota s výškou (1000–700 hPa)";
            if (inversions != null && inversions.Count > 0)
            {
                InversionLayer best = inversions[0];
                foreach (var inv in inversions)
                    if (inv.DeltaTC > best.DeltaTC) best = inv;

                invVal = string.Format(CultureInfo.InvariantCulture, "+{0:0.0} °C ({1}–{2} hPa)", best.DeltaTC, best.BaseHpa, best.TopHpa);
                invDesc = string.Format(
                    CultureInfo.InvariantCulture,
                    "Základna ~{0} m, horní hr. ~{1} m n. m.",
                    ApproxAltitudeMeters(best.BaseHpa), ApproxAltitudeMeters(best.TopHpa));
            }
            DrawIndexRow(g, x, ref y, "Teplotní inverze:", invVal, invDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 5. K-Index & Total Totals
            string kiTtVal = "N/A";
            string kiTtDesc = "";
            if (t850.HasValue && t500.HasValue && td850.HasValue)
            {
                double tt = (t850.Value - t500.Value) + (td850.Value - t500.Value);
                if (t700.HasValue && td700.HasValue)
                {
                    double ki = (t850.Value - t500.Value) + td850.Value - (t700.Value - td700.Value);
                    kiTtVal = string.Format(CultureInfo.InvariantCulture, "KI {0:0.0} °C  |  TT {1:0.0}", ki, tt);
                    kiTtDesc = ki >= 30 ? "Vysoký bouřkový potenciál" : (ki >= 20 ? "Možné ojedinělé bouřky" : "Nízký potenciál bouřek");
                }
                else
                {
                    kiTtVal = string.Format(CultureInfo.InvariantCulture, "TT {0:0.0}", tt);
                }
            }
            DrawIndexRow(g, x, ref y, "K-Index / TT:", kiTtVal, kiTtDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 6. Lifted Index (LI)
            string liStr = "N/A";
            string liDesc = "";
            if (t500.HasValue && parcelRes != null && parcelRes.ParcelCurvePT.Count > 0)
            {
                double? tP500 = null;
                foreach (var kv in parcelRes.ParcelCurvePT)
                {
                    if (Math.Abs(kv.Key - 500.0) < 6.0) { tP500 = kv.Value; break; }
                }
                if (tP500.HasValue)
                {
                    double li = t500.Value - tP500.Value;
                    liStr = li.ToString("0.0", CultureInfo.InvariantCulture) + " K";
                    liDesc = li <= -4 ? "Silná instabilita (LI ≤ −4)" : (li <= 0 ? "Mírná instabilita" : "Stabilní zvrstvení");
                }
            }
            DrawIndexRow(g, x, ref y, "Lifted Index (LI):", liStr, liDesc, headFont, bodyFont, darkBrush, mutedBrush);

            // 7. Freezing level height + T850/T500
            string frzStr = (_freezingSeries != null && ti < _freezingSeries.Length && _freezingSeries[ti].HasValue)
                ? _freezingSeries[ti].Value.ToString("0", CultureInfo.InvariantCulture) + " m n. m."
                : "N/A";
            string tSum = string.Format(
                CultureInfo.InvariantCulture,
                "T850: {0}  |  T500: {1}",
                t850.HasValue ? (t850.Value.ToString("0.0", CultureInfo.InvariantCulture) + " °C") : "—",
                t500.HasValue ? (t500.Value.ToString("0.0", CultureInfo.InvariantCulture) + " °C") : "—");
            DrawIndexRow(g, x, ref y, "Hladina 0 °C:", frzStr, tSum, headFont, bodyFont, darkBrush, mutedBrush);
        }

        private static void DrawIndexRow(
            Graphics g, int x, ref int y,
            string label, string val, string desc,
            Font headFont, Font bodyFont, Brush darkBrush, Brush mutedBrush)
        {
            g.DrawString(label, bodyFont, mutedBrush, x, y);
            g.DrawString(val, headFont, darkBrush, x + 108, y - 1);
            y += 17;
            if (!string.IsNullOrEmpty(desc))
            {
                g.DrawString(desc, bodyFont, mutedBrush, x + 4, y);
                y += 19;
            }
            else
            {
                y += 7;
            }
        }
    }
}
