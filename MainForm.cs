using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class MainForm : Form
    {
        private readonly WeatherService _weatherService = new WeatherService();
        private readonly Random _jitterRng = new Random();
        private ForecastResult _lastResult;
        private readonly Dictionary<string, Dictionary<string, double?>> _modelMapsData = new Dictionary<string, Dictionary<string, double?>>();
        private readonly Dictionary<string, string> _modelMapKeys = new Dictionary<string, string>();
        private readonly Dictionary<string, ForecastResult> _resultCache = new Dictionary<string, ForecastResult>();
        private readonly List<string> _cacheOrder = new List<string>();
        private CancellationTokenSource _fetchCts;
        private bool _suppressAutoFetch;
        private bool _hasUserFetchedOnce;
        private Bitmap _currentPreviewBitmap;

        // Settings state (managed via SettingsDialog and persisted via SettingsManager)
        private int _dataSourceIndex = 0;
        private string _openMeteoKeyOrUrl = "";
        private string _meteologixApiKey = "";
        private string _outputDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MeteoBarbucha");
        private bool _autoRunEnabled = false;
        private int _autoHoursIndex = 1;
        private bool _seasonalThemeAuto = true;
        private int _fixedThemeIndex = 0;
        private bool _imgwSparse6hStep = true;
        private ThemePalette _activeTheme = SeasonalTheme.GetPalette(SeasonalTheme.DetectSeasonForDate(DateTime.Now));
        private string _updateManifestUrl = UpdateService.DefaultManifestUrl;

        // Top header controls (for responsive layout & seasonal theme)
        private ThemedHeaderPanel _headerPanel;
        private Panel _sidebarPanel;
        private Label _lblTitle;
        private Label _lblCopyright;
        private Label _lblSeasonBadge;
        private Label _lblSub;
        private Button _btnHeaderSettings;
        private Button _btnHeaderOpenFolder;
        private Button _btnHeaderFeedback;
        private Button _btnHeaderHelp;
        private Button _btnHeaderUpdate;
        private Button _btnHeaderDiag;

        // Sidebar operational controls
        private ComboBox _cmbParam;
        private ComboBox _cmbWindUnit;
        private ComboBox _cmbRollingWindow;
        private CheckBox _chkWarn;
        private NumericUpDown _numWarn;
        private Button _btnWarnPresets;
        private ComboBox _cmbAggMode;
        private RadioButton _rbDays;
        private RadioButton _rbHours;
        private RadioButton _rbPresets;
        private ComboBox _cmbDays;
        private ComboBox _cmbPresetGroup;
        private ComboBox _cmbPresetItem;
        private DateTimePicker _dtpStart;
        private DateTimePicker _dtpEnd;
        private Label _lblHourRange;
        private CheckedListBox _chkModels;
        private Button _btnRun;
        private Button _btnCancelFetch;
        private Button _btnSaveAll;

        // Timers
        private System.Windows.Forms.Timer _autoTimer;
        private System.Windows.Forms.Timer _ageTimer;
        private System.Windows.Forms.Timer _timelinePlayTimer;
        private System.Windows.Forms.Timer _chmiAutoTimer;

        // Timeline & Tabs
        private TrackBar _trkTimeStep;
        private Label _lblTimeStep;
        private Button _btnPlayTimeline;
        private ComboBox _cmbPlaySpeed;
        private ComboBox _cmbCompareMode;
        private Label _lblRefModel;
        private ComboBox _cmbRefModel;
        private CheckBox _chkShowChmiObs;
        private CheckBox _chkAutoRefreshChmiObs;
        private Label _lblChmiObsStatus;
        private TabControl _tabs;
        private DataGridView _grid;
        private TabPage _tabOverview;
        private ForecastOverviewControl _overviewControl;
        private TabPage _tabUpperAir;
        private EuropeUpperAirControl _upperAirControl;
        private TabPage _tabSynoptic;
        private SynopticChartsControl _synopticControl;

        // ORP Tab controls
        private TabPage _tabOrp;
        private DataGridView _gridOrp;
        private TextBox _txtOrpFilter;
        private CheckBox _chkOrpWarnOnly;

        // Maps & Area tabs
        private ComboBox _cmbMapSelect;
        private Label _lblSelectMap;
        private ZoomablePictureBox _picMap;
        private Label _lblOd;
        private Label _lblDo;
        private int _periodAnchorY;
        private Label _lblModelsHeader;
        private LinkLabel _lnkHiRes, _lnkNeighbors, _lnkGlobal, _lnkAlt, _lnkAll, _lnkNone;
        private Panel _modelDataPanel;
        private Label _lblModelDataHeader;
        private Label _lblModelDataRuns;
        private Label _lblModelDataSpeed;
        private Button _btnForceModelUpdate;
        private LinkLabel _lnkModelDataSubmenu;
        private BufferedFlowLayoutPanel _multiViewPanel;
        private Button _btnBackToMultiView;
        private Button _btnResetZoom;
        private Label _lblZoomHint;
        private TabPage _tabArea;
        private BufferedFlowLayoutPanel _areaMultiViewPanel;
        private ComboBox _cmbAreaPreset;
        private readonly List<ZoomablePictureBox> _areaCards = new List<ZoomablePictureBox>();
        private float _areaZoom = 1.0f;
        private PointF _areaPan = PointF.Empty;
        private bool _syncingAreaView;
        private int _multiViewRenderVersion;

        private class ThemedHeaderPanel : Panel
        {
            public ThemePalette Palette;

            public ThemedHeaderPanel()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Palette != null)
                    SeasonalTheme.PaintHeaderBanner(e.Graphics, ClientRectangle, Palette);
                else
                    base.OnPaint(e);
            }
        }

        private class BufferedFlowLayoutPanel : FlowLayoutPanel
        {
            public BufferedFlowLayoutPanel()
            {
                DoubleBuffered = true;
            }

            protected override Point ScrollToControl(Control activeControl)
            {
                // Prevent WinForms focus changes from jumping scroll position
                return DisplayRectangle.Location;
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                var hme = e as HandledMouseEventArgs;
                if (hme != null) hme.Handled = true;
                ScrollByWheelDelta(e.Delta);
            }

            public void ScrollByWheelDelta(int delta)
            {
                if (!VerticalScroll.Visible || delta == 0)
                    return;

                int stepPx = (int)Math.Round((delta / 120.0) * 96.0);
                if (stepPx == 0)
                    stepPx = delta > 0 ? 16 : -16;

                int curY = -AutoScrollPosition.Y;
                int maxY = Math.Max(0, VerticalScroll.Maximum - VerticalScroll.LargeChange + 1);
                int targetY = Math.Max(0, Math.Min(maxY, curY - stepPx));
                if (targetY != curY)
                {
                    AutoScrollPosition = new Point(-AutoScrollPosition.X, targetY);
                    PerformLayout();
                    Invalidate();
                }
            }
        }

        private class MultiViewCardSlot
        {
            public string ModelName;
            public string ModelKey;
            public Panel MultiCard;
            public Label MultiTitle;
            public PictureBox MultiPic;
            public Panel AreaCard;
            public Label AreaTitle;
            public ZoomablePictureBox AreaPic;
        }

        private readonly List<MultiViewCardSlot> _cardSlots = new List<MultiViewCardSlot>();
        private string _lastCardSignature = "";
        private readonly List<Bitmap> _activeDisplayedBitmaps = new List<Bitmap>();
        private readonly Dictionary<string, List<Tuple<string, string, Bitmap>>> _frameCache = new Dictionary<string, List<Tuple<string, string, Bitmap>>>();
        private readonly List<string> _frameCacheOrder = new List<string>();
        private readonly object _frameRenderLock = new object();

        // Log & Status
        private TextBox _txtLog;
        private ToolStripStatusLabel _lblStatus;
        private ToolStripStatusLabel _lblDataAge;
        private ToolStripProgressBar _progress;

        public MainForm()
        {
            InitializeUi();
            ApplySavedSettings();
            ApplySeasonalTheme();
            UpdateAutoTimer();
            FormClosing += (s, e) =>
            {
                StopTimelinePlayback();
                if (_chmiAutoTimer != null) _chmiAutoTimer.Stop();
                ClearFrameCache();
                SaveCurrentSettings();
            };
            Shown += async (s, e) => await CheckForUpdatesOnStartupAsync();
        }

        private void InitializeUi()
        {
            Text = "MeteoBarbucha ČR — Multi-Model Analyzátor";
            Size = new Size(1420, 840);
            MinimumSize = new Size(1340, 730);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.FromArgb(241, 245, 249);
            KeyPreview = true;
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
                // Ignore if executable icon cannot be extracted
            }

            // Top Header (Seasonal gradient banner + responsive non-overlapping layout)
            _headerPanel = new ThemedHeaderPanel
            {
                Dock = DockStyle.Top,
                Height = 68,
                BackColor = Color.FromArgb(15, 23, 42),
                Padding = new Padding(16, 10, 14, 10),
                Palette = _activeTheme
            };

            _lblTitle = new Label
            {
                Text = "MeteoBarbucha ČR",
                ForeColor = Color.White,
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 15.5f, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(16, 9)
            };

            _lblCopyright = new Label
            {
                Text = "Made with Antigravity 2026",
                ForeColor = Color.FromArgb(96, 165, 250),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Italic),
                AutoSize = true,
                Location = new Point(222, 16)
            };

            _lblSeasonBadge = new Label
            {
                Text = "❄ Zima",
                ForeColor = Color.FromArgb(224, 242, 254),
                BackColor = Color.FromArgb(30, 58, 138),
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                AutoSize = true,
                Padding = new Padding(6, 2, 6, 2),
                Location = new Point(392, 14)
            };

            _lblSub = new Label
            {
                Text = "Multi-modelová analýza předpovědí, shody a výstrah pro 14 krajů a 206 ORP ČR",
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 8.8f),
                AutoSize = false,
                AutoEllipsis = true,
                Location = new Point(18, 40),
                Size = new Size(520, 20)
            };

            _btnHeaderSettings = CreateHeaderButton("⚙ Nastavení", 560, 108, Color.FromArgb(37, 99, 235), Color.FromArgb(59, 130, 246), true);
            _btnHeaderSettings.Click += (s, e) => OpenSettingsDialog();

            _btnHeaderOpenFolder = CreateHeaderButton("Složka výstupů", 674, 116, Color.FromArgb(30, 41, 59), Color.FromArgb(71, 85, 105), false);
            _btnHeaderOpenFolder.Click += (s, e) => OpenOutputFolder();

            _btnHeaderFeedback = CreateHeaderButton("Návrh na změnu", 796, 136, Color.FromArgb(30, 41, 59), Color.FromArgb(71, 85, 105), false);
            _btnHeaderFeedback.Click += (s, e) =>
            {
                string dsLabel = _lastResult != null ? _lastResult.DataSourceLabel : null;
                using (var dlg = new FeedbackDialog(dsLabel))
                    dlg.ShowDialog(this);
            };

            _btnHeaderHelp = CreateHeaderButton("Návod k použití", 1064, 120, Color.FromArgb(16, 185, 129), Color.FromArgb(5, 150, 105), true);
            _btnHeaderHelp.Click += (s, e) =>
            {
                using (var dlg = new HelpDialog())
                    dlg.ShowDialog(this);
            };

            _btnHeaderUpdate = CreateHeaderButton("Aktualizace", 1190, 102, Color.FromArgb(51, 65, 85), Color.FromArgb(100, 116, 139), false);
            _btnHeaderUpdate.Click += (s, e) => OpenUpdateDialog();

            _btnHeaderDiag = CreateHeaderButton("Diagnostika", 1298, 38, Color.FromArgb(51, 65, 85), Color.FromArgb(100, 116, 139), false);
            _btnHeaderDiag.Text = "ℹ";
            _btnHeaderDiag.Click += (s, e) => AppLogger.ShowDiagnosticsDialog(this, _lastResult, GetSelectedDataSource());

            _headerPanel.Controls.AddRange(new Control[]
            {
                _lblTitle, _lblCopyright, _lblSeasonBadge, _lblSub,
                _btnHeaderSettings, _btnHeaderOpenFolder, _btnHeaderFeedback, _btnHeaderHelp, _btnHeaderUpdate, _btnHeaderDiag
            });
            _headerPanel.Resize += (s, e) => LayoutHeaderControls();
            LayoutHeaderControls();

            // Clean Left Sidebar (fits without scrolling!)
            _sidebarPanel = new Panel
            {
                Dock = DockStyle.Left,
                Width = 328,
                BackColor = Color.White,
                Padding = new Padding(14),
                AutoScroll = true
            };
            var sidebar = _sidebarPanel;

            int y = 10;

            var lblParam = new Label { Text = "Parametr předpovědi (a jednotka větru):", Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Location = new Point(14, y), AutoSize = true };
            y += 20;
            _cmbParam = new ComboBox
            {
                Location = new Point(14, y),
                Width = 224,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            foreach (var p in CzechData.AvailableParameters)
                _cmbParam.Items.Add(p);
            _cmbParam.SelectedIndex = 0;

            _cmbWindUnit = new ComboBox
            {
                Location = new Point(244, y),
                Width = 64,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
            };
            _cmbWindUnit.Items.AddRange(new object[] { "m/s", "km/h" });
            _cmbWindUnit.SelectedIndex = 0;
            _cmbWindUnit.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressAutoFetch) return;
                bool toMs = IsWindInMs();
                var p = GetSelectedParameter();
                if (p == WeatherParameter.WindSpeed10m || p == WeatherParameter.WindGusts10m)
                {
                    _suppressAutoFetch = true;
                    try
                    {
                        double scaled = toMs ? ((double)_numWarn.Value / 3.6) : ((double)_numWarn.Value * 3.6);
                        _numWarn.Value = Math.Max(_numWarn.Minimum, Math.Min(_numWarn.Maximum, (decimal)Math.Round(scaled, 1)));
                    }
                    finally { _suppressAutoFetch = false; }
                }
                if (_lastResult != null && (_lastResult.Parameter == WeatherParameter.WindSpeed10m || _lastResult.Parameter == WeatherParameter.WindGusts10m))
                {
                    WeatherService.ConvertWindUnits(_lastResult, toMs);
                    RefreshAllViewsFromLastResult();
                }
            };

            var paramDebounceTimer = new System.Windows.Forms.Timer { Interval = 500 };
            paramDebounceTimer.Tick += async (s, e) =>
            {
                paramDebounceTimer.Stop();
                // Auto-download on parameter change ONLY after user has selected models and initiated at least one run!
                if (_hasUserFetchedOnce && (GetSelectedModels().Count > 0 || GetSelectedDataSource() == DataSourcePreference.AlternativeOpenOnly))
                    await RunFetchAndProcessAsync(true);
            };
            _cmbParam.SelectedIndexChanged += (s, e) =>
            {
                UpdateDefaultWarningForParam();
                if (!_suppressAutoFetch && _hasUserFetchedOnce)
                {
                    paramDebounceTimer.Stop();
                    paramDebounceTimer.Start();
                }
            };
            y += 28;

            var lblWin = new Label { Text = "Klouzavý úhrn / časové okno:", Font = new Font("Segoe UI", 9f, FontStyle.Bold), Location = new Point(14, y), AutoSize = true };
            y += 19;
            _cmbRollingWindow = new ComboBox
            {
                Location = new Point(14, y),
                Width = 294,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbRollingWindow.Items.AddRange(new object[]
            {
                "Celé zvolené období (souhrn)",
                "Max. 1h úhrn / hodinový extrém",
                "Max. 3h klouzavý úhrn / průměr",
                "Max. 6h klouzavý úhrn / průměr",
                "Max. 12h klouzavý úhrn / průměr",
                "Max. 24h klouzavý úhrn / průměr"
            });
            _cmbRollingWindow.SelectedIndex = 0;
            _cmbRollingWindow.SelectedIndexChanged += (s, e) =>
            {
                if (_suppressAutoFetch || _lastResult == null) return;
                StopTimelinePlayback();
                _suppressAutoFetch = true;
                try
                {
                    if (_trkTimeStep != null && _trkTimeStep.Value >= 0)
                        _trkTimeStep.Value = -1;
                    _lastResult.SelectedTimeStepIndex = -1;
                }
                finally
                {
                    _suppressAutoFetch = false;
                }
                EnsembleStats.ApplyRollingWindow(_lastResult, GetSelectedRollingHours());
                UpdateTimeStepLabel();
                RefreshAllViewsFromLastResult();
            };
            y += 28;

            _chkWarn = new CheckBox
            {
                Text = "Výstraha ≥",
                Location = new Point(14, y + 3),
                AutoSize = true,
                Checked = false
            };
            _numWarn = new NumericUpDown
            {
                Location = new Point(108, y),
                Width = 72,
                Minimum = -50,
                Maximum = 5000,
                DecimalPlaces = 1,
                Value = 30.0m,
                Enabled = true
            };
            _btnWarnPresets = new Button
            {
                Text = "Prahy ČHMÚ ▾",
                Location = new Point(186, y - 1),
                Size = new Size(122, 25),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(30, 41, 59),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnWarnPresets.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            _btnWarnPresets.Click += (s, e) => ShowWarningPresetsMenu();

            _chkWarn.CheckedChanged += (s, e) => RefreshWarningOverlay();
            _numWarn.ValueChanged += (s, e) => RefreshWarningOverlay();
            y += 29;

            var lblAgg = new Label { Text = "Výpočet za kraj / ORP:", Font = new Font("Segoe UI", 9f, FontStyle.Bold), Location = new Point(14, y), AutoSize = true };
            y += 19;
            _cmbAggMode = new ComboBox
            {
                Location = new Point(14, y),
                Width = 294,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbAggMode.Items.AddRange(new object[]
            {
                "Průměr v oblasti (ze sítě ČR)",
                "Maximum v oblasti (ze sítě ČR)",
                "Minimum v oblasti (ze sítě ČR)",
                "Správní město (1 bod)"
            });
            _cmbAggMode.SelectedIndex = 0;
            _cmbAggMode.SelectedIndexChanged += (s, e) =>
            {
                if (_lastResult != null)
                    RefreshAllViewsFromLastResult();
            };
            y += 29;

            var lblHorizont = new Label { Text = "Období předpovědi:", Font = new Font("Segoe UI", 9f, FontStyle.Bold), Location = new Point(14, y), AutoSize = true };
            y += 21;

            _rbDays = new RadioButton
            {
                Text = "Horizont dopředu:",
                Location = new Point(14, y),
                AutoSize = true,
                Checked = true
            };
            _cmbDays = new ComboBox
            {
                Location = new Point(168, y - 2),
                Width = 140,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbDays.Items.AddRange(new object[] { "1 den (24 h)", "2 dny (48 h)", "3 dny (72 h)", "5 dní (120 h)", "7 dní (168 h)" });
            _cmbDays.SelectedIndex = 2;
            y += 25;

            _rbHours = new RadioButton
            {
                Text = "Vlastní úsek v hodinách:",
                Location = new Point(14, y),
                AutoSize = true
            };
            y += 23;

            DateTime nowHour = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, 0, 0);
            _periodAnchorY = y;
            _lblOd = new Label { Text = "Od:", Location = new Point(28, y + 3), AutoSize = true };
            _dtpStart = new DateTimePicker
            {
                Location = new Point(62, y),
                Width = 246,
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "dd.MM.yyyy HH:00",
                Value = nowHour,
                Enabled = false
            };
            y += 26;

            _lblDo = new Label { Text = "Do:", Location = new Point(28, y + 3), AutoSize = true };
            _dtpEnd = new DateTimePicker
            {
                Location = new Point(62, y),
                Width = 246,
                Format = DateTimePickerFormat.Custom,
                CustomFormat = "dd.MM.yyyy HH:00",
                Value = nowHour.AddHours(24),
                Enabled = false
            };
            y += 24;

            _lblHourRange = new Label
            {
                Text = "Režim: od aktuální hodiny dopředu",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.1f),
                Location = new Point(62, y),
                AutoSize = true
            };
            y += 21;

            _rbDays.CheckedChanged += (s, e) => UpdatePeriodModeUi();
            _rbHours.CheckedChanged += (s, e) => UpdatePeriodModeUi();

            _rbPresets = new RadioButton
            {
                Text = "Předpovědi:",
                Location = new Point(14, y),
                AutoSize = true
            };
            _cmbPresetGroup = new ComboBox
            {
                Location = new Point(114, y - 2),
                Width = 194,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
            };
            foreach (var grp in ForecastPeriodPresets.GetGroups())
                _cmbPresetGroup.Items.Add(grp);
            _cmbPresetGroup.SelectedIndex = 0;
            y += 25;

            _cmbPresetItem = new ComboBox
            {
                Location = new Point(28, y),
                Width = 280,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
            };
            PopulatePresetSubItems();
            y += 26;

            _rbPresets.CheckedChanged += async (s, e) =>
            {
                UpdatePeriodModeUi();
                if (_rbPresets.Checked && !_suppressAutoFetch && _hasUserFetchedOnce &&
                    (GetSelectedModels().Count > 0 || GetSelectedDataSource() == DataSourcePreference.AlternativeOpenOnly))
                {
                    await RunFetchAndProcessAsync(true);
                }
            };
            _cmbPresetGroup.SelectedIndexChanged += async (s, e) =>
            {
                bool prevSup = _suppressAutoFetch;
                _suppressAutoFetch = true;
                try
                {
                    PopulatePresetSubItems();
                    UpdateHourRangeLabel();
                }
                finally
                {
                    _suppressAutoFetch = prevSup;
                }
                if (!_suppressAutoFetch && _rbPresets.Checked && _hasUserFetchedOnce &&
                    (GetSelectedModels().Count > 0 || GetSelectedDataSource() == DataSourcePreference.AlternativeOpenOnly))
                {
                    await RunFetchAndProcessAsync(true);
                }
            };
            _cmbPresetItem.SelectedIndexChanged += async (s, e) =>
            {
                UpdateHourRangeLabel();
                if (!_suppressAutoFetch && _rbPresets.Checked && _hasUserFetchedOnce &&
                    (GetSelectedModels().Count > 0 || GetSelectedDataSource() == DataSourcePreference.AlternativeOpenOnly))
                {
                    await RunFetchAndProcessAsync(true);
                }
            };

            _dtpStart.ValueChanged += (s, e) => UpdateHourRangeLabel();
            _dtpEnd.ValueChanged += (s, e) => UpdateHourRangeLabel();

            _lblModelsHeader = new Label { Text = "Meteorologické modely:", Font = new Font("Segoe UI", 9.2f, FontStyle.Bold), Location = new Point(14, y), AutoSize = true };
            y += 20;

            // Preset links row for quick model group selection (including Okolní státy)
            _lnkHiRes = new LinkLabel { Text = "Hi-Res", Location = new Point(14, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f, FontStyle.Bold) };
            _lnkNeighbors = new LinkLabel { Text = "Okolní státy", Location = new Point(58, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f, FontStyle.Bold) };
            _lnkGlobal = new LinkLabel { Text = "Globální", Location = new Point(136, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f) };
            _lnkAlt = new LinkLabel { Text = "Alt. zdroje", Location = new Point(190, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f) };
            _lnkAll = new LinkLabel { Text = "Vše", Location = new Point(256, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f) };
            _lnkNone = new LinkLabel { Text = "Nic", Location = new Point(284, y), AutoSize = true, Font = new Font("Segoe UI", 8.3f) };

            _lnkHiRes.Click += (s, e) => SelectModelPreset("hires");
            _lnkNeighbors.Click += (s, e) => SelectModelPreset("neighbors");
            _lnkGlobal.Click += (s, e) => SelectModelPreset("global");
            _lnkAlt.Click += (s, e) => SelectModelPreset("alt");
            _lnkAll.Click += (s, e) => SetAllModelsChecked(true);
            _lnkNone.Click += (s, e) => SetAllModelsChecked(false);
            y += 19;

            _chkModels = new CheckedListBox
            {
                Location = new Point(14, y),
                Size = new Size(294, 178),
                CheckOnClick = true,
                BorderStyle = BorderStyle.FixedSingle
            };
            // IMPORTANT: Zero models selected on startup to protect open APIs!
            foreach (var m in CzechData.AvailableModels)
                _chkModels.Items.Add(m, false);
            y += 186;

            _btnRun = new Button
            {
                Text = "Stáhnout data a spočítat",
                Location = new Point(14, y),
                Size = new Size(294, 38),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnRun.FlatAppearance.BorderSize = 0;
            _btnRun.Click += async (s, e) =>
            {
                _hasUserFetchedOnce = true;
                await RunFetchAndProcessAsync(false);
            };

            _btnCancelFetch = new Button
            {
                Text = "✕ Zrušit",
                Location = new Point(224, y),
                Size = new Size(84, 38),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(220, 38, 38),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Visible = false,
                Cursor = Cursors.Hand
            };
            _btnCancelFetch.FlatAppearance.BorderSize = 0;
            _btnCancelFetch.Click += (s, e) =>
            {
                if (_fetchCts != null)
                    _fetchCts.Cancel();
            };
            y += 43;

            _btnSaveAll = new Button
            {
                Text = "Uložit snímky a tabulky (CSV)",
                Location = new Point(14, y),
                Size = new Size(294, 35),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.3f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnSaveAll.FlatAppearance.BorderSize = 0;
            _btnSaveAll.Click += (s, e) => SaveAllResults(true);
            y += 40;

            _modelDataPanel = new Panel
            {
                Location = new Point(14, y),
                Size = new Size(294, 92),
                BackColor = Color.FromArgb(248, 250, 252),
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(6, 4, 6, 4)
            };

            _lblModelDataHeader = new Label
            {
                Text = "Data stažených modelů:",
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(6, 4),
                AutoSize = true
            };

            _lnkModelDataSubmenu = new LinkLabel
            {
                Text = "Běhy / IMGW ▾",
                Font = new Font("Segoe UI", 8.1f, FontStyle.Bold),
                Location = new Point(192, 4),
                AutoSize = true
            };
            _lnkModelDataSubmenu.Click += (s, e) => OpenSettingsDialog();

            _lblModelDataRuns = new Label
            {
                Text = "Běhy: dosud nestaženo",
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(51, 65, 85),
                Location = new Point(6, 22),
                Size = new Size(280, 18),
                AutoEllipsis = true
            };

            _lblModelDataSpeed = new Label
            {
                Text = "Stav: připraveno (IMGW krok 6 h)",
                Font = new Font("Segoe UI", 8.0f),
                ForeColor = Color.FromArgb(100, 116, 139),
                Location = new Point(6, 40),
                Size = new Size(280, 18),
                AutoEllipsis = true
            };

            _btnForceModelUpdate = new Button
            {
                Text = "↻ Vynutit aktualizaci dat",
                Location = new Point(6, 61),
                Size = new Size(280, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(30, 41, 59),
                Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnForceModelUpdate.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            _btnForceModelUpdate.Click += async (s, e) =>
            {
                _hasUserFetchedOnce = true;
                await RunFetchAndProcessAsync(false, true);
            };

            _modelDataPanel.Controls.AddRange(new Control[]
            {
                _lblModelDataHeader, _lnkModelDataSubmenu, _lblModelDataRuns, _lblModelDataSpeed, _btnForceModelUpdate
            });

            sidebar.Controls.AddRange(new Control[]
            {
                lblParam, _cmbParam, _cmbWindUnit,
                lblWin, _cmbRollingWindow,
                _chkWarn, _numWarn, _btnWarnPresets,
                lblAgg, _cmbAggMode,
                lblHorizont, _rbDays, _cmbDays, _rbHours, _lblOd, _dtpStart, _lblDo, _dtpEnd, _lblHourRange, _rbPresets, _cmbPresetGroup, _cmbPresetItem,
                _lblModelsHeader, _lnkHiRes, _lnkNeighbors, _lnkGlobal, _lnkAlt, _lnkAll, _lnkNone, _chkModels,
                _btnCancelFetch, _btnRun, _btnSaveAll, _modelDataPanel
            });

            UpdateSidebarPeriodLayout();

            // Background Timers
            _autoTimer = new System.Windows.Forms.Timer();
            _autoTimer.Tick += async (s, e) =>
            {
                // Reschedule next tick with fresh random jitter (+1..12 min)
                ScheduleNextJitteredAutoTick(false);
                if (GetSelectedModels().Count == 0 && GetSelectedDataSource() != DataSourcePreference.AlternativeOpenOnly)
                {
                    AppendLog("Automatické stahování přeskočeno (nejsou vybrány žádné modely).");
                    return;
                }
                AppendLog("Spouštím automatické stažení dat na pozadí...");
                await RunFetchAndProcessAsync(false);
            };

            _ageTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            _ageTimer.Tick += (s, e) => UpdateDataAgeStatus();
            _ageTimer.Start();

            // Main Workspace Panel
            var mainPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(12)
            };

            var timelineBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = 76,
                BackColor = Color.White,
                Padding = new Padding(10, 4, 10, 4)
            };
            var lblTimeTitle = new Label
            {
                Text = "Časová osa:",
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Location = new Point(10, 10),
                AutoSize = true
            };
            _btnPlayTimeline = new Button
            {
                Text = "▶ Přehrát",
                Location = new Point(92, 5),
                Size = new Size(86, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnPlayTimeline.FlatAppearance.BorderSize = 0;
            _btnPlayTimeline.Click += (s, e) => ToggleTimelinePlayback();

            _timelinePlayTimer = new System.Windows.Forms.Timer { Interval = 900 };
            _timelinePlayTimer.Tick += (s, e) => AdvanceTimelineStep();

            _cmbPlaySpeed = new ComboBox
            {
                Location = new Point(182, 5),
                Width = 56,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbPlaySpeed.Items.AddRange(new object[] { "0.5×", "1×", "2×" });
            _cmbPlaySpeed.SelectedIndex = 1;
            _cmbPlaySpeed.SelectedIndexChanged += (s, e) =>
            {
                if (_timelinePlayTimer != null)
                {
                    _timelinePlayTimer.Interval = _cmbPlaySpeed.SelectedIndex == 0 ? 1800 : (_cmbPlaySpeed.SelectedIndex == 2 ? 450 : 900);
                }
            };

            _trkTimeStep = new TrackBar
            {
                Location = new Point(242, 4),
                AutoSize = false,
                Size = new Size(260, 28),
                Minimum = -1,
                Maximum = -1,
                Value = -1,
                TickStyle = TickStyle.None,
                Enabled = false
            };
            _lblTimeStep = new Label
            {
                Text = "Celé období (souhrn)   |   Zkratky: Mezerník (přehrát), ← / → (krok)",
                ForeColor = Color.FromArgb(37, 99, 235),
                Font = new Font("Segoe UI", 8.6f, FontStyle.Bold),
                Location = new Point(508, 10),
                AutoSize = true
            };
            _trkTimeStep.ValueChanged += (s, e) => OnTimeStepChanged();

            // Row 2: Ensemble comparison modes + Live ČHMÚ station observations
            var lblComp = new Label
            {
                Text = "Porovnání:",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(8, 45),
                AutoSize = true
            };
            _cmbCompareMode = new ComboBox
            {
                Location = new Point(78, 42),
                Width = 186,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbCompareMode.Items.AddRange(new object[]
            {
                "Standardní hodnoty",
                "Δ Odchylka od ref. modelu",
                "Δ Změna oproti min. běhu"
            });
            _cmbCompareMode.SelectedIndex = 0;
            _cmbCompareMode.SelectedIndexChanged += (s, e) => OnComparisonOrStationOptionChanged();

            _lblRefModel = new Label
            {
                Text = "Ref.:",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Location = new Point(270, 45),
                AutoSize = true,
                Enabled = false
            };
            _cmbRefModel = new ComboBox
            {
                Location = new Point(304, 42),
                Width = 176,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = false
            };
            _cmbRefModel.SelectedIndexChanged += (s, e) => OnComparisonOrStationOptionChanged();

            _chkShowChmiObs = new CheckBox
            {
                Text = "Stanice ČHMÚ (OpenData)",
                Location = new Point(490, 44),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                ForeColor = Color.FromArgb(6, 95, 70),
                Cursor = Cursors.Hand
            };
            _chkShowChmiObs.CheckedChanged += async (s, e) => await OnChmiStationsToggledAsync();

            _chkAutoRefreshChmiObs = new CheckBox
            {
                Text = "Auto 10 min",
                Location = new Point(682, 44),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Color.FromArgb(51, 65, 85),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _chkAutoRefreshChmiObs.CheckedChanged += (s, e) => UpdateChmiAutoTimer();

            _chmiAutoTimer = new System.Windows.Forms.Timer { Interval = 10 * 60 * 1000 };
            _chmiAutoTimer.Tick += async (s, e) => await OnChmiAutoTimerTickAsync();

            _lblChmiObsStatus = new Label
            {
                Text = "",
                Location = new Point(782, 46),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.3f),
                ForeColor = Color.FromArgb(100, 116, 139)
            };

            timelineBar.Controls.AddRange(new Control[]
            {
                lblTimeTitle, _btnPlayTimeline, _cmbPlaySpeed, _trkTimeStep, _lblTimeStep,
                lblComp, _cmbCompareMode, _lblRefModel, _cmbRefModel, _chkShowChmiObs, _chkAutoRefreshChmiObs, _lblChmiObsStatus
            });

            _tabs = new TabControl { Dock = DockStyle.Fill };

            // Tab 1: Kraje Table
            var tabTable = new TabPage("Tabulka krajů (14 krajů)");
            _grid = CreateStyledGrid(true);
            tabTable.Controls.Add(_grid);

            // Tab 2: ORP Table (206 ORP municipalities)
            _tabOrp = new TabPage("Tabulka ORP (206 obcí)");
            var orpTop = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Color.White, Padding = new Padding(8) };
            var lblOrpSearch = new Label { Text = "Hledat ORP / kraj:", Location = new Point(10, 12), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            _txtOrpFilter = new TextBox { Location = new Point(134, 9), Width = 190 };
            _txtOrpFilter.TextChanged += (s, e) => { if (_lastResult != null) PopulateOrpGrid(_lastResult); };

            _chkOrpWarnOnly = new CheckBox
            {
                Text = "Jen ORP nad prahem shody (≥ 50 % modelů)",
                Location = new Point(340, 11),
                AutoSize = true
            };
            _chkOrpWarnOnly.CheckedChanged += (s, e) => { if (_lastResult != null) PopulateOrpGrid(_lastResult); };

            var btnExportOrp = new Button
            {
                Text = "Exportovat ORP do CSV",
                Location = new Point(645, 7),
                Size = new Size(165, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnExportOrp.FlatAppearance.BorderSize = 0;
            btnExportOrp.Click += (s, e) => ExportOrpCsvOnly();

            var lblOrpHint = new Label
            {
                Text = "Dvojklik na řádek ORP otevře meteogram / sondáž",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.3f),
                Location = new Point(822, 13),
                AutoSize = true
            };

            orpTop.Controls.AddRange(new Control[] { lblOrpSearch, _txtOrpFilter, _chkOrpWarnOnly, btnExportOrp, lblOrpHint });

            _gridOrp = CreateStyledGrid(false);
            _gridOrp.CellDoubleClick += OnOrpRowDoubleClicked;
            _tabOrp.Controls.Add(_gridOrp);
            _tabOrp.Controls.Add(orpTop);

            // Tab 3: Maps (Multi-view + Detail)
            var tabMaps = new TabPage("Mapy ČR (Multi-view / Detail)");
            var mapTop = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8), BackColor = Color.White };

            _btnBackToMultiView = new Button
            {
                Text = "← Zpět na Multi-view",
                Location = new Point(10, 9),
                Size = new Size(155, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Visible = false,
                Cursor = Cursors.Hand
            };
            _btnBackToMultiView.FlatAppearance.BorderSize = 0;
            _btnBackToMultiView.Click += (s, e) => SwitchToMultiView();

            _lblSelectMap = new Label { Text = "Detail mapy:", Location = new Point(175, 13), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Enabled = false };
            _cmbMapSelect = new ComboBox { Location = new Point(262, 10), Width = 280, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
            _cmbMapSelect.SelectedIndexChanged += (s, e) =>
            {
                if (_cmbMapSelect.SelectedItem != null && _picMap.Visible)
                    DisplaySelectedMap();
            };

            _btnResetZoom = new Button
            {
                Text = "Resetovat zoom",
                Location = new Point(552, 9),
                Size = new Size(118, 28),
                FlatStyle = FlatStyle.Flat,
                Visible = false
            };
            _lblZoomHint = new Label
            {
                Text = "Klikněte na libovolnou mapu v Multi-view pro detail a zoom",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.5f),
                Location = new Point(680, 14),
                AutoSize = true
            };

            mapTop.Controls.AddRange(new Control[] { _btnBackToMultiView, _lblSelectMap, _cmbMapSelect, _btnResetZoom, _lblZoomHint });

            _picMap = new ZoomablePictureBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(245, 248, 252),
                ShowCzechDetailOverlay = true,
                Visible = false
            };
            _picMap.ImageMouseMoved += OnMapMouseMoved;
            _picMap.ImageClicked += pt => OpenMeteogramAtPixel(pt, _cmbMapSelect.SelectedItem != null ? _cmbMapSelect.SelectedItem.ToString() : null);
            _btnResetZoom.Click += (s, e) => _picMap.ResetView();

            _multiViewPanel = new BufferedFlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(10),
                Visible = true
            };

            tabMaps.Controls.Add(_picMap);
            tabMaps.Controls.Add(_multiViewPanel);
            tabMaps.Controls.Add(mapTop);

            // Tab 4: Výběr oblast
            _tabArea = new TabPage("Výběr oblast");
            var areaTop = new Panel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(8), BackColor = Color.White };
            var lblArea = new Label { Text = "Oblast zájmu:", Location = new Point(10, 13), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
            _cmbAreaPreset = new ComboBox { Location = new Point(100, 10), Width = 220, DropDownStyle = ComboBoxStyle.DropDownList };
            _cmbAreaPreset.Items.AddRange(new object[]
            {
                "Celá ČR (výchozí)",
                "Praha a Střední Čechy",
                "Šumava / Jižní Čechy",
                "Západní Čechy (PLK / KVK)",
                "Krušné hory / Ústecko",
                "Krkonoše / Liberecko",
                "Východní Čechy (HKK / PAK)",
                "Kraj Vysočina",
                "Jižní Morava",
                "Jeseníky / Olomoucko",
                "Beskydy / Ostravsko"
            });
            _cmbAreaPreset.SelectedIndex = 0;
            _cmbAreaPreset.SelectedIndexChanged += (s, e) => ApplyAreaPreset(_cmbAreaPreset.SelectedIndex);

            var btnZoomIn = new Button
            {
                Text = "Lupa +",
                Location = new Point(332, 9),
                Size = new Size(76, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnZoomIn.FlatAppearance.BorderSize = 0;
            btnZoomIn.Click += (s, e) => ZoomAllAreaCards(1.25f);

            var btnZoomOut = new Button
            {
                Text = "Lupa −",
                Location = new Point(414, 9),
                Size = new Size(76, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnZoomOut.FlatAppearance.BorderSize = 0;
            btnZoomOut.Click += (s, e) => ZoomAllAreaCards(1f / 1.25f);

            var btnAreaReset = new Button
            {
                Text = "Celá ČR (0)",
                Location = new Point(496, 9),
                Size = new Size(92, 28),
                FlatStyle = FlatStyle.Flat
            };
            btnAreaReset.Click += (s, e) =>
            {
                _cmbAreaPreset.SelectedIndex = 0;
                ApplyAreaPreset(0);
            };

            var lblAreaHint = new Label
            {
                Text = "Kolečko: plynulé rolování | Ctrl+kolečko nebo +/−: lupa | Šipky: posun | 0: reset",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.4f),
                Location = new Point(598, 14),
                AutoSize = true
            };

            areaTop.Controls.AddRange(new Control[] { lblArea, _cmbAreaPreset, btnZoomIn, btnZoomOut, btnAreaReset, lblAreaHint });

            _areaMultiViewPanel = new BufferedFlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                BackColor = Color.FromArgb(241, 245, 249),
                Padding = new Padding(10)
            };

            _tabArea.Controls.Add(_areaMultiViewPanel);
            _tabArea.Controls.Add(areaTop);

            // Tab 5: Log & Diagnostics
            var tabLog = new TabPage("Log průběhu");
            var logTop = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Color.White, Padding = new Padding(8, 6, 8, 6) };
            var btnLogDiag = new Button
            {
                Text = "Diagnostika provozu...",
                Location = new Point(8, 6),
                Size = new Size(168, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnLogDiag.FlatAppearance.BorderSize = 0;
            btnLogDiag.Click += (s, e) => AppLogger.ShowDiagnosticsDialog(this, _lastResult, GetSelectedDataSource());

            var btnLogFolder = new Button
            {
                Text = "Otevřít složku logů",
                Location = new Point(184, 6),
                Size = new Size(148, 28),
                FlatStyle = FlatStyle.Flat
            };
            btnLogFolder.Click += (s, e) =>
            {
                try
                {
                    string dir = AppLogger.GetLogDirectory();
                    Directory.CreateDirectory(dir);
                    Process.Start("explorer.exe", dir);
                }
                catch { }
            };
            logTop.Controls.Add(btnLogDiag);
            logTop.Controls.Add(btnLogFolder);

            _txtLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                ReadOnly = true,
                Font = new Font("Consolas", 9.5f),
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.FromArgb(226, 232, 240)
            };
            tabLog.Controls.Add(_txtLog);
            tabLog.Controls.Add(logTop);

            _tabOverview = new TabPage("Přehled předpovědi (6 param.)");
            _overviewControl = new ForecastOverviewControl(GetOverviewQueryParams, AppendLog);
            _tabOverview.Controls.Add(_overviewControl);

            _tabUpperAir = new TabPage("Výšková analýza (Evropa)");
            _upperAirControl = new EuropeUpperAirControl(
                () => Tuple.Create(GetPreferredEuropeModelId(), GetSelectedDays(), _openMeteoKeyOrUrl),
                AppendLog);
            _tabUpperAir.Controls.Add(_upperAirControl);

            _tabSynoptic = new TabPage("Synoptika (Evropa)");
            _synopticControl = new SynopticChartsControl(AppendLog);
            _tabSynoptic.Controls.Add(_synopticControl);

            _tabs.TabPages.Add(tabTable);
            _tabs.TabPages.Add(_tabOverview);
            _tabs.TabPages.Add(_tabOrp);
            _tabs.TabPages.Add(tabMaps);
            _tabs.TabPages.Add(_tabArea);
            _tabs.TabPages.Add(_tabUpperAir);
            _tabs.TabPages.Add(_tabSynoptic);
            _tabs.TabPages.Add(tabLog);

            _tabs.SelectedIndexChanged += async (s, e) =>
            {
                try
                {
                    if (_tabs.SelectedTab == _tabOverview && _overviewControl != null && !_overviewControl.HasData && !IsDisposed && !Disposing)
                    {
                        await _overviewControl.LoadOverviewAsync(_lastResult);
                    }
                    else if (_tabs.SelectedTab == _tabUpperAir && _upperAirControl != null && !_upperAirControl.HasData && !IsDisposed && !Disposing)
                    {
                        await _upperAirControl.LoadEuropeAsync(null, GetSelectedDays(), GetPreferredEuropeModelIds());
                    }
                    else if (_tabs.SelectedTab == _tabSynoptic && _synopticControl != null && !_synopticControl.HasData && !IsDisposed && !Disposing)
                    {
                        await _synopticControl.LoadCatalogAsync(null, false);
                    }
                }
                catch
                {
                }
            };

            mainPanel.Controls.Add(_tabs);
            mainPanel.Controls.Add(timelineBar);

            // StatusStrip
            var statusStrip = new StatusStrip();
            _lblStatus = new ToolStripStatusLabel("Připraveno. Vyberte meteorologické modely vlevo a klikněte na 'Stáhnout data a spočítat'.")
            {
                Spring = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            _progress = new ToolStripProgressBar { Width = 150, Style = ProgressBarStyle.Blocks, Visible = false };
            _lblDataAge = new ToolStripStatusLabel("Data: dosud nenačtena")
            {
                ForeColor = Color.FromArgb(71, 85, 105),
                BorderSides = ToolStripStatusLabelBorderSides.Left,
                Padding = new Padding(8, 0, 8, 0)
            };
            var lblVersion = new ToolStripStatusLabel("Verze " + UpdateService.CurrentVersion + "  |  Vydáno: " + UpdateService.ReleaseDate)
            {
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(51, 65, 85),
                BorderSides = ToolStripStatusLabelBorderSides.Left,
                Padding = new Padding(10, 0, 6, 0)
            };

            statusStrip.Items.Add(_lblStatus);
            statusStrip.Items.Add(_progress);
            statusStrip.Items.Add(_lblDataAge);
            statusStrip.Items.Add(lblVersion);

            Controls.Add(mainPanel);
            Controls.Add(sidebar);
            Controls.Add(_headerPanel);
            Controls.Add(statusStrip);

            UpdateSettingsSummaryLabel();
        }

        private void LayoutHeaderControls()
        {
            if (_headerPanel == null || _btnHeaderSettings == null)
                return;

            int right = _headerPanel.ClientSize.Width - 12;
            const int gap = 6;

            Button[] btnsRightToLeft = new Button[]
            {
                _btnHeaderDiag,
                _btnHeaderUpdate,
                _btnHeaderHelp,
                _btnHeaderFeedback,
                _btnHeaderOpenFolder,
                _btnHeaderSettings
            };

            for (int i = 0; i < btnsRightToLeft.Length; i++)
            {
                Button b = btnsRightToLeft[i];
                if (b == null) continue;
                right -= b.Width;
                b.Location = new Point(right, 17);
                right -= gap;
            }

            int maxTextRight = _btnHeaderSettings.Left - 12;

            if (_lblTitle != null && _lblCopyright != null)
            {
                int copyX = _lblTitle.Right + 10;
                _lblCopyright.Location = new Point(copyX, 16);
                _lblCopyright.Visible = (copyX + _lblCopyright.Width <= maxTextRight);
            }

            if (_lblSeasonBadge != null && _lblCopyright != null)
            {
                bool hasSeasonBadge = !string.IsNullOrEmpty(_lblSeasonBadge.Text);
                int badgeX = (_lblCopyright.Visible ? _lblCopyright.Right : _lblTitle.Right) + 10;
                _lblSeasonBadge.Location = new Point(badgeX, 14);
                _lblSeasonBadge.Visible = hasSeasonBadge && (badgeX + _lblSeasonBadge.Width <= maxTextRight);
            }

            if (_lblSub != null)
            {
                int availW = Math.Max(140, maxTextRight - _lblSub.Left);
                _lblSub.Size = new Size(availW, 20);
            }
        }

        private void ApplySeasonalTheme()
        {
            var kind = SeasonalTheme.ResolveActiveKind(_seasonalThemeAuto, _fixedThemeIndex, DateTime.Now);
            _activeTheme = SeasonalTheme.GetPalette(kind);

            BackColor = _activeTheme.WorkspaceBack;
            if (_sidebarPanel != null)
                _sidebarPanel.BackColor = _activeTheme.SidebarBack;
            if (_multiViewPanel != null)
                _multiViewPanel.BackColor = _activeTheme.CardsPanelBack;
            if (_areaMultiViewPanel != null)
                _areaMultiViewPanel.BackColor = _activeTheme.CardsPanelBack;

            if (_headerPanel != null)
            {
                _headerPanel.BackColor = _activeTheme.HeaderStart;
                _headerPanel.Palette = _activeTheme;
                if (_lblTitle != null) _lblTitle.ForeColor = _activeTheme.TitleColor;
                if (_lblCopyright != null) _lblCopyright.ForeColor = _activeTheme.CopyrightColor;
                if (_lblSub != null) _lblSub.ForeColor = _activeTheme.SubtitleColor;
                if (_lblSeasonBadge != null)
                {
                    _lblSeasonBadge.Text = _activeTheme.BadgeText;
                    _lblSeasonBadge.BackColor = _activeTheme.BadgeBack;
                    _lblSeasonBadge.ForeColor = _activeTheme.BadgeFore;
                }

                if (_btnHeaderSettings != null)
                {
                    _btnHeaderSettings.BackColor = _activeTheme.PrimaryAccent;
                    _btnHeaderSettings.FlatAppearance.BorderColor = _activeTheme.PrimaryAccentBorder;
                }

                Button[] secBtns = new Button[] { _btnHeaderOpenFolder, _btnHeaderFeedback };
                foreach (var b in secBtns)
                {
                    if (b == null) continue;
                    b.BackColor = _activeTheme.SecondaryButtonBg;
                    b.FlatAppearance.BorderColor = _activeTheme.SecondaryButtonBorder;
                }

                LayoutHeaderControls();
                _headerPanel.Invalidate();
            }

            if (_btnRun != null)
                _btnRun.BackColor = _activeTheme.PrimaryAccent;
            if (_btnPlayTimeline != null && (_timelinePlayTimer == null || !_timelinePlayTimer.Enabled))
                _btnPlayTimeline.BackColor = _activeTheme.PrimaryAccent;
        }

        private static Button CreateHeaderButton(string text, int x, int width, Color bg, Color border, bool bold)
        {
            var btn = new Button
            {
                Text = text,
                Size = new Size(width, 34),
                Location = new Point(x, 17),
                FlatStyle = FlatStyle.Flat,
                BackColor = bg,
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            if (bold)
                btn.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            btn.FlatAppearance.BorderColor = border;
            return btn;
        }

        private static DataGridView CreateStyledGrid(bool autoFill)
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = true,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = autoFill ? DataGridViewAutoSizeColumnsMode.Fill : DataGridViewAutoSizeColumnsMode.DisplayedCells,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                ColumnHeadersHeight = autoFill ? 68 : 52
            };
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(15, 23, 42);
            g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
            return g;
        }

        private async void OpenSettingsDialog()
        {
            try
            {
                bool triggerRefresh = false;
                using (var dlg = new SettingsDialog(
                    _dataSourceIndex,
                    _openMeteoKeyOrUrl,
                    _meteologixApiKey,
                    _outputDir,
                    _autoRunEnabled,
                    _autoHoursIndex,
                    _seasonalThemeAuto,
                    _fixedThemeIndex,
                    _imgwSparse6hStep,
                    _lastResult))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        _dataSourceIndex = dlg.DataSourceIndex;
                        _openMeteoKeyOrUrl = dlg.OpenMeteoKeyOrUrl;
                        _meteologixApiKey = dlg.MeteologixApiKey;
                        _outputDir = dlg.OutputDir;
                        _autoRunEnabled = dlg.AutoRunEnabled;
                        _autoHoursIndex = dlg.AutoHoursIndex;
                        _seasonalThemeAuto = dlg.SeasonalThemeAuto;
                        _fixedThemeIndex = dlg.FixedThemeIndex;
                        _imgwSparse6hStep = dlg.ImgwSparse6hStep;
                        triggerRefresh = dlg.ForceRefreshRequested;

                        if (dlg.CacheCleared)
                        {
                            _resultCache.Clear();
                            _cacheOrder.Clear();
                        }

                        ApplySeasonalTheme();
                        UpdateSettingsSummaryLabel();
                        UpdateAutoTimer();
                        SaveCurrentSettings();
                    }
                    else if (dlg.CacheCleared)
                    {
                        _resultCache.Clear();
                        _cacheOrder.Clear();
                    }
                }

                if (triggerRefresh && !IsDisposed && !Disposing)
                {
                    _hasUserFetchedOnce = true;
                    await RunFetchAndProcessAsync(false, true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("OpenSettingsDialog: " + ex.Message);
            }
        }

        private void UpdateSettingsSummaryLabel()
        {
            if (_lblModelDataRuns == null || _lblModelDataSpeed == null)
                return;

            string stepTag = _imgwSparse6hStep ? "IMGW krok 6 h" : "IMGW krok 1 h";
            if (_lastResult == null || _lastResult.Models == null || _lastResult.Models.Count == 0)
            {
                _lblModelDataRuns.Text = "Běhy: dosud nestaženo";
                _lblModelDataSpeed.Text = "Stav: připraveno (" + stepTag + ")";
                return;
            }

            var runList = new List<string>();
            foreach (var m in _lastResult.Models)
            {
                if (_lastResult.ModelRunTimes != null && _lastResult.ModelRunTimes.ContainsKey(m.Id))
                {
                    string rt = _lastResult.ModelRunTimes[m.Id];
                    int pIdx = rt.IndexOf('(');
                    string shortRt = pIdx > 0 ? rt.Substring(0, Math.Min(rt.Length, pIdx + 4)) + ")" : rt;
                    runList.Add(m.DisplayName.Split(' ')[0] + " " + shortRt);
                }
            }

            _lblModelDataRuns.Text = runList.Count > 0
                ? "Běh: " + string.Join(", ", runList)
                : "Staženo: " + _lastResult.FetchedAt.ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);

            string ageTag = _lastResult.IsOfflineFallback ? "⚠ OFFLINE" : _lastResult.FetchedAt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            _lblModelDataSpeed.Text = "Hotovo (" + ageTag + ") | " + stepTag;
        }

        private bool IsWindInMs()
        {
            return _cmbWindUnit == null || _cmbWindUnit.SelectedIndex != 1;
        }

        private void ShowWarningPresetsMenu()
        {
            var menu = new ContextMenuStrip();
            var presets = CzechData.GetWarningPresets(GetSelectedParameter(), IsWindInMs());
            foreach (var p in presets)
            {
                var preset = p;
                var item = menu.Items.Add(preset.Label);
                item.Click += (s, e) =>
                {
                    _suppressAutoFetch = true;
                    try
                    {
                        _numWarn.Value = Math.Max(_numWarn.Minimum, Math.Min(_numWarn.Maximum, (decimal)preset.Threshold));
                        _chkWarn.Checked = true;
                    }
                    finally
                    {
                        _suppressAutoFetch = false;
                    }
                    RefreshWarningOverlay();
                };
            }
            menu.Show(_btnWarnPresets, new Point(0, _btnWarnPresets.Height));
        }

        private void SelectModelPreset(string group)
        {
            for (int i = 0; i < _chkModels.Items.Count; i++)
            {
                var m = _chkModels.Items[i] as WeatherModelInfo;
                if (m == null) continue;
                bool check = false;
                if (group == "hires") check = CzechData.IsHighResModel(m.Id);
                else if (group == "neighbors") check = CzechData.IsNeighborCountryModel(m.Id);
                else if (group == "global") check = CzechData.IsGlobalModel(m.Id);
                else if (group == "alt") check = !CzechData.IsOpenMeteoModel(m.Id);
                _chkModels.SetItemChecked(i, check);
            }
        }

        private int GetSelectedRollingHours()
        {
            switch (_cmbRollingWindow.SelectedIndex)
            {
                case 1: return 1;
                case 2: return 3;
                case 3: return 6;
                case 4: return 12;
                case 5: return 24;
                default: return 0;
            }
        }

        private void PopulatePresetSubItems()
        {
            if (_cmbPresetItem == null || _cmbPresetGroup == null) return;
            int prevItemIdx = _cmbPresetItem.SelectedIndex;
            _cmbPresetItem.Items.Clear();

            var freshGroups = ForecastPeriodPresets.GetGroups(DateTime.Now);
            int grpIdx = _cmbPresetGroup.SelectedIndex;
            ForecastPresetGroup grp = (grpIdx >= 0 && grpIdx < freshGroups.Count)
                ? freshGroups[grpIdx]
                : (_cmbPresetGroup.SelectedItem as ForecastPresetGroup);

            if (grp != null)
            {
                foreach (var item in grp.Items)
                    _cmbPresetItem.Items.Add(item);
                if (_cmbPresetItem.Items.Count > 0)
                    _cmbPresetItem.SelectedIndex = (prevItemIdx >= 0 && prevItemIdx < _cmbPresetItem.Items.Count) ? prevItemIdx : 0;
            }
        }

        private Tuple<DateTime, DateTime> GetSelectedPresetRange()
        {
            var item = _cmbPresetItem != null ? _cmbPresetItem.SelectedItem as ForecastPresetItem : null;
            DateTime now = DateTime.Now;
            if (item != null && item.RangeFactory != null)
                return item.RangeFactory(now);
            return Tuple.Create(now.Date.AddHours(6), now.Date.AddHours(22));
        }

        private void UpdatePeriodModeUi()
        {
            bool daysMode = _rbDays.Checked;
            bool hoursMode = _rbHours.Checked;
            bool presetsMode = _rbPresets != null && _rbPresets.Checked;
            _cmbDays.Enabled = daysMode;
            _dtpStart.Enabled = hoursMode;
            _dtpEnd.Enabled = hoursMode;
            if (_cmbPresetGroup != null) _cmbPresetGroup.Enabled = presetsMode;
            if (_cmbPresetItem != null) _cmbPresetItem.Enabled = presetsMode;
            UpdateSidebarPeriodLayout();
            UpdateHourRangeLabel();
        }

        private void UpdateSidebarPeriodLayout()
        {
            if (_lblOd == null || _rbPresets == null) return;
            bool showCustom = _rbHours.Checked;
            _lblOd.Visible = showCustom;
            _dtpStart.Visible = showCustom;
            _lblDo.Visible = showCustom;
            _dtpEnd.Visible = showCustom;

            int y = _periodAnchorY;
            if (showCustom)
            {
                _lblOd.Location = new Point(28, y + 3);
                _dtpStart.Location = new Point(62, y);
                y += 26;
                _lblDo.Location = new Point(28, y + 3);
                _dtpEnd.Location = new Point(62, y);
                y += 24;
            }

            _lblHourRange.Location = new Point(32, y);
            y += 20;
            _rbPresets.Location = new Point(14, y);
            _cmbPresetGroup.Location = new Point(114, y - 2);
            y += 25;
            _cmbPresetItem.Location = new Point(28, y);
            y += 27;

            _lblModelsHeader.Location = new Point(14, y);
            y += 20;
            _lnkHiRes.Location = new Point(14, y);
            _lnkNeighbors.Location = new Point(58, y);
            _lnkGlobal.Location = new Point(136, y);
            _lnkAlt.Location = new Point(190, y);
            _lnkAll.Location = new Point(256, y);
            _lnkNone.Location = new Point(284, y);
            y += 19;

            _chkModels.Location = new Point(14, y);
            _chkModels.Height = showCustom ? 174 : 224;
            y += _chkModels.Height + 8;

            _btnRun.Location = new Point(14, y);
            _btnCancelFetch.Location = new Point(224, y);
            y += 43;
            _btnSaveAll.Location = new Point(14, y);
            y += 40;
            _modelDataPanel.Location = new Point(14, y);
        }

        private void UpdateHourRangeLabel()
        {
            if (_rbDays.Checked)
            {
                _lblHourRange.Text = "Režim: od aktuální hodiny dopředu";
                _lblHourRange.ForeColor = Color.FromArgb(100, 116, 139);
                return;
            }

            if (_rbPresets != null && _rbPresets.Checked)
            {
                var range = GetSelectedPresetRange();
                _lblHourRange.Text = "Úsek: " + ForecastPeriodPresets.FormatRangePreview(range.Item1, range.Item2);
                _lblHourRange.ForeColor = Color.FromArgb(37, 99, 235);
                return;
            }

            var s = new DateTime(_dtpStart.Value.Year, _dtpStart.Value.Month, _dtpStart.Value.Day, _dtpStart.Value.Hour, 0, 0);
            var e = new DateTime(_dtpEnd.Value.Year, _dtpEnd.Value.Month, _dtpEnd.Value.Day, _dtpEnd.Value.Hour, 0, 0);
            double hours = (e - s).TotalHours;
            if (hours <= 0)
            {
                _lblHourRange.Text = "Chyba: 'Do' musí být po 'Od'";
                _lblHourRange.ForeColor = Color.FromArgb(220, 38, 38);
            }
            else
            {
                _lblHourRange.Text = "Rozsah: " + hours.ToString("0", CultureInfo.InvariantCulture) + " hodin";
                _lblHourRange.ForeColor = Color.FromArgb(37, 99, 235);
            }
        }

        private void SetAllModelsChecked(bool state)
        {
            for (int i = 0; i < _chkModels.Items.Count; i++)
                _chkModels.SetItemChecked(i, state);
        }

        private void OpenOutputFolder()
        {
            string dir = (_outputDir ?? "").Trim();
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }

        private Tuple<List<WeatherModelInfo>, DateTime, DateTime, bool, string> GetOverviewQueryParams()
        {
            var models = GetSelectedModels();
            DateTime nowLocal = DateTime.Now;
            DateTime nowHour = new DateTime(nowLocal.Year, nowLocal.Month, nowLocal.Day, nowLocal.Hour, 0, 0);
            DateTime startH, endH;

            if (_rbHours != null && _rbHours.Checked)
            {
                startH = _dtpStart.Value;
                endH = _dtpEnd.Value;
            }
            else if (_rbPresets != null && _rbPresets.Checked)
            {
                var pr = GetSelectedPresetRange();
                startH = pr.Item1;
                endH = pr.Item2;
            }
            else
            {
                int days = GetSelectedDays();
                startH = nowHour;
                endH = nowHour.AddHours(days * 24);
            }

            return Tuple.Create(models, startH, endH, IsWindInMs(), _openMeteoKeyOrUrl);
        }

        private List<string> GetPreferredEuropeModelIds()
        {
            var res = new List<string>();
            var selModels = GetSelectedModels();
            foreach (var m in selModels)
            {
                if (EuropeUpperAirService.IsSupportedEuropeModel(m.Id) && !res.Contains(m.Id))
                    res.Add(m.Id);
            }
            if (res.Count == 0) res.Add("ecmwf_ifs025");
            return res;
        }

        private string GetPreferredEuropeModelId()
        {
            return GetPreferredEuropeModelIds()[0];
        }

        private int GetSelectedDays()
        {
            switch (_cmbDays.SelectedIndex)
            {
                case 0: return 1;
                case 1: return 2;
                case 2: return 3;
                case 3: return 5;
                case 4: return 7;
                default: return 3;
            }
        }

        private List<WeatherModelInfo> GetSelectedModels()
        {
            var list = new List<WeatherModelInfo>();
            foreach (var item in _chkModels.CheckedItems)
            {
                var m = item as WeatherModelInfo;
                if (m != null) list.Add(m);
            }
            return list;
        }

        private void AppendLog(string message)
        {
            AppLogger.Info(message);
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(AppendLogUiOnly), message);
                return;
            }
            AppendLogUiOnly(message);
        }

        private void AppendLogUiOnly(string message)
        {
            if (_txtLog != null && !_txtLog.IsDisposed)
                _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
        }

        private void ReportDownloadProgress(int current, int total, string text)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<int, int, string>(ReportDownloadProgress), current, total, text);
                return;
            }
            if (total > 0)
            {
                _progress.Style = ProgressBarStyle.Blocks;
                _progress.Maximum = total;
                _progress.Value = Math.Max(0, Math.Min(total, current));
            }
            if (!string.IsNullOrEmpty(text))
            {
                _lblStatus.Text = text;
                if (_lblModelDataSpeed != null)
                    _lblModelDataSpeed.Text = text;
            }
        }

        private WeatherParameter GetSelectedParameter()
        {
            var info = _cmbParam.SelectedItem as WeatherParameterInfo;
            return info != null ? info.Parameter : WeatherParameter.TotalPrecipitation;
        }

        private RegionAggregationMode GetSelectedAggMode()
        {
            if (_cmbAggMode.SelectedIndex == 1) return RegionAggregationMode.RegionMax;
            if (_cmbAggMode.SelectedIndex == 2) return RegionAggregationMode.RegionMin;
            if (_cmbAggMode.SelectedIndex == 3) return RegionAggregationMode.PointValue;
            return RegionAggregationMode.RegionAverage;
        }

        private void UpdateAutoTimer()
        {
            _autoTimer.Stop();
            if (!_autoRunEnabled)
                return;
            ScheduleNextJitteredAutoTick(true);
        }

        private void ScheduleNextJitteredAutoTick(bool logActivation)
        {
            _autoTimer.Stop();
            if (!_autoRunEnabled) return;

            int baseHours = 3;
            switch (_autoHoursIndex)
            {
                case 0: baseHours = 1; break;
                case 1: baseHours = 3; break;
                case 2: baseHours = 6; break;
                case 3: baseHours = 12; break;
            }

            // Add +1 to +12 minutes of random jitter to spread institutional requests across time
            int jitterSeconds = _jitterRng.Next(60, 721);
            int totalMs = (baseHours * 3600 + jitterSeconds) * 1000;
            _autoTimer.Interval = totalMs;
            _autoTimer.Start();

            DateTime nextAt = DateTime.Now.AddMilliseconds(totalMs);
            if (logActivation)
            {
                AppendLog(string.Format(
                    CultureInfo.InvariantCulture,
                    "Automatické stahování zapnuto (interval {0} h + rozložení +{1:0.0} min, další v {2:HH:mm:ss}).",
                    baseHours, jitterSeconds / 60.0, nextAt));
            }
        }

        private void UpdateDataAgeStatus()
        {
            if (_lastResult == null)
            {
                _lblDataAge.Text = "Data: dosud nenačtena";
                _lblDataAge.ForeColor = Color.FromArgb(100, 116, 139);
                return;
            }

            if (_lastResult.IsOfflineFallback)
            {
                _lblDataAge.Text = "⚠ OFFLINE záloha (" + _lastResult.OfflineCachedAt.ToString("dd.MM. HH:mm") + ")";
                _lblDataAge.ForeColor = Color.FromArgb(180, 83, 9);
                return;
            }

            int mins = Math.Max(0, (int)Math.Round((DateTime.Now - _lastResult.FetchedAt).TotalMinutes));
            string agePart = mins == 0 ? "právě teď" : ("před " + mins + " min");
            _lblDataAge.Text = "Staženo: " + agePart + " (" + _lastResult.FetchedAt.ToString("HH:mm") + ")";
            _lblDataAge.ForeColor = mins > 180 ? Color.FromArgb(180, 83, 9) : Color.FromArgb(51, 65, 85);
        }

        private DataSourcePreference GetSelectedDataSource()
        {
            return SettingsDialog.MapIndexToSource(_dataSourceIndex);
        }

        private void ToggleTimelinePlayback()
        {
            if (_timelinePlayTimer.Enabled)
            {
                StopTimelinePlayback();
                return;
            }
            if (!_trkTimeStep.Enabled || _trkTimeStep.Maximum < 0)
                return;

            if (_trkTimeStep.Value < 0 || _trkTimeStep.Value >= _trkTimeStep.Maximum)
                _trkTimeStep.Value = 0;

            _btnPlayTimeline.Text = "⏸ Pauza";
            _btnPlayTimeline.BackColor = Color.FromArgb(217, 119, 6);
            _timelinePlayTimer.Start();
        }

        private void StopTimelinePlayback()
        {
            if (_timelinePlayTimer != null)
                _timelinePlayTimer.Stop();
            if (_btnPlayTimeline != null)
            {
                _btnPlayTimeline.Text = "▶ Přehrát";
                _btnPlayTimeline.BackColor = _activeTheme != null ? _activeTheme.PrimaryAccent : Color.FromArgb(37, 99, 235);
            }
        }

        private void AdvanceTimelineStep()
        {
            if (_lastResult == null || !_trkTimeStep.Enabled || _trkTimeStep.Maximum < 0)
            {
                StopTimelinePlayback();
                return;
            }

            int next = _trkTimeStep.Value + 1;
            if (next < 0 || next > _trkTimeStep.Maximum)
                next = 0;
            _trkTimeStep.Value = next;
        }

        private void StoreResultInMemoryCache(string cacheKey, ForecastResult result)
        {
            _resultCache[cacheKey] = result;
            _cacheOrder.Remove(cacheKey);
            _cacheOrder.Add(cacheKey);
            while (_cacheOrder.Count > 48)
            {
                string oldest = _cacheOrder[0];
                _cacheOrder.RemoveAt(0);
                _resultCache.Remove(oldest);
            }
        }

        private string BuildCacheKey(List<WeatherModelInfo> models, int days, DateTime? startHour, DateTime? endHour, WeatherParameter param, DataSourcePreference ds)
        {
            var ids = new List<string>();
            foreach (var m in models) ids.Add(m.Id);
            string period = (startHour.HasValue && endHour.HasValue)
                ? startHour.Value.ToString("yyyyMMddHH") + "-" + endHour.Value.ToString("yyyyMMddHH")
                : "D" + days + "@" + DateTime.Now.ToString("yyyyMMddHH");
            return ds + "|" + param + "|" + period + "|" + string.Join(",", ids) + "|" + (_meteologixApiKey ?? "").Trim() + "|" + (_openMeteoKeyOrUrl ?? "").Trim();
        }

        private void UpdateDefaultWarningForParam()
        {
            var p = GetSelectedParameter();
            _suppressAutoFetch = true;
            try
            {
                bool isWind = (p == WeatherParameter.WindSpeed10m || p == WeatherParameter.WindGusts10m);
                if (_cmbWindUnit != null)
                    _cmbWindUnit.Enabled = isWind;

                bool warnAllowed = (p != WeatherParameter.CloudCover);
                _chkWarn.Enabled = warnAllowed;
                _numWarn.Enabled = warnAllowed;
                _btnWarnPresets.Enabled = warnAllowed;

                // Auto-enable warning overlay ONLY for UTCI (Max & Min); keep unchecked for CloudCover and other parameters by default
                _chkWarn.Checked = (p == WeatherParameter.UtciMax || p == WeatherParameter.UtciMin);
                _chkWarn.Text = EnsembleStats.IsBelowThresholdWarning(p) ? "Výstraha ≤" : "Výstraha ≥";

                switch (p)
                {
                    case WeatherParameter.UtciMax:
                        _numWarn.Value = 32.0m;
                        break;
                    case WeatherParameter.UtciMin:
                        _numWarn.Value = -13.0m;
                        break;
                    case WeatherParameter.WindGusts10m:
                    case WeatherParameter.WindSpeed10m:
                        _numWarn.Value = IsWindInMs() ? 18.0m : 65.0m;
                        break;
                    case WeatherParameter.TotalPrecipitation:
                        _numWarn.Value = 30.0m;
                        break;
                    case WeatherParameter.Snowfall:
                        _numWarn.Value = 7.0m;
                        break;
                    case WeatherParameter.Temperature2mMax:
                        _numWarn.Value = 31.0m;
                        break;
                    case WeatherParameter.Temperature2mMin:
                        _numWarn.Value = -12.0m;
                        break;
                    case WeatherParameter.Cape:
                        _numWarn.Value = 1000.0m;
                        break;
                    case WeatherParameter.FreezingLevelHeight:
                        _numWarn.Value = 1000.0m;
                        break;
                    case WeatherParameter.DewPoint2m:
                        _numWarn.Value = 16.0m;
                        break;
                    case WeatherParameter.SunshineDuration:
                        _numWarn.Value = 75.0m;
                        break;
                    case WeatherParameter.WinterRoadIndex:
                        _numWarn.Value = 4.0m;
                        break;
                    default:
                        _numWarn.Value = 30.0m;
                        break;
                }
            }
            finally
            {
                _suppressAutoFetch = false;
            }
        }

        private void RefreshWarningOverlay()
        {
            if (_suppressAutoFetch || _lastResult == null) return;
            _lastResult.EffectiveAgreementThreshold = (double)_numWarn.Value;
            _lastResult.WarningThreshold = _chkWarn.Checked ? (double?)_numWarn.Value : null;
            RefreshAllViewsFromLastResult();
        }

        private void RefreshAllViewsFromLastResult()
        {
            if (_lastResult == null) return;
            _lastResult.EffectiveAgreementThreshold = (double)_numWarn.Value;
            _lastResult.WarningThreshold = _chkWarn.Checked ? (double?)_numWarn.Value : null;
            PopulateGrid(_lastResult);
            PopulateOrpGrid(_lastResult);
            BuildSummaryMaps(_lastResult);
            if (_picMap.Visible)
                DisplaySelectedMap();
        }

        private void SetupTimelineForResult(ForecastResult result)
        {
            StopTimelinePlayback();
            _suppressAutoFetch = true;
            try
            {
                if (result != null && result.TimeSteps != null && result.TimeSteps.Count > 1)
                {
                    _trkTimeStep.Minimum = -1;
                    _trkTimeStep.Maximum = result.TimeSteps.Count - 1;
                    _trkTimeStep.Value = Math.Max(-1, Math.Min(result.TimeSteps.Count - 1, result.SelectedTimeStepIndex));
                    _trkTimeStep.Enabled = true;
                    _btnPlayTimeline.Enabled = true;
                }
                else
                {
                    _trkTimeStep.Minimum = -1;
                    _trkTimeStep.Maximum = -1;
                    _trkTimeStep.Value = -1;
                    _trkTimeStep.Enabled = false;
                    _btnPlayTimeline.Enabled = false;
                }
                UpdateTimeStepLabel();
            }
            finally
            {
                _suppressAutoFetch = false;
            }
        }

        private static string FormatComputedDataSpan(ForecastResult result)
        {
            if (result == null) return "";
            if (result.TimeSteps != null && result.TimeSteps.Count > 0)
            {
                DateTime dtStart, dtEnd;
                bool okStart = DateTime.TryParse(result.TimeSteps[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out dtStart);
                bool okEnd = DateTime.TryParse(result.TimeSteps[result.TimeSteps.Count - 1], CultureInfo.InvariantCulture, DateTimeStyles.None, out dtEnd);
                if (okStart && okEnd)
                {
                    DateTime endBoundary = dtEnd.AddHours(1);
                    int totalH = Math.Max(1, (int)Math.Round((endBoundary - dtStart).TotalHours));
                    return string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:dd.MM. HH:mm} – {1:dd.MM. HH:mm} ({2} h)",
                        dtStart, endBoundary, totalH);
                }
            }
            return result.PeriodDescription ?? "";
        }

        private void UpdateTimeStepLabel()
        {
            string dataSpan = FormatComputedDataSpan(_lastResult);
            string spanPart = string.IsNullOrEmpty(dataSpan) ? "" : ("  |  Data: " + dataSpan);

            if (_lastResult == null || _trkTimeStep.Value < 0 || _lastResult.TimeSteps == null || _trkTimeStep.Value >= _lastResult.TimeSteps.Count)
            {
                string winNote = (_lastResult != null && _lastResult.RollingWindowHours > 0)
                    ? "Max. " + _lastResult.RollingWindowHours + "h klouzavé okno"
                    : "Celé období (souhrn)";
                _lblTimeStep.Text = winNote + spanPart;
            }
            else
            {
                string stepTxt = _lastResult.TimeSteps[_trkTimeStep.Value].Replace("T", " ");
                DateTime dtStep;
                if (DateTime.TryParse(_lastResult.TimeSteps[_trkTimeStep.Value], CultureInfo.InvariantCulture, DateTimeStyles.None, out dtStep))
                    stepTxt = dtStep.ToString("dd.MM. HH:mm", CultureInfo.InvariantCulture);
                _lblTimeStep.Text = string.Format(
                    CultureInfo.InvariantCulture,
                    "Krok: {0} ({1}/{2}){3}",
                    stepTxt, _trkTimeStep.Value + 1, _lastResult.TimeSteps.Count, spanPart);
            }
        }

        private void OnTimeStepChanged()
        {
            if (_suppressAutoFetch || _lastResult == null) return;
            _lastResult.SelectedTimeStepIndex = _trkTimeStep.Value;
            UpdateTimeStepLabel();
            RefreshAllViewsFromLastResult();
        }

        private async System.Threading.Tasks.Task RunFetchAndProcessAsync(bool useCache = false, bool forceRefresh = false)
        {
            StopTimelinePlayback();
            if (GetSelectedParameter() == WeatherParameter.UpperAirEurope)
            {
                if (_tabUpperAir != null && _upperAirControl != null)
                {
                    _tabs.SelectedTab = _tabUpperAir;
                    await _upperAirControl.LoadEuropeAsync(null, GetSelectedDays(), GetPreferredEuropeModelIds());
                    if (!IsDisposed && !Disposing)
                        _lblStatus.Text = "Hotovo — Výšková analýza Evropy (850 / 700 / 500 hPa, srovnání modelů).";
                }
                return;
            }
            if (GetSelectedParameter() == WeatherParameter.SynopticAnalysis || GetSelectedParameter() == WeatherParameter.SynopticForecast)
            {
                if (_tabSynoptic != null && _synopticControl != null)
                {
                    bool isAna = GetSelectedParameter() == WeatherParameter.SynopticAnalysis;
                    _tabs.SelectedTab = _tabSynoptic;
                    await _synopticControl.LoadCatalogAsync(isAna, forceRefresh);
                    if (!IsDisposed && !Disposing)
                        _lblStatus.Text = isAna
                            ? "Hotovo — Synoptická analýza Evropy (ČHMÚ / DWD / UK Met Office / KNMI / Met Éireann)."
                            : "Hotovo — Synoptická předpověď Evropy (ČHMÚ / DWD / UK Met Office / KNMI).";
                }
                return;
            }

            var ds = GetSelectedDataSource();
            var models = GetSelectedModels();
            if (models.Count == 0 && ds != DataSourcePreference.AlternativeOpenOnly && ds != DataSourcePreference.MeteologixOnly)
            {
                MessageBox.Show(this, "Nejprve v levém panelu zaškrtněte alespoň jeden meteorologický model (nebo klikněte na předvolbu Hi-Res / Globální / Vše).", "Vyberte modely", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var prevCts = _fetchCts;
            if (prevCts != null)
            {
                try { prevCts.Cancel(); }
                catch { }
            }
            var myCts = new CancellationTokenSource();
            _fetchCts = myCts;
            var ct = myCts.Token;

            _btnRun.Width = 204;
            _btnCancelFetch.Visible = true;
            _btnCancelFetch.BringToFront();
            _btnSaveAll.Enabled = false;
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.Visible = true;
            _lblStatus.Text = "Stahuji data a počítám hodnoty...";

            try
            {
                int days = GetSelectedDays();
                bool isPresetsMode = (_rbPresets != null && _rbPresets.Checked);
                DateTime? startHour = null;
                DateTime? endHour = null;
                if (_rbHours.Checked)
                {
                    startHour = _dtpStart.Value;
                    endHour = _dtpEnd.Value;
                }
                else if (isPresetsMode)
                {
                    var pr = GetSelectedPresetRange();
                    startHour = pr.Item1;
                    endHour = pr.Item2;
                }
                WeatherParameter param = GetSelectedParameter();

                string cacheKey = BuildCacheKey(models, days, startHour, endHour, param, ds);
                ForecastResult cached;
                if (useCache && _resultCache.TryGetValue(cacheKey, out cached))
                {
                    _lastResult = cached;
                    WeatherService.ConvertWindUnits(_lastResult, IsWindInMs());
                    AppendLog("Načteno z mezipaměti (bez čekání): " + CzechData.GetParameterInfo(param).DisplayName + (isPresetsMode && _cmbPresetItem != null ? " [" + _cmbPresetItem.Text + "]" : ""));
                }
                else if (isPresetsMode)
                {
                    DateTime presetNow = DateTime.Now;
                    var env = ForecastPeriodPresets.GetFullEnvelope(presetNow);
                    int envDays = Math.Max(1, (int)Math.Ceiling((env.Item2 - env.Item1).TotalDays));
                    var masterResult = await _weatherService.FetchPrecipitationAsync(
                        models, envDays, env.Item1, env.Item2, param,
                        _meteologixApiKey, AppendLog, ct, ds, _openMeteoKeyOrUrl, ReportDownloadProgress, IsWindInMs(), _imgwSparse6hStep, forceRefresh);
                    if (ct.IsCancellationRequested || _fetchCts != myCts) return;

                    ClearFrameCache();

                    int presetCachedCount = 0;
                    foreach (var pRange in ForecastPeriodPresets.GetAllDistinctRanges(presetNow))
                    {
                        var sliced = WeatherService.SliceResultForTimeWindow(masterResult, pRange.Item1, pRange.Item2);
                        if (sliced == null) continue;
                        string pk = BuildCacheKey(models, days, pRange.Item1, pRange.Item2, param, ds);
                        StoreResultInMemoryCache(pk, sliced);
                        presetCachedCount++;
                    }

                    ForecastResult selectedSliced;
                    if (_resultCache.TryGetValue(cacheKey, out selectedSliced))
                    {
                        _lastResult = selectedSliced;
                    }
                    else
                    {
                        _lastResult = WeatherService.SliceResultForTimeWindow(masterResult, startHour.Value, endHour.Value) ?? masterResult;
                        StoreResultInMemoryCache(cacheKey, _lastResult);
                    }

                    AppendLog("Předpovědi: do mezipaměti uloženo všech " + presetCachedCount + " časových úseků (přepínání je nyní okamžité).");
                }
                else
                {
                    _lastResult = await _weatherService.FetchPrecipitationAsync(
                        models, days, startHour, endHour, param,
                        _meteologixApiKey, AppendLog, ct, ds, _openMeteoKeyOrUrl, ReportDownloadProgress, IsWindInMs(), _imgwSparse6hStep, forceRefresh);
                    if (ct.IsCancellationRequested || _fetchCts != myCts) return;

                    ClearFrameCache();
                    StoreResultInMemoryCache(cacheKey, _lastResult);
                }

                if (ct.IsCancellationRequested || _fetchCts != myCts) return;

                EnsembleStats.ApplyRollingWindow(_lastResult, GetSelectedRollingHours());
                _lastResult.EffectiveAgreementThreshold = (double)_numWarn.Value;
                _lastResult.WarningThreshold = _chkWarn.Checked ? (double?)_numWarn.Value : null;
                _lastResult.SelectedTimeStepIndex = -1;

                PopulateReferenceModelCombo(_lastResult);
                ApplyComparisonFieldsToResult(_lastResult);
                if (_chkShowChmiObs != null && _chkShowChmiObs.Checked)
                {
                    await LoadChmiStationsForResultAsync(_lastResult, false);
                }
                else if (_lblChmiObsStatus != null)
                {
                    _lblChmiObsStatus.Text = "";
                }

                if (ct.IsCancellationRequested || _fetchCts != myCts) return;

                SetupTimelineForResult(_lastResult);
                RefreshAllViewsFromLastResult();
                UpdateDataAgeStatus();
                UpdateSettingsSummaryLabel();

                _btnSaveAll.Enabled = true;
                string offlineTag = _lastResult.IsOfflineFallback ? " [⚠ OFFLINE ZÁLOHA]" : "";
                _lblStatus.Text = "Hotovo [" + (_lastResult.DataSourceLabel ?? "API") + "]" + offlineTag + " (" + _lastResult.PeriodDescription + "). Kliknutím na mapu zobrazíte graf.";
            }
            catch (OperationCanceledException)
            {
                if (_fetchCts == myCts)
                {
                    AppendLog("Stahování bylo zrušeno uživatelem.");
                    _lblStatus.Text = "Stahování zrušeno.";
                }
            }
            catch (ObjectDisposedException odEx)
            {
                if (!myCts.IsCancellationRequested && _fetchCts == myCts)
                {
                    AppLogger.Error("Chyba při stahování: " + odEx.Message);
                    AppendLog("CHYBA: " + odEx.Message);
                    _lblStatus.Text = "Chyba při stahování dat.";
                    MessageBox.Show(this, "Nastala chyba při stahování nebo zpracování dat:\n\n" + odEx.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                if (!myCts.IsCancellationRequested && _fetchCts == myCts)
                {
                    AppLogger.Error("Chyba při stahování: " + ex.Message);
                    AppendLog("CHYBA: " + ex.Message);
                    _lblStatus.Text = "Chyba při stahování dat.";
                    MessageBox.Show(this, "Nastala chyba při stahování nebo zpracování dat:\n\n" + ex.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                if (_fetchCts == myCts)
                {
                    _btnCancelFetch.Visible = false;
                    _btnRun.Width = 294;
                    _btnRun.Enabled = true;
                    _progress.Visible = false;
                }
            }
        }

        private void OnMapMouseMoved(PointF? imgPt)
        {
            if (_cmbMapSelect.SelectedItem == null) return;
            OnAreaMapMouseMoved(_picMap, _cmbMapSelect.SelectedItem.ToString(), imgPt);
        }

        private void PopulateReferenceModelCombo(ForecastResult result)
        {
            if (_cmbRefModel == null || result == null) return;
            string prevId = (_cmbRefModel.SelectedItem as WeatherModelInfo) != null
                ? ((WeatherModelInfo)_cmbRefModel.SelectedItem).Id
                : null;

            _suppressAutoFetch = true;
            try
            {
                _cmbRefModel.Items.Clear();
                int pickIdx = 0;
                for (int i = 0; i < result.Models.Count; i++)
                {
                    var m = result.Models[i];
                    _cmbRefModel.Items.Add(m);
                    if (!string.IsNullOrEmpty(prevId) && m.Id == prevId)
                        pickIdx = i;
                    else if (string.IsNullOrEmpty(prevId) && (m.Id == "chmi_aladin_cz_1km" || (m.Id == "icon_d2" && pickIdx == 0)))
                        pickIdx = i;
                }
                if (_cmbRefModel.Items.Count > 0)
                    _cmbRefModel.SelectedIndex = pickIdx;
            }
            finally
            {
                _suppressAutoFetch = false;
            }
        }

        private void ApplyComparisonFieldsToResult(ForecastResult result)
        {
            if (result == null) return;
            int modeIdx = _cmbCompareMode != null ? _cmbCompareMode.SelectedIndex : 0;
            result.ActiveComparisonMode = modeIdx == 1
                ? ComparisonMode.DiffFromReferenceModel
                : (modeIdx == 2 ? ComparisonMode.RunToRunTrend : ComparisonMode.StandardValues);

            var refM = _cmbRefModel != null ? (_cmbRefModel.SelectedItem as WeatherModelInfo) : null;
            result.ReferenceModelId = refM != null ? refM.Id : (result.Models.Count > 0 ? result.Models[0].Id : null);
            result.ShowChmiStations = (_chkShowChmiObs != null && _chkShowChmiObs.Checked);
        }

        private void OnComparisonOrStationOptionChanged()
        {
            bool isRefDiff = (_cmbCompareMode != null && _cmbCompareMode.SelectedIndex == 1);
            if (_lblRefModel != null) _lblRefModel.Enabled = isRefDiff;
            if (_cmbRefModel != null) _cmbRefModel.Enabled = isRefDiff && _cmbRefModel.Items.Count > 0;

            if (_suppressAutoFetch || _lastResult == null) return;
            ApplyComparisonFieldsToResult(_lastResult);
            ClearFrameCache();
            RefreshAllViewsFromLastResult();
        }

        private void UpdateChmiAutoTimer()
        {
            bool active = (_chkShowChmiObs != null && _chkShowChmiObs.Checked &&
                           _chkAutoRefreshChmiObs != null && _chkAutoRefreshChmiObs.Checked);
            if (_chmiAutoTimer != null)
            {
                _chmiAutoTimer.Stop();
                if (active)
                    _chmiAutoTimer.Start();
            }
        }

        private async Task OnChmiAutoTimerTickAsync()
        {
            if (_lastResult == null || _chkShowChmiObs == null || !_chkShowChmiObs.Checked ||
                _chkAutoRefreshChmiObs == null || !_chkAutoRefreshChmiObs.Checked)
                return;

            try
            {
                await LoadChmiStationsForResultAsync(_lastResult, true);
                foreach (var kv in _resultCache)
                {
                    if (kv.Value != null && kv.Value.Parameter == _lastResult.Parameter)
                    {
                        kv.Value.ChmiStations = _lastResult.ChmiStations;
                        kv.Value.ShowChmiStations = _lastResult.ShowChmiStations;
                    }
                }
                ClearFrameCache();
                PopulateGrid(_lastResult);
                BuildSummaryMaps(_lastResult);
                if (_picMap.Visible) DisplaySelectedMap();
            }
            catch
            {
            }
        }

        private async Task OnChmiStationsToggledAsync()
        {
            if (_chkAutoRefreshChmiObs != null)
                _chkAutoRefreshChmiObs.Enabled = (_chkShowChmiObs != null && _chkShowChmiObs.Checked);
            UpdateChmiAutoTimer();

            if (_lastResult == null) return;
            _lastResult.ShowChmiStations = _chkShowChmiObs.Checked;
            if (_chkShowChmiObs.Checked)
            {
                await LoadChmiStationsForResultAsync(_lastResult, false);
            }
            else if (_lblChmiObsStatus != null)
            {
                _lblChmiObsStatus.Text = "";
            }
            ClearFrameCache();
            PopulateGrid(_lastResult);
            BuildSummaryMaps(_lastResult);
            if (_picMap.Visible) DisplaySelectedMap();
        }

        private async Task LoadChmiStationsForResultAsync(ForecastResult result, bool forceRefresh = false)
        {
            if (result == null) return;
            if (!ChmiOpenDataService.IsParameterSupported(result.Parameter))
            {
                result.ChmiStations = new List<ChmiStationObservation>();
                if (_lblChmiObsStatus != null)
                    _lblChmiObsStatus.Text = "Parametr stanice neměří";
                return;
            }

            if (_lblChmiObsStatus != null)
                _lblChmiObsStatus.Text = forceRefresh ? "Aktualizuji ČHMÚ..." : "Načítám ČHMÚ...";

            var stations = await ChmiOpenDataService.FetchObservationsAsync(result.Parameter, AppendLog, default(CancellationToken), forceRefresh);
            result.ChmiStations = stations ?? new List<ChmiStationObservation>();
            foreach (var kv in _resultCache)
            {
                if (kv.Value != null && kv.Value.Parameter == result.Parameter)
                {
                    kv.Value.ChmiStations = result.ChmiStations;
                    kv.Value.ShowChmiStations = result.ShowChmiStations;
                }
            }
            if (_lblChmiObsStatus != null)
            {
                if (result.ChmiStations.Count > 0)
                {
                    DateTime maxObs = DateTime.MinValue;
                    foreach (var s in result.ChmiStations)
                        if (s.ObservedAtLocal > maxObs) maxObs = s.ObservedAtLocal;
                    string autoSuffix = (_chkAutoRefreshChmiObs != null && _chkAutoRefreshChmiObs.Checked) ? " ↻" : "";
                    _lblChmiObsStatus.Text = string.Format(CultureInfo.InvariantCulture, "✓ {0} stanic (k {1:HH:mm}){2}", result.ChmiStations.Count, maxObs, autoSuffix);

                    var verifLog = EnsembleStats.ComputeChmiVerification(result);
                    if (verifLog != null && !string.IsNullOrEmpty(verifLog.BestModelId) && verifLog.ByModel.ContainsKey(verifLog.BestModelId))
                    {
                        var best = verifLog.ByModel[verifLog.BestModelId];
                        string unitLbl = string.IsNullOrEmpty(result.Unit) ? "" : (" " + result.Unit);
                        AppendLog(string.Format(
                            CultureInfo.InvariantCulture,
                            "Verifikace vs. ČHMÚ ({0} stanic, {1} h): nejpřesnější {2} — MAE {3:0.0}{4}, Bias {5:+0.0;-0.0;0.0}{4}, RMSE {6:0.0}{4}.",
                            verifLog.MatchedStations, verifLog.MatchedHours, best.ModelDisplayName, best.Mae, unitLbl, best.Bias, best.Rmse));
                    }
                }
                else
                {
                    string errNote = ChmiOpenDataService.LastErrorSummary;
                    _lblChmiObsStatus.Text = string.IsNullOrEmpty(errNote)
                        ? "Stanice nedostupné"
                        : "Stanice nedostupné (viz log)";
                }
            }
        }

        private double? LookupPointValue(GeoGridPoint nearest, string modelKey, out int agreeHits, out int agreeTotal)
        {
            agreeHits = 0;
            agreeTotal = 0;
            if (nearest == null || _lastResult == null) return null;
            int step = _lastResult.SelectedTimeStepIndex;

            if (EnsembleStats.IsSummaryMapKey(modelKey))
            {
                var vals = new List<double>(_lastResult.Models.Count);
                foreach (var m in _lastResult.Models)
                {
                    double? mv = WeatherService.GetEffectiveGridPointValue(_lastResult, nearest, m.Id, step);
                    if (mv.HasValue)
                        vals.Add(mv.Value);
                }
                return EnsembleStats.ComputeSummaryFromValues(vals, modelKey, _lastResult.EffectiveAgreementThreshold, _lastResult.Parameter, out agreeHits, out agreeTotal);
            }

            return WeatherService.GetEffectiveGridPointValue(_lastResult, nearest, modelKey, step);
        }

        private void OpenMeteogramAtPixel(PointF imgPt, string modelName)
        {
            if (_lastResult == null || _lastResult.GridPoints == null || _lastResult.GridPoints.Count == 0)
                return;

            double lat, lon;
            if (!MapRenderer.TryImagePixelToLatLon(imgPt, out lat, out lon))
                return;

            string regionCode = CzechData.FindRegionCode(lat, lon);
            if (string.IsNullOrEmpty(regionCode))
                return;

            string modelKey = (!string.IsNullOrEmpty(modelName) && _modelMapKeys.ContainsKey(modelName))
                ? _modelMapKeys[modelName]
                : null;

            // If user clicked directly on/near an active ČHMÚ station marker, open station detail (current, min/max, trend graph)
            if (_lastResult.ShowChmiStations &&
                _lastResult.ActiveComparisonMode == ComparisonMode.StandardValues)
            {
                var st = MapRenderer.FindNearestChmiStation(_lastResult, imgPt, 26.0);
                if (st != null)
                {
                    Action openModelFallback = null;
                    if (_lastResult.Parameter != WeatherParameter.SignificantWeather || (!string.IsNullOrEmpty(modelKey) && !EnsembleStats.IsSummaryMapKey(modelKey)))
                    {
                        openModelFallback = () => OpenDialogAtLatLon(st.Latitude, st.Longitude, st.RegionCode, modelName, modelKey);
                    }
                    using (var stDlg = new ChmiStationDetailDialog(_lastResult, st, openModelFallback))
                        stDlg.ShowDialog(this);
                    return;
                }
            }

            if (_lastResult.Parameter == WeatherParameter.SignificantWeather)
            {
                if (string.IsNullOrEmpty(modelKey) || EnsembleStats.IsSummaryMapKey(modelKey))
                    return;
            }

            OpenDialogAtLatLon(lat, lon, regionCode, modelName, modelKey);
        }

        private void OpenDialogAtLatLon(double lat, double lon, string regionCode, string modelName, string modelKey)
        {
            if (_lastResult == null || _lastResult.GridPoints == null || _lastResult.GridPoints.Count == 0)
                return;

            GeoGridPoint nearest = null;
            double bestD2 = double.MaxValue;
            foreach (var gp in _lastResult.GridPoints)
            {
                double d2 = (gp.Latitude - lat) * (gp.Latitude - lat) + (gp.Longitude - lon) * (gp.Longitude - lon);
                if (d2 < bestD2) { bestD2 = d2; nearest = gp; }
            }
            if (nearest == null) return;

            if (_lastResult.Parameter == WeatherParameter.SignificantWeather && !string.IsNullOrEmpty(modelKey) && !EnsembleStats.IsSummaryMapKey(modelKey))
            {
                using (var dlg = new ThermodiagramDialog(_lastResult, nearest, regionCode, modelName, modelKey))
                    dlg.ShowDialog(this);
            }
            else
            {
                string initModelId = (!string.IsNullOrEmpty(modelKey) && !EnsembleStats.IsSummaryMapKey(modelKey)) ? modelKey : null;
                using (var dlg = new MeteogramDialog(_lastResult, nearest, regionCode, initModelId))
                    dlg.ShowDialog(this);
            }
        }

        private void OnOrpRowDoubleClicked(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || _lastResult == null) return;
            var orp = _gridOrp.Rows[e.RowIndex].Tag as OrpAreaInfo;
            if (orp == null) return;

            string firstModelName = _lastResult.Models.Count > 0 ? _lastResult.Models[0].DisplayName : null;
            string firstModelId = _lastResult.Models.Count > 0 ? _lastResult.Models[0].Id : null;
            OpenDialogAtLatLon(orp.CenterLat, orp.CenterLon, orp.Name + ", " + orp.RegionCode, firstModelName, firstModelId);
        }

        private void ApplySavedSettings()
        {
            var s = SettingsManager.Load();
            if (s == null) return;

            _suppressAutoFetch = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(s.OutputDir))
                    _outputDir = s.OutputDir;
                if (!string.IsNullOrEmpty(s.MeteologixApiKey))
                    _meteologixApiKey = s.MeteologixApiKey;
                if (!string.IsNullOrEmpty(s.OpenMeteoCustomKeyOrUrl))
                    _openMeteoKeyOrUrl = s.OpenMeteoCustomKeyOrUrl;
                if (s.DataSourceIndex >= 0 && s.DataSourceIndex <= 4)
                    _dataSourceIndex = s.DataSourceIndex;
                _seasonalThemeAuto = s.SeasonalThemeAuto;
                if (s.FixedThemeIndex >= 0 && s.FixedThemeIndex <= 4)
                    _fixedThemeIndex = s.FixedThemeIndex;
                _imgwSparse6hStep = s.ImgwSparse6hStep;
                if (!string.IsNullOrWhiteSpace(s.UpdateManifestUrl))
                    _updateManifestUrl = s.UpdateManifestUrl;
                if (s.ParamIndex >= 0 && s.ParamIndex < _cmbParam.Items.Count)
                    _cmbParam.SelectedIndex = s.ParamIndex;
                if (s.AggModeIndex >= 0 && s.AggModeIndex < _cmbAggMode.Items.Count)
                    _cmbAggMode.SelectedIndex = s.AggModeIndex;
                if (s.ForecastDaysIndex >= 0 && s.ForecastDaysIndex < _cmbDays.Items.Count)
                    _cmbDays.SelectedIndex = s.ForecastDaysIndex;
                if (s.PresetGroupIndex >= 0 && _cmbPresetGroup != null && s.PresetGroupIndex < _cmbPresetGroup.Items.Count)
                {
                    _cmbPresetGroup.SelectedIndex = s.PresetGroupIndex;
                    PopulatePresetSubItems();
                }
                if (s.PresetItemIndex >= 0 && _cmbPresetItem != null && s.PresetItemIndex < _cmbPresetItem.Items.Count)
                    _cmbPresetItem.SelectedIndex = s.PresetItemIndex;
                if (s.PeriodModeIndex == 1) _rbHours.Checked = true;
                else if (s.PeriodModeIndex == 2 && _rbPresets != null) _rbPresets.Checked = true;
                else _rbDays.Checked = true;
                UpdatePeriodModeUi();
                if (s.AutoHoursIndex >= 0 && s.AutoHoursIndex < _cmbAutoHoursCount())
                    _autoHoursIndex = s.AutoHoursIndex;
                _autoRunEnabled = s.AutoRunEnabled;
                if (_chkAutoRefreshChmiObs != null)
                    _chkAutoRefreshChmiObs.Checked = s.AutoRefreshChmiObs;
                if (_cmbWindUnit != null)
                    _cmbWindUnit.SelectedIndex = s.WindUseKmh ? 1 : 0;
                UpdateDefaultWarningForParam();

                if (s.UtciWarningThreshold >= -50 && s.UtciWarningThreshold <= 5000)
                    _numWarn.Value = (decimal)s.UtciWarningThreshold;

                // NOTE: Model checkboxes intentionally stay UNCHECKED on startup to avoid unwanted API calls!
                UpdateSettingsSummaryLabel();
            }
            finally
            {
                _suppressAutoFetch = false;
            }
        }

        private int _cmbAutoHoursCount()
        {
            return 4;
        }

        private void SaveCurrentSettings()
        {
            var s = new AppSettings
            {
                OutputDir = (_outputDir ?? "").Trim(),
                MeteologixApiKey = _meteologixApiKey,
                OpenMeteoCustomKeyOrUrl = _openMeteoKeyOrUrl,
                DataSourceIndex = _dataSourceIndex,
                UpdateManifestUrl = _updateManifestUrl,
                ParamIndex = _cmbParam.SelectedIndex,
                AggModeIndex = _cmbAggMode.SelectedIndex,
                ForecastDaysIndex = _cmbDays.SelectedIndex,
                PeriodModeIndex = (_rbPresets != null && _rbPresets.Checked) ? 2 : (_rbHours.Checked ? 1 : 0),
                PresetGroupIndex = _cmbPresetGroup != null ? _cmbPresetGroup.SelectedIndex : 0,
                PresetItemIndex = _cmbPresetItem != null ? _cmbPresetItem.SelectedIndex : 0,
                AutoHoursIndex = _autoHoursIndex,
                AutoRunEnabled = _autoRunEnabled,
                AutoRefreshChmiObs = _chkAutoRefreshChmiObs != null && _chkAutoRefreshChmiObs.Checked,
                SeasonalThemeAuto = _seasonalThemeAuto,
                FixedThemeIndex = _fixedThemeIndex,
                ImgwSparse6hStep = _imgwSparse6hStep,
                WindUseKmh = !IsWindInMs(),
                UtciWarningThreshold = (double)_numWarn.Value
            };
            SettingsManager.Save(s);
        }

        private void OpenUpdateDialog()
        {
            using (var dlg = new UpdateDialog(_updateManifestUrl))
            {
                dlg.ShowDialog(this);
                _updateManifestUrl = dlg.ManifestUrl;
                SaveCurrentSettings();
            }
        }

        private async System.Threading.Tasks.Task CheckForUpdatesOnStartupAsync()
        {
            if (string.IsNullOrWhiteSpace(_updateManifestUrl))
                return;
            try
            {
                var info = await UpdateService.CheckForUpdateAsync(_updateManifestUrl);
                if (info.IsNewer)
                {
                    var res = MessageBox.Show(
                        this,
                        "Je dostupná nová verze aplikace MeteoBarbucha ČR (" + info.Version + ").\n\n" +
                        (string.IsNullOrEmpty(info.Notes) ? "" : info.Notes + "\n\n") +
                        "Chcete ji nyní stáhnout a aktualizovat?",
                        "Dostupná aktualizace",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);

                    if (res == DialogResult.Yes)
                    {
                        using (var dlg = new UpdateDialog(_updateManifestUrl, info))
                        {
                            dlg.ShowDialog(this);
                            if (!string.IsNullOrWhiteSpace(dlg.ManifestUrl))
                                _updateManifestUrl = dlg.ManifestUrl;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private void BuildSummaryMaps(ForecastResult result)
        {
            var regionalTable = WeatherService.ComputeRegionalTable(result, GetSelectedAggMode());
            string prevSelected = _cmbMapSelect.SelectedItem != null ? _cmbMapSelect.SelectedItem.ToString() : null;

            _modelMapsData.Clear();
            _modelMapKeys.Clear();
            _cmbMapSelect.Items.Clear();

            // 1) Individual weather models FIRST (sorted: local/regional high-res first, then global)
            foreach (var model in result.Models)
            {
                var modelValues = new Dictionary<string, double?>();
                foreach (var r in CzechData.Regions)
                {
                    double? v;
                    regionalTable[r.Code].TryGetValue(mIdOrModel(model), out v);
                    modelValues[r.Code] = v;
                }
                string title = EnsembleStats.FormatModelNameWithRun(result, model.Id, model.DisplayName, true);
                if (EnsembleStats.IsModelRunStale(result, model.Id))
                    title = "⚠ " + title;

                _modelMapsData[title] = modelValues;
                _modelMapKeys[title] = model.Id;
                _cmbMapSelect.Items.Add(title);
            }

            // 2) Calculated / derived ensemble quantities AT THE END
            string op = EnsembleStats.IsBelowThresholdWarning(result.Parameter) ? "≤" : "≥";
            string thStr = result.EffectiveAgreementThreshold.ToString("0.#", CultureInfo.InvariantCulture) + " " + result.Unit;

            var summaryDefs = new[]
            {
                Tuple.Create("Medián modelů (P50)", EnsembleStats.KeyMedian),
                Tuple.Create("Percentil P10 (spodní odhad)", EnsembleStats.KeyP10),
                Tuple.Create("Percentil P90 (horní scénář)", EnsembleStats.KeyP90),
                Tuple.Create("Průměr všech modelů", EnsembleStats.KeyMean),
                Tuple.Create("Extrém / Maximum ze všech modelů", EnsembleStats.KeyMax),
                Tuple.Create("Rozptyl modelů (Max - Min)", EnsembleStats.KeySpread),
                Tuple.Create("Shoda modelů " + op + " " + thStr + " (%)", EnsembleStats.KeyAgreement)
            };

            var rowVals = new List<double>();
            foreach (var def in summaryDefs)
            {
                var mapDict = new Dictionary<string, double?>();
                foreach (var r in CzechData.Regions)
                {
                    rowVals.Clear();
                    foreach (var m in result.Models)
                    {
                        double? v;
                        regionalTable[r.Code].TryGetValue(m.Id, out v);
                        if (v.HasValue) rowVals.Add(v.Value);
                    }
                    int hits, tot;
                    mapDict[r.Code] = EnsembleStats.ComputeSummaryFromValues(rowVals, def.Item2, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot);
                }

                _modelMapsData[def.Item1] = mapDict;
                _modelMapKeys[def.Item1] = def.Item2;
                _cmbMapSelect.Items.Add(def.Item1);
            }

            int restoreIdx = prevSelected != null ? _cmbMapSelect.Items.IndexOf(prevSelected) : -1;
            _cmbMapSelect.SelectedIndex = restoreIdx >= 0 ? restoreIdx : 0;

            PopulateMultiView();
        }

        private static string mIdOrModel(WeatherModelInfo m)
        {
            return m.Id;
        }

        private string BuildFrameCacheKey(ForecastResult res, int stepIdx)
        {
            if (res == null) return "";
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}|{9}",
                res.GetHashCode(),
                stepIdx,
                res.RollingWindowHours,
                GetSelectedAggMode(),
                res.WarningThreshold.HasValue ? res.WarningThreshold.Value.ToString("0.##", CultureInfo.InvariantCulture) : "none",
                res.EffectiveAgreementThreshold.ToString("0.##", CultureInfo.InvariantCulture),
                res.WindInMs,
                res.ActiveComparisonMode,
                res.ReferenceModelId ?? "",
                res.ShowChmiStations);
        }

        private HashSet<Bitmap> CollectLiveDisplayedBitmaps()
        {
            var live = new HashSet<Bitmap>();
            if (_currentPreviewBitmap != null)
                live.Add(_currentPreviewBitmap);
            if (_picMap != null)
            {
                var pb = _picMap.Image as Bitmap;
                if (pb != null) live.Add(pb);
            }
            for (int i = 0; i < _cardSlots.Count; i++)
            {
                var slot = _cardSlots[i];
                if (slot == null) continue;
                if (slot.MultiPic != null)
                {
                    var mb = slot.MultiPic.Image as Bitmap;
                    if (mb != null) live.Add(mb);
                }
                if (slot.AreaPic != null)
                {
                    var ab = slot.AreaPic.Image as Bitmap;
                    if (ab != null) live.Add(ab);
                }
            }
            return live;
        }

        private void DetachAndDisposeCardSlots()
        {
            for (int i = 0; i < _cardSlots.Count; i++)
            {
                var slot = _cardSlots[i];
                if (slot == null) continue;
                if (slot.MultiPic != null) slot.MultiPic.Image = null;
                if (slot.AreaPic != null) slot.AreaPic.Image = null;
                if (slot.MultiCard != null) slot.MultiCard.Dispose();
                if (slot.AreaCard != null) slot.AreaCard.Dispose();
            }
            _cardSlots.Clear();
            _areaCards.Clear();
        }

        private void ClearFrameCache()
        {
            HashSet<Bitmap> liveOnUi = CollectLiveDisplayedBitmaps();
            lock (_frameRenderLock)
            {
                _activeDisplayedBitmaps.Clear();
                foreach (var lb in liveOnUi)
                    _activeDisplayedBitmaps.Add(lb);

                foreach (var kv in _frameCache)
                {
                    foreach (var item in kv.Value)
                    {
                        if (item.Item3 != null && !_activeDisplayedBitmaps.Contains(item.Item3))
                            item.Item3.Dispose();
                    }
                }
                _frameCache.Clear();
                _frameCacheOrder.Clear();
            }
        }

        private static ForecastResult CloneResultForStep(ForecastResult src, int stepIdx)
        {
            return new ForecastResult
            {
                FetchedAt = src.FetchedAt,
                ForecastDays = src.ForecastDays,
                RollingWindowHours = src.RollingWindowHours,
                Parameter = src.Parameter,
                Unit = src.Unit,
                WindInMs = src.WindInMs,
                DataSourceLabel = src.DataSourceLabel,
                IsOfflineFallback = src.IsOfflineFallback,
                OfflineCachedAt = src.OfflineCachedAt,
                WarningThreshold = src.WarningThreshold,
                EffectiveAgreementThreshold = src.EffectiveAgreementThreshold,
                PeriodDescription = src.PeriodDescription,
                Dates = src.Dates,
                TimeSteps = src.TimeSteps,
                SelectedTimeStepIndex = stepIdx,
                Models = src.Models,
                RegionModelSums = src.RegionModelSums,
                BaseRegionModelSums = src.BaseRegionModelSums,
                GridPoints = src.GridPoints,
                ModelRunTimes = src.ModelRunTimes,
                ModelRunUtcTimes = src.ModelRunUtcTimes,
                ModelNotes = src.ModelNotes,
                ActiveComparisonMode = src.ActiveComparisonMode,
                ReferenceModelId = src.ReferenceModelId,
                ShowChmiStations = src.ShowChmiStations,
                ChmiStations = src.ChmiStations,
                PreviousModelRunLabels = src.PreviousModelRunLabels,
                PrevRunRegionSums = src.PrevRunRegionSums
            };
        }

        private List<Tuple<string, string, Bitmap>> RenderJobsParallel(ForecastResult resultForStep, List<Tuple<string, string, Dictionary<string, double?>>> jobs)
        {
            var arr = new Tuple<string, string, Bitmap>[jobs.Count];
            System.Threading.Tasks.Parallel.For(0, jobs.Count, i =>
            {
                var job = jobs[i];
                Bitmap bmp = MapRenderer.RenderMapBitmap(job.Item2, job.Item1, resultForStep, job.Item3);
                arr[i] = Tuple.Create(job.Item1, job.Item2, bmp);
            });
            return new List<Tuple<string, string, Bitmap>>(arr);
        }

        private async void PrewarmNextFramesAsync(ForecastResult resultRef, List<Tuple<string, string, Dictionary<string, double?>>> baseJobs)
        {
            try
            {
                if (resultRef == null || resultRef.TimeSteps == null || resultRef.TimeSteps.Count < 2)
                    return;

                int cur = resultRef.SelectedTimeStepIndex;
                int max = resultRef.TimeSteps.Count - 1;
                var aggMode = GetSelectedAggMode();

                for (int offset = 1; offset <= 2; offset++)
                {
                    if (IsDisposed || Disposing || _lastResult != resultRef || _timelinePlayTimer == null || !_timelinePlayTimer.Enabled)
                        return;

                    int nextStep = cur + offset;
                    if (nextStep < 0 || nextStep > max)
                        nextStep = (nextStep > max) ? (nextStep - (max + 1)) : 0;

                    string fKey = BuildFrameCacheKey(resultRef, nextStep);
                    lock (_frameRenderLock)
                    {
                        if (_frameCache.ContainsKey(fKey))
                            continue;
                    }

                    var stepCopy = CloneResultForStep(resultRef, nextStep);
                    var rendered = await Task.Run(() =>
                    {
                        var regTbl = WeatherService.ComputeRegionalTable(stepCopy, aggMode);
                        var stepJobs = new List<Tuple<string, string, Dictionary<string, double?>>>(baseJobs.Count);
                        var rowVals = new List<double>();
                        foreach (var bj in baseJobs)
                        {
                            string mName = bj.Item1;
                            string mKey = bj.Item2;
                            var mDict = new Dictionary<string, double?>();
                            if (EnsembleStats.IsSummaryMapKey(mKey))
                            {
                                foreach (var r in CzechData.Regions)
                                {
                                    rowVals.Clear();
                                    foreach (var m in stepCopy.Models)
                                    {
                                        double? v;
                                        regTbl[r.Code].TryGetValue(m.Id, out v);
                                        if (v.HasValue) rowVals.Add(v.Value);
                                    }
                                    int hits, tot;
                                    mDict[r.Code] = EnsembleStats.ComputeSummaryFromValues(rowVals, mKey, stepCopy.EffectiveAgreementThreshold, stepCopy.Parameter, out hits, out tot);
                                }
                            }
                            else
                            {
                                foreach (var r in CzechData.Regions)
                                {
                                    double? v;
                                    regTbl[r.Code].TryGetValue(mKey, out v);
                                    mDict[r.Code] = v;
                                }
                            }
                            stepJobs.Add(Tuple.Create(mName, mKey, mDict));
                        }
                        return RenderJobsParallel(stepCopy, stepJobs);
                    });

                    if (IsDisposed || Disposing || _lastResult != resultRef)
                    {
                        foreach (var item in rendered) item.Item3.Dispose();
                        return;
                    }

                    StoreFrameInCache(fKey, rendered);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("PrewarmNextFramesAsync: " + ex.Message);
            }
        }

        private void StoreFrameInCache(string frameKey, List<Tuple<string, string, Bitmap>> rendered)
        {
            lock (_frameRenderLock)
            {
                if (_frameCache.ContainsKey(frameKey))
                {
                    foreach (var item in rendered)
                    {
                        if (item.Item3 != null && !_activeDisplayedBitmaps.Contains(item.Item3))
                            item.Item3.Dispose();
                    }
                    return;
                }

                _frameCache[frameKey] = rendered;
                _frameCacheOrder.Remove(frameKey);
                _frameCacheOrder.Add(frameKey);

                while (_frameCacheOrder.Count > 10)
                {
                    string oldest = _frameCacheOrder[0];
                    _frameCacheOrder.RemoveAt(0);
                    List<Tuple<string, string, Bitmap>> evicted;
                    if (_frameCache.TryGetValue(oldest, out evicted))
                    {
                        _frameCache.Remove(oldest);
                        foreach (var item in evicted)
                        {
                            if (item.Item3 != null && !_activeDisplayedBitmaps.Contains(item.Item3))
                                item.Item3.Dispose();
                        }
                    }
                }
            }
        }

        private async void PopulateMultiView()
        {
            try
            {
                await PopulateMultiViewCoreAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Error("PopulateMultiView: " + ex.Message);
            }
        }

        private async Task PopulateMultiViewCoreAsync()
        {
            if (IsDisposed || Disposing)
                return;

            int myRenderVer = ++_multiViewRenderVersion;

            if (_lastResult == null)
            {
                _multiViewPanel.SuspendLayout();
                _areaMultiViewPanel.SuspendLayout();
                _multiViewPanel.Controls.Clear();
                _areaMultiViewPanel.Controls.Clear();
                DetachAndDisposeCardSlots();
                _lastCardSignature = "";
                _multiViewPanel.ResumeLayout();
                _areaMultiViewPanel.ResumeLayout();
                return;
            }

            var renderJobs = new List<Tuple<string, string, Dictionary<string, double?>>>();
            var sigParts = new List<string>();
            foreach (var item in _cmbMapSelect.Items)
            {
                string modelName = item.ToString();
                Dictionary<string, double?> values;
                if (!_modelMapsData.TryGetValue(modelName, out values))
                    continue;
                string modelKey = _modelMapKeys.ContainsKey(modelName) ? _modelMapKeys[modelName] : null;
                renderJobs.Add(Tuple.Create(modelName, modelKey, values));
                sigParts.Add(modelKey ?? modelName);
            }
            string signature = string.Join("|", sigParts);
            var resultRef = _lastResult;
            int stepSnapshot = resultRef.SelectedTimeStepIndex;
            string frameKey = BuildFrameCacheKey(resultRef, stepSnapshot);

            List<Tuple<string, string, Bitmap>> rendered = null;
            lock (_frameRenderLock)
            {
                List<Tuple<string, string, Bitmap>> cachedFrame;
                if (_frameCache.TryGetValue(frameKey, out cachedFrame))
                {
                    rendered = cachedFrame;
                }
            }

            if (rendered == null)
            {
                var stepCopy = CloneResultForStep(resultRef, stepSnapshot);
                rendered = await Task.Run(() => RenderJobsParallel(stepCopy, renderJobs));

                if (IsDisposed || Disposing || myRenderVer != _multiViewRenderVersion || _lastResult != resultRef || _lastResult.SelectedTimeStepIndex != stepSnapshot)
                {
                    StoreFrameInCache(frameKey, rendered);
                    return;
                }
                StoreFrameInCache(frameKey, rendered);
            }

            if (IsDisposed || Disposing || myRenderVer != _multiViewRenderVersion)
                return;

            var prevDisplayed = CollectLiveDisplayedBitmaps();
            bool canReuseInPlace = (_lastCardSignature == signature && _cardSlots.Count == rendered.Count);

            if (canReuseInPlace)
            {
                for (int i = 0; i < rendered.Count; i++)
                {
                    var entry = rendered[i];
                    var slot = _cardSlots[i];
                    Bitmap fullBmp = entry.Item3;

                    slot.ModelName = entry.Item1;
                    slot.ModelKey = entry.Item2;

                    if (slot.MultiTitle.Text != entry.Item1)
                        slot.MultiTitle.Text = entry.Item1;
                    if (slot.AreaTitle.Text != entry.Item1)
                        slot.AreaTitle.Text = entry.Item1;

                    slot.MultiPic.Image = fullBmp;
                    slot.AreaPic.Image = fullBmp;
                    slot.AreaPic.SetView(_areaZoom, _areaPan, false);
                }
            }
            else
            {
                _multiViewPanel.SuspendLayout();
                _areaMultiViewPanel.SuspendLayout();
                _multiViewPanel.Controls.Clear();
                _areaMultiViewPanel.Controls.Clear();
                DetachAndDisposeCardSlots();
                _lastCardSignature = signature;

                foreach (var entry in rendered)
                {
                    string modelName = entry.Item1;
                    string modelKey = entry.Item2;
                    Bitmap fullBmp = entry.Item3;

                    bool stale = EnsembleStats.IsModelRunStale(resultRef, modelKey);
                    bool isSummary = EnsembleStats.IsSummaryMapKey(modelKey);
                    Color headerCol = stale
                        ? Color.FromArgb(180, 83, 9)
                        : (isSummary ? Color.FromArgb(100, 116, 139) : Color.FromArgb(15, 23, 42));
                    Color cardFrameCol = isSummary ? Color.FromArgb(148, 163, 184) : Color.White;

                    var card = new Panel
                    {
                        Size = new Size(550, 376),
                        Margin = new Padding(10),
                        Padding = isSummary ? new Padding(2) : Padding.Empty,
                        BackColor = cardFrameCol,
                        BorderStyle = BorderStyle.FixedSingle,
                        Cursor = Cursors.Hand
                    };

                    var cardTitle = new Label
                    {
                        Text = modelName,
                        Dock = DockStyle.Top,
                        Height = 28,
                        BackColor = headerCol,
                        ForeColor = Color.White,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(8, 0, 0, 0),
                        Cursor = Cursors.Hand
                    };

                    var pic = new PictureBox
                    {
                        Dock = DockStyle.Fill,
                        Image = fullBmp,
                        SizeMode = PictureBoxSizeMode.Zoom,
                        BackColor = Color.FromArgb(245, 248, 252),
                        Cursor = Cursors.Hand
                    };

                    var slot = new MultiViewCardSlot
                    {
                        ModelName = modelName,
                        ModelKey = modelKey,
                        MultiCard = card,
                        MultiTitle = cardTitle,
                        MultiPic = pic
                    };

                    EventHandler openDetail = (s, e) => SwitchToDetailView(slot.ModelName);
                    card.Click += openDetail;
                    cardTitle.Click += openDetail;
                    pic.Click += openDetail;

                    card.Controls.Add(pic);
                    card.Controls.Add(cardTitle);
                    _multiViewPanel.Controls.Add(card);

                    var areaCard = new Panel
                    {
                        Size = new Size(550, 376),
                        Margin = new Padding(10),
                        Padding = isSummary ? new Padding(2) : Padding.Empty,
                        BackColor = cardFrameCol,
                        BorderStyle = BorderStyle.FixedSingle
                    };

                    var areaTitle = new Label
                    {
                        Text = modelName,
                        Dock = DockStyle.Top,
                        Height = 28,
                        BackColor = headerCol,
                        ForeColor = Color.White,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                        TextAlign = ContentAlignment.MiddleLeft,
                        Padding = new Padding(8, 0, 0, 0)
                    };

                    var areaPic = new ZoomablePictureBox
                    {
                        Dock = DockStyle.Fill,
                        Image = fullBmp,
                        BackColor = Color.FromArgb(245, 248, 252),
                        RequireCtrlForWheelZoom = true,
                        ShowCzechDetailOverlay = true
                    };
                    areaPic.SetView(_areaZoom, _areaPan, false);
                    areaPic.WheelScrollRequested += delta => _areaMultiViewPanel.ScrollByWheelDelta(delta);
                    areaPic.ViewChanged += (z, p) => SyncAreaView(areaPic, z, p);
                    areaPic.ImageMouseMoved += pt => OnAreaMapMouseMoved(areaPic, slot.ModelName, pt);
                    areaPic.ImageClicked += pt => OpenMeteogramAtPixel(pt, slot.ModelName);

                    _areaCards.Add(areaPic);
                    areaCard.Controls.Add(areaPic);
                    areaCard.Controls.Add(areaTitle);
                    _areaMultiViewPanel.Controls.Add(areaCard);

                    slot.AreaCard = areaCard;
                    slot.AreaTitle = areaTitle;
                    slot.AreaPic = areaPic;
                    _cardSlots.Add(slot);
                }

                _multiViewPanel.ResumeLayout();
                _areaMultiViewPanel.ResumeLayout();
                if (!_picMap.Visible)
                    SwitchToMultiView();
            }

            // Update _activeDisplayedBitmaps from live controls FIRST, then safely dispose unused bitmaps
            var nowLive = CollectLiveDisplayedBitmaps();
            lock (_frameRenderLock)
            {
                _activeDisplayedBitmaps.Clear();
                foreach (var lb in nowLive)
                    _activeDisplayedBitmaps.Add(lb);

                var cachedSet = new HashSet<Bitmap>();
                foreach (var kv in _frameCache)
                    foreach (var it in kv.Value)
                        if (it.Item3 != null) cachedSet.Add(it.Item3);

                foreach (var oldBmp in prevDisplayed)
                {
                    if (oldBmp != null && !nowLive.Contains(oldBmp) && !cachedSet.Contains(oldBmp))
                        oldBmp.Dispose();
                }
            }

            if (_timelinePlayTimer != null && _timelinePlayTimer.Enabled)
                PrewarmNextFramesAsync(resultRef, renderJobs);
        }

        private void SyncAreaView(ZoomablePictureBox source, float zoom, PointF pan)
        {
            if (_syncingAreaView) return;
            _syncingAreaView = true;
            try
            {
                _areaZoom = zoom;
                _areaPan = pan;
                foreach (var card in _areaCards)
                {
                    if (card != source)
                        card.SetView(zoom, pan, false);
                }
            }
            finally
            {
                _syncingAreaView = false;
            }
        }

        private void ZoomAllAreaCards(float factor)
        {
            float newZoom = Math.Max(0.8f, Math.Min(8.0f, _areaZoom * factor));
            _areaZoom = newZoom;
            SyncAreaView(null, _areaZoom, _areaPan);
        }

        private void ApplyAreaPreset(int index)
        {
            float zoom = 1.0f;
            PointF pan = PointF.Empty;
            switch (index)
            {
                case 1: zoom = 2.6f; pan = new PointF(0.11f, 0.04f); break;
                case 2: zoom = 2.5f; pan = new PointF(0.11f, -0.21f); break;
                case 3: zoom = 2.6f; pan = new PointF(0.28f, 0.00f); break;
                case 4: zoom = 2.6f; pan = new PointF(0.20f, 0.19f); break;
                case 5: zoom = 2.8f; pan = new PointF(0.01f, 0.22f); break;
                case 6: zoom = 2.5f; pan = new PointF(-0.07f, 0.08f); break;
                case 7: zoom = 2.6f; pan = new PointF(-0.03f, -0.09f); break;
                case 8: zoom = 2.5f; pan = new PointF(-0.14f, -0.17f); break;
                case 9: zoom = 2.6f; pan = new PointF(-0.22f, 0.06f); break;
                case 10: zoom = 2.7f; pan = new PointF(-0.33f, 0.02f); break;
            }
            _areaZoom = zoom;
            _areaPan = pan;
            SyncAreaView(null, zoom, pan);
        }

        private void OnAreaMapMouseMoved(ZoomablePictureBox targetBox, string modelName, PointF? imgPt)
        {
            if (!imgPt.HasValue || _lastResult == null || _lastResult.GridPoints == null || _lastResult.GridPoints.Count == 0)
            {
                if (targetBox != null) targetBox.SetHoverOverlay(null, Point.Empty);
                return;
            }

            double lat, lon;
            if (!MapRenderer.TryImagePixelToLatLon(imgPt.Value, out lat, out lon))
            {
                if (targetBox != null) targetBox.SetHoverOverlay(null, Point.Empty);
                return;
            }

            string regionCode = CzechData.FindRegionCode(lat, lon);
            if (string.IsNullOrEmpty(regionCode))
            {
                if (targetBox != null) targetBox.SetHoverOverlay(null, Point.Empty);
                return;
            }

            GeoGridPoint nearest = null;
            double bestD2 = double.MaxValue;
            foreach (var gp in _lastResult.GridPoints)
            {
                double d2 = (gp.Latitude - lat) * (gp.Latitude - lat) + (gp.Longitude - lon) * (gp.Longitude - lon);
                if (d2 < bestD2) { bestD2 = d2; nearest = gp; }
            }
            if (nearest == null) return;

            string modelKey = _modelMapKeys.ContainsKey(modelName) ? _modelMapKeys[modelName] : null;
            int hits, tot;
            double? val = LookupPointValue(nearest, modelKey, out hits, out tot);
            bool isDelta = (_lastResult.ActiveComparisonMode != ComparisonMode.StandardValues) &&
                           modelKey != EnsembleStats.KeyAgreement &&
                           modelKey != EnsembleStats.KeySpread;

            string valText;
            if (!val.HasValue)
            {
                valText = "N/A";
            }
            else if (modelKey == EnsembleStats.KeyAgreement)
            {
                valText = string.Format(CultureInfo.InvariantCulture, "{0:0} % ({1}/{2} modelů)", val.Value, hits, tot);
            }
            else if (isDelta)
            {
                string sign = val.Value > 0.005 ? "+" : "";
                valText = sign + val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " " + _lastResult.Unit;
            }
            else if (_lastResult.Parameter == WeatherParameter.SignificantWeather)
            {
                valText = CzechData.GetWmoShortLabel(val.Value) + " (" + ((int)Math.Round(val.Value)) + ")";
            }
            else if (_lastResult.Parameter == WeatherParameter.WinterRoadIndex)
            {
                valText = WinterRoadCalculator.GetFullLabel(val.Value);
            }
            else if (_lastResult.Parameter == WeatherParameter.SunshineDuration)
            {
                var cs = CultureInfo.GetCultureInfo("cs-CZ");
                string sunPrefix = val.Value >= 50.0 ? "☀ " : "";
                valText = sunPrefix + val.Value.ToString("0.0", cs) + " %";
                if (!EnsembleStats.IsSummaryMapKey(modelKey))
                {
                    double sunH, dayH;
                    double? pctCheck = SunshineCalculator.ComputePointSunshineHoursAndDaylight(nearest, modelKey, _lastResult, out sunH, out dayH);
                    if (pctCheck.HasValue && dayH >= 0.05)
                        valText += string.Format(cs, " ({0:0.0} h ze {1:0.0} h dne)", sunH, dayH);
                    else if (pctCheck.HasValue)
                        valText += " (noc)";
                }
            }
            else if (_lastResult.Parameter == WeatherParameter.WindSpeed10m || _lastResult.Parameter == WeatherParameter.WindGusts10m)
            {
                valText = val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " " + _lastResult.Unit;
                double? dir = !EnsembleStats.IsSummaryMapKey(modelKey)
                    ? WeatherService.GetGridPointWindDirection(nearest, modelKey, _lastResult.SelectedTimeStepIndex)
                    : null;
                if (dir.HasValue)
                    valText += " (" + CzechData.FormatWindDirectionCardinal(dir.Value) + " " + ((int)Math.Round(dir.Value)) + "°)";
            }
            else if (CzechData.IsUpperAirAnalysis(_lastResult.Parameter))
            {
                var cs = CultureInfo.GetCultureInfo("cs-CZ");
                valText = val.Value.ToString("0.0", cs) + " " + _lastResult.Unit;
                if (!EnsembleStats.IsSummaryMapKey(modelKey))
                {
                    double? gph = WeatherService.GetGridPointGeopotential(nearest, modelKey, _lastResult.SelectedTimeStepIndex);
                    double? uws = WeatherService.GetGridPointUpperWindMs(nearest, modelKey, _lastResult.SelectedTimeStepIndex);
                    double? uwd = WeatherService.GetGridPointWindDirection(nearest, modelKey, _lastResult.SelectedTimeStepIndex);
                    if (gph.HasValue)
                        valText += string.Format(cs, " | Z: {0:0.0} gpdm ({1:0} m)", gph.Value / 10.0, gph.Value);
                    if (uws.HasValue)
                    {
                        valText += string.Format(cs, " | Vítr: {0:0.0} m/s", uws.Value);
                        if (uwd.HasValue)
                            valText += " (" + CzechData.FormatWindDirectionCardinal(uwd.Value) + " " + ((int)Math.Round(uwd.Value)) + "°)";
                    }
                }
            }
            else
            {
                valText = val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " " + _lastResult.Unit;
            }

            // Append live ČHMÚ station readout & bias if cursor is near an active station pin
            string chmiHoverPart = "";
            string chmiStatusExtra = "";
            var nearSt = MapRenderer.FindNearestChmiStation(_lastResult, imgPt.Value, 26.0);
            if (nearSt != null)
            {
                bool matchedStepHour = false;
                double? stVal = nearSt.CurrentValue;
                string timeTag = "aktuální " + nearSt.ObservedAtLocal.ToString("HH:mm", CultureInfo.InvariantCulture);
                if (_lastResult.SelectedTimeStepIndex >= 0 && _lastResult.SelectedTimeStepIndex < _lastResult.TimeSteps.Count)
                {
                    double? hv;
                    string ts = _lastResult.TimeSteps[_lastResult.SelectedTimeStepIndex];
                    if (nearSt.HourlyValues.TryGetValue(ts, out hv))
                    {
                        stVal = hv;
                        matchedStepHour = true;
                        timeTag = ts.Length >= 16 ? ("naměřeno " + ts.Substring(11, 5)) : timeTag;
                    }
                }
                if (stVal.HasValue)
                {
                    var cz = CultureInfo.GetCultureInfo("cs-CZ");
                    double scale = ((_lastResult.Parameter == WeatherParameter.WindSpeed10m || _lastResult.Parameter == WeatherParameter.WindGusts10m) && !_lastResult.WindInMs) ? 3.6 : 1.0;
                    double dispSt = Math.Round(stVal.Value * scale, 1);

                    string stText = _lastResult.Parameter == WeatherParameter.WinterRoadIndex
                        ? WinterRoadCalculator.GetShortLabel(dispSt)
                        : string.Format(cz, "{0:0.0} {1}", dispSt, _lastResult.Unit);

                    string stSrcTag = "ČHMÚ";
                    string diffStr = (!isDelta && val.HasValue && modelKey != EnsembleStats.KeyAgreement && _lastResult.Parameter != WeatherParameter.WinterRoadIndex && (_lastResult.SelectedTimeStepIndex < 0 || matchedStepHour))
                        ? string.Format(cz, ", Δ {0:+0.0;-0.0;0.0}", val.Value - dispSt)
                        : "";
                    string rawTPart = (nearSt.CurrentTempC.HasValue && (_lastResult.Parameter == WeatherParameter.UtciMax || _lastResult.Parameter == WeatherParameter.UtciMin))
                        ? string.Format(cz, " (T2m {0:0.0}°)", nearSt.CurrentTempC.Value)
                        : "";
                    chmiHoverPart = string.Format(cz, " | ● {0} {1} ({2}): {3}{4}{5}", stSrcTag, nearSt.Name, timeTag, stText, rawTPart, diffStr);

                    if (nearSt.ObservedMin.HasValue && nearSt.ObservedMax.HasValue && _lastResult.Parameter != WeatherParameter.WinterRoadIndex)
                    {
                        chmiStatusExtra = string.Format(
                            cz,
                            " [Min {0:0.0} / Max {1:0.0} {2} | klik = detail stanice]",
                            nearSt.ObservedMin.Value * scale, nearSt.ObservedMax.Value * scale, _lastResult.Unit);
                    }
                }
            }

            bool isWarn = !isDelta && modelKey != EnsembleStats.KeyAgreement &&
                          _lastResult.WarningThreshold.HasValue &&
                          val.HasValue &&
                          EnsembleStats.ExceedsThreshold(val.Value, _lastResult.WarningThreshold.Value, _lastResult.Parameter);
            string overlayText = (isWarn ? "⚠ " : "") + valText + " (" + regionCode + ")" + chmiHoverPart + (isWarn ? " — VÝSTRAHA!" : "");
            if (targetBox != null)
                targetBox.SetHoverOverlay(overlayText, targetBox.PointToClient(Cursor.Position));
            _lblStatus.Text = string.Format(CultureInfo.InvariantCulture, "Kurzor: {0:0.00}° N, {1:0.00}° E ({2})  |  {3}: {4}{5}{6}{7}", lat, lon, regionCode, modelName, valText, chmiHoverPart, chmiStatusExtra, isWarn ? "  [⚠ VÝSTRAHA]" : "");
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            // When the timeline TrackBar is focused/active, arrow keys ALWAYS control the timeline (never pan the map)
            if (_trkTimeStep != null && _trkTimeStep.Enabled && _trkTimeStep.Focused)
            {
                if (keyData == Keys.Left)
                {
                    StopTimelinePlayback();
                    _trkTimeStep.Value = Math.Max(_trkTimeStep.Minimum, _trkTimeStep.Value - 1);
                    return true;
                }
                if (keyData == Keys.Right)
                {
                    StopTimelinePlayback();
                    _trkTimeStep.Value = Math.Min(_trkTimeStep.Maximum, _trkTimeStep.Value + 1);
                    return true;
                }
            }

            // Keyboard shortcuts for timeline when focus is not inside a text/number editor
            if (!(ActiveControl is TextBoxBase) && !(ActiveControl is NumericUpDown) && !(ActiveControl is ComboBox))
            {
                if (keyData == Keys.Space && _trkTimeStep.Enabled)
                {
                    ToggleTimelinePlayback();
                    return true;
                }

                bool onAreaZoomed = (_tabs != null && _tabs.SelectedTab == _tabArea && _areaZoom > 1.05f);
                if ((keyData == (Keys.Alt | Keys.Left) || (!onAreaZoomed && keyData == Keys.Left)) && _trkTimeStep.Enabled)
                {
                    StopTimelinePlayback();
                    _trkTimeStep.Value = Math.Max(_trkTimeStep.Minimum, _trkTimeStep.Value - 1);
                    return true;
                }
                if ((keyData == (Keys.Alt | Keys.Right) || (!onAreaZoomed && keyData == Keys.Right)) && _trkTimeStep.Enabled)
                {
                    StopTimelinePlayback();
                    _trkTimeStep.Value = Math.Min(_trkTimeStep.Maximum, _trkTimeStep.Value + 1);
                    return true;
                }
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_trkTimeStep != null && _trkTimeStep.Focused)
                return;

            if (_tabs != null && _tabs.SelectedTab == _tabArea && !(ActiveControl is TextBoxBase))
            {
                if (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus)
                {
                    ZoomAllAreaCards(1.25f);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus)
                {
                    ZoomAllAreaCards(1f / 1.25f);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0)
                {
                    _cmbAreaPreset.SelectedIndex = 0;
                    ApplyAreaPreset(0);
                    e.Handled = true;
                }
                else if ((e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) && !e.Alt)
                {
                    float step = 0.04f;
                    if (e.KeyCode == Keys.Left) _areaPan.X += step;
                    if (e.KeyCode == Keys.Right) _areaPan.X -= step;
                    if (e.KeyCode == Keys.Up) _areaPan.Y += step;
                    if (e.KeyCode == Keys.Down) _areaPan.Y -= step;
                    SyncAreaView(null, _areaZoom, _areaPan);
                    e.Handled = true;
                }
            }
        }

        private void SwitchToDetailView(string modelName)
        {
            _multiViewPanel.Visible = false;
            _picMap.Visible = true;
            _btnBackToMultiView.Visible = true;
            _btnResetZoom.Visible = true;
            _lblSelectMap.Enabled = true;
            _cmbMapSelect.Enabled = true;
            _lblZoomHint.Text = "Kolečko: zoom | Tažení: posun | Klik: graf / sondáž | Dvojklik: reset";

            int idx = _cmbMapSelect.Items.IndexOf(modelName);
            if (idx >= 0)
                _cmbMapSelect.SelectedIndex = idx;
            DisplaySelectedMap();
        }

        private void SwitchToMultiView()
        {
            _picMap.Visible = false;
            _multiViewPanel.Visible = true;
            _btnBackToMultiView.Visible = false;
            _btnResetZoom.Visible = false;
            _lblSelectMap.Enabled = false;
            _cmbMapSelect.Enabled = false;
            _lblZoomHint.Text = "Klikněte na libovolnou mapu pro detailní zoom a posun";
        }

        private void ExportOrpCsvOnly()
        {
            if (_lastResult == null) return;
            try
            {
                string stamp = _lastResult.FetchedAt.ToString("yyyy-MM-dd_HH-mm-ss");
                string prefix = CzechData.GetParameterInfo(_lastResult.Parameter).FilePrefix;
                string csvPath = Path.Combine(_outputDir, "tabulky", prefix + "_ORP_" + stamp + ".csv");
                CsvExporter.ExportOrpToCsv(csvPath, _lastResult, GetSelectedAggMode());
                AppendLog("Uložena CSV tabulka ORP: " + csvPath);
                MessageBox.Show(this, "Tabulka všech 206 ORP byla uložena do:\n" + csvPath, "Export ORP dokončen", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Chyba při exportu ORP CSV:\n" + ex.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SaveAllResults(bool showDialog)
        {
            if (_lastResult == null || _modelMapsData.Count == 0)
                return;

            string baseDir = (_outputDir ?? "").Trim();
            if (string.IsNullOrEmpty(baseDir))
            {
                MessageBox.Show(this, "V Nastavení zadejte platnou výstupní složku.", "Upozornění", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                string stamp = _lastResult.FetchedAt.ToString("yyyy-MM-dd_HH-mm-ss");
                string prefix = CzechData.GetParameterInfo(_lastResult.Parameter).FilePrefix;
                string snapshotsDir = Path.Combine(baseDir, "snimky", prefix + "_" + stamp);
                string csvKrajePath = Path.Combine(baseDir, "tabulky", prefix + "_kraje_" + stamp + ".csv");
                string csvOrpPath = Path.Combine(baseDir, "tabulky", prefix + "_ORP_" + stamp + ".csv");

                int savedCount = 0;
                foreach (var kvp in _modelMapsData)
                {
                    string fileKey = _modelMapKeys[kvp.Key];
                    MapRenderer.SaveModelMapSnapshot(snapshotsDir, fileKey, kvp.Key, _lastResult, kvp.Value);
                    savedCount++;
                }

                CsvExporter.ExportToCsv(csvKrajePath, _lastResult, GetSelectedAggMode());
                CsvExporter.ExportOrpToCsv(csvOrpPath, _lastResult, GetSelectedAggMode());
                AppendLog("Uloženo " + savedCount + " PNG map + CSV tabulky krajů a ORP do: " + baseDir);

                _lblStatus.Text = "Uloženo " + savedCount + " snímků + tabulky Krajů a ORP (" + stamp + ").";
                if (showDialog)
                    MessageBox.Show(this, "Uloženo " + savedCount + " mapových snímků a CSV tabulky (14 krajů + 206 ORP) do složky:\n" + baseDir, "Uložení dokončeno", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Chyba při ukládání: " + ex.Message);
                AppendLog("CHYBA při ukládání: " + ex.Message);
                if (showDialog)
                    MessageBox.Show(this, "Chyba při ukládání souborů:\n\n" + ex.Message, "Chyba", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void StyleValueCell(DataGridViewCell cell, double val, ForecastResult result, bool isAgreementCol)
        {
            bool isDelta = !isAgreementCol && result.ActiveComparisonMode != ComparisonMode.StandardValues;
            Color bg = isAgreementCol
                ? MapRenderer.GetAgreementColor(val)
                : (isDelta
                    ? MapRenderer.GetAnomalyColor(val, result.Parameter, result.WindInMs)
                    : MapRenderer.GetValueColor(val, result.Parameter, result.WindInMs));
            Color fg = MapRenderer.GetIdealTextColor(bg);
            cell.Style.BackColor = bg;
            cell.Style.ForeColor = fg;

            if (!isAgreementCol && !isDelta && result.WarningThreshold.HasValue && EnsembleStats.ExceedsThreshold(val, result.WarningThreshold.Value, result.Parameter))
            {
                cell.Style.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
                cell.Value = "⚠ " + Convert.ToString(cell.Value, CultureInfo.InvariantCulture);
            }
        }

        private void PopulateGrid(ForecastResult result)
        {
            _grid.Columns.Clear();
            _grid.Rows.Clear();

            string unit = string.IsNullOrEmpty(result.Unit) ? "mm" : result.Unit;
            var regionalTable = WeatherService.ComputeRegionalTable(result, GetSelectedAggMode());

            _grid.Columns.Add("Code", "Kód");
            _grid.Columns["Code"].FillWeight = 36;

            _grid.Columns.Add("Name", "Kraj");
            _grid.Columns["Name"].FillWeight = 115;

            foreach (var m in result.Models)
            {
                bool stale = EnsembleStats.IsModelRunStale(result, m.Id);
                bool derived = result.ModelNotes != null && result.ModelNotes.ContainsKey(m.Id);
                string runTag = EnsembleStats.FormatShortModelRun(result, m.Id, false);
                string runPart = !string.IsNullOrEmpty(runTag) ? ("[" + runTag + "] ") : "";
                string hdr = m.DisplayName + (derived ? " *" : "") + (stale ? "\n⚠ " + runPart + "(" + unit + ")" : "\n" + runPart + "(" + unit + ")");

                var col = new DataGridViewTextBoxColumn
                {
                    Name = m.Id,
                    HeaderText = hdr,
                    FillWeight = 68,
                    SortMode = DataGridViewColumnSortMode.NotSortable
                };
                col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                if (stale)
                {
                    col.HeaderCell.Style.BackColor = Color.FromArgb(254, 243, 199);
                    col.HeaderCell.Style.ForeColor = Color.FromArgb(180, 83, 9);
                }
                _grid.Columns.Add(col);
            }

            AddSummaryColumn(_grid, "Med", "Medián\n(" + unit + ")", true);
            AddSummaryColumn(_grid, "P10", "P10\n(" + unit + ")", false);
            AddSummaryColumn(_grid, "P90", "P90\n(" + unit + ")", false);
            AddSummaryColumn(_grid, "Avg", "Průměr\n(" + unit + ")", false);
            string op = EnsembleStats.IsBelowThresholdWarning(result.Parameter) ? "≤" : "≥";
            AddSummaryColumn(_grid, "Agree", "Shoda " + op + " " + result.EffectiveAgreementThreshold.ToString("0.#", CultureInfo.InvariantCulture) + "\n(%)", true);

            var modelTotals = new Dictionary<string, double>();
            var modelCounts = new Dictionary<string, int>();
            foreach (var m in result.Models)
            {
                modelTotals[m.Id] = 0;
                modelCounts[m.Id] = 0;
            }

            var rowVals = new List<double>();
            foreach (var r in CzechData.Regions)
            {
                int rowIdx = _grid.Rows.Add();
                var row = _grid.Rows[rowIdx];
                row.Cells["Code"].Value = r.Code;
                row.Cells["Name"].Value = r.Name;
                rowVals.Clear();

                foreach (var m in result.Models)
                {
                    double? val;
                    regionalTable[r.Code].TryGetValue(m.Id, out val);
                    if (val.HasValue)
                    {
                        bool isDeltaCell = result.ActiveComparisonMode != ComparisonMode.StandardValues;
                        if (isDeltaCell)
                            row.Cells[m.Id].Value = val.Value.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
                        else if (result.Parameter == WeatherParameter.SignificantWeather)
                            row.Cells[m.Id].Value = ((int)Math.Round(val.Value)) + " — " + CzechData.GetWmoShortLabel(val.Value);
                        else if (result.Parameter == WeatherParameter.WinterRoadIndex)
                            row.Cells[m.Id].Value = ((int)Math.Round(val.Value)) + " — " + WinterRoadCalculator.GetShortLabel(val.Value);
                        else
                            row.Cells[m.Id].Value = val.Value.ToString("0.0", CultureInfo.InvariantCulture);
                        StyleValueCell(row.Cells[m.Id], val.Value, result, false);
                        rowVals.Add(val.Value);
                        modelTotals[m.Id] += val.Value;
                        modelCounts[m.Id]++;
                    }
                    else
                    {
                        row.Cells[m.Id].Value = "—";
                        row.Cells[m.Id].Style.ForeColor = Color.Gray;
                    }
                }

                if (rowVals.Count > 0)
                {
                    int hits, tot;
                    double med = EnsembleStats.ComputePercentile(rowVals, 50.0).Value;
                    double p10 = EnsembleStats.ComputePercentile(rowVals, 10.0).Value;
                    double p90 = EnsembleStats.ComputePercentile(rowVals, 90.0).Value;
                    double avg = EnsembleStats.ComputeSummaryFromValues(rowVals, EnsembleStats.KeyMean, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot).Value;
                    double ag = EnsembleStats.ComputeSummaryFromValues(rowVals, EnsembleStats.KeyAgreement, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot).Value;

                    SetSummaryCell(row.Cells["Med"], med, result, false);
                    SetSummaryCell(row.Cells["P10"], p10, result, false);
                    SetSummaryCell(row.Cells["P90"], p90, result, false);
                    SetSummaryCell(row.Cells["Avg"], avg, result, false);

                    row.Cells["Agree"].Value = string.Format(CultureInfo.InvariantCulture, "{0:0}% ({1}/{2})", ag, hits, tot);
                    StyleValueCell(row.Cells["Agree"], ag, result, true);
                }
            }

            // Summary row: Průměr ČR
            int sumIdx = _grid.Rows.Add();
            var sumRow = _grid.Rows[sumIdx];
            sumRow.DefaultCellStyle.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            sumRow.DefaultCellStyle.BackColor = Color.FromArgb(226, 232, 240);
            sumRow.Cells["Code"].Value = "ČR";
            sumRow.Cells["Name"].Value = "Průměr za ČR";

            var crVals = new List<double>();
            foreach (var m in result.Models)
            {
                if (modelCounts[m.Id] > 0)
                {
                    double avg = modelTotals[m.Id] / modelCounts[m.Id];
                    sumRow.Cells[m.Id].Value = avg.ToString("0.0", CultureInfo.InvariantCulture);
                    crVals.Add(avg);
                }
            }
            if (crVals.Count > 0)
            {
                int ch, ct2;
                sumRow.Cells["Med"].Value = EnsembleStats.ComputePercentile(crVals, 50.0).Value.ToString("0.0", CultureInfo.InvariantCulture);
                sumRow.Cells["P10"].Value = EnsembleStats.ComputePercentile(crVals, 10.0).Value.ToString("0.0", CultureInfo.InvariantCulture);
                sumRow.Cells["P90"].Value = EnsembleStats.ComputePercentile(crVals, 90.0).Value.ToString("0.0", CultureInfo.InvariantCulture);
                sumRow.Cells["Avg"].Value = EnsembleStats.ComputeSummaryFromValues(crVals, EnsembleStats.KeyMean, result.EffectiveAgreementThreshold, result.Parameter, out ch, out ct2).Value.ToString("0.0", CultureInfo.InvariantCulture);
            }

            // Live verification rows against ČHMÚ OpenData stations (Bias = Model - Obs, MAE = Mean Absolute Error)
            if (result.ShowChmiStations && result.ActiveComparisonMode == ComparisonMode.StandardValues)
            {
                var verif = EnsembleStats.ComputeChmiVerification(result);
                if (verif != null && verif.ByModel.Count > 0)
                {
                    int biasIdx = _grid.Rows.Add();
                    var biasRow = _grid.Rows[biasIdx];
                    biasRow.DefaultCellStyle.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
                    biasRow.DefaultCellStyle.BackColor = Color.FromArgb(241, 245, 249);
                    biasRow.Cells["Code"].Value = "ČHMÚ";
                    biasRow.Cells["Name"].Value = "Bias vs. ČHMÚ (M − O)";

                    int maeIdx = _grid.Rows.Add();
                    var maeRow = _grid.Rows[maeIdx];
                    maeRow.DefaultCellStyle.Font = new Font("Segoe UI", 8.8f, FontStyle.Bold);
                    maeRow.DefaultCellStyle.BackColor = Color.FromArgb(248, 250, 252);
                    maeRow.Cells["Code"].Value = "ČHMÚ";
                    maeRow.Cells["Name"].Value = "MAE vs. ČHMÚ (přesnost)";

                    foreach (var m in result.Models)
                    {
                        ModelVerificationStats st;
                        if (verif.ByModel.TryGetValue(m.Id, out st) && st != null)
                        {
                            ApplyVerificationCells(biasRow.Cells[m.Id], maeRow.Cells[m.Id], st, unit);
                        }
                        else
                        {
                            biasRow.Cells[m.Id].Value = "—";
                            biasRow.Cells[m.Id].Style.ForeColor = Color.Gray;
                            maeRow.Cells[m.Id].Value = "—";
                            maeRow.Cells[m.Id].Style.ForeColor = Color.Gray;
                        }
                    }

                    if (verif.EnsembleMedian != null)
                        ApplyVerificationCells(biasRow.Cells["Med"], maeRow.Cells["Med"], verif.EnsembleMedian, unit);
                    if (verif.EnsembleMean != null)
                        ApplyVerificationCells(biasRow.Cells["Avg"], maeRow.Cells["Avg"], verif.EnsembleMean, unit);

                    string scopeLabel = verif.UsedNearestLeadFallback
                        ? (verif.MatchedStations + " st. (t0)")
                        : (verif.MatchedStations + " st. / " + verif.MatchedHours + " h");
                    biasRow.Cells["Agree"].Value = scopeLabel;
                    biasRow.Cells["Agree"].Style.ForeColor = Color.FromArgb(51, 65, 85);

                    if (!string.IsNullOrEmpty(verif.BestModelName))
                    {
                        string shortBest = verif.BestModelName.Length > 18
                            ? verif.BestModelName.Substring(0, 17) + "…"
                            : verif.BestModelName;
                        maeRow.Cells["Agree"].Value = "★ " + shortBest;
                        maeRow.Cells["Agree"].Style.BackColor = Color.FromArgb(209, 250, 229);
                        maeRow.Cells["Agree"].Style.ForeColor = Color.FromArgb(6, 95, 70);
                        maeRow.Cells["Agree"].ToolTipText = "Nejpřesnější model (nejnižší MAE): " + verif.BestModelName;
                    }
                }
            }
        }

        private static void ApplyVerificationCells(DataGridViewCell biasCell, DataGridViewCell maeCell, ModelVerificationStats st, string unit)
        {
            string tip = string.Format(
                CultureInfo.InvariantCulture,
                "{0}: Bias {1:+0.00;-0.00;0.00} {4} | MAE {2:0.00} {4} | RMSE {3:0.00} {4} ({5} stanic, {6} vzorků)",
                st.ModelDisplayName, st.Bias, st.Mae, st.Rmse, unit, st.StationCount, st.SampleCount);

            biasCell.Value = st.Bias.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
            biasCell.ToolTipText = tip;
            if (Math.Abs(st.Bias) <= 0.3)
            {
                biasCell.Style.BackColor = Color.FromArgb(220, 252, 231);
                biasCell.Style.ForeColor = Color.FromArgb(22, 101, 52);
            }
            else if (st.Bias > 0.3)
            {
                biasCell.Style.BackColor = Color.FromArgb(254, 226, 226);
                biasCell.Style.ForeColor = Color.FromArgb(153, 27, 27);
            }
            else
            {
                biasCell.Style.BackColor = Color.FromArgb(219, 234, 254);
                biasCell.Style.ForeColor = Color.FromArgb(30, 64, 175);
            }

            maeCell.Value = (st.IsBestMae ? "★ " : "") + st.Mae.ToString("0.0", CultureInfo.InvariantCulture);
            maeCell.ToolTipText = tip;
            if (st.IsBestMae)
            {
                maeCell.Style.BackColor = Color.FromArgb(209, 250, 229);
                maeCell.Style.ForeColor = Color.FromArgb(6, 95, 70);
            }
            else
            {
                maeCell.Style.ForeColor = Color.FromArgb(30, 41, 59);
            }
        }

        private static void AddSummaryColumn(DataGridView grid, string name, string header, bool bold)
        {
            var col = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                FillWeight = 62
            };
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (bold)
                col.DefaultCellStyle.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            grid.Columns.Add(col);
        }

        private static void SetSummaryCell(DataGridViewCell cell, double val, ForecastResult result, bool isAgree)
        {
            bool isDelta = !isAgree && result.ActiveComparisonMode != ComparisonMode.StandardValues;
            cell.Value = isDelta
                ? val.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)
                : val.ToString("0.0", CultureInfo.InvariantCulture);
            StyleValueCell(cell, val, result, isAgree);
        }

        private void PopulateOrpGrid(ForecastResult result)
        {
            _gridOrp.SuspendLayout();
            _gridOrp.Columns.Clear();
            _gridOrp.Rows.Clear();

            string unit = string.IsNullOrEmpty(result.Unit) ? "mm" : result.Unit;
            var orps = OrpCatalog.GetAllOrps();
            var orpTable = OrpCatalog.ComputeOrpTable(result, GetSelectedAggMode());
            string filter = (_txtOrpFilter.Text ?? "").Trim();
            bool warnOnly = _chkOrpWarnOnly.Checked;

            _gridOrp.Columns.Add("Kraj", "Kraj");
            _gridOrp.Columns.Add("ORP", "Obec s rozšířenou působností (ORP)");

            string op = EnsembleStats.IsBelowThresholdWarning(result.Parameter) ? "≤" : "≥";
            AddOrpNumericCol("Med", "Medián (" + unit + ")", true);
            AddOrpNumericCol("P90", "P90 (" + unit + ")", false);
            AddOrpNumericCol("P10", "P10 (" + unit + ")", false);
            AddOrpNumericCol("Max", "Extrém (" + unit + ")", false);
            AddOrpNumericCol("Agree", "Shoda " + op + " " + result.EffectiveAgreementThreshold.ToString("0.#", CultureInfo.InvariantCulture) + " (%)", true);

            foreach (var m in result.Models)
            {
                AddOrpNumericCol(m.Id, EnsembleStats.FormatModelNameWithRun(result, m.Id, m.DisplayName, false) + " (" + unit + ")", false);
            }

            var rowVals = new List<double>();
            foreach (var orp in orps)
            {
                if (!string.IsNullOrEmpty(filter))
                {
                    if (orp.Name.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0 &&
                        orp.RegionCode.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0)
                        continue;
                }

                rowVals.Clear();
                var rowMap = orpTable[orp.Name];
                foreach (var m in result.Models)
                {
                    double? v;
                    if (rowMap.TryGetValue(m.Id, out v) && v.HasValue)
                        rowVals.Add(v.Value);
                }

                int hits = 0, tot = 0;
                double? ag = EnsembleStats.ComputeSummaryFromValues(rowVals, EnsembleStats.KeyAgreement, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot);
                if (warnOnly && (!ag.HasValue || ag.Value < 50.0))
                    continue;

                int rIdx = _gridOrp.Rows.Add();
                var row = _gridOrp.Rows[rIdx];
                row.Tag = orp;
                row.Cells["Kraj"].Value = orp.RegionCode;
                row.Cells["ORP"].Value = orp.Name;

                if (rowVals.Count > 0)
                {
                    double med = EnsembleStats.ComputePercentile(rowVals, 50.0).Value;
                    double p90 = EnsembleStats.ComputePercentile(rowVals, 90.0).Value;
                    double p10 = EnsembleStats.ComputePercentile(rowVals, 10.0).Value;
                    double mx = EnsembleStats.ComputeSummaryFromValues(rowVals, EnsembleStats.KeyMax, result.EffectiveAgreementThreshold, result.Parameter, out hits, out tot).Value;

                    SetNumericSortableCell(row.Cells["Med"], med, result, false);
                    SetNumericSortableCell(row.Cells["P90"], p90, result, false);
                    SetNumericSortableCell(row.Cells["P10"], p10, result, false);
                    SetNumericSortableCell(row.Cells["Max"], mx, result, false);
                    row.Cells["Agree"].Value = Math.Round(ag.Value, 0);
                    StyleValueCell(row.Cells["Agree"], ag.Value, result, true);
                }

                foreach (var m in result.Models)
                {
                    double? val;
                    rowMap.TryGetValue(m.Id, out val);
                    if (val.HasValue)
                    {
                        SetNumericSortableCell(row.Cells[m.Id], val.Value, result, false);
                    }
                    else
                    {
                        row.Cells[m.Id].Value = null;
                    }
                }
            }

            _gridOrp.ResumeLayout();
        }

        private void AddOrpNumericCol(string name, string header, bool bold)
        {
            var col = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                ValueType = typeof(double)
            };
            col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            col.DefaultCellStyle.Format = name == "Agree" ? "0'%'" : "0.0";
            col.DefaultCellStyle.NullValue = "—";
            if (bold)
                col.DefaultCellStyle.Font = new Font("Segoe UI", 9f, FontStyle.Bold);
            _gridOrp.Columns.Add(col);
        }

        private static void SetNumericSortableCell(DataGridViewCell cell, double val, ForecastResult result, bool isAgree)
        {
            bool isDelta = !isAgree && result.ActiveComparisonMode != ComparisonMode.StandardValues;
            cell.Value = Math.Round(val, 1);
            Color bg = isAgree
                ? MapRenderer.GetAgreementColor(val)
                : (isDelta
                    ? MapRenderer.GetAnomalyColor(val, result.Parameter, result.WindInMs)
                    : MapRenderer.GetValueColor(val, result.Parameter, result.WindInMs));
            cell.Style.BackColor = bg;
            cell.Style.ForeColor = MapRenderer.GetIdealTextColor(bg);
            if (!isAgree && !isDelta && result.WarningThreshold.HasValue && EnsembleStats.ExceedsThreshold(val, result.WarningThreshold.Value, result.Parameter))
            {
                cell.Style.Font = new Font("Segoe UI", 9.2f, FontStyle.Bold);
            }
        }

        private void DisplaySelectedMap()
        {
            if (_cmbMapSelect.SelectedItem == null || _lastResult == null) return;
            string key = _cmbMapSelect.SelectedItem.ToString();
            Dictionary<string, double?> values;
            if (_modelMapsData.TryGetValue(key, out values))
            {
                if (_currentPreviewBitmap != null)
                {
                    _picMap.Image = null;
                    _currentPreviewBitmap.Dispose();
                    _currentPreviewBitmap = null;
                }
                string modelKey = _modelMapKeys.ContainsKey(key) ? _modelMapKeys[key] : null;
                _currentPreviewBitmap = MapRenderer.RenderMapBitmap(modelKey, key, _lastResult, values);
                _picMap.Image = _currentPreviewBitmap;
            }
        }
    }
}
