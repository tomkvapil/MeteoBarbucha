using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class SettingsDialog : Form
    {
        public int DataSourceIndex { get; private set; }
        public string OpenMeteoKeyOrUrl { get; private set; }
        public string MeteologixApiKey { get; private set; }
        public string OutputDir { get; private set; }
        public bool AutoRunEnabled { get; private set; }
        public int AutoHoursIndex { get; private set; }
        public bool SeasonalThemeAuto { get; private set; }
        public int FixedThemeIndex { get; private set; }
        public bool ImgwSparse6hStep { get; private set; }
        public bool CacheCleared { get; private set; }
        public bool ForceRefreshRequested { get; private set; }

        private readonly ComboBox _cmbDataSource;
        private readonly TextBox _txtOmKey;
        private readonly TextBox _txtMlxKey;
        private readonly Button _btnVerify;
        private readonly Label _lblVerifyStatus;
        private readonly CheckBox _chkSeasonalAuto;
        private readonly ComboBox _cmbFixedTheme;
        private readonly Label _lblSeasonPreview;
        private readonly ComboBox _cmbImgwStep;
        private readonly TextBox _txtModelRuns;
        private readonly TextBox _txtOutDir;
        private readonly CheckBox _chkAuto;
        private readonly ComboBox _cmbAutoHours;
        private readonly Label _lblCacheStats;
        private readonly ForecastResult _lastResult;

        public SettingsDialog(
            int dataSourceIndex,
            string openMeteoKeyOrUrl,
            string meteologixApiKey,
            string outputDir,
            bool autoRunEnabled,
            int autoHoursIndex,
            bool seasonalThemeAuto,
            int fixedThemeIndex,
            bool imgwSparse6hStep,
            ForecastResult lastResult)
        {
            _lastResult = lastResult;

            Text = "Nastavení aplikace — MeteoBarbucha ČR";
            Size = new Size(590, 820);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.White;

            int y = 14;

            // Section 1: Data Sources & API Keys
            var lblSec1 = new Label
            {
                Text = "1. Zdroje dat a API klíče (uloženo šifrovaně přes Windows DPAPI)",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 25;

            var lblDs = new Label { Text = "Preferovaný režim zdrojů dat:", Location = new Point(20, y + 3), AutoSize = true };
            _cmbDataSource = new ComboBox
            {
                Location = new Point(225, y),
                Width = 320,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbDataSource.Items.AddRange(new object[]
            {
                "Automaticky (více zdrojů + záloha při 429)",
                "Alternativní zdroje (MET Norway + Bright Sky)",
                "Preferovat Meteologix API + Open-Meteo",
                "Pouze Open-Meteo API",
                "Pouze Meteologix / Kachelmann API"
            });
            _cmbDataSource.SelectedIndex = (dataSourceIndex >= 0 && dataSourceIndex < _cmbDataSource.Items.Count) ? dataSourceIndex : 0;
            y += 31;

            var lblOm = new Label { Text = "Open-Meteo klíč nebo vlastní URL (volitelné):", Location = new Point(20, y), AutoSize = true };
            y += 20;
            _txtOmKey = new TextBox
            {
                Location = new Point(20, y),
                Width = 525,
                Text = openMeteoKeyOrUrl ?? ""
            };
            y += 27;

            var lblMlx = new Label { Text = "Meteologix API klíč (X-API-Key, volitelné):", Location = new Point(20, y), AutoSize = true };
            y += 20;
            _txtMlxKey = new TextBox
            {
                Location = new Point(20, y),
                Width = 420,
                UseSystemPasswordChar = true,
                Text = meteologixApiKey ?? ""
            };
            _btnVerify = new Button
            {
                Text = "Ověřit klíč",
                Location = new Point(448, y - 1),
                Size = new Size(97, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(30, 41, 59),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            _btnVerify.FlatAppearance.BorderSize = 0;
            _btnVerify.Click += async (s, e) =>
            {
                _btnVerify.Enabled = false;
                _lblVerifyStatus.Text = "Ověřuji Meteologix API klíč...";
                _lblVerifyStatus.ForeColor = Color.FromArgb(37, 99, 235);
                var res = await WeatherService.VerifyMeteologixApiKeyAsync(_txtMlxKey.Text);
                _lblVerifyStatus.Text = res.Item2;
                _lblVerifyStatus.ForeColor = res.Item1 ? Color.FromArgb(5, 150, 105) : Color.FromArgb(220, 38, 38);
                _btnVerify.Enabled = true;
            };
            y += 26;

            _lblVerifyStatus = new Label
            {
                Text = "Bez klíče aplikace využívá bezplatné zdroje Open-Meteo, MET Norway, Bright Sky a IMGW.",
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = Color.FromArgb(100, 116, 139),
                Location = new Point(20, y),
                Size = new Size(525, 18)
            };
            y += 22;

            // Section 2: Downloaded Models Submenu & IMGW COSMO 2k8 GRIB1
            var sepModels = new Panel { Location = new Point(20, y), Size = new Size(525, 1), BackColor = Color.FromArgb(226, 232, 240) };
            y += 9;

            var lblSecModels = new Label
            {
                Text = "2. Data stažených modelů (běhy, aktualizace) a IMGW COSMO (Polsko)",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 23;

            var lblImgw = new Label { Text = "IMGW COSMO 2k8 (GRIB1):", Location = new Point(20, y + 3), AutoSize = true };
            _cmbImgwStep = new ComboBox
            {
                Location = new Point(195, y),
                Width = 350,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbImgwStep.Items.AddRange(new object[]
            {
                "Řídký krok po 6 h (doporučeno — ~0,6 až 1,2 GB / běh)",
                "Hodinový krok po 1 h (⚠ vysoká datová 3,7–9,2 GB a CPU náročnost)"
            });
            _cmbImgwStep.SelectedIndex = imgwSparse6hStep ? 0 : 1;
            _cmbImgwStep.SelectedIndexChanged += (s, e) =>
            {
                if (_cmbImgwStep.SelectedIndex == 1 && Visible)
                {
                    var ans = MessageBox.Show(
                        this,
                        "UPOZORNĚNÍ: Každý hodinový soubor polského modelu IMGW COSMO má ~154 MB.\n\n" +
                        "Hodinový krok znamená stažení 3,7 GB (24 h) až 9,2 GB (60 h) dat a vysokou zátěž CPU při dekódování GRIB1.\n" +
                        "Surové GRIB1 soubory se ihned po dekódování mažou, v cache zůstávají jen dekódované hodnoty.\n\n" +
                        "Opravdu chcete povolit hodinový krok?",
                        "Varování — vysoká datová a CPU náročnost",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);
                    if (ans != DialogResult.Yes)
                        _cmbImgwStep.SelectedIndex = 0;
                }
            };
            y += 29;

            _txtModelRuns = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(525, 76),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(248, 250, 252),
                Font = new Font("Consolas", 8.4f),
                Text = BuildModelRunsSummary(lastResult)
            };
            y += 82;

            var btnForceRefresh = new Button
            {
                Text = "↻ Vynutit aktualizaci stažených modelů nyní",
                Location = new Point(20, y),
                Size = new Size(290, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(15, 23, 42),
                Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnForceRefresh.Click += (s, e) =>
            {
                ForceRefreshRequested = true;
                SaveFieldsAndCloseOk();
            };
            y += 34;

            // Section 3: Seasonal Appearance
            var sepTheme = new Panel { Location = new Point(20, y), Size = new Size(525, 1), BackColor = Color.FromArgb(226, 232, 240) };
            y += 9;

            var lblSecTheme = new Label
            {
                Text = "3. Vzhled aplikace a sezónní motiv (Jaro / Léto / Podzim / Zima)",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 23;

            _chkSeasonalAuto = new CheckBox
            {
                Text = "Automaticky měnit vzhled horního banneru a okna podle ročního období",
                Location = new Point(20, y),
                AutoSize = true,
                Checked = seasonalThemeAuto
            };
            y += 24;

            var lblFixedTheme = new Label
            {
                Text = "Pevný vzhled (při vypnutí automatiky):",
                Location = new Point(38, y + 3),
                AutoSize = true
            };
            _cmbFixedTheme = new ComboBox
            {
                Location = new Point(285, y),
                Width = 260,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Enabled = !seasonalThemeAuto
            };
            _cmbFixedTheme.Items.AddRange(new object[]
            {
                "Výchozí tmavý (klasický vzhled)",
                "Jaro (svěží smaragdový motiv)",
                "Léto (slunečný azurový motiv)",
                "Podzim (teplý jantarový motiv)",
                "Zima (ledový půlnoční motiv)"
            });
            _cmbFixedTheme.SelectedIndex = (fixedThemeIndex >= 0 && fixedThemeIndex < _cmbFixedTheme.Items.Count) ? fixedThemeIndex : 0;
            y += 26;

            _lblSeasonPreview = new Label
            {
                Location = new Point(38, y),
                Size = new Size(507, 19),
                Font = new Font("Segoe UI", 8.3f, FontStyle.Bold),
                ForeColor = Color.FromArgb(37, 99, 235)
            };
            _chkSeasonalAuto.CheckedChanged += (s, e) =>
            {
                _cmbFixedTheme.Enabled = !_chkSeasonalAuto.Checked;
                UpdateThemePreviewLabel();
            };
            _cmbFixedTheme.SelectedIndexChanged += (s, e) => UpdateThemePreviewLabel();
            UpdateThemePreviewLabel();
            y += 22;

            // Section 4: Output & Scheduled Download
            var sep1 = new Panel { Location = new Point(20, y), Size = new Size(525, 1), BackColor = Color.FromArgb(226, 232, 240) };
            y += 9;

            var lblSec2 = new Label
            {
                Text = "4. Ukládání výstupů, automatika a mezipaměť (cache)",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 22;

            var lblOut = new Label { Text = "Složka pro snímky map (PNG) a tabulky (CSV):", Location = new Point(20, y), AutoSize = true };
            y += 20;
            _txtOutDir = new TextBox
            {
                Location = new Point(20, y),
                Width = 420,
                Text = outputDir ?? ""
            };
            var btnBrowse = new Button
            {
                Text = "Vybrat...",
                Location = new Point(448, y - 1),
                Size = new Size(97, 26),
                FlatStyle = FlatStyle.Flat
            };
            btnBrowse.Click += (s, e) =>
            {
                using (var fb = new FolderBrowserDialog())
                {
                    fb.SelectedPath = _txtOutDir.Text;
                    if (fb.ShowDialog(this) == DialogResult.OK)
                        _txtOutDir.Text = fb.SelectedPath;
                }
            };
            y += 30;

            _chkAuto = new CheckBox
            {
                Text = "Automaticky stahovat čerstvá data pro vybrané modely každých:",
                Location = new Point(20, y + 3),
                AutoSize = true,
                Checked = autoRunEnabled
            };
            _cmbAutoHours = new ComboBox
            {
                Location = new Point(455, y),
                Width = 90,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbAutoHours.Items.AddRange(new object[] { "1 h", "3 h", "6 h", "12 h" });
            _cmbAutoHours.SelectedIndex = (autoHoursIndex >= 0 && autoHoursIndex < _cmbAutoHours.Items.Count) ? autoHoursIndex : 1;
            y += 28;

            _lblCacheStats = new Label
            {
                Location = new Point(20, y),
                AutoSize = true,
                ForeColor = Color.FromArgb(51, 65, 85)
            };
            RefreshCacheStatsLabel();
            y += 22;

            var btnClearCache = new Button
            {
                Text = "Vymazat mezipaměť (cache)",
                Location = new Point(20, y),
                Size = new Size(210, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(30, 41, 59),
                Cursor = Cursors.Hand
            };
            btnClearCache.Click += (s, e) =>
            {
                int del = DiskCache.ClearAll();
                CacheCleared = true;
                RefreshCacheStatsLabel();
                MessageBox.Show(this, "Mezipaměť byla vymazána (" + del + " souborů). Další stažení načte čerstvá data ze sítě.", "Mezipaměť vymazána", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            var btnDiag = new Button
            {
                Text = "Diagnostika a logy...",
                Location = new Point(242, y),
                Size = new Size(185, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(30, 41, 59),
                Cursor = Cursors.Hand
            };
            btnDiag.Click += (s, e) =>
            {
                DataSourcePreference ds = MapIndexToSource(_cmbDataSource.SelectedIndex);
                AppLogger.ShowDiagnosticsDialog(this, _lastResult, ds);
            };

            // Bottom buttons
            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = Color.FromArgb(241, 245, 249)
            };

            var btnSave = new Button
            {
                Text = "Uložit nastavení",
                Location = new Point(298, 9),
                Size = new Size(140, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Click += (s, e) => SaveFieldsAndCloseOk();

            var btnCancel = new Button
            {
                Text = "Zrušit",
                Location = new Point(448, 9),
                Size = new Size(97, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(51, 65, 85),
                Cursor = Cursors.Hand
            };
            btnCancel.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };

            bottom.Controls.Add(btnSave);
            bottom.Controls.Add(btnCancel);

            Controls.AddRange(new Control[]
            {
                lblSec1, lblDs, _cmbDataSource, lblOm, _txtOmKey, lblMlx, _txtMlxKey, _btnVerify, _lblVerifyStatus,
                sepModels, lblSecModels, lblImgw, _cmbImgwStep, _txtModelRuns, btnForceRefresh,
                sepTheme, lblSecTheme, _chkSeasonalAuto, lblFixedTheme, _cmbFixedTheme, _lblSeasonPreview,
                sep1, lblSec2, lblOut, _txtOutDir, btnBrowse, _chkAuto, _cmbAutoHours, _lblCacheStats, btnClearCache, btnDiag,
                bottom
            });
        }

        private void SaveFieldsAndCloseOk()
        {
            DataSourceIndex = _cmbDataSource.SelectedIndex;
            OpenMeteoKeyOrUrl = _txtOmKey.Text.Trim();
            MeteologixApiKey = _txtMlxKey.Text.Trim();
            ImgwSparse6hStep = (_cmbImgwStep.SelectedIndex != 1);
            SeasonalThemeAuto = _chkSeasonalAuto.Checked;
            FixedThemeIndex = _cmbFixedTheme.SelectedIndex;
            OutputDir = _txtOutDir.Text.Trim();
            AutoRunEnabled = _chkAuto.Checked;
            AutoHoursIndex = _cmbAutoHours.SelectedIndex;
            DialogResult = DialogResult.OK;
            Close();
        }

        private static string BuildModelRunsSummary(ForecastResult res)
        {
            if (res == null || res.Models == null || res.Models.Count == 0)
                return "Zatím nejsou načtena žádná data modelů. Po stažení se zde zobrazí přesný čas běhu každého modelu.";

            var sb = new StringBuilder();
            sb.AppendLine("Staženo v: " + res.FetchedAt.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture) + "   (" + (res.DataSourceLabel ?? "API") + ")");
            foreach (var m in res.Models)
            {
                string rt = (res.ModelRunTimes != null && res.ModelRunTimes.ContainsKey(m.Id)) ? res.ModelRunTimes[m.Id] : "běh neuveden";
                string note = (res.ModelNotes != null && res.ModelNotes.ContainsKey(m.Id)) ? (" [" + res.ModelNotes[m.Id] + "]") : "";
                sb.AppendLine("• " + m.DisplayName + ": " + rt + note);
            }
            return sb.ToString();
        }

        private void UpdateThemePreviewLabel()
        {
            var kind = SeasonalTheme.ResolveActiveKind(_chkSeasonalAuto.Checked, _cmbFixedTheme.SelectedIndex, DateTime.Now);
            var pal = SeasonalTheme.GetPalette(kind);
            if (_chkSeasonalAuto.Checked)
                _lblSeasonPreview.Text = "Aktivní sezóna dle kalendáře (" + DateTime.Now.ToString("dd.MM.") + "): " + pal.BadgeText + " — mění horní banner a tón okna.";
            else if (kind == SeasonThemeKind.DefaultClassic)
                _lblSeasonPreview.Text = "Aktivní vzhled: Výchozí tmavý (automatická sezónní změna je vypnutá).";
            else
                _lblSeasonPreview.Text = "Aktivní pevný vzhled: " + pal.BadgeText + " (automatická sezónní změna je vypnutá).";
            _lblSeasonPreview.ForeColor = pal.PrimaryAccent;
        }

        private void RefreshCacheStatsLabel()
        {
            int cnt;
            long bytes;
            DiskCache.GetCacheStats(out cnt, out bytes);
            _lblCacheStats.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Aktuálně uloženo v mezipaměti: {0} souborů ({1:0.00} MB)",
                cnt, bytes / (1024.0 * 1024.0));
        }

        public static DataSourcePreference MapIndexToSource(int index)
        {
            switch (index)
            {
                case 1: return DataSourcePreference.AlternativeOpenOnly;
                case 2: return DataSourcePreference.PreferMeteologix;
                case 3: return DataSourcePreference.OpenMeteoOnly;
                case 4: return DataSourcePreference.MeteologixOnly;
                default: return DataSourcePreference.AutoMultiSource;
            }
        }
    }
}
