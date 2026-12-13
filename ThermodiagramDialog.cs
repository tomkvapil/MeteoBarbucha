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
    public class ThermodiagramDialog : Form
    {
        public static readonly int[] Levels = { 1000, 975, 950, 925, 900, 850, 800, 700, 600, 500, 400, 300, 200 };
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");
        private static readonly HttpClient _http = CreateHttpClient();

        private static readonly Color[] ModelColors = new Color[]
        {
            Color.FromArgb(220, 38, 38),   // Crimson Red
            Color.FromArgb(37, 99, 235),   // Royal Blue
            Color.FromArgb(5, 150, 105),   // Emerald
            Color.FromArgb(234, 88, 12),   // Vivid Orange
            Color.FromArgb(147, 51, 234),  // Purple
            Color.FromArgb(8, 145, 178),   // Teal/Cyan
            Color.FromArgb(219, 39, 119),  // Magenta
            Color.FromArgb(180, 83, 9)     // Amber Brown
        };

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(24) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        public class ModelSoundingData
        {
            public string ModelKey;
            public string ApiModelId;
            public string DisplayName;
            public string ShortName;
            public string ProxyNote;
            public Color LineColor;
            public List<string> Times = new List<string>();
            public Dictionary<string, int> TimeIndex = new Dictionary<string, int>();
            public Dictionary<int, double?[]> TempByLevel = new Dictionary<int, double?[]>();
            public Dictionary<int, double?[]> RhByLevel = new Dictionary<int, double?[]>();
            public Dictionary<int, double?[]> WindByLevel = new Dictionary<int, double?[]>();
            public Dictionary<int, double?[]> WindDirByLevel = new Dictionary<int, double?[]>();
            public Dictionary<int, double?[]> GphByLevel = new Dictionary<int, double?[]>();
            public double?[] CapeSeries;
            public double?[] CinSeries;
            public double?[] FreezingSeries;
            public string LoadError;

            public int GetTimeIndexForIso(string isoTime)
            {
                if (string.IsNullOrEmpty(isoTime)) return -1;
                int idx;
                return TimeIndex.TryGetValue(isoTime, out idx) ? idx : -1;
            }

            public double? GetTemp(int p, int ti)
            {
                double?[] arr;
                if (ti >= 0 && TempByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length)
                    return arr[ti];
                return null;
            }

            public double? GetDewPoint(int p, int ti)
            {
                double? t = GetTemp(p, ti);
                double?[] rhArr;
                if (t.HasValue && ti >= 0 && RhByLevel.TryGetValue(p, out rhArr) && rhArr != null && ti < rhArr.Length && rhArr[ti].HasValue)
                    return ComputeDewPoint(t.Value, rhArr[ti].Value);
                return null;
            }

            public double? GetWindMs(int p, int ti)
            {
                double?[] arr;
                if (ti >= 0 && WindByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length && arr[ti].HasValue)
                    return arr[ti].Value / 3.6;
                return null;
            }

            public double? GetWindDir(int p, int ti)
            {
                double?[] arr;
                if (ti >= 0 && WindDirByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length)
                    return arr[ti];
                return null;
            }

            public int GetAltitudeMeters(int p, int ti)
            {
                double?[] arr;
                if (ti >= 0 && GphByLevel.TryGetValue(p, out arr) && arr != null && ti < arr.Length && arr[ti].HasValue)
                    return (int)Math.Round(arr[ti].Value);
                return ApproxAltitudeMeters(p);
            }

            public int InterpolateAltitudeMeters(double hpa, int ti)
            {
                for (int i = 0; i < Levels.Length - 1; i++)
                {
                    int pLow = Levels[i];
                    int pHigh = Levels[i + 1];
                    if (hpa <= pLow && hpa >= pHigh)
                    {
                        double z1 = GetAltitudeMeters(pLow, ti);
                        double z2 = GetAltitudeMeters(pHigh, ti);
                        double frac = (Math.Log(pLow) - Math.Log(hpa)) / (Math.Log(pLow) - Math.Log(pHigh));
                        return (int)Math.Round(z1 + frac * (z2 - z1));
                    }
                }
                return ApproxAltitudeMeters(hpa);
            }

            public double? InterpolateEnvTemp(double pTarget, int ti)
            {
                for (int i = 0; i < Levels.Length - 1; i++)
                {
                    int pLow = Levels[i];
                    int pHigh = Levels[i + 1];
                    if (pTarget <= pLow && pTarget >= pHigh)
                    {
                        double? t1 = GetTemp(pLow, ti);
                        double? t2 = GetTemp(pHigh, ti);
                        if (!t1.HasValue || !t2.HasValue) return t1 ?? t2;
                        double frac = (Math.Log(pLow) - Math.Log(pTarget)) / (Math.Log(pLow) - Math.Log(pHigh));
                        return t1.Value + frac * (t2.Value - t1.Value);
                    }
                }
                return null;
            }
        }

        private class ModelOption
        {
            public string ModelKey;
            public string ApiModelId;
            public string DisplayName;
            public string ShortName;
            public string ProxyNote;
            public Color LineColor;
            public CheckBox OverlayCheck;
            public override string ToString() { return DisplayName; }
        }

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

        private readonly ForecastResult _sourceResult;
        private readonly double _lat;
        private readonly double _lon;
        private readonly string _regionCode;

        private readonly List<ModelOption> _options = new List<ModelOption>();
        private readonly Dictionary<string, ModelSoundingData> _loadedByApiId = new Dictionary<string, ModelSoundingData>();
        private readonly List<string> _masterTimes = new List<string>();
        private string _validityRangeNote;
        private string _statusText = "Stahuji rozšířený vertikální profil (13 hladin, vítr, střih, inverze)...";

        private readonly Panel _canvas;
        private readonly TrackBar _trkTime;
        private readonly Label _lblTime;
        private readonly CheckBox _chkEmagram;
        private readonly CheckBox _chkParcel;
        private readonly ComboBox _cmbPrimaryModel;
        private readonly FlowLayoutPanel _compareFlow;

        private bool _suppressUiEvents;
        private CancellationTokenSource _cts;
        private int _pendingLoads;

        public ThermodiagramDialog(ForecastResult result, GeoGridPoint point, string regionCode, string modelName, string modelKey)
        {
            _sourceResult = result;
            _lat = point.Latitude;
            _lon = point.Longitude;
            _regionCode = regionCode;

            BuildModelOptions(result, modelName, modelKey);

            Text = string.Format(
                CsCz,
                "Předpovědní termodiagram (porovnání modelů) — {0:0.00}° N, {1:0.00}° E ({2})",
                _lat, _lon, regionCode);
            Size = new Size(1210, 815);
            MinimumSize = new Size(960, 650);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // Row 1: Time slider + Emagram/Parcel toggles
            var topBar = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(12, 6, 12, 6) };
            var lblTitle = new Label { Text = "Čas sondáže:", Font = new Font("Segoe UI", 9f, FontStyle.Bold), Location = new Point(12, 12), AutoSize = true };
            _trkTime = new TrackBar { Location = new Point(106, 5), Width = 340, Minimum = 0, Maximum = 0, TickStyle = TickStyle.None, Enabled = false };
            _lblTime = new Label { Text = "Načítám...", Font = new Font("Segoe UI", 9.3f, FontStyle.Bold), ForeColor = Color.FromArgb(37, 99, 235), Location = new Point(454, 12), AutoSize = true };

            _chkEmagram = new CheckBox
            {
                Text = "Emagram (rovné izotermy)",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(628, 11),
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkEmagram.CheckedChanged += (s, e) => _canvas.Invalidate();

            _chkParcel = new CheckBox
            {
                Text = "Křivka částice (CAPE/CIN)",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(818, 11),
                Checked = true,
                AutoSize = true,
                Cursor = Cursors.Hand
            };
            _chkParcel.CheckedChanged += (s, e) => _canvas.Invalidate();

            _trkTime.ValueChanged += (s, e) =>
            {
                UpdateTimeLabelText();
                _canvas.Invalidate();
            };

            topBar.Controls.AddRange(new Control[] { lblTitle, _trkTime, _lblTime, _chkEmagram, _chkParcel });

            // Row 2: Primary model switcher + multi-model comparison checkboxes
            var modelsBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 40,
                BackColor = Color.FromArgb(248, 250, 252),
                Padding = new Padding(12, 5, 12, 4)
            };
            var lblPrimary = new Label
            {
                Text = "Primární model:",
                Font = new Font("Segoe UI", 8.7f, FontStyle.Bold),
                Location = new Point(12, 11),
                AutoSize = true
            };
            _cmbPrimaryModel = new ComboBox
            {
                Location = new Point(116, 7),
                Width = 220,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            var lblComp = new Label
            {
                Text = "Porovnat v grafu:",
                Font = new Font("Segoe UI", 8.7f, FontStyle.Bold),
                ForeColor = Color.FromArgb(51, 65, 85),
                Location = new Point(346, 11),
                AutoSize = true
            };
            _compareFlow = new FlowLayoutPanel
            {
                Location = new Point(458, 5),
                Height = 30,
                Width = 720,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Color.Transparent
            };

            _suppressUiEvents = true;
            try
            {
                for (int i = 0; i < _options.Count; i++)
                {
                    var opt = _options[i];
                    _cmbPrimaryModel.Items.Add(opt);

                    var chk = new CheckBox
                    {
                        Text = "■ " + opt.ShortName,
                        Checked = (i == 0),
                        AutoSize = true,
                        Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                        ForeColor = opt.LineColor,
                        Margin = new Padding(2, 4, 10, 0),
                        Cursor = Cursors.Hand
                    };
                    var captured = opt;
                    chk.CheckedChanged += async (s, e) => await OnCompareCheckChangedAsync(captured);
                    opt.OverlayCheck = chk;
                    _compareFlow.Controls.Add(chk);
                }
                if (_cmbPrimaryModel.Items.Count > 0)
                    _cmbPrimaryModel.SelectedIndex = 0;
            }
            finally
            {
                _suppressUiEvents = false;
            }

            _cmbPrimaryModel.SelectedIndexChanged += async (s, e) => await OnPrimaryModelChangedAsync();
            modelsBar.Controls.AddRange(new Control[] { lblPrimary, _cmbPrimaryModel, lblComp, _compareFlow });

            _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            typeof(Panel).InvokeMember("DoubleBuffered",
                System.Reflection.BindingFlags.SetProperty | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, _canvas, new object[] { true });
            _canvas.Paint += OnCanvasPaint;
            _canvas.Resize += (s, e) => _canvas.Invalidate();

            Controls.Add(_canvas);
            Controls.Add(modelsBar);
            Controls.Add(topBar);

            Shown += async (s, e) => await EnsureActiveModelsLoadedAsync(true);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                var cts = _cts;
                _cts = null;
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
            }
            base.Dispose(disposing);
        }

        private void BuildModelOptions(ForecastResult result, string initialName, string initialKey)
        {
            var usedApiIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1) Initial model first
            AddOptionIfUnique(result, initialKey, initialName, usedApiIds);

            // 2) All other models present in active ForecastResult
            if (result != null && result.Models != null)
            {
                foreach (var m in result.Models)
                    AddOptionIfUnique(result, m.Id, m.DisplayName, usedApiIds);
            }

            // 3) Guarantee core synoptic comparison models are available even if only 1 model was fetched on map
            var coreDefaults = new[]
            {
                Tuple.Create("chmi_aladin_central_europe_2km", "ALADIN 2 km"),
                Tuple.Create("icon_d2", "ICON-D2"),
                Tuple.Create("icon_eu", "ICON-EU"),
                Tuple.Create("ecmwf_ifs025", "ECMWF IFS"),
                Tuple.Create("gfs_global", "GFS Global")
            };
            foreach (var c in coreDefaults)
            {
                if (_options.Count >= 8) break;
                AddOptionIfUnique(result, c.Item1, c.Item2, usedApiIds);
            }
        }

        private void AddOptionIfUnique(ForecastResult result, string modelKey, string displayName, HashSet<string> usedApiIds)
        {
            string proxyNote;
            string apiId = ResolveApiModel(modelKey, out proxyNote);
            if (!usedApiIds.Add(apiId))
                return;

            string fullLabel = EnsembleStats.FormatModelNameWithRun(result, modelKey, displayName ?? apiId, true);
            string shortLabel = MakeShortModelLabel(displayName ?? apiId);
            string runTag = EnsembleStats.FormatShortModelRun(result, modelKey, false);
            if (!string.IsNullOrEmpty(runTag))
                shortLabel = shortLabel + " [" + runTag + "]";

            _options.Add(new ModelOption
            {
                ModelKey = modelKey ?? apiId,
                ApiModelId = apiId,
                DisplayName = fullLabel,
                ShortName = shortLabel,
                ProxyNote = proxyNote,
                LineColor = ModelColors[_options.Count % ModelColors.Length]
            });
        }

        private static string MakeShortModelLabel(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Model";
            if (name.IndexOf("ALADIN", StringComparison.OrdinalIgnoreCase) >= 0) return "ALADIN 2km";
            if (name.IndexOf("ICON-D2 RUC", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-D2 RUC";
            if (name.IndexOf("ICON-D2", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-D2";
            if (name.IndexOf("ICON-EU", StringComparison.OrdinalIgnoreCase) >= 0) return "ICON-EU";
            if (name.IndexOf("ECMWF", StringComparison.OrdinalIgnoreCase) >= 0) return "ECMWF";
            if (name.IndexOf("GFS", StringComparison.OrdinalIgnoreCase) >= 0) return "GFS";
            if (name.IndexOf("GEM", StringComparison.OrdinalIgnoreCase) >= 0) return "GEM";
            if (name.IndexOf("ARPEGE", StringComparison.OrdinalIgnoreCase) >= 0) return "ARPEGE";
            if (name.IndexOf("HARMONIE", StringComparison.OrdinalIgnoreCase) >= 0) return "HARMONIE";
            if (name.IndexOf("C-LAEF", StringComparison.OrdinalIgnoreCase) >= 0) return "C-LAEF";
            if (name.IndexOf("UKMO", StringComparison.OrdinalIgnoreCase) >= 0) return "UKMO";
            if (name.IndexOf("JMA", StringComparison.OrdinalIgnoreCase) >= 0) return "JMA";
            return name.Length > 14 ? name.Substring(0, 14) : name;
        }

        public static string ResolveApiModel(string modelKey, out string proxyNote)
        {
            if (modelKey == "chmi_aladin_cz_1km")
            {
                proxyNote = "Zdroj výškových hladin: ALADIN Central Europe 2 km";
                return "chmi_aladin_central_europe_2km";
            }
            if (modelKey == "brightsky_dwd")
            {
                proxyNote = "Zástupný výškový profil: DWD ICON-EU (Bright Sky je přízemní)";
                return "icon_eu";
            }
            if (modelKey == "metno_seamless")
            {
                proxyNote = "Zástupný výškový profil: ECMWF IFS 0.25° (MET Norway je přízemní)";
                return "ecmwf_ifs025";
            }
            if (modelKey == ImgwCosmoService.ModelId)
            {
                proxyNote = "Zástupný výškový profil: DWD ICON-EU (IMGW GRIB1 je přízemní)";
                return "icon_eu";
            }
            if (string.IsNullOrEmpty(modelKey) || modelKey.StartsWith("meteologix_", StringComparison.OrdinalIgnoreCase) || EnsembleStats.IsSummaryMapKey(modelKey))
            {
                proxyNote = "Zástupný výškový profil: ECMWF IFS 0.25°";
                return "ecmwf_ifs025";
            }
            proxyNote = null;
            return modelKey;
        }

        private static int GetMaxSoundingDays(string apiModelId, ForecastResult result)
        {
            int reqDays = result != null ? result.ForecastDays : 5;
            if (CzechData.IsGlobalModel(apiModelId))
                return Math.Max(10, Math.Min(10, reqDays));
            if (apiModelId == "icon_eu" || apiModelId == "meteofrance_arpege_europe")
                return 6;
            return Math.Max(4, Math.Min(5, reqDays));
        }

        private ModelOption GetPrimaryOption()
        {
            return _cmbPrimaryModel.SelectedItem as ModelOption ?? (_options.Count > 0 ? _options[0] : null);
        }

        private List<ModelOption> GetActiveOverlayOptions()
        {
            var list = new List<ModelOption>();
            var primary = GetPrimaryOption();
            if (primary != null && primary.OverlayCheck != null && primary.OverlayCheck.Checked)
                list.Add(primary);

            foreach (var opt in _options)
            {
                if (opt == primary) continue;
                if (opt.OverlayCheck != null && opt.OverlayCheck.Checked)
                    list.Add(opt);
            }

            if (list.Count == 0 && primary != null)
                list.Add(primary);
            return list;
        }

        private async Task OnPrimaryModelChangedAsync()
        {
            if (_suppressUiEvents) return;
            var primary = GetPrimaryOption();
            if (primary != null && primary.OverlayCheck != null && !primary.OverlayCheck.Checked)
            {
                _suppressUiEvents = true;
                try { primary.OverlayCheck.Checked = true; }
                finally { _suppressUiEvents = false; }
            }
            await EnsureActiveModelsLoadedAsync(false);
        }

        private async Task OnCompareCheckChangedAsync(ModelOption opt)
        {
            if (_suppressUiEvents) return;
            // Ensure at least one model stays checked
            int checkedCnt = 0;
            foreach (var o in _options)
                if (o.OverlayCheck != null && o.OverlayCheck.Checked) checkedCnt++;
            if (checkedCnt == 0 && opt.OverlayCheck != null)
            {
                _suppressUiEvents = true;
                try { opt.OverlayCheck.Checked = true; }
                finally { _suppressUiEvents = false; }
                return;
            }
            // If primary got unchecked, move primary to first checked option
            var primary = GetPrimaryOption();
            if (primary != null && primary.OverlayCheck != null && !primary.OverlayCheck.Checked)
            {
                _suppressUiEvents = true;
                try
                {
                    for (int i = 0; i < _options.Count; i++)
                    {
                        if (_options[i].OverlayCheck != null && _options[i].OverlayCheck.Checked)
                        {
                            _cmbPrimaryModel.SelectedIndex = i;
                            break;
                        }
                    }
                }
                finally { _suppressUiEvents = false; }
            }
            await EnsureActiveModelsLoadedAsync(false);
        }

        private async Task EnsureActiveModelsLoadedAsync(bool isInitialLoad)
        {
            if (IsDisposed || Disposing) return;

            var activeOpts = GetActiveOverlayOptions();
            var toFetch = new List<ModelOption>();
            foreach (var opt in activeOpts)
            {
                if (!_loadedByApiId.ContainsKey(opt.ApiModelId))
                    toFetch.Add(opt);
            }

            if (toFetch.Count > 0)
            {
                if (_cts == null) _cts = new CancellationTokenSource();
                var ct = _cts.Token;

                _pendingLoads += toFetch.Count;
                _statusText = "Stahuji výškový profil (" + toFetch[0].ShortName + (toFetch.Count > 1 ? " +" + (toFetch.Count - 1) : "") + ")...";
                _canvas.Invalidate();

                var saved = SettingsManager.Load();
                string customOm = saved != null ? saved.OpenMeteoCustomKeyOrUrl : null;

                var tasks = new List<Task<ModelSoundingData>>();
                foreach (var opt in toFetch)
                {
                    var captured = opt;
                    int days = GetMaxSoundingDays(captured.ApiModelId, _sourceResult);
                    tasks.Add(FetchModelSoundingAsync(
                        _lat, _lon, captured.ModelKey, captured.ApiModelId, captured.DisplayName,
                        captured.ShortName, captured.ProxyNote, captured.LineColor, days, customOm, ct));
                }

                ModelSoundingData[] fetched;
                try
                {
                    fetched = await Task.WhenAll(tasks);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                finally
                {
                    _pendingLoads = Math.Max(0, _pendingLoads - toFetch.Count);
                }

                if (IsDisposed || Disposing) return;

                foreach (var d in fetched)
                {
                    if (d != null)
                        _loadedByApiId[d.ApiModelId] = d;
                }
            }

            RebuildMasterTimeline(isInitialLoad);
            _statusText = null;
            _canvas.Invalidate();
        }

        public static async Task<ModelSoundingData> FetchModelSoundingAsync(
            double lat,
            double lon,
            string modelKey,
            string apiModelId,
            string displayName,
            string shortName,
            string proxyNote,
            Color lineColor,
            int forecastDays,
            string openMeteoCustomKeyOrUrl,
            CancellationToken ct)
        {
            var data = new ModelSoundingData
            {
                ModelKey = modelKey,
                ApiModelId = apiModelId,
                DisplayName = displayName,
                ShortName = shortName,
                ProxyNote = proxyNote,
                LineColor = lineColor
            };

            try
            {
                var vars = new List<string> { "cape", "convective_inhibition", "freezing_level_height" };
                foreach (int p in Levels)
                {
                    vars.Add("temperature_" + p + "hPa");
                    vars.Add("relative_humidity_" + p + "hPa");
                    vars.Add("wind_speed_" + p + "hPa");
                    vars.Add("wind_direction_" + p + "hPa");
                    vars.Add("geopotential_height_" + p + "hPa");
                }

                string query = string.Format(
                    CultureInfo.InvariantCulture,
                    "latitude={0:0.00}&longitude={1:0.00}&hourly={2}&models={3}&timezone=Europe%2FPrague&forecast_days={4}",
                    lat, lon, string.Join(",", vars), apiModelId, forecastDays);
                string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);

                string json = DiskCache.TryGet(url);
                if (string.IsNullOrEmpty(json))
                {
                    try
                    {
                        using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                        {
                            if ((int)resp.StatusCode == 429)
                                throw new Exception("Limit dotazů Open-Meteo (HTTP 429) — zkuste za chvíli.");
                            resp.EnsureSuccessStatusCode();
                            json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        }
                        DiskCache.Put(url, json);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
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

                foreach (var t in timeArr)
                    data.Times.Add(Convert.ToString(t, CultureInfo.InvariantCulture));

                data.CapeSeries = ParseArray(hourly, "cape", apiModelId);
                data.CinSeries = ParseArray(hourly, "convective_inhibition", apiModelId);
                data.FreezingSeries = ParseArray(hourly, "freezing_level_height", apiModelId);

                foreach (int p in Levels)
                {
                    data.TempByLevel[p] = ParseArray(hourly, "temperature_" + p + "hPa", apiModelId);
                    data.RhByLevel[p] = ParseArray(hourly, "relative_humidity_" + p + "hPa", apiModelId);
                    data.WindByLevel[p] = ParseArray(hourly, "wind_speed_" + p + "hPa", apiModelId);
                    data.WindDirByLevel[p] = ParseArray(hourly, "wind_direction_" + p + "hPa", apiModelId);
                    data.GphByLevel[p] = ParseArray(hourly, "geopotential_height_" + p + "hPa", apiModelId);
                }

                int lastValidIdx = -1;
                for (int ti = data.Times.Count - 1; ti >= 0; ti--)
                {
                    int validLvls = 0;
                    foreach (int p in Levels)
                        if (data.GetTemp(p, ti).HasValue) validLvls++;
                    if (validLvls >= 2) { lastValidIdx = ti; break; }
                }
                if (lastValidIdx >= 0 && lastValidIdx + 1 < data.Times.Count)
                    data.Times.RemoveRange(lastValidIdx + 1, data.Times.Count - (lastValidIdx + 1));

                for (int i = 0; i < data.Times.Count; i++)
                    data.TimeIndex[data.Times[i]] = i;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                data.LoadError = ex.Message;
            }

            return data;
        }

        private void RebuildMasterTimeline(bool isInitialLoad)
        {
            string prevIso = (_trkTime.Value >= 0 && _trkTime.Value < _masterTimes.Count) ? _masterTimes[_trkTime.Value] : null;
            var activeOpts = GetActiveOverlayOptions();

            var timeSet = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var opt in activeOpts)
            {
                ModelSoundingData d;
                if (_loadedByApiId.TryGetValue(opt.ApiModelId, out d) && d != null && d.Times.Count > 0)
                {
                    foreach (var ts in d.Times)
                        timeSet.Add(ts);
                }
            }

            _masterTimes.Clear();
            foreach (var ts in timeSet)
                _masterTimes.Add(ts);

            if (_masterTimes.Count > 0)
            {
                DateTime dt0, dt1;
                bool ok0 = DateTime.TryParse(_masterTimes[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt0);
                bool ok1 = DateTime.TryParse(_masterTimes[_masterTimes.Count - 1], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt1);
                if (ok0 && ok1)
                {
                    int spanH = Math.Max(1, (int)Math.Round((dt1 - dt0).TotalHours) + 1);
                    _validityRangeNote = string.Format(
                        CsCz,
                        "Platnost sondáže: {0:dd.MM. HH:mm} – {1:dd.MM. HH:mm} ({2} h / {3:0.0} dnů)",
                        dt0, dt1, spanH, spanH / 24.0);
                }
            }

            int maxIdx = Math.Max(0, _masterTimes.Count - 1);
            int targetIdx = Math.Min(12, maxIdx);

            if (!string.IsNullOrEmpty(prevIso))
            {
                int found = _masterTimes.IndexOf(prevIso);
                if (found >= 0) targetIdx = found;
            }
            else if (isInitialLoad && _sourceResult != null && _sourceResult.SelectedTimeStepIndex >= 0 &&
                     _sourceResult.TimeSteps != null && _sourceResult.SelectedTimeStepIndex < _sourceResult.TimeSteps.Count)
            {
                string activeTs = _sourceResult.TimeSteps[_sourceResult.SelectedTimeStepIndex];
                int found = _masterTimes.IndexOf(activeTs);
                if (found >= 0) targetIdx = found;
            }

            _trkTime.Maximum = maxIdx;
            _trkTime.Value = Math.Max(0, Math.Min(maxIdx, targetIdx));
            _trkTime.Enabled = _masterTimes.Count > 1;
            UpdateTimeLabelText();
        }

        private void UpdateTimeLabelText()
        {
            if (_trkTime.Value >= 0 && _trkTime.Value < _masterTimes.Count)
            {
                DateTime dt;
                string ts = _masterTimes[_trkTime.Value].Replace("T", " ");
                if (DateTime.TryParse(_masterTimes[_trkTime.Value], CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    ts = dt.ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
                _lblTime.Text = string.Format(CultureInfo.InvariantCulture, "{0} ({1}/{2})", ts, _trkTime.Value + 1, _masterTimes.Count);
            }
            else
            {
                _lblTime.Text = "Nedostupné";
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
                    tParcelNextC = (tBaseC + 273.15) * Math.Pow(pNext / baseP, 0.2857) - 273.15;
                }
                else
                {
                    double pStartMoist = Math.Min(pCur, pLcl);
                    double tStartC = (pCur > pLcl) ? tLclC : tParcelC;
                    double tK = tStartC + 273.15;
                    double es = 6.112 * Math.Exp((17.67 * tStartC) / (tStartC + 243.5));
                    double rs = Eps * es / Math.Max(10.0, pStartMoist - es);
                    double numer = (Rd * tK + Lv * rs) / Cp;
                    double denom = 1.0 + (Lv * Lv * rs * Eps) / (Cp * Rd * tK * tK);
                    double dTdLnP = numer / denom;
                    double dLnP = Math.Log(pNext / pStartMoist);
                    tParcelNextC = tStartC + dTdLnP * dLnP;
                }

                double tParcelMidC = 0.5 * (tParcelC + tParcelNextC);
                double? tEnvMidC = envTempAtPressure(pMid);
                if (tEnvMidC.HasValue)
                {
                    double diff = tParcelMidC - tEnvMidC.Value;
                    double dLnP = Math.Log(pCur / pNext);
                    double dEnergy = Rd * diff * dLnP;

                    if (pMid <= pLcl + 5.0 && diff > 0.0)
                    {
                        if (!foundLfc)
                        {
                            foundLfc = true;
                            res.LfcHpa = Math.Round(pMid);
                            negCin = accumNeg;
                        }
                        posCape += dEnergy;
                    }
                    else if (!foundLfc && diff < 0.0)
                    {
                        accumNeg += dEnergy;
                    }

                    if (foundLfc && prevDiff > 0.0 && diff <= 0.0)
                        res.ElHpa = Math.Round(pMid);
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

            var primaryOpt = GetPrimaryOption();
            var activeOpts = GetActiveOverlayOptions();
            bool multiMode = activeOpts.Count > 1;

            ModelSoundingData primaryData = null;
            if (primaryOpt != null)
                _loadedByApiId.TryGetValue(primaryOpt.ApiModelId, out primaryData);

            using (var titleFont = new Font("Segoe UI", 10.8f, FontStyle.Bold))
            using (var subNoteFont = new Font("Segoe UI", 8.4f, FontStyle.Bold))
            using (var axisFont = new Font("Segoe UI", 8.0f))
            using (var altAxisFont = new Font("Segoe UI", 7.8f, FontStyle.Bold))
            using (var boxHeadFont = new Font("Segoe UI", 8.8f, FontStyle.Bold))
            using (var darkBrush = new SolidBrush(Color.FromArgb(15, 23, 42)))
            using (var warnBrush = new SolidBrush(Color.FromArgb(180, 83, 9)))
            using (var mutedBrush = new SolidBrush(Color.FromArgb(100, 116, 139)))
            using (var altBrush = new SolidBrush(Color.FromArgb(30, 64, 175)))
            {
                bool isEmagram = _chkEmagram.Checked;
                string diagType = isEmagram ? "Emagram" : "Skew-T / Log-P";
                string modelTitle = multiMode
                    ? string.Format(CsCz, "Porovnání {0} modelů (primární: {1})", activeOpts.Count, primaryOpt != null ? primaryOpt.ShortName : "")
                    : (primaryOpt != null ? primaryOpt.DisplayName : "Model");

                string header = string.Format(
                    CsCz,
                    "Předpovědní termodiagram ({4}) — {0}  |  {1:0.00}° N, {2:0.00}° E ({3})",
                    modelTitle, _lat, _lon, _regionCode, diagType);
                g.DrawString(header, titleFont, darkBrush, 20, 6);

                int topMargin = 42;
                string subLine = _validityRangeNote ?? "";
                if (primaryOpt != null && !string.IsNullOrEmpty(primaryOpt.ProxyNote))
                    subLine = string.IsNullOrEmpty(subLine) ? ("ℹ " + primaryOpt.ProxyNote) : (subLine + "   |   ℹ " + primaryOpt.ProxyNote);
                if (_pendingLoads > 0 && !string.IsNullOrEmpty(_statusText))
                    subLine = _statusText;
                if (!string.IsNullOrEmpty(subLine))
                {
                    g.DrawString(subLine, subNoteFont, (primaryOpt != null && !string.IsNullOrEmpty(primaryOpt.ProxyNote)) ? warnBrush : mutedBrush, 22, 26);
                    topMargin = 50;
                }

                if (_masterTimes.Count == 0 || primaryData == null)
                {
                    string msg = !string.IsNullOrEmpty(_statusText)
                        ? _statusText
                        : (primaryData != null && !string.IsNullOrEmpty(primaryData.LoadError) ? "Termodiagram nelze načíst: " + primaryData.LoadError : "Načítám...");
                    g.DrawString(msg, titleFont, mutedBrush, 24, topMargin + 12);
                    return;
                }

                int leftAxisW = 118;
                int windStaffWidth = 96;
                int rightPanelWidth = 320;
                int bottomMargin = multiMode ? 62 : 48;
                Rectangle plot = new Rectangle(leftAxisW, topMargin, w - leftAxisW - windStaffWidth - rightPanelWidth - 18, h - topMargin - bottomMargin);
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

                int masterIdx = Math.Max(0, Math.Min(_masterTimes.Count - 1, _trkTime.Value));
                string activeIso = _masterTimes[masterIdx];
                int pTi = primaryData.GetTimeIndexForIso(activeIso);

                var inversions = pTi >= 0
                    ? DetectInversions(p => primaryData.GetTemp(p, pTi))
                    : new List<InversionLayer>();

                int baseP = (pTi >= 0 && primaryData.GetTemp(975, pTi).HasValue) ? 975 : 1000;
                double? tLow = pTi >= 0 ? primaryData.GetTemp(baseP, pTi) : null;
                double? tdLow = pTi >= 0 ? primaryData.GetDewPoint(baseP, pTi) : null;
                ParcelProfileResult parcelRes = null;
                if (tLow.HasValue && tdLow.HasValue)
                    parcelRes = ComputeParcelProfile(baseP, tLow.Value, tdLow.Value, p => primaryData.InterpolateEnvTemp(p, pTi));

                Region prevClip = g.Clip;
                g.SetClip(plot);

                // Highlight detected inversion layers (primary model)
                if (inversions.Count > 0)
                {
                    using (var invBrush = new SolidBrush(Color.FromArgb(42, 245, 158, 11)))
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
                                string.Format(CsCz, "Inverze +{0:0.0} °C", inv.DeltaTC),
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

                // Isotherms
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

                // Parcel curve (primary model)
                if (_chkParcel.Checked && parcelRes != null && parcelRes.ParcelCurvePT.Count >= 2)
                {
                    var pPts = new List<PointF>(parcelRes.ParcelCurvePT.Count);
                    foreach (var kv in parcelRes.ParcelCurvePT)
                    {
                        float py = pToY(kv.Key);
                        pPts.Add(new PointF(tToX(kv.Value, py), py));
                    }
                    using (var parcelPen = new Pen(Color.FromArgb(147, 51, 234), 1.9f) { DashStyle = DashStyle.Dot })
                        g.DrawLines(parcelPen, pPts.ToArray());

                    DrawLevelTag(g, plot, pToY, parcelRes.LclHpa, "LCL", Color.FromArgb(37, 99, 235), axisFont);
                    DrawLevelTag(g, plot, pToY, parcelRes.LfcHpa, "LFC", Color.FromArgb(217, 119, 6), axisFont);
                    DrawLevelTag(g, plot, pToY, parcelRes.ElHpa, "EL", Color.FromArgb(147, 51, 234), axisFont);
                }

                // Draw all active models (secondary models first, primary on top for max clarity)
                for (int oi = activeOpts.Count - 1; oi >= 0; oi--)
                {
                    var opt = activeOpts[oi];
                    ModelSoundingData mData;
                    if (!_loadedByApiId.TryGetValue(opt.ApiModelId, out mData) || mData == null)
                        continue;

                    int mTi = mData.GetTimeIndexForIso(activeIso);
                    if (mTi < 0) continue;

                    var tPts = new List<PointF>();
                    var tdPts = new List<PointF>();
                    foreach (int p in Levels)
                    {
                        double? temp = mData.GetTemp(p, mTi);
                        if (!temp.HasValue) continue;
                        float py = pToY(p);
                        tPts.Add(new PointF(tToX(temp.Value, py), py));

                        double? td = mData.GetDewPoint(p, mTi);
                        if (td.HasValue)
                            tdPts.Add(new PointF(tToX(td.Value, py), py));
                    }

                    bool isPrimary = (opt == primaryOpt);
                    Color tColor = multiMode ? opt.LineColor : Color.FromArgb(220, 38, 38);
                    Color tdColor = multiMode ? opt.LineColor : Color.FromArgb(16, 185, 129);
                    float tWidth = isPrimary ? 2.7f : 2.1f;
                    float tdWidth = isPrimary ? 2.1f : 1.65f;

                    if (tdPts.Count >= 2)
                    {
                        using (var tdPen = new Pen(tdColor, tdWidth))
                        {
                            if (multiMode) tdPen.DashStyle = DashStyle.Dash;
                            g.DrawLines(tdPen, tdPts.ToArray());
                        }
                    }
                    if (tPts.Count >= 2)
                    {
                        using (var tPen = new Pen(tColor, tWidth))
                            g.DrawLines(tPen, tPts.ToArray());
                    }
                }

                g.Clip = prevClip;

                using (var borderPen = new Pen(Color.FromArgb(100, 116, 139), 1.2f))
                    g.DrawRectangle(borderPen, plot);

                // Pressure + real geopotential altitude labels + vertical wind barb staff (primary model)
                int[] labeledLevels = { 1000, 950, 900, 850, 800, 700, 600, 500, 400, 300, 200 };
                var labelSet = new HashSet<int>(labeledLevels);
                float barbAxisX = plot.Right + 32f;
                g.DrawString("Tlak", axisFont, mutedBrush, 18, plot.Top - 16);
                g.DrawString("m n. m.", altAxisFont, altBrush, plot.Left - 52, plot.Top - 16);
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
                        g.DrawString(pLbl, axisFont, mutedBrush, plot.Left - 58 - sz.Width, py - sz.Height / 2f);

                        int altM = primaryData.GetAltitudeMeters(p, pTi);
                        string altLbl = altM.ToString("0", CultureInfo.InvariantCulture) + " m";
                        SizeF asz = g.MeasureString(altLbl, altAxisFont);
                        g.DrawString(altLbl, altAxisFont, altBrush, plot.Left - asz.Width - 5, py - asz.Height / 2f);

                        double? wMs = primaryData.GetWindMs(p, pTi);
                        double? wDir = primaryData.GetWindDir(p, pTi);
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

                // Bottom legend
                int ly = plot.Bottom + 22;
                if (!multiMode)
                {
                    using (var redB = new SolidBrush(Color.FromArgb(220, 38, 38)))
                    using (var greenB = new SolidBrush(Color.FromArgb(16, 185, 129)))
                    using (var purpleB = new SolidBrush(Color.FromArgb(147, 51, 234)))
                    {
                        g.FillRectangle(redB, plot.Left, ly + 5, 15, 4);
                        g.DrawString("T (°C)", axisFont, darkBrush, plot.Left + 19, ly);
                        g.FillRectangle(greenB, plot.Left + 74, ly + 5, 15, 4);
                        g.DrawString("Td (°C)", axisFont, darkBrush, plot.Left + 93, ly);
                        g.FillRectangle(purpleB, plot.Left + 152, ly + 5, 15, 4);
                        g.DrawString("Částice   |   Modrá: 0 °C   |   Žlutý pás: inverze", axisFont, darkBrush, plot.Left + 171, ly);
                    }
                }
                else
                {
                    int lx = plot.Left;
                    foreach (var opt in activeOpts)
                    {
                        string lbl = opt.ShortName;
                        SizeF sz = g.MeasureString(lbl, boxHeadFont);
                        if (lx + 24 + sz.Width > plot.Right)
                        {
                            lx = plot.Left;
                            ly += 18;
                        }
                        using (var pSolid = new Pen(opt.LineColor, 3f))
                            g.DrawLine(pSolid, lx, ly + 7, lx + 16, ly + 7);
                        g.DrawString(lbl, boxHeadFont, darkBrush, lx + 20, ly);
                        lx += (int)sz.Width + 30;
                    }
                    g.DrawString("Plná čára: T (°C)   |   Čárkovaná: Td (°C)   |   Vítr, inverze a částice dle primárního modelu", axisFont, mutedBrush, plot.Left, ly + 17);
                }

                // Right-side Meteorological Indices Panel (+ Multi-model comparison block when 2+ models active)
                Rectangle idxRect = new Rectangle(plot.Right + windStaffWidth + 6, plot.Top, rightPanelWidth, plot.Height);
                DrawIndicesPanel(g, idxRect, primaryData, pTi, activeIso, activeOpts, baseP, parcelRes, inversions, boxHeadFont, axisFont, darkBrush, mutedBrush);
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
            ModelSoundingData primaryData,
            int ti,
            string activeIso,
            List<ModelOption> activeOpts,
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
            g.DrawString("Indexy (" + primaryData.ShortName + ")", headFont, darkBrush, x, y);
            y += 20;

            if (ti < 0)
            {
                g.DrawString("Primární model nemá data pro tento čas (kratší horizont).", bodyFont, mutedBrush, x, y);
                y += 30;
            }
            else
            {
                double? t850 = primaryData.GetTemp(850, ti);
                double? td850 = primaryData.GetDewPoint(850, ti);
                double? t700 = primaryData.GetTemp(700, ti);
                double? td700 = primaryData.GetDewPoint(700, ti);
                double? t500 = primaryData.GetTemp(500, ti);

                // 1. CAPE + CIN
                double? modelCape = (primaryData.CapeSeries != null && ti < primaryData.CapeSeries.Length) ? primaryData.CapeSeries[ti] : null;
                double? modelCin = (primaryData.CinSeries != null && ti < primaryData.CinSeries.Length) ? primaryData.CinSeries[ti] : null;
                double effCape = modelCape ?? (parcelRes != null ? parcelRes.ProfileCape : 0.0);
                double? effCin = modelCin ?? (parcelRes != null ? (double?)parcelRes.ProfileCin : null);

                string capeCinVal = string.Format(
                    CsCz, "{0:0} / {1} J/kg", effCape,
                    effCin.HasValue ? effCin.Value.ToString("0", CsCz) : "—");
                string capeCinDesc = effCin.HasValue && effCin.Value < -100
                    ? "Silná zádržná vrstva (CIN < −100)"
                    : (effCape >= 1000 ? "Výrazná konvekční energie" : "Model / profil CAPE a CIN");
                DrawIndexRow(g, x, ref y, "CAPE / CIN:", capeCinVal, capeCinDesc, headFont, bodyFont, darkBrush, mutedBrush);

                // 2. LCL / LFC / EL
                string lclStr = (parcelRes != null && parcelRes.LclHpa.HasValue)
                    ? string.Format(CsCz, "{0:0} hPa ({1} m)", parcelRes.LclHpa.Value, primaryData.InterpolateAltitudeMeters(parcelRes.LclHpa.Value, ti))
                    : "N/A";
                string lfcElDesc = (parcelRes != null && parcelRes.LfcHpa.HasValue)
                    ? string.Format(CsCz, "LFC: {0:0} hPa ({1} m) | EL: {2}",
                        parcelRes.LfcHpa.Value,
                        primaryData.InterpolateAltitudeMeters(parcelRes.LfcHpa.Value, ti),
                        parcelRes.ElHpa.HasValue ? (parcelRes.ElHpa.Value.ToString("0", CsCz) + " hPa") : "—")
                    : "Bez hladiny volné konvekce (LFC)";
                DrawIndexRow(g, x, ref y, "Hladina LCL:", lclStr, lfcElDesc, headFont, bodyFont, darkBrush, mutedBrush);

                // 3. Wind Shear
                int p1km = primaryData.GetWindMs(850, ti).HasValue ? 850 : 900;
                double? shear01 = ComputeVectorBulkShearMs(
                    primaryData.GetWindMs(baseP, ti), primaryData.GetWindDir(baseP, ti),
                    primaryData.GetWindMs(p1km, ti), primaryData.GetWindDir(p1km, ti));
                double? shear06 = ComputeVectorBulkShearMs(
                    primaryData.GetWindMs(baseP, ti), primaryData.GetWindDir(baseP, ti),
                    primaryData.GetWindMs(500, ti), primaryData.GetWindDir(500, ti));

                string shearVal = string.Format(
                    CsCz, "{0} / {1} m/s",
                    shear01.HasValue ? shear01.Value.ToString("0.0", CsCz) : "—",
                    shear06.HasValue ? shear06.Value.ToString("0.0", CsCz) : "—");
                string shearDesc = "Vektorový střih přízemí–850 / 500 hPa";
                if (shear06.HasValue)
                {
                    if (shear06.Value >= 20.0) shearDesc = "Silný střih (≥20 m/s — riziko supercel)";
                    else if (shear06.Value >= 12.0) shearDesc = "Střední střih (12–20 m/s — multicely)";
                    else shearDesc = "Slabý střih (<12 m/s — pulzní bouřky)";
                }
                DrawIndexRow(g, x, ref y, "Střih 0–1 / 0–6:", shearVal, shearDesc, headFont, bodyFont, darkBrush, mutedBrush);

                // 4. Inversion
                string invVal = "Žádná";
                string invDesc = "Klesající teplota s výškou (1000–700 hPa)";
                if (inversions != null && inversions.Count > 0)
                {
                    InversionLayer best = inversions[0];
                    foreach (var inv in inversions)
                        if (inv.DeltaTC > best.DeltaTC) best = inv;
                    invVal = string.Format(CsCz, "+{0:0.0} °C ({1}–{2} hPa)", best.DeltaTC, best.BaseHpa, best.TopHpa);
                    invDesc = string.Format(CsCz, "Základna {0} m, vrchol {1} m n. m.",
                        primaryData.GetAltitudeMeters(best.BaseHpa, ti), primaryData.GetAltitudeMeters(best.TopHpa, ti));
                }
                DrawIndexRow(g, x, ref y, "Inverze:", invVal, invDesc, headFont, bodyFont, darkBrush, mutedBrush);

                // 5. K-Index / TT & LI
                string kiStr = "N/A";
                if (t850.HasValue && t500.HasValue && td850.HasValue)
                {
                    double tt = (t850.Value - t500.Value) + (td850.Value - t500.Value);
                    if (t700.HasValue && td700.HasValue)
                    {
                        double ki = (t850.Value - t500.Value) + td850.Value - (t700.Value - td700.Value);
                        kiStr = string.Format(CsCz, "KI {0:0.0} | TT {1:0.0}", ki, tt);
                    }
                    else
                    {
                        kiStr = string.Format(CsCz, "TT {0:0.0}", tt);
                    }
                }
                string liDesc = "";
                if (t500.HasValue && parcelRes != null && parcelRes.ParcelCurvePT.Count > 0)
                {
                    foreach (var kv in parcelRes.ParcelCurvePT)
                    {
                        if (Math.Abs(kv.Key - 500.0) < 6.0)
                        {
                            double li = t500.Value - kv.Value;
                            liDesc = string.Format(CsCz, "Lifted Index (LI): {0:0.0} K", li);
                            break;
                        }
                    }
                }
                DrawIndexRow(g, x, ref y, "K-Index / TT:", kiStr, liDesc, headFont, bodyFont, darkBrush, mutedBrush);

                // 6. Freezing level + T850/T500
                string frzStr = (primaryData.FreezingSeries != null && ti < primaryData.FreezingSeries.Length && primaryData.FreezingSeries[ti].HasValue)
                    ? primaryData.FreezingSeries[ti].Value.ToString("0", CsCz) + " m n. m."
                    : "N/A";
                string tSum = string.Format(
                    CsCz, "T850: {0}  |  T500: {1}",
                    t850.HasValue ? (t850.Value.ToString("0.0", CsCz) + " °C") : "—",
                    t500.HasValue ? (t500.Value.ToString("0.0", CsCz) + " °C") : "—");
                DrawIndexRow(g, x, ref y, "Hladina 0 °C:", frzStr, tSum, headFont, bodyFont, darkBrush, mutedBrush);
            }

            // Multi-model comparison mini-table when 2+ models are overlaid
            if (activeOpts.Count > 1 && y + 48 < rect.Bottom)
            {
                y += 4;
                using (var sepPen = new Pen(Color.FromArgb(203, 213, 225), 1f))
                    g.DrawLine(sepPen, rect.Left + 8, y, rect.Right - 8, y);
                y += 7;

                g.DrawString("Porovnání modelů (T850 | T500 | 0 °C | CAPE)", headFont, darkBrush, x, y);
                y += 19;

                foreach (var opt in activeOpts)
                {
                    if (y + 18 > rect.Bottom - 4) break;
                    ModelSoundingData md;
                    _loadedByApiId.TryGetValue(opt.ApiModelId, out md);

                    using (var dotB = new SolidBrush(opt.LineColor))
                        g.FillEllipse(dotB, x, y + 4, 8, 8);

                    string shortN = opt.ShortName.Length > 11 ? opt.ShortName.Substring(0, 11) : opt.ShortName;
                    g.DrawString(shortN, headFont, darkBrush, x + 12, y);

                    string valsText;
                    if (md == null)
                    {
                        valsText = "načítám...";
                    }
                    else if (!string.IsNullOrEmpty(md.LoadError))
                    {
                        valsText = "nedostupné (" + (md.LoadError.Length > 20 ? md.LoadError.Substring(0, 20) + "…" : md.LoadError) + ")";
                    }
                    else
                    {
                        int mTi = md.GetTimeIndexForIso(activeIso);
                        if (mTi < 0)
                        {
                            valsText = "mimo horizont";
                        }
                        else
                        {
                            double? mt850 = md.GetTemp(850, mTi);
                            double? mt500 = md.GetTemp(500, mTi);
                            double? mfrz = (md.FreezingSeries != null && mTi < md.FreezingSeries.Length) ? md.FreezingSeries[mTi] : null;
                            double? mcape = (md.CapeSeries != null && mTi < md.CapeSeries.Length) ? md.CapeSeries[mTi] : null;
                            valsText = string.Format(
                                CsCz, "{0} | {1} | {2} | {3}",
                                mt850.HasValue ? mt850.Value.ToString("0.0", CsCz) + "°" : "—",
                                mt500.HasValue ? mt500.Value.ToString("0.0", CsCz) + "°" : "—",
                                mfrz.HasValue ? mfrz.Value.ToString("0", CsCz) + "m" : "—",
                                mcape.HasValue ? mcape.Value.ToString("0", CsCz) + "J" : "—");
                        }
                    }

                    g.DrawString(valsText, bodyFont, mutedBrush, x + 102, y + 1);
                    y += 19;
                }
            }
        }

        private static void DrawIndexRow(
            Graphics g, int x, ref int y,
            string label, string val, string desc,
            Font headFont, Font bodyFont, Brush darkBrush, Brush mutedBrush)
        {
            g.DrawString(label, bodyFont, mutedBrush, x, y);
            g.DrawString(val, headFont, darkBrush, x + 104, y - 1);
            y += 16;
            if (!string.IsNullOrEmpty(desc))
            {
                g.DrawString(desc, bodyFont, mutedBrush, x + 4, y);
                y += 17;
            }
            else
            {
                y += 6;
            }
        }
    }
}
