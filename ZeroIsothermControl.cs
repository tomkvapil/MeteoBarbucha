using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class ZeroIsothermStepInfo
    {
        public double? ZeroTempHpa;
        public double? ZeroTempMeters;
        public bool HasWarmNoseAloft;
        public double? WetBulbZeroHpa;
        public double? WetBulbZeroMeters;
        public double? CclHpa;
        public double? CclMeters;
        public double? ConvectiveTempC;
    }

    public static class ZeroIsothermPhysics
    {
        public static readonly int[] Levels = { 1000, 975, 950, 925, 900, 850, 800, 700, 600, 500 };

        private const double Cp = 1004.0;
        private const double Lv = 2.501e6;
        private const double Eps = 0.622;

        public static double SaturationVaporPressureHpa(double tempC)
        {
            return 6.112 * Math.Exp((17.67 * tempC) / (tempC + 243.5));
        }

        public static double DewPointFromVaporPressure(double eHpa)
        {
            double clamped = Math.Max(0.01, eHpa);
            double lnRatio = Math.Log(clamped / 6.112);
            return (243.5 * lnRatio) / (17.67 - lnRatio);
        }

        /// <summary>
        /// Exact isobaric wet-bulb temperature Tw (°C) at pressure pHpa (hPa)
        /// by solving e_s(Tw) + (Cp * p / (Eps * Lv)) * (Tw - T) = (RH / 100) * e_s(T).
        /// </summary>
        public static double ComputeIsobaricWetBulbC(double tempC, double rhPct, double pHpa)
        {
            double rh = Math.Max(1.0, Math.Min(100.0, rhPct));
            if (rh >= 99.9) return tempC;

            double es = SaturationVaporPressureHpa(tempC);
            double e = (rh / 100.0) * es;
            double td = DewPointFromVaporPressure(e);
            double gamma = (Cp * Math.Max(100.0, pHpa)) / (Eps * Lv);

            double lo = td - 0.5;
            double hi = tempC + 0.5;
            for (int iter = 0; iter < 28; iter++)
            {
                double mid = 0.5 * (lo + hi);
                double f = SaturationVaporPressureHpa(mid) + gamma * (mid - tempC) - e;
                if (f > 0.0)
                    hi = mid;
                else
                    lo = mid;
            }
            return 0.5 * (lo + hi);
        }

        /// <summary>
        /// Computes saturation mixing ratio r (kg/kg) at dewpoint tdC and pressure pHpa.
        /// </summary>
        public static double MixingRatioFromDewPoint(double tdC, double pHpa)
        {
            double e = SaturationVaporPressureHpa(tdC);
            double denom = Math.Max(10.0, pHpa - e);
            return Eps * e / denom;
        }

        /// <summary>
        /// Saturation temperature (°C) along constant mixing ratio line r at pressure pHpa.
        /// </summary>
        public static double SaturationTempForMixingRatio(double mixingRatio, double pHpa)
        {
            double e = (mixingRatio * pHpa) / (Eps + mixingRatio);
            return DewPointFromVaporPressure(e);
        }

        /// <summary>
        /// Finds the highest (lowest-pressure) 0 °C crossing in a vertical profile between 1000 and 500 hPa,
        /// and flags whether an elevated warm nose (> 0 °C above a sub-freezing lower layer) exists.
        /// </summary>
        public static double? FindPrimaryZeroCrossingHpa(
            Func<int, double?> getValAtLevel,
            out bool hasWarmNoseAloft)
        {
            hasWarmNoseAloft = false;
            var validP = new List<int>(Levels.Length);
            var validV = new List<double>(Levels.Length);
            for (int i = 0; i < Levels.Length; i++)
            {
                double? v = getValAtLevel(Levels[i]);
                if (v.HasValue)
                {
                    validP.Add(Levels[i]);
                    validV.Add(v.Value);
                }
            }
            if (validP.Count < 2)
                return null;

            bool lowestIsFreezing = validV[0] <= 0.0;
            double? primaryZeroP = null;

            for (int i = 0; i < validP.Count - 1; i++)
            {
                double v1 = validV[i];
                double v2 = validV[i + 1];
                int p1 = validP[i];
                int p2 = validP[i + 1];

                if (lowestIsFreezing && (v1 > 0.1 || v2 > 0.1))
                    hasWarmNoseAloft = true;

                if (v1 > 0.0 && v2 <= 0.0)
                {
                    double frac = v1 / (v1 - v2);
                    double logP = Math.Log(p1) + frac * (Math.Log(p2) - Math.Log(p1));
                    primaryZeroP = Math.Exp(logP);
                }
                else if (v1 <= 0.0 && v2 > 0.0)
                {
                    hasWarmNoseAloft = true;
                }
            }

            if (!primaryZeroP.HasValue)
            {
                if (validV[validV.Count - 1] > 0.0)
                    return 500.0;
                return null; // Entire column <= 0 °C
            }

            return primaryZeroP;
        }

        /// <summary>
        /// Computes the Convective Condensation Level (CCL) as the intersection of the
        /// surface/boundary-layer constant mixing-ratio line with the environmental T(p) curve,
        /// plus the convective temperature Tc (°C) obtained by dry-adiabatic descent to surface pressure.
        /// </summary>
        public static double? ComputeCclHpa(
            double surfacePressureHpa,
            double surfaceTdC,
            Func<double, double?> envTempAtPressure,
            out double? convectiveTempC)
        {
            convectiveTempC = null;
            double pSurf = Math.Max(700.0, Math.Min(1040.0, surfacePressureHpa));
            double r0 = MixingRatioFromDewPoint(surfaceTdC, pSurf);

            double pStart = Math.Min(1000.0, pSurf);
            double? prevDiff = null;
            double prevP = pStart;

            for (double p = pStart; p >= 500.0; p -= 5.0)
            {
                double? tEnv = envTempAtPressure(p);
                if (!tEnv.HasValue) continue;

                double tSat = SaturationTempForMixingRatio(r0, p);
                double diff = tEnv.Value - tSat; // positive when unsaturated; <= 0 at/above CCL

                if (diff <= 0.0)
                {
                    double cclP = p;
                    double cclT = tSat;
                    if (prevDiff.HasValue && prevDiff.Value > 0.0 && prevDiff.Value - diff > 1e-6)
                    {
                        double frac = prevDiff.Value / (prevDiff.Value - diff);
                        cclP = prevP + frac * (p - prevP);
                        cclT = SaturationTempForMixingRatio(r0, cclP);
                    }
                    double tcK = (cclT + 273.15) * Math.Pow(pSurf / cclP, 0.2857);
                    convectiveTempC = tcK - 273.15;
                    return cclP;
                }

                prevDiff = diff;
                prevP = p;
            }

            return null;
        }

        public static int ApproxAltitudeMeters(double hpa)
        {
            return (int)Math.Round(44330.0 * (1.0 - Math.Pow(hpa / 1013.25, 0.1903)));
        }
    }

    public class ZeroIsothermView : UserControl
    {
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");
        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(24) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        private readonly ForecastResult _result;
        private readonly GeoGridPoint _point;
        private readonly string _regionCode;

        private readonly ComboBox _cmbModel;
        private readonly CheckBox _chkZeroIso;
        private readonly CheckBox _chkWetBulb;
        private readonly CheckBox _chkCcl;
        private readonly Button _btnSounding;
        private readonly Panel _canvas;

        private CancellationTokenSource _loadCts;
        private string _loadedModelKey;
        private string _activeModelLabel;
        private string _proxySourceNote;
        private string _validityRangeNote;
        private string _statusText = "Načítám výškový profil nulové izotermy (1000–500 hPa)...";

        private readonly List<string> _times = new List<string>();
        private readonly Dictionary<int, double?[]> _tempByLevel = new Dictionary<int, double?[]>();
        private readonly Dictionary<int, double?[]> _twByLevel = new Dictionary<int, double?[]>();
        private readonly Dictionary<int, double?[]> _gphByLevel = new Dictionary<int, double?[]>();
        private double?[] _surfacePressure;
        private double?[] _surfaceTd;
        private double?[] _freezingLevel;
        private ZeroIsothermStepInfo[] _stepInfo;

        private Bitmap _cachedFieldBmp;
        private int _cachedFieldW;
        private int _cachedFieldH;
        private int _dataVersion;
        private int _cachedFieldVersion = -1;

        private int _hoverStepIdx = -1;
        private Point _hoverMousePt;

        public ZeroIsothermView(ForecastResult result, GeoGridPoint point, string regionCode)
        {
            _result = result;
            _point = point;
            _regionCode = regionCode;
            Dock = DockStyle.Fill;
            BackColor = Color.White;

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 42,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(10, 6, 10, 6)
            };

            var lblMod = new Label
            {
                Text = "Model:",
                Location = new Point(10, 12),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold)
            };

            _cmbModel = new ComboBox
            {
                Location = new Point(60, 8),
                Width = 190,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            if (result != null && result.Models != null)
            {
                foreach (var m in result.Models)
                    _cmbModel.Items.Add(m);
                if (_cmbModel.Items.Count > 0)
                    _cmbModel.SelectedIndex = 0;
            }
            _cmbModel.SelectedIndexChanged += async (s, e) => await LoadSelectedModelAsync(true);

            _chkZeroIso = new CheckBox
            {
                Text = "T = 0 °C (vrstva)",
                Checked = true,
                Location = new Point(262, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 64, 175),
                Cursor = Cursors.Hand
            };
            _chkZeroIso.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkWetBulb = new CheckBox
            {
                Text = "Tw = 0 °C (vlhká t.)",
                Checked = true,
                Location = new Point(394, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                ForeColor = Color.FromArgb(5, 150, 105),
                Cursor = Cursors.Hand
            };
            _chkWetBulb.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkCcl = new CheckBox
            {
                Text = "CCL (konv. kondenz.)",
                Checked = true,
                Location = new Point(544, 11),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                ForeColor = Color.FromArgb(147, 51, 234),
                Cursor = Cursors.Hand
            };
            _chkCcl.CheckedChanged += (s, e) => _canvas.Invalidate();

            _btnSounding = new Button
            {
                Text = "🌡 Termodiagram",
                Location = new Point(718, 7),
                Size = new Size(134, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                Enabled = _cmbModel.Items.Count > 0,
                Cursor = Cursors.Hand
            };
            _btnSounding.FlatAppearance.BorderSize = 0;
            _btnSounding.Click += (s, e) =>
            {
                var sel = _cmbModel.SelectedItem as WeatherModelInfo;
                if (sel == null) return;
                using (var dlg = new ThermodiagramDialog(_result, _point, _regionCode, sel.DisplayName, sel.Id))
                    dlg.ShowDialog(FindForm());
            };

            topBar.Controls.AddRange(new Control[] { lblMod, _cmbModel, _chkZeroIso, _chkWetBulb, _chkCcl, _btnSounding });

            _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _canvas, new object[] { true });
            _canvas.Paint += OnCanvasPaint;
            _canvas.Resize += (s, e) => _canvas.Invalidate();
            _canvas.MouseMove += OnCanvasMouseMove;
            _canvas.MouseLeave += (s, e) => { _hoverStepIdx = -1; _canvas.Invalidate(); };

            Controls.Add(_canvas);
            Controls.Add(topBar);
        }

        public async Task EnsureLoadedAsync()
        {
            await LoadSelectedModelAsync(false);
        }

        public void SelectModelById(string modelId)
        {
            if (string.IsNullOrEmpty(modelId)) return;
            for (int i = 0; i < _cmbModel.Items.Count; i++)
            {
                var m = _cmbModel.Items[i] as WeatherModelInfo;
                if (m != null && m.Id == modelId)
                {
                    if (_cmbModel.SelectedIndex != i)
                        _cmbModel.SelectedIndex = i;
                    break;
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelPendingLoad();
                DisposeCachedField();
            }
            base.Dispose(disposing);
        }

        private void CancelPendingLoad()
        {
            var cts = _loadCts;
            _loadCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private void DisposeCachedField()
        {
            if (_cachedFieldBmp != null)
            {
                try { _cachedFieldBmp.Dispose(); } catch { }
                _cachedFieldBmp = null;
            }
        }

        private static string ResolveApiModel(string modelKey, out string proxyNote)
        {
            if (modelKey == "chmi_aladin_cz_1km")
            {
                proxyNote = "Zdroj hladin: ALADIN Central Europe 2 km";
                return "chmi_aladin_central_europe_2km";
            }
            if (modelKey == "brightsky_dwd")
            {
                proxyNote = "Zástupný profil: DWD ICON-EU";
                return "icon_eu";
            }
            if (modelKey == "metno_seamless")
            {
                proxyNote = "Zástupný profil: ECMWF IFS 0.25°";
                return "ecmwf_ifs025";
            }
            if (string.IsNullOrEmpty(modelKey) || modelKey.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase) || EnsembleStats.IsSummaryMapKey(modelKey))
            {
                proxyNote = "Zástupný profil: ECMWF IFS 0.25°";
                return "ecmwf_ifs025";
            }
            proxyNote = null;
            return modelKey;
        }

        private static int GetHorizonDays(string apiModelId, ForecastResult res)
        {
            int req = res != null ? res.ForecastDays : 5;
            if (CzechData.IsGlobalModel(apiModelId))
                return Math.Max(7, Math.Min(10, Math.Max(req, 7)));
            if (apiModelId == "icon_eu" || apiModelId == "meteofrance_arpege_europe")
                return 6;
            return Math.Max(4, Math.Min(5, req));
        }

        private async Task LoadSelectedModelAsync(bool forceReload)
        {
            var sel = _cmbModel.SelectedItem as WeatherModelInfo;
            if (sel == null)
            {
                _statusText = "Žádný model k zobrazení.";
                _canvas.Invalidate();
                return;
            }
            if (!forceReload && _loadedModelKey == sel.Id && _times.Count > 0)
                return;

            CancelPendingLoad();
            var myCts = new CancellationTokenSource();
            _loadCts = myCts;
            var ct = myCts.Token;

            string proxyNote;
            string apiModelId = ResolveApiModel(sel.Id, out proxyNote);
            _proxySourceNote = proxyNote;
            _activeModelLabel = EnsembleStats.FormatModelNameWithRun(_result, sel.Id, sel.DisplayName, true);
            _statusText = "Stahuji hladiny 1000–500 hPa pro " + _activeModelLabel + "...";
            _canvas.Invalidate();

            try
            {
                var vars = new List<string> { "temperature_2m", "dew_point_2m", "surface_pressure", "freezing_level_height" };
                foreach (int p in ZeroIsothermPhysics.Levels)
                {
                    vars.Add("temperature_" + p + "hPa");
                    vars.Add("relative_humidity_" + p + "hPa");
                    vars.Add("geopotential_height_" + p + "hPa");
                }

                int days = GetHorizonDays(apiModelId, _result);
                string query = string.Format(
                    CultureInfo.InvariantCulture,
                    "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                    _point.Latitude, _point.Longitude, string.Join(",", vars), apiModelId, days);

                var saved = SettingsManager.Load();
                string url = WeatherService.BuildOpenMeteoForecastUrl(query, saved != null ? saved.OpenMeteoCustomKeyOrUrl : null);

                string json = DiskCache.TryGet(url);
                if (string.IsNullOrEmpty(json))
                {
                    try
                    {
                        using (var resp = await _http.GetAsync(url, ct))
                        {
                            resp.EnsureSuccessStatusCode();
                            json = await resp.Content.ReadAsStringAsync();
                        }
                        DiskCache.Put(url, json);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch
                    {
                        DateTime staleAt;
                        json = DiskCache.TryGetStale(url, out staleAt);
                        if (string.IsNullOrEmpty(json))
                            throw;
                    }
                }

                if (ct.IsCancellationRequested || IsDisposed || Disposing)
                    return;

                ParseAndCompute(json, apiModelId);
                _loadedModelKey = sel.Id;
                _statusText = null;
                _dataVersion++;
                _canvas.Invalidate();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    _statusText = "Profil nulové izotermy nelze načíst: " + ex.Message;
                    _canvas.Invalidate();
                }
            }
        }

        private void ParseAndCompute(string json, string apiModelId)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("hourly"))
                throw new Exception("Model neposkytuje výškové hladiny 1000–500 hPa.");

            var hourly = root["hourly"] as Dictionary<string, object>;
            var timeArr = hourly["time"] as object[];
            if (timeArr == null || timeArr.Length == 0)
                throw new Exception("Chybí časová osa výškového profilu.");

            _times.Clear();
            foreach (var t in timeArr)
                _times.Add(Convert.ToString(t, CultureInfo.InvariantCulture));

            _surfacePressure = ParseArray(hourly, "surface_pressure", apiModelId);
            _surfaceTd = ParseArray(hourly, "dew_point_2m", apiModelId);
            _freezingLevel = ParseArray(hourly, "freezing_level_height", apiModelId);

            var rhByLevel = new Dictionary<int, double?[]>();
            _tempByLevel.Clear();
            _twByLevel.Clear();
            _gphByLevel.Clear();

            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                _tempByLevel[p] = ParseArray(hourly, "temperature_" + p + "hPa", apiModelId);
                rhByLevel[p] = ParseArray(hourly, "relative_humidity_" + p + "hPa", apiModelId);
                _gphByLevel[p] = ParseArray(hourly, "geopotential_height_" + p + "hPa", apiModelId);
            }

            // Trim trailing hours without valid upper-air levels
            int lastValid = -1;
            for (int ti = _times.Count - 1; ti >= 0; ti--)
            {
                int cnt = 0;
                foreach (int p in ZeroIsothermPhysics.Levels)
                    if (GetSeriesVal(_tempByLevel, p, ti).HasValue) cnt++;
                if (cnt >= 2)
                {
                    lastValid = ti;
                    break;
                }
            }
            if (lastValid < 1)
                throw new Exception("Model nemá dostatek platných výškových dat.");
            if (lastValid + 1 < _times.Count)
                _times.RemoveRange(lastValid + 1, _times.Count - (lastValid + 1));

            int nSteps = _times.Count;
            foreach (int p in ZeroIsothermPhysics.Levels)
            {
                var twArr = new double?[nSteps];
                for (int ti = 0; ti < nSteps; ti++)
                {
                    double? t = GetSeriesVal(_tempByLevel, p, ti);
                    double? rh = GetSeriesVal(rhByLevel, p, ti);
                    if (t.HasValue && rh.HasValue)
                        twArr[ti] = ZeroIsothermPhysics.ComputeIsobaricWetBulbC(t.Value, rh.Value, p);
                }
                _twByLevel[p] = twArr;
            }

            _stepInfo = new ZeroIsothermStepInfo[nSteps];
            for (int ti = 0; ti < nSteps; ti++)
            {
                var info = new ZeroIsothermStepInfo();
                int stepIdx = ti;

                bool warmNose;
                info.ZeroTempHpa = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(
                    p => GetSeriesVal(_tempByLevel, p, stepIdx), out warmNose);
                info.HasWarmNoseAloft = warmNose;
                if (info.ZeroTempHpa.HasValue)
                    info.ZeroTempMeters = InterpolateAltitudeMeters(info.ZeroTempHpa.Value, stepIdx);
                else if (_freezingLevel != null && stepIdx < _freezingLevel.Length && _freezingLevel[stepIdx].HasValue)
                    info.ZeroTempMeters = _freezingLevel[stepIdx].Value;

                bool twWarmNose;
                info.WetBulbZeroHpa = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(
                    p => GetSeriesVal(_twByLevel, p, stepIdx), out twWarmNose);
                if (info.WetBulbZeroHpa.HasValue)
                    info.WetBulbZeroMeters = InterpolateAltitudeMeters(info.WetBulbZeroHpa.Value, stepIdx);

                double? pSurf = (_surfacePressure != null && stepIdx < _surfacePressure.Length) ? _surfacePressure[stepIdx] : null;
                double? tdSurf = (_surfaceTd != null && stepIdx < _surfaceTd.Length) ? _surfaceTd[stepIdx] : null;
                if (!tdSurf.HasValue)
                {
                    double? t1000 = GetSeriesVal(_tempByLevel, 975, stepIdx) ?? GetSeriesVal(_tempByLevel, 1000, stepIdx);
                    double? rh1000 = GetSeriesVal(rhByLevel, 975, stepIdx) ?? GetSeriesVal(rhByLevel, 1000, stepIdx);
                    if (t1000.HasValue && rh1000.HasValue)
                        tdSurf = ThermodiagramDialog.ComputeDewPoint(t1000.Value, rh1000.Value);
                }
                if (tdSurf.HasValue)
                {
                    double? tc;
                    info.CclHpa = ZeroIsothermPhysics.ComputeCclHpa(
                        pSurf ?? 985.0,
                        tdSurf.Value,
                        p => InterpolateLevelValue(_tempByLevel, p, stepIdx),
                        out tc);
                    info.ConvectiveTempC = tc;
                    if (info.CclHpa.HasValue)
                        info.CclMeters = InterpolateAltitudeMeters(info.CclHpa.Value, stepIdx);
                }

                _stepInfo[ti] = info;
            }

            DateTime dt0, dt1;
            bool ok0 = DateTime.TryParse(_times[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt0);
            bool ok1 = DateTime.TryParse(_times[nSteps - 1], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt1);
            if (ok0 && ok1)
            {
                int spanH = Math.Max(1, (int)Math.Round((dt1 - dt0).TotalHours) + 1);
                _validityRangeNote = string.Format(
                    CsCz,
                    "Platnost: {0:dd.MM. HH:mm} – {1:dd.MM. HH:mm} ({2} h / {3:0.0} dnů)",
                    dt0, dt1, spanH, spanH / 24.0);
            }
            else
            {
                _validityRangeNote = null;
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

        private static double? GetSeriesVal(Dictionary<int, double?[]> map, int p, int ti)
        {
            double?[] arr;
            if (map.TryGetValue(p, out arr) && arr != null && ti >= 0 && ti < arr.Length)
                return arr[ti];
            return null;
        }

        private double? InterpolateLevelValue(Dictionary<int, double?[]> map, double pTarget, int ti)
        {
            int[] lvls = ZeroIsothermPhysics.Levels;
            if (pTarget >= lvls[0]) return GetSeriesVal(map, lvls[0], ti);
            if (pTarget <= lvls[lvls.Length - 1]) return GetSeriesVal(map, lvls[lvls.Length - 1], ti);

            for (int i = 0; i < lvls.Length - 1; i++)
            {
                int p1 = lvls[i];
                int p2 = lvls[i + 1];
                if (pTarget <= p1 && pTarget >= p2)
                {
                    double? v1 = GetSeriesVal(map, p1, ti);
                    double? v2 = GetSeriesVal(map, p2, ti);
                    if (!v1.HasValue || !v2.HasValue) return v1 ?? v2;
                    double frac = (Math.Log(p1) - Math.Log(pTarget)) / (Math.Log(p1) - Math.Log(p2));
                    return v1.Value + frac * (v2.Value - v1.Value);
                }
            }
            return null;
        }

        private double InterpolateAltitudeMeters(double pTarget, int ti)
        {
            double? gph = InterpolateLevelValue(_gphByLevel, pTarget, ti);
            if (gph.HasValue) return Math.Round(gph.Value);
            return ZeroIsothermPhysics.ApproxAltitudeMeters(pTarget);
        }

        private int GetRepresentativeAltitudeMeters(int p)
        {
            double?[] arr;
            if (_gphByLevel.TryGetValue(p, out arr) && arr != null)
            {
                double sum = 0;
                int cnt = 0;
                for (int i = 0; i < Math.Min(_times.Count, arr.Length); i++)
                {
                    if (arr[i].HasValue) { sum += arr[i].Value; cnt++; }
                }
                if (cnt > 0) return (int)Math.Round(sum / cnt);
            }
            return ZeroIsothermPhysics.ApproxAltitudeMeters(p);
        }

        private Rectangle GetPlotRect()
        {
            int w = _canvas.Width;
            int h = _canvas.Height;
            int top = string.IsNullOrEmpty(_validityRangeNote) && string.IsNullOrEmpty(_proxySourceNote) ? 46 : 58;
            return new Rectangle(76, top, Math.Max(10, w - 76 - 84), Math.Max(10, h - top - 82));
        }

        private void OnCanvasMouseMove(object sender, MouseEventArgs e)
        {
            Rectangle plot = GetPlotRect();
            int n = _times.Count;
            if (n < 2 || !plot.Contains(e.Location))
            {
                if (_hoverStepIdx != -1) { _hoverStepIdx = -1; _canvas.Invalidate(); }
                return;
            }
            double frac = (double)(e.X - plot.Left) / Math.Max(1, plot.Width);
            int idx = Math.Max(0, Math.Min(n - 1, (int)Math.Round(frac * (n - 1))));
            _hoverMousePt = e.Location;
            _hoverStepIdx = idx;
            _canvas.Invalidate();
        }

        private static Color MapTempToLayerColor(double tempC)
        {
            // Clear visual split at 0 °C: warm amber/peach above 0 °C, icy blue below 0 °C
            if (tempC >= 0.0)
            {
                double t = Math.Min(1.0, tempC / 18.0);
                int r = (int)Math.Round(254 - t * 14);
                int g = (int)Math.Round(243 - t * 105);
                int b = (int)Math.Round(210 - t * 155);
                return Color.FromArgb(215, r, g, b);
            }
            else
            {
                double t = Math.Min(1.0, Math.Abs(tempC) / 28.0);
                int r = (int)Math.Round(224 - t * 165);
                int g = (int)Math.Round(242 - t * 130);
                int b = (int)Math.Round(254 - t * 30);
                return Color.FromArgb(215, r, g, b);
            }
        }

        private Bitmap EnsureBackgroundFieldBitmap(int width, int height)
        {
            if (_cachedFieldBmp != null && _cachedFieldW == width && _cachedFieldH == height && _cachedFieldVersion == _dataVersion)
                return _cachedFieldBmp;

            DisposeCachedField();
            if (width < 4 || height < 4 || _times.Count < 2)
                return null;

            int gridW = Math.Min(width, Math.Max(40, _times.Count * 2));
            int gridH = Math.Min(height, 140);
            var bmp = new Bitmap(gridW, gridH);

            double logPMax = Math.Log(1000.0);
            double logPMin = Math.Log(500.0);
            int n = _times.Count;

            for (int y = 0; y < gridH; y++)
            {
                double vFrac = (double)y / Math.Max(1, gridH - 1); // 0 = top (500 hPa), 1 = bottom (1000 hPa)
                double logP = logPMin + vFrac * (logPMax - logPMin);
                double p = Math.Exp(logP);

                for (int x = 0; x < gridW; x++)
                {
                    double tPos = (double)x / Math.Max(1, gridW - 1) * (n - 1);
                    int i0 = Math.Max(0, Math.Min(n - 1, (int)Math.Floor(tPos)));
                    int i1 = Math.Min(n - 1, i0 + 1);
                    double alpha = tPos - i0;

                    double? t0 = InterpolateLevelValue(_tempByLevel, p, i0);
                    double? t1 = InterpolateLevelValue(_tempByLevel, p, i1);
                    if (t0.HasValue && t1.HasValue)
                    {
                        double tempC = t0.Value + alpha * (t1.Value - t0.Value);
                        bmp.SetPixel(x, y, MapTempToLayerColor(tempC));
                    }
                    else
                    {
                        bmp.SetPixel(x, y, Color.FromArgb(248, 250, 252));
                    }
                }
            }

            _cachedFieldBmp = bmp;
            _cachedFieldW = width;
            _cachedFieldH = height;
            _cachedFieldVersion = _dataVersion;
            return _cachedFieldBmp;
        }

        private void OnCanvasPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            using (var titleFont = new Font("Segoe UI", 10.6f, FontStyle.Bold))
            using (var subFont = new Font("Segoe UI", 8.3f, FontStyle.Bold))
            using (var axisFont = new Font("Segoe UI", 8.1f))
            using (var legFont = new Font("Segoe UI", 8.3f, FontStyle.Bold))
            using (var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            using (var altBrush = new SolidBrush(Color.FromArgb(30, 64, 175)))
            using (var warnBrush = new SolidBrush(Color.FromArgb(180, 83, 9)))
            {
                string title = string.Format(
                    CsCz,
                    "Nulová izoterma (1000–500 hPa) — {0}  |  Bod: {1:0.00}° N, {2:0.00}° E ({3})",
                    _activeModelLabel ?? "Model", _point.Latitude, _point.Longitude, _regionCode);
                g.DrawString(title, titleFont, darkBrush, 20, 8);

                string sub = _validityRangeNote ?? "";
                if (!string.IsNullOrEmpty(_proxySourceNote))
                    sub = string.IsNullOrEmpty(sub) ? ("ℹ " + _proxySourceNote) : (sub + "   |   ℹ " + _proxySourceNote);
                if (!string.IsNullOrEmpty(sub))
                    g.DrawString(sub, subFont, string.IsNullOrEmpty(_proxySourceNote) ? mutedBrush : warnBrush, 20, 28);

                Rectangle plot = GetPlotRect();
                if (!string.IsNullOrEmpty(_statusText) || _times.Count < 2 || plot.Width < 80 || plot.Height < 80)
                {
                    g.DrawString(_statusText ?? "Načítám...", titleFont, mutedBrush, 24, plot.Top + 18);
                    return;
                }

                double logPMax = Math.Log(1000.0);
                double logPMin = Math.Log(500.0);
                Func<double, float> pToY = p =>
                {
                    double clamped = Math.Max(500.0, Math.Min(1000.0, p));
                    double frac = (logPMax - Math.Log(clamped)) / (logPMax - logPMin);
                    return plot.Bottom - (float)(frac * plot.Height);
                };

                // 1) Shaded warm (>0°C) vs freezing (<=0°C) temperature layer field
                if (_chkZeroIso.Checked)
                {
                    Bitmap field = EnsureBackgroundFieldBitmap(plot.Width, plot.Height);
                    if (field != null)
                    {
                        var prevInterp = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.DrawImage(field, plot);
                        g.InterpolationMode = prevInterp;
                    }
                }

                // 2) Horizontal pressure/altitude gridlines
                int[] axisLevels = { 1000, 950, 900, 850, 800, 700, 600, 500 };
                g.DrawString("Tlak", axisFont, mutedBrush, 16, plot.Top - 16);
                g.DrawString("Výška (m n. m.)", subFont, altBrush, plot.Right + 4, plot.Top - 16);

                using (var gridPen = new Pen(Color.FromArgb(120, 148, 163, 184), 1f))
                {
                    foreach (int p in axisLevels)
                    {
                        float py = pToY(p);
                        g.DrawLine(gridPen, plot.Left, py, plot.Right, py);

                        string pLbl = p + " hPa";
                        SizeF psz = g.MeasureString(pLbl, axisFont);
                        g.DrawString(pLbl, axisFont, darkBrush, plot.Left - psz.Width - 6, py - psz.Height / 2f);

                        int altM = GetRepresentativeAltitudeMeters(p);
                        string aLbl = altM.ToString("0", CultureInfo.InvariantCulture) + " m";
                        g.DrawString(aLbl, axisFont, altBrush, plot.Right + 6, py - psz.Height / 2f);
                    }
                }

                // 3) Vertical time gridlines + midnight day dividers + bottom time axis
                int n = _times.Count;
                int xStep = Math.Max(1, n / 9);
                using (var vGridPen = new Pen(Color.FromArgb(110, 148, 163, 184), 1f))
                using (var dayPen = new Pen(Color.FromArgb(150, 71, 85, 105), 1.2f) { DashStyle = DashStyle.Dash })
                {
                    for (int i = 0; i < n; i++)
                    {
                        float px = plot.Left + (float)i / (n - 1) * plot.Width;
                        bool isMidnight = _times[i].EndsWith("T00:00", StringComparison.Ordinal);
                        if (isMidnight && i > 0)
                            g.DrawLine(dayPen, px, plot.Top, px, plot.Bottom);

                        if (i % xStep == 0 || i == n - 1)
                        {
                            if (!isMidnight)
                                g.DrawLine(vGridPen, px, plot.Top, px, plot.Bottom);

                            DateTime dt;
                            string tLbl = _times[i].Replace("T", " ");
                            if (DateTime.TryParse(_times[i], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                                tLbl = dt.ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
                            SizeF tsz = g.MeasureString(tLbl, axisFont);
                            float tx = Math.Max(plot.Left - 8, Math.Min(plot.Right - tsz.Width + 8, px - tsz.Width / 2f));
                            g.DrawString(tLbl, axisFont, mutedBrush, tx, plot.Bottom + 5);
                        }
                    }
                }

                // 4) Curves clipped to plot
                Region prevClip = g.Clip;
                g.SetClip(plot);

                if (_chkZeroIso.Checked)
                {
                    // Draw exact 0 °C contour segments across all pressure intervals (shows warm noses / inversions!)
                    using (var zeroHalo = new Pen(Color.FromArgb(200, 255, 255, 255), 4.6f))
                    using (var zeroPen = new Pen(Color.FromArgb(29, 78, 216), 2.7f))
                    {
                        DrawIsoZeroContour(g, plot, _tempByLevel, pToY, zeroHalo);
                        DrawIsoZeroContour(g, plot, _tempByLevel, pToY, zeroPen);
                    }
                }

                if (_chkWetBulb.Checked)
                {
                    using (var twHalo = new Pen(Color.FromArgb(190, 255, 255, 255), 3.8f))
                    using (var twPen = new Pen(Color.FromArgb(5, 150, 105), 2.4f) { DashStyle = DashStyle.Dash })
                    {
                        DrawIsoZeroContour(g, plot, _twByLevel, pToY, twHalo);
                        DrawIsoZeroContour(g, plot, _twByLevel, pToY, twPen);
                    }
                }

                if (_chkCcl.Checked && _stepInfo != null)
                {
                    using (var cclHalo = new Pen(Color.FromArgb(180, 255, 255, 255), 3.6f))
                    using (var cclPen = new Pen(Color.FromArgb(147, 51, 234), 2.2f) { DashStyle = DashStyle.DashDot })
                    {
                        DrawStepCurve(g, plot, pToY, i => _stepInfo[i].CclHpa, cclHalo);
                        DrawStepCurve(g, plot, pToY, i => _stepInfo[i].CclHpa, cclPen);
                    }
                }

                g.Clip = prevClip;

                using (var borderPen = new Pen(Color.FromArgb(100, 116, 139), 1.3f))
                    g.DrawRectangle(borderPen, plot);

                // 5) Hover crosshair + tooltip
                if (_hoverStepIdx >= 0 && _hoverStepIdx < n)
                {
                    float hx = plot.Left + (float)_hoverStepIdx / (n - 1) * plot.Width;
                    using (var hPen = new Pen(Color.FromArgb(15, 23, 42), 1.2f) { DashStyle = DashStyle.Dot })
                    {
                        g.DrawLine(hPen, hx, plot.Top, hx, plot.Bottom);
                        g.DrawLine(hPen, plot.Left, _hoverMousePt.Y, plot.Right, _hoverMousePt.Y);
                    }

                    double hoverFrac = (double)(plot.Bottom - _hoverMousePt.Y) / Math.Max(1, plot.Height);
                    double hoverP = Math.Exp(logPMax - hoverFrac * (logPMax - logPMin));
                    DrawHoverTooltip(g, plot, _hoverStepIdx, hoverP, axisFont, legFont);
                }

                // 6) Bottom legend
                int ly = plot.Bottom + 28;
                int lx = plot.Left;

                using (var warmSw = new SolidBrush(MapTempToLayerColor(8.0)))
                using (var coldSw = new SolidBrush(MapTempToLayerColor(-8.0)))
                using (var bPen = new Pen(Color.FromArgb(29, 78, 216), 2.5f))
                using (var gPen = new Pen(Color.FromArgb(5, 150, 105), 2.3f) { DashStyle = DashStyle.Dash })
                using (var pPen = new Pen(Color.FromArgb(147, 51, 234), 2.2f) { DashStyle = DashStyle.DashDot })
                {
                    g.FillRectangle(warmSw, lx, ly + 2, 14, 12);
                    g.DrawString("T > 0 °C (teplá vrstva)", axisFont, darkBrush, lx + 18, ly);
                    lx += 148;

                    g.FillRectangle(coldSw, lx, ly + 2, 14, 12);
                    g.DrawString("T ≤ 0 °C (mráz)", axisFont, darkBrush, lx + 18, ly);
                    lx += 118;

                    g.DrawLine(bPen, lx, ly + 8, lx + 20, ly + 8);
                    g.DrawString("Nulová izoterma (T = 0 °C)", legFont, darkBrush, lx + 24, ly);
                    lx += 188;

                    g.DrawLine(gPen, lx, ly + 8, lx + 20, ly + 8);
                    g.DrawString("Izobar. vlhká teplota (Tw = 0 °C)", legFont, darkBrush, lx + 24, ly);
                    lx += 216;

                    if (lx + 160 > plot.Right) { lx = plot.Left; ly += 19; }
                    g.DrawLine(pPen, lx, ly + 8, lx + 20, ly + 8);
                    g.DrawString("Konvekčně kondenzační hladina (CCL)", legFont, darkBrush, lx + 24, ly);
                }
            }
        }

        private void DrawIsoZeroContour(
            Graphics g,
            Rectangle plot,
            Dictionary<int, double?[]> field,
            Func<double, float> pToY,
            Pen pen)
        {
            // Marching-squares 0-contour over (timeStep, pressureLevel) cells so warm noses & inversions draw smoothly
            int n = _times.Count;
            int[] lvls = ZeroIsothermPhysics.Levels;
            var segPts = new List<PointF>(4);

            for (int ti = 0; ti < n - 1; ti++)
            {
                float x0 = plot.Left + (float)ti / (n - 1) * plot.Width;
                float x1 = plot.Left + (float)(ti + 1) / (n - 1) * plot.Width;

                for (int li = 0; li < lvls.Length - 1; li++)
                {
                    int pLow = lvls[li];
                    int pHigh = lvls[li + 1];
                    double? vBL = GetSeriesVal(field, pLow, ti);
                    double? vBR = GetSeriesVal(field, pLow, ti + 1);
                    double? vTL = GetSeriesVal(field, pHigh, ti);
                    double? vTR = GetSeriesVal(field, pHigh, ti + 1);
                    if (!vBL.HasValue || !vBR.HasValue || !vTL.HasValue || !vTR.HasValue)
                        continue;

                    float yB = pToY(pLow);
                    float yT = pToY(pHigh);

                    segPts.Clear();
                    AddZeroEdgeCrossing(segPts, x0, yB, vBL.Value, x1, yB, vBR.Value);
                    AddZeroEdgeCrossing(segPts, x1, yB, vBR.Value, x1, yT, vTR.Value);
                    AddZeroEdgeCrossing(segPts, x1, yT, vTR.Value, x0, yT, vTL.Value);
                    AddZeroEdgeCrossing(segPts, x0, yT, vTL.Value, x0, yB, vBL.Value);

                    if (segPts.Count == 2)
                    {
                        g.DrawLine(pen, segPts[0], segPts[1]);
                    }
                    else if (segPts.Count == 4)
                    {
                        g.DrawLine(pen, segPts[0], segPts[1]);
                        g.DrawLine(pen, segPts[2], segPts[3]);
                    }
                }
            }
        }

        private static void AddZeroEdgeCrossing(List<PointF> pts, float x1, float y1, double v1, float x2, float y2, double v2)
        {
            if ((v1 > 0.0 && v2 <= 0.0) || (v1 <= 0.0 && v2 > 0.0))
            {
                double t = v1 / (v1 - v2);
                pts.Add(new PointF(x1 + (float)(t * (x2 - x1)), y1 + (float)(t * (y2 - y1))));
            }
        }

        private void DrawStepCurve(Graphics g, Rectangle plot, Func<double, float> pToY, Func<int, double?> getP, Pen pen)
        {
            int n = _times.Count;
            PointF? prev = null;
            for (int i = 0; i < n; i++)
            {
                double? p = getP(i);
                if (!p.HasValue || p.Value < 500.0 || p.Value > 1000.0)
                {
                    prev = null;
                    continue;
                }
                float px = plot.Left + (float)i / (n - 1) * plot.Width;
                float py = pToY(p.Value);
                PointF cur = new PointF(px, py);
                if (prev.HasValue)
                    g.DrawLine(pen, prev.Value, cur);
                prev = cur;
            }
        }

        private void DrawHoverTooltip(Graphics g, Rectangle plot, int ti, double hoverP, Font rowFont, Font boldFont)
        {
            var lines = new List<string>();
            DateTime dt;
            string ts = _times[ti].Replace("T", " ");
            if (DateTime.TryParse(_times[ti], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                ts = dt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
            lines.Add("Čas: " + ts);

            ZeroIsothermStepInfo info = (_stepInfo != null && ti < _stepInfo.Length) ? _stepInfo[ti] : null;
            if (info != null)
            {
                if (info.ZeroTempHpa.HasValue)
                {
                    string wn = info.HasWarmNoseAloft ? "  [⚠ teplá vrstva ve výšce]" : "";
                    lines.Add(string.Format(CsCz, "T = 0 °C (nulovka): {0:0} m n. m. ({1:0} hPa){2}", info.ZeroTempMeters ?? 0, info.ZeroTempHpa.Value, wn));
                }
                else
                {
                    lines.Add("T = 0 °C (nulovka): pod 1000 hPa (mráz v celém profilu)");
                }

                if (info.WetBulbZeroHpa.HasValue)
                    lines.Add(string.Format(CsCz, "Tw = 0 °C (vlhká t.): {0:0} m n. m. ({1:0} hPa)", info.WetBulbZeroMeters ?? 0, info.WetBulbZeroHpa.Value));
                else
                    lines.Add("Tw = 0 °C (vlhká t.): pod 1000 hPa (sněžení až k zemi)");

                if (info.CclHpa.HasValue)
                {
                    string tcPart = info.ConvectiveTempC.HasValue
                        ? string.Format(CsCz, " | Tc: {0:0.0} °C", info.ConvectiveTempC.Value)
                        : "";
                    lines.Add(string.Format(CsCz, "CCL (konv. kondenz.): {0:0} m n. m. ({1:0} hPa){2}", info.CclMeters ?? 0, info.CclHpa.Value, tcPart));
                }
                else
                {
                    lines.Add("CCL (konv. kondenz.): nad 500 hPa / nedostupná");
                }
            }

            double? tAtCursor = InterpolateLevelValue(_tempByLevel, hoverP, ti);
            double? twAtCursor = InterpolateLevelValue(_twByLevel, hoverP, ti);
            double zAtCursor = InterpolateAltitudeMeters(hoverP, ti);
            if (tAtCursor.HasValue)
            {
                string twStr = twAtCursor.HasValue ? string.Format(CsCz, ", Tw = {0:0.0} °C", twAtCursor.Value) : "";
                lines.Add(string.Format(CsCz, "Kurzor ({0:0} hPa / {1:0} m): T = {2:0.0} °C{3}", hoverP, zAtCursor, tAtCursor.Value, twStr));
            }

            float maxW = 0;
            foreach (string ln in lines)
            {
                SizeF sz = g.MeasureString(ln, boldFont);
                if (sz.Width > maxW) maxW = sz.Width;
            }

            float boxW = maxW + 18f;
            float boxH = lines.Count * 17.5f + 10f;
            float bx = _hoverMousePt.X + 16f;
            if (bx + boxW > plot.Right - 4) bx = _hoverMousePt.X - boxW - 14f;
            if (bx < plot.Left + 4) bx = plot.Left + 4;
            float by = Math.Max(plot.Top + 6f, Math.Min(plot.Bottom - boxH - 6f, _hoverMousePt.Y - 12f));

            using (var bg = new SolidBrush(Color.FromArgb(242, 15, 23, 42)))
            using (var border = new Pen(Color.FromArgb(100, 116, 139), 1f))
            using (var white = new SolidBrush(Color.White))
            using (var blue = new SolidBrush(Color.FromArgb(147, 197, 253)))
            using (var emerald = new SolidBrush(Color.FromArgb(110, 231, 183)))
            using (var violet = new SolidBrush(Color.FromArgb(216, 180, 254)))
            {
                g.FillRectangle(bg, bx, by, boxW, boxH);
                g.DrawRectangle(border, bx, by, boxW, boxH);
                float ty = by + 5f;
                for (int i = 0; i < lines.Count; i++)
                {
                    Brush br = white;
                    if (lines[i].StartsWith("T = 0")) br = blue;
                    else if (lines[i].StartsWith("Tw = 0")) br = emerald;
                    else if (lines[i].StartsWith("CCL")) br = violet;

                    Font fn = (i == 0 || i <= 3) ? boldFont : rowFont;
                    g.DrawString(lines[i], fn, br, bx + 8f, ty);
                    ty += 17.5f;
                }
            }
        }
    }
}
