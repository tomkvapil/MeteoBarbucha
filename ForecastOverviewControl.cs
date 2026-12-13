using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class ForecastOverviewBundle
    {
        public string PeriodDescription { get; set; }
        public DateTime FetchedAt { get; set; }
        public bool WindInMs { get; set; }
        public List<WeatherModelInfo> Models { get; set; }
        public Dictionary<string, string> ModelRunTimes { get; set; }
        public Dictionary<string, DateTime> ModelRunUtcTimes { get; set; }

        public ForecastResult Tmin { get; set; }
        public ForecastResult Tmax { get; set; }
        public ForecastResult Precip { get; set; }
        public ForecastResult Snow { get; set; }
        public ForecastResult Wind { get; set; }
        public ForecastResult WindGusts { get; set; }
        public ForecastResult Weather { get; set; }

        public ForecastOverviewBundle()
        {
            Models = new List<WeatherModelInfo>();
            ModelRunTimes = new Dictionary<string, string>();
            ModelRunUtcTimes = new Dictionary<string, DateTime>();
        }
    }

    public static class ForecastOverviewService
    {
        private static readonly HttpClient _http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + UpdateService.CurrentVersion);
            return c;
        }

        public static async Task<ForecastOverviewBundle> FetchOverviewAsync(
            List<WeatherModelInfo> selectedModels,
            DateTime startHour,
            DateTime endHour,
            bool windInMs,
            string openMeteoCustomKeyOrUrl,
            Action<string> log,
            CancellationToken ct)
        {
            var omModels = new List<WeatherModelInfo>();
            if (selectedModels != null)
            {
                foreach (var m in selectedModels)
                {
                    if (CzechData.IsOpenMeteoModel(m.Id))
                        omModels.Add(m);
                }
            }
            if (omModels.Count == 0)
            {
                // Fallback to core Czechia synoptic models
                foreach (var m in CzechData.AvailableModels)
                {
                    if (m.Id == "chmi_aladin_cz_1km" || m.Id == "icon_d2" || m.Id == "ecmwf_ifs025")
                        omModels.Add(m);
                }
            }

            DateTime cleanStart = new DateTime(startHour.Year, startHour.Month, startHour.Day, startHour.Hour, 0, 0);
            DateTime exclusiveEnd = new DateTime(endHour.Year, endHour.Month, endHour.Day, endHour.Hour, 0, 0);
            if (exclusiveEnd <= cleanStart)
                exclusiveEnd = cleanStart.AddHours(24);
            DateTime cleanEnd = exclusiveEnd.AddHours(-1);

            var latList = new List<string>();
            var lonList = new List<string>();
            foreach (var r in CzechData.Regions)
            {
                latList.Add(r.Latitude.ToString("0.0000", CultureInfo.InvariantCulture));
                lonList.Add(r.Longitude.ToString("0.0000", CultureInfo.InvariantCulture));
            }

            bool hasIconD2 = false;
            foreach (var m in omModels)
                if (m.Id == "icon_d2" || m.Id == "dwd_icon_d2_ruc_native") { hasIconD2 = true; break; }
            double maxGridLon = hasIconD2 ? 18.50 : 18.85;

            var gridCoords = new List<Tuple<double, double, string>>();
            for (double lat = 48.55; lat <= 51.06; lat += 0.30)
            {
                for (double lon = 12.10; lon <= maxGridLon; lon += 0.42)
                {
                    double rLat = Math.Round(lat, 2);
                    double rLon = Math.Round(lon, 2);
                    if (!CzechData.IsNearOrInsideCzechia(rLat, rLon, 0.28))
                        continue;
                    latList.Add(rLat.ToString("0.00", CultureInfo.InvariantCulture));
                    lonList.Add(rLon.ToString("0.00", CultureInfo.InvariantCulture));
                    gridCoords.Add(Tuple.Create(rLat, rLon, CzechData.FindRegionCode(rLat, rLon)));
                }
            }

            var modelIds = new List<string>();
            foreach (var m in omModels) modelIds.Add(m.Id);

            string sParam = cleanStart.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
            string eParam = cleanEnd.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture);
            const string vars = "temperature_2m,precipitation,snowfall,wind_speed_10m,wind_gusts_10m,wind_direction_10m,weather_code";

            string query = string.Format(
                CultureInfo.InvariantCulture,
                "latitude={0}&longitude={1}&hourly={2}&models={3}&timezone=Europe%2FPrague&start_hour={4}&end_hour={5}",
                string.Join(",", latList),
                string.Join(",", lonList),
                vars,
                string.Join(",", modelIds),
                Uri.EscapeDataString(sParam),
                Uri.EscapeDataString(eParam));

            string url = WeatherService.BuildOpenMeteoForecastUrl(query, openMeteoCustomKeyOrUrl);
            string json = DiskCache.TryGet(url);
            if (!string.IsNullOrEmpty(json))
            {
                if (log != null) log("Přehled 6 parametrů načten z 12h diskové mezipaměti (0 síťových dotazů).");
            }
            else
            {
                if (log != null) log("Stahuji přehled 6 parametrů (Tmin, Tmax, Srážky, Sníh, Vítr, Počasí) pro " + omModels.Count + " modelů v 1 dotazu...");
                try
                {
                    using (var resp = await _http.GetAsync(url, ct).ConfigureAwait(false))
                    {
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

            string periodDesc = string.Format(
                CultureInfo.InvariantCulture,
                "{0:dd.MM.yyyy HH:00} – {1:dd.MM.yyyy HH:00} ({2:0} h)",
                cleanStart, exclusiveEnd, (exclusiveEnd - cleanStart).TotalHours);

            int days = Math.Max(1, (int)Math.Ceiling((exclusiveEnd - cleanStart).TotalDays));
            var bundle = new ForecastOverviewBundle
            {
                PeriodDescription = periodDesc,
                FetchedAt = DateTime.Now,
                WindInMs = windInMs,
                Models = new List<WeatherModelInfo>(omModels)
            };

            bundle.Tmin = CreateSubResult(WeatherParameter.Temperature2mMin, "°C", windInMs, days, periodDesc, omModels);
            bundle.Tmax = CreateSubResult(WeatherParameter.Temperature2mMax, "°C", windInMs, days, periodDesc, omModels);
            bundle.Precip = CreateSubResult(WeatherParameter.TotalPrecipitation, "mm", windInMs, days, periodDesc, omModels);
            bundle.Snow = CreateSubResult(WeatherParameter.Snowfall, "cm", windInMs, days, periodDesc, omModels);
            bundle.Wind = CreateSubResult(WeatherParameter.WindSpeed10m, windInMs ? "m/s" : "km/h", windInMs, days, periodDesc, omModels);
            bundle.WindGusts = CreateSubResult(WeatherParameter.WindGusts10m, windInMs ? "m/s" : "km/h", windInMs, days, periodDesc, omModels);
            bundle.Weather = CreateSubResult(WeatherParameter.SignificantWeather, "WMO", windInMs, days, periodDesc, omModels);

            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            object parsed = ser.DeserializeObject(json);
            object[] items = parsed as object[];
            if (items == null) items = new object[] { parsed };

            int regionCount = CzechData.Regions.Count;
            bool singleModel = omModels.Count == 1;
            double windScale = windInMs ? (1.0 / 3.6) : 1.0;

            var allSubs = new[] { bundle.Tmin, bundle.Tmax, bundle.Precip, bundle.Snow, bundle.Wind, bundle.WindGusts, bundle.Weather };

            for (int i = 0; i < Math.Min(items.Length, regionCount); i++)
            {
                var r = CzechData.Regions[i];
                var itemDict = items[i] as Dictionary<string, object>;
                if (itemDict == null || !itemDict.ContainsKey("hourly")) continue;
                var hourly = itemDict["hourly"] as Dictionary<string, object>;
                if (hourly == null) continue;

                if (i == 0 && hourly.ContainsKey("time"))
                {
                    var tArr = hourly["time"] as object[];
                    if (tArr != null)
                    {
                        foreach (var t in tArr)
                        {
                            string ts = Convert.ToString(t, CultureInfo.InvariantCulture);
                            foreach (var sub in allSubs)
                            {
                                sub.Dates.Add(ts);
                                sub.TimeSteps.Add(ts);
                            }
                        }
                    }
                }

                foreach (var m in omModels)
                {
                    double?[] tSer = ReadSeries(hourly, "temperature_2m", m.Id, singleModel, 1.0);
                    double?[] pSer = ReadSeries(hourly, "precipitation", m.Id, singleModel, 1.0);
                    double?[] sSer = ReadSeries(hourly, "snowfall", m.Id, singleModel, 1.0);
                    double?[] wSer = ReadSeries(hourly, "wind_speed_10m", m.Id, singleModel, windScale);
                    double?[] gSer = ReadSeries(hourly, "wind_gusts_10m", m.Id, singleModel, windScale);
                    double?[] wxSer = ReadSeries(hourly, "weather_code", m.Id, singleModel, 1.0);

                    SetRegionData(bundle.Tmin, r.Code, m.Id, tSer, Aggregate(tSer, TimeAggregation.Min));
                    SetRegionData(bundle.Tmax, r.Code, m.Id, tSer, Aggregate(tSer, TimeAggregation.Max));
                    SetRegionData(bundle.Precip, r.Code, m.Id, pSer, Aggregate(pSer, TimeAggregation.Sum));
                    SetRegionData(bundle.Snow, r.Code, m.Id, sSer, Aggregate(sSer, TimeAggregation.Sum));
                    SetRegionData(bundle.Wind, r.Code, m.Id, wSer, Aggregate(wSer, TimeAggregation.Max));
                    SetRegionData(bundle.WindGusts, r.Code, m.Id, gSer, Aggregate(gSer, TimeAggregation.Max));
                    SetRegionData(bundle.Weather, r.Code, m.Id, wxSer, ComputePrevailingWeatherCode(wxSer));
                }
            }

            for (int gi = 0; gi < gridCoords.Count && (regionCount + gi) < items.Length; gi++)
            {
                var itemDict = items[regionCount + gi] as Dictionary<string, object>;
                if (itemDict == null || !itemDict.ContainsKey("hourly")) continue;
                var hourly = itemDict["hourly"] as Dictionary<string, object>;
                if (hourly == null) continue;

                double lat = gridCoords[gi].Item1;
                double lon = gridCoords[gi].Item2;
                string rc = gridCoords[gi].Item3;

                var gpTmin = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpTmax = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpPrec = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpSnow = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpWind = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpGust = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };
                var gpWx = new GeoGridPoint { Latitude = lat, Longitude = lon, RegionCode = rc };

                foreach (var m in omModels)
                {
                    double?[] tSer = ReadSeries(hourly, "temperature_2m", m.Id, singleModel, 1.0);
                    double?[] pSer = ReadSeries(hourly, "precipitation", m.Id, singleModel, 1.0);
                    double?[] sSer = ReadSeries(hourly, "snowfall", m.Id, singleModel, 1.0);
                    double?[] wSer = ReadSeries(hourly, "wind_speed_10m", m.Id, singleModel, windScale);
                    double?[] gSer = ReadSeries(hourly, "wind_gusts_10m", m.Id, singleModel, windScale);
                    double?[] dSer = ReadSeries(hourly, "wind_direction_10m", m.Id, singleModel, 1.0);
                    double?[] wxSer = ReadSeries(hourly, "weather_code", m.Id, singleModel, 1.0);

                    gpTmin.ModelSeries[m.Id] = tSer;
                    gpTmin.ModelValues[m.Id] = Aggregate(tSer, TimeAggregation.Min);

                    gpTmax.ModelSeries[m.Id] = tSer;
                    gpTmax.ModelValues[m.Id] = Aggregate(tSer, TimeAggregation.Max);

                    gpPrec.ModelSeries[m.Id] = pSer;
                    gpPrec.ModelValues[m.Id] = Aggregate(pSer, TimeAggregation.Sum);

                    gpSnow.ModelSeries[m.Id] = sSer;
                    gpSnow.ModelValues[m.Id] = Aggregate(sSer, TimeAggregation.Sum);

                    gpWind.ModelSeries[m.Id] = wSer;
                    gpWind.ModelValues[m.Id] = Aggregate(wSer, TimeAggregation.Max);
                    gpWind.WindDirectionSeries[m.Id] = dSer;
                    gpWind.WindDirectionValues[m.Id] = DominantWindDir(wSer, dSer);

                    gpGust.ModelSeries[m.Id] = gSer;
                    gpGust.ModelValues[m.Id] = Aggregate(gSer, TimeAggregation.Max);
                    gpGust.WindDirectionSeries[m.Id] = dSer;
                    gpGust.WindDirectionValues[m.Id] = DominantWindDir(gSer, dSer);

                    gpWx.ModelSeries[m.Id] = wxSer;
                    gpWx.ModelValues[m.Id] = ComputePrevailingWeatherCode(wxSer);
                }

                bundle.Tmin.GridPoints.Add(gpTmin);
                bundle.Tmax.GridPoints.Add(gpTmax);
                bundle.Precip.GridPoints.Add(gpPrec);
                bundle.Snow.GridPoints.Add(gpSnow);
                bundle.Wind.GridPoints.Add(gpWind);
                bundle.WindGusts.GridPoints.Add(gpGust);
                bundle.Weather.GridPoints.Add(gpWx);
            }

            foreach (var sub in allSubs)
                EnsembleStats.SnapshotBaseValues(sub);

            return bundle;
        }

        private static ForecastResult CreateSubResult(
            WeatherParameter param,
            string unit,
            bool windInMs,
            int days,
            string periodDesc,
            List<WeatherModelInfo> models)
        {
            var r = new ForecastResult
            {
                FetchedAt = DateTime.Now,
                ForecastDays = days,
                Parameter = param,
                Unit = unit,
                WindInMs = windInMs,
                PeriodDescription = periodDesc,
                DataSourceLabel = "Open-Meteo (přehled)",
                Models = new List<WeatherModelInfo>(models)
            };
            foreach (var reg in CzechData.Regions)
            {
                r.RegionModelSums[reg.Code] = new Dictionary<string, double?>();
                r.RegionModelSeries[reg.Code] = new Dictionary<string, double?[]>();
            }
            return r;
        }

        private static void SetRegionData(ForecastResult res, string regCode, string modelId, double?[] series, double? val)
        {
            res.RegionModelSeries[regCode][modelId] = series;
            res.RegionModelSums[regCode][modelId] = val;
        }

        private static double?[] ReadSeries(Dictionary<string, object> hourly, string varName, string modelId, bool singleModel, double scale)
        {
            string key = varName + "_" + modelId;
            if (!hourly.ContainsKey(key) && singleModel && hourly.ContainsKey(varName))
                key = varName;
            if (!hourly.ContainsKey(key)) return null;
            var raw = hourly[key] as object[];
            if (raw == null) return null;
            var arr = new double?[raw.Length];
            for (int i = 0; i < raw.Length; i++)
            {
                if (raw[i] != null)
                    arr[i] = Math.Round(Convert.ToDouble(raw[i], CultureInfo.InvariantCulture) * scale, 2);
            }
            return arr;
        }

        private static double? Aggregate(double?[] ser, TimeAggregation agg)
        {
            if (ser == null || ser.Length == 0) return null;
            double sum = 0, min = double.MaxValue, max = double.MinValue;
            int cnt = 0;
            for (int i = 0; i < ser.Length; i++)
            {
                if (!ser[i].HasValue) continue;
                double v = ser[i].Value;
                sum += v;
                if (v < min) min = v;
                if (v > max) max = v;
                cnt++;
            }
            if (cnt == 0) return null;
            if (agg == TimeAggregation.Min) return Math.Round(min, 2);
            if (agg == TimeAggregation.Max) return Math.Round(max, 2);
            if (agg == TimeAggregation.Mean) return Math.Round(sum / cnt, 2);
            return Math.Round(sum, 2);
        }

        private static double? DominantWindDir(double?[] spd, double?[] dir)
        {
            if (spd == null || dir == null) return null;
            int n = Math.Min(spd.Length, dir.Length);
            double maxSpd = double.MinValue;
            double? best = null;
            for (int i = 0; i < n; i++)
            {
                if (spd[i].HasValue && dir[i].HasValue && spd[i].Value >= maxSpd)
                {
                    maxSpd = spd[i].Value;
                    best = dir[i].Value;
                }
            }
            return best;
        }

        /// <summary>
        /// Prevailing weather for forecasters: picks most significant precipitation/thunderstorm/fog phenomenon
        /// if it occurs meaningfully, otherwise the most frequent sky-cover code (Jasno/Polojasno/Zataženo).
        /// </summary>
        public static double? ComputePrevailingWeatherCode(double?[] ser)
        {
            if (ser == null || ser.Length == 0) return null;
            double maxSig = -1;
            int sigCount = 0;
            var skyFreq = new Dictionary<int, int>();
            int valid = 0;

            for (int i = 0; i < ser.Length; i++)
            {
                if (!ser[i].HasValue) continue;
                int c = (int)Math.Round(ser[i].Value);
                valid++;
                if (c >= 45)
                {
                    sigCount++;
                    if (c > maxSig) maxSig = c;
                }
                else
                {
                    int cur;
                    skyFreq.TryGetValue(c, out cur);
                    skyFreq[c] = cur + 1;
                }
            }
            if (valid == 0) return null;
            if (maxSig >= 95 || (sigCount >= Math.Max(1, valid / 5) && maxSig >= 45))
                return maxSig;

            int bestSky = 0;
            int bestFreq = -1;
            foreach (var kv in skyFreq)
            {
                if (kv.Value > bestFreq || (kv.Value == bestFreq && kv.Key > bestSky))
                {
                    bestFreq = kv.Value;
                    bestSky = kv.Key;
                }
            }
            return bestFreq >= 0 ? (double?)bestSky : maxSig;
        }
    }

    public class ForecastOverviewControl : UserControl
    {
        private static readonly CultureInfo CsCz = CultureInfo.GetCultureInfo("cs-CZ");

        private readonly ComboBox _cmbModel;
        private readonly Button _btnLoad;
        private readonly Button _btnExportCsv;
        private readonly Label _lblInfo;
        private readonly TabControl _subTabs;
        private readonly DataGridView _grid;
        private readonly FlowLayoutPanel _multiPanel;

        private readonly Func<Tuple<List<WeatherModelInfo>, DateTime, DateTime, bool, string>> _getQueryParams;
        private readonly Action<string> _log;

        private ForecastOverviewBundle _bundle;
        private CancellationTokenSource _cts;
        private readonly List<Bitmap> _cardBitmaps = new List<Bitmap>();
        private bool _suppressModelEvent;

        private class ModelChoice
        {
            public string Key { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label; }
        }

        public ForecastOverviewControl(
            Func<Tuple<List<WeatherModelInfo>, DateTime, DateTime, bool, string>> getQueryParams,
            Action<string> log)
        {
            _getQueryParams = getQueryParams;
            _log = log;
            Dock = DockStyle.Fill;
            BackColor = Color.FromArgb(241, 245, 249);

            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 46,
                BackColor = Color.White,
                Padding = new Padding(10, 6, 10, 6)
            };

            var lblMod = new Label
            {
                Text = "Zobrazený model:",
                Location = new Point(10, 14),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold)
            };

            _cmbModel = new ComboBox
            {
                Location = new Point(126, 10),
                Width = 235,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbModel.SelectedIndexChanged += async (s, e) =>
            {
                if (!_suppressModelEvent && _bundle != null)
                    await RefreshOverviewDisplayAsync();
            };

            _btnLoad = new Button
            {
                Text = "⟳ Načíst přehled 6 parametrů",
                Location = new Point(372, 8),
                Size = new Size(200, 29),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnLoad.FlatAppearance.BorderSize = 0;
            _btnLoad.Click += async (s, e) => await LoadOverviewAsync();

            _btnExportCsv = new Button
            {
                Text = "Export CSV",
                Location = new Point(580, 8),
                Size = new Size(96, 29),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnExportCsv.Click += (s, e) => ExportOverviewCsv();

            _lblInfo = new Label
            {
                Text = "Klikněte na „Načíst přehled 6 parametrů“ pro rychlou orientaci (Tmin, Tmax, Srážky, Sníh, Vítr, Počasí).",
                Location = new Point(686, 14),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.4f),
                ForeColor = Color.FromArgb(71, 85, 105)
            };

            topBar.Controls.AddRange(new Control[] { lblMod, _cmbModel, _btnLoad, _btnExportCsv, _lblInfo });

            _subTabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold)
            };

            var tabTbl = new TabPage("📊 Přehledová tabulka (14 krajů)") { BackColor = Color.White };
            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                GridColor = Color.FromArgb(226, 232, 240),
                EnableHeadersVisualStyles = false,
                ColumnHeadersHeight = 36
            };
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 41, 59);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _grid.DefaultCellStyle.Font = new Font("Segoe UI", 9f);
            _grid.RowTemplate.Height = 27;
            tabTbl.Controls.Add(_grid);

            var tabMulti = new TabPage("🗺 Multi-view (všech 6 parametrů najednou)") { BackColor = Color.FromArgb(241, 245, 249) };
            _multiPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(8)
            };
            tabMulti.Controls.Add(_multiPanel);

            _subTabs.TabPages.Add(tabTbl);
            _subTabs.TabPages.Add(tabMulti);

            Controls.Add(_subTabs);
            Controls.Add(topBar);
        }

        public bool HasData { get { return _bundle != null; } }

        public void SyncModelRunsFromResult(ForecastResult mainResult)
        {
            if (_bundle == null || mainResult == null) return;
            foreach (var kv in mainResult.ModelRunTimes)
                _bundle.ModelRunTimes[kv.Key] = kv.Value;
            foreach (var kv in mainResult.ModelRunUtcTimes)
                _bundle.ModelRunUtcTimes[kv.Key] = kv.Value;

            var subs = new[] { _bundle.Tmin, _bundle.Tmax, _bundle.Precip, _bundle.Snow, _bundle.Wind, _bundle.WindGusts, _bundle.Weather };
            foreach (var sub in subs)
            {
                if (sub == null) continue;
                foreach (var kv in mainResult.ModelRunTimes) sub.ModelRunTimes[kv.Key] = kv.Value;
                foreach (var kv in mainResult.ModelRunUtcTimes) sub.ModelRunUtcTimes[kv.Key] = kv.Value;
            }
        }

        public async Task LoadOverviewAsync(ForecastResult mainResultForRuns = null)
        {
            if (_getQueryParams == null || IsDisposed || Disposing) return;

            CancelCurrent();
            var myCts = new CancellationTokenSource();
            _cts = myCts;
            var ct = myCts.Token;

            _btnLoad.Enabled = false;
            _lblInfo.Text = "Stahuji přehled 6 parametrů pro zvolené období...";
            _lblInfo.ForeColor = Color.FromArgb(37, 99, 235);

            try
            {
                var q = _getQueryParams();
                var bundle = await ForecastOverviewService.FetchOverviewAsync(
                    q.Item1, q.Item2, q.Item3, q.Item4, q.Item5, _log, ct);

                if (ct.IsCancellationRequested || _cts != myCts || IsDisposed || Disposing)
                    return;

                _bundle = bundle;
                if (mainResultForRuns != null)
                    SyncModelRunsFromResult(mainResultForRuns);

                PopulateModelDropdown();
                _btnExportCsv.Enabled = true;
                _lblInfo.Text = "Období: " + _bundle.PeriodDescription + "  |  Modelů: " + _bundle.Models.Count;
                _lblInfo.ForeColor = Color.FromArgb(6, 95, 70);

                await RefreshOverviewDisplayAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !Disposing)
                {
                    _lblInfo.Text = "Chyba načtení přehledu: " + ex.Message;
                    _lblInfo.ForeColor = Color.FromArgb(185, 28, 28);
                }
            }
            finally
            {
                if (!IsDisposed && !Disposing)
                    _btnLoad.Enabled = true;
            }
        }

        private void PopulateModelDropdown()
        {
            string prevKey = (_cmbModel.SelectedItem is ModelChoice) ? ((ModelChoice)_cmbModel.SelectedItem).Key : null;
            _suppressModelEvent = true;
            try
            {
                _cmbModel.Items.Clear();
                _cmbModel.Items.Add(new ModelChoice { Key = EnsembleStats.KeyMedian, Label = "Medián vybraných modelů (ansámbl)" });
                foreach (var m in _bundle.Models)
                {
                    string lbl = EnsembleStats.FormatModelNameWithRun(_bundle.Tmax, m.Id, m.DisplayName, true);
                    _cmbModel.Items.Add(new ModelChoice { Key = m.Id, Label = lbl });
                }

                int selIdx = 0;
                if (!string.IsNullOrEmpty(prevKey))
                {
                    for (int i = 0; i < _cmbModel.Items.Count; i++)
                    {
                        var mc = _cmbModel.Items[i] as ModelChoice;
                        if (mc != null && mc.Key == prevKey) { selIdx = i; break; }
                    }
                }
                _cmbModel.SelectedIndex = selIdx;
            }
            finally
            {
                _suppressModelEvent = false;
            }
        }

        private async Task RefreshOverviewDisplayAsync()
        {
            if (_bundle == null || IsDisposed || Disposing) return;
            var sel = _cmbModel.SelectedItem as ModelChoice;
            string modelKey = sel != null ? sel.Key : EnsembleStats.KeyMedian;
            string modelLabel = sel != null ? sel.Label : "Medián modelů";

            PopulateOverviewTable(modelKey);
            await PopulateSixParamMultiViewAsync(modelKey, modelLabel);
        }

        private Dictionary<string, double?> ComputeRegionMapForKey(ForecastResult res, string modelKey)
        {
            var regTable = WeatherService.ComputeRegionalTable(res, RegionAggregationMode.RegionAverage);
            var map = new Dictionary<string, double?>();
            var vals = new List<double>();

            foreach (var r in CzechData.Regions)
            {
                if (EnsembleStats.IsSummaryMapKey(modelKey))
                {
                    vals.Clear();
                    foreach (var m in res.Models)
                    {
                        double? v;
                        if (regTable[r.Code].TryGetValue(m.Id, out v) && v.HasValue)
                            vals.Add(v.Value);
                    }
                    int h, t;
                    map[r.Code] = EnsembleStats.ComputeSummaryFromValues(vals, modelKey, 0.0, res.Parameter, out h, out t);
                }
                else
                {
                    double? v;
                    regTable[r.Code].TryGetValue(modelKey, out v);
                    map[r.Code] = v;
                }
            }
            return map;
        }

        private double? ComputeRegionWindDirection(ForecastResult windRes, string regionCode, string modelKey)
        {
            if (windRes == null || windRes.GridPoints == null) return null;
            double sinSum = 0, cosSum = 0;
            int cnt = 0;
            foreach (var gp in windRes.GridPoints)
            {
                if (gp.RegionCode != regionCode) continue;
                if (EnsembleStats.IsSummaryMapKey(modelKey))
                {
                    foreach (var m in windRes.Models)
                    {
                        double? d = WeatherService.GetGridPointWindDirection(gp, m.Id, -1);
                        if (d.HasValue)
                        {
                            double rad = d.Value * Math.PI / 180.0;
                            sinSum += Math.Sin(rad);
                            cosSum += Math.Cos(rad);
                            cnt++;
                        }
                    }
                }
                else
                {
                    double? d = WeatherService.GetGridPointWindDirection(gp, modelKey, -1);
                    if (d.HasValue)
                    {
                        double rad = d.Value * Math.PI / 180.0;
                        sinSum += Math.Sin(rad);
                        cosSum += Math.Cos(rad);
                        cnt++;
                    }
                }
            }
            if (cnt == 0) return null;
            return (Math.Atan2(sinSum, cosSum) * 180.0 / Math.PI + 360.0) % 360.0;
        }

        private void PopulateOverviewTable(string modelKey)
        {
            string wUnit = _bundle.WindInMs ? "m/s" : "km/h";
            var mapTmin = ComputeRegionMapForKey(_bundle.Tmin, modelKey);
            var mapTmax = ComputeRegionMapForKey(_bundle.Tmax, modelKey);
            var mapPrec = ComputeRegionMapForKey(_bundle.Precip, modelKey);
            var mapSnow = ComputeRegionMapForKey(_bundle.Snow, modelKey);
            var mapWind = ComputeRegionMapForKey(_bundle.Wind, modelKey);
            var mapGust = ComputeRegionMapForKey(_bundle.WindGusts, modelKey);
            var mapWx = ComputeRegionMapForKey(_bundle.Weather, modelKey);

            _grid.SuspendLayout();
            _grid.Columns.Clear();
            _grid.Rows.Clear();

            _grid.Columns.Add("Code", "Kód");
            _grid.Columns["Code"].FillWeight = 34;
            _grid.Columns.Add("Name", "Kraj");
            _grid.Columns["Name"].FillWeight = 110;
            _grid.Columns.Add("Tmin", "Tmin (°C)");
            _grid.Columns["Tmin"].FillWeight = 62;
            _grid.Columns.Add("Tmax", "Tmax (°C)");
            _grid.Columns["Tmax"].FillWeight = 62;
            _grid.Columns.Add("Precip", "Srážky (mm)");
            _grid.Columns["Precip"].FillWeight = 66;
            _grid.Columns.Add("Snow", "Sníh (cm)");
            _grid.Columns["Snow"].FillWeight = 62;
            _grid.Columns.Add("Wind", "Vítr / nárazy (" + wUnit + ")");
            _grid.Columns["Wind"].FillWeight = 104;
            _grid.Columns.Add("Weather", "Převládající počasí");
            _grid.Columns["Weather"].FillWeight = 105;

            foreach (string colName in new[] { "Tmin", "Tmax", "Precip", "Snow" })
                _grid.Columns[colName].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

            double sumMin = 0, sumMax = 0, sumP = 0, sumS = 0, sumW = 0, sumG = 0;
            int cntMin = 0, cntMax = 0, cntP = 0, cntS = 0, cntW = 0, cntG = 0;

            foreach (var r in CzechData.Regions)
            {
                int idx = _grid.Rows.Add();
                var row = _grid.Rows[idx];
                row.Cells["Code"].Value = r.Code;
                row.Cells["Name"].Value = r.Name;

                double? tmin = mapTmin[r.Code];
                double? tmax = mapTmax[r.Code];
                double? prec = mapPrec[r.Code];
                double? snow = mapSnow[r.Code];
                double? wind = mapWind[r.Code];
                double? gust = mapGust[r.Code];
                double? wx = mapWx[r.Code];
                double? wdir = ComputeRegionWindDirection(_bundle.Wind, r.Code, modelKey);

                row.Cells["Tmin"].Value = tmin.HasValue ? tmin.Value.ToString("0.0", CsCz) : "—";
                row.Cells["Tmax"].Value = tmax.HasValue ? tmax.Value.ToString("0.0", CsCz) : "—";
                row.Cells["Precip"].Value = prec.HasValue ? prec.Value.ToString("0.0", CsCz) : "—";
                row.Cells["Snow"].Value = snow.HasValue ? snow.Value.ToString("0.0", CsCz) : "—";

                if (tmin.HasValue)
                {
                    sumMin += tmin.Value; cntMin++;
                    row.Cells["Tmin"].Style.BackColor = TintColor(MapRenderer.GetValueColor(tmin.Value, WeatherParameter.Temperature2mMin));
                }
                if (tmax.HasValue)
                {
                    sumMax += tmax.Value; cntMax++;
                    row.Cells["Tmax"].Style.BackColor = TintColor(MapRenderer.GetValueColor(tmax.Value, WeatherParameter.Temperature2mMax));
                }
                if (prec.HasValue)
                {
                    sumP += prec.Value; cntP++;
                    if (prec.Value >= 0.2) row.Cells["Precip"].Style.BackColor = TintColor(MapRenderer.GetValueColor(prec.Value, WeatherParameter.TotalPrecipitation));
                }
                if (snow.HasValue)
                {
                    sumS += snow.Value; cntS++;
                    if (snow.Value >= 0.1) row.Cells["Snow"].Style.BackColor = TintColor(MapRenderer.GetValueColor(snow.Value, WeatherParameter.Snowfall));
                }

                if (wind.HasValue)
                {
                    sumW += wind.Value; cntW++;
                    string dirStr = wdir.HasValue ? (CzechData.FormatWindDirectionCardinal(wdir.Value) + " ") : "";
                    string gStr = gust.HasValue ? (" / " + gust.Value.ToString("0.0", CsCz)) : "";
                    if (gust.HasValue) { sumG += gust.Value; cntG++; }
                    row.Cells["Wind"].Value = dirStr + wind.Value.ToString("0.0", CsCz) + gStr;
                    if (gust.HasValue && ((_bundle.WindInMs && gust.Value >= 15.0) || (!_bundle.WindInMs && gust.Value >= 54.0)))
                        row.Cells["Wind"].Style.BackColor = Color.FromArgb(254, 243, 199);
                }
                else
                {
                    row.Cells["Wind"].Value = "—";
                }

                if (wx.HasValue)
                {
                    row.Cells["Weather"].Value = CzechData.GetWmoShortLabel(wx.Value) + " (WMO " + ((int)Math.Round(wx.Value)) + ")";
                    row.Cells["Weather"].Style.BackColor = TintColor(MapRenderer.GetValueColor(wx.Value, WeatherParameter.SignificantWeather));
                }
                else
                {
                    row.Cells["Weather"].Value = "—";
                }
            }

            // Summary row for ČR
            int sIdx = _grid.Rows.Add();
            var sRow = _grid.Rows[sIdx];
            sRow.DefaultCellStyle.BackColor = Color.FromArgb(226, 232, 240);
            sRow.DefaultCellStyle.Font = new Font("Segoe UI", 9.1f, FontStyle.Bold);
            sRow.Cells["Code"].Value = "ČR";
            sRow.Cells["Name"].Value = "Průměr za ČR";
            sRow.Cells["Tmin"].Value = cntMin > 0 ? (sumMin / cntMin).ToString("0.0", CsCz) : "—";
            sRow.Cells["Tmax"].Value = cntMax > 0 ? (sumMax / cntMax).ToString("0.0", CsCz) : "—";
            sRow.Cells["Precip"].Value = cntP > 0 ? (sumP / cntP).ToString("0.0", CsCz) : "—";
            sRow.Cells["Snow"].Value = cntS > 0 ? (sumS / cntS).ToString("0.0", CsCz) : "—";
            sRow.Cells["Wind"].Value = cntW > 0
                ? ((sumW / cntW).ToString("0.0", CsCz) + (cntG > 0 ? (" / " + (sumG / cntG).ToString("0.0", CsCz)) : ""))
                : "—";
            sRow.Cells["Weather"].Value = "—";

            _grid.ResumeLayout();
        }

        private static Color TintColor(Color c)
        {
            return Color.FromArgb(
                (c.R + 255 * 2) / 3,
                (c.G + 255 * 2) / 3,
                (c.B + 255 * 2) / 3);
        }

        private async Task PopulateSixParamMultiViewAsync(string modelKey, string modelLabel)
        {
            var bundleRef = _bundle;
            if (bundleRef == null) return;

            var specs = new[]
            {
                Tuple.Create("1. Teplota 2m — Minimum (°C)", bundleRef.Tmin),
                Tuple.Create("2. Teplota 2m — Maximum (°C)", bundleRef.Tmax),
                Tuple.Create("3. Celkové srážky (mm)", bundleRef.Precip),
                Tuple.Create("4. Sníh / Sněžení (cm)", bundleRef.Snow),
                Tuple.Create("5. Vítr 10m + směr (" + (bundleRef.WindInMs ? "m/s" : "km/h") + ")", bundleRef.Wind),
                Tuple.Create("6. Převládající počasí (WMO)", bundleRef.Weather)
            };

            var rendered = await Task.Run(() =>
            {
                var list = new List<Tuple<string, Bitmap>>();
                foreach (var sp in specs)
                {
                    var regMap = ComputeRegionMapForKey(sp.Item2, modelKey);
                    Bitmap bmp = MapRenderer.RenderMapBitmap(modelLabel, modelKey, sp.Item2, regMap);
                    list.Add(Tuple.Create(sp.Item1, bmp));
                }
                return list;
            });

            if (IsDisposed || Disposing || _bundle != bundleRef)
            {
                foreach (var item in rendered)
                    if (item.Item2 != null) try { item.Item2.Dispose(); } catch { }
                return;
            }

            _multiPanel.SuspendLayout();
            _multiPanel.Controls.Clear();
            DisposeCardBitmaps();

            foreach (var item in rendered)
            {
                string cardHeader = item.Item1;
                Bitmap bmp = item.Item2;
                _cardBitmaps.Add(bmp);

                var card = new Panel
                {
                    Size = new Size(470, 326),
                    Margin = new Padding(8),
                    BackColor = Color.White,
                    BorderStyle = BorderStyle.FixedSingle,
                    Cursor = Cursors.Hand
                };

                var lbl = new Label
                {
                    Text = cardHeader + "  —  " + modelLabel,
                    Dock = DockStyle.Top,
                    Height = 26,
                    BackColor = Color.FromArgb(15, 23, 42),
                    ForeColor = Color.White,
                    Font = new Font("Segoe UI", 8.7f, FontStyle.Bold),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(8, 0, 0, 0),
                    Cursor = Cursors.Hand
                };

                var pic = new PictureBox
                {
                    Dock = DockStyle.Fill,
                    Image = bmp,
                    SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = Color.FromArgb(245, 248, 252),
                    Cursor = Cursors.Hand
                };

                EventHandler showBig = (s, e) => ShowFullMapPreview(cardHeader + " — " + modelLabel, bmp);
                card.Click += showBig;
                lbl.Click += showBig;
                pic.Click += showBig;

                card.Controls.Add(pic);
                card.Controls.Add(lbl);
                _multiPanel.Controls.Add(card);
            }

            _multiPanel.ResumeLayout();
        }

        private void ShowFullMapPreview(string title, Bitmap bmp)
        {
            if (bmp == null) return;
            using (var dlg = new Form())
            {
                dlg.Text = title;
                dlg.Size = new Size(1080, 720);
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.BackColor = Color.White;
                var pb = new ZoomablePictureBox
                {
                    Dock = DockStyle.Fill,
                    Image = bmp,
                    ShowCzechDetailOverlay = true,
                    BackColor = Color.FromArgb(245, 248, 252)
                };
                dlg.Controls.Add(pb);
                dlg.ShowDialog(FindForm());
            }
        }

        private void ExportOverviewCsv()
        {
            if (_bundle == null || _grid.Rows.Count == 0) return;
            using (var sfd = new SaveFileDialog())
            {
                sfd.Title = "Uložit přehledovou tabulku (CSV)";
                sfd.Filter = "CSV soubor (*.csv)|*.csv";
                sfd.FileName = "prehled_6_parametru_" + DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture) + ".csv";
                if (sfd.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                var sb = new StringBuilder();
                var headers = new List<string>();
                foreach (DataGridViewColumn col in _grid.Columns)
                    headers.Add(col.HeaderText);
                sb.AppendLine(string.Join(";", headers));

                foreach (DataGridViewRow row in _grid.Rows)
                {
                    var cells = new List<string>();
                    foreach (DataGridViewCell c in row.Cells)
                        cells.Add(Convert.ToString(c.Value, CsCz) ?? "");
                    sb.AppendLine(string.Join(";", cells));
                }

                File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(true));
                MessageBox.Show(FindForm(), "Přehledová tabulka byla uložena do:\n" + sfd.FileName, "Export CSV", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void CancelCurrent()
        {
            var cts = _cts;
            _cts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private void DisposeCardBitmaps()
        {
            foreach (var bmp in _cardBitmaps)
            {
                try { bmp.Dispose(); } catch { }
            }
            _cardBitmaps.Clear();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelCurrent();
                DisposeCardBitmaps();
            }
            base.Dispose(disposing);
        }
    }
}
