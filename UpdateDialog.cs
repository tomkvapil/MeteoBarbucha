using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class UpdateDialog : Form
    {
        private readonly TextBox _txtUrl;
        private readonly Label _lblStatus;
        private readonly TextBox _txtNotes;
        private readonly Button _btnCheck;
        private readonly Button _btnInstall;
        private readonly Button _btnOpenGitHub;
        private UpdateInfo _lastUpdate;

        public string ManifestUrl { get { return _txtUrl.Text.Trim(); } }

        public UpdateDialog(string currentManifestUrl)
            : this(currentManifestUrl, null)
        {
        }

        public UpdateDialog(string currentManifestUrl, UpdateInfo preloadedUpdate)
        {
            Text = "Aktualizace aplikace — MeteoBarbucha ČR";
            Size = new Size(640, 440);
            MinimumSize = new Size(560, 380);
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.White;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;

            int y = 18;
            var lblVer = new Label
            {
                Text = "Aktuální verze aplikace: " + UpdateService.CurrentVersion,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 34;

            var lblUrl = new Label
            {
                Text = "URL aktualizačního manifestu (version.json nebo GitHub /releases/latest):",
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 24;

            _txtUrl = new TextBox
            {
                Location = new Point(20, y),
                Width = 580,
                Text = currentManifestUrl ?? ""
            };
            y += 32;

            var lblHint = new Label
            {
                Text = "Příklad: https://api.github.com/repos/tomkvapil/MeteoBarbucha/releases/latest",
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 8.3f),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 28;

            _btnCheck = new Button
            {
                Text = "Zkontrolovat aktualizace",
                Location = new Point(20, y),
                Size = new Size(185, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnCheck.FlatAppearance.BorderSize = 0;
            _btnCheck.Click += async (s, e) => await CheckAsync();

            _btnInstall = new Button
            {
                Text = "Stáhnout a ověřit (.exe)",
                Location = new Point(215, y),
                Size = new Size(195, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
                Enabled = false,
                Cursor = Cursors.Hand
            };
            _btnInstall.FlatAppearance.BorderSize = 0;
            _btnInstall.Click += async (s, e) => await DownloadAsync();

            _btnOpenGitHub = new Button
            {
                Text = "Otevřít na GitHubu",
                Location = new Point(420, y),
                Size = new Size(180, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(241, 245, 249),
                ForeColor = Color.FromArgb(30, 41, 59),
                Font = new Font("Segoe UI", 9.2f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            _btnOpenGitHub.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            _btnOpenGitHub.Click += (s, e) => OpenReleasePage();
            y += 46;

            _lblStatus = new Label
            {
                Text = "Zadejte URL a klikněte na 'Zkontrolovat aktualizace'.",
                ForeColor = Color.FromArgb(51, 65, 85),
                Location = new Point(20, y),
                Size = new Size(580, 22)
            };
            y += 26;

            _txtNotes = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(580, 124),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(248, 250, 252)
            };

            var btnClose = new Button
            {
                Text = "Zavřít",
                Location = new Point(500, 358),
                Size = new Size(100, 32),
                FlatStyle = FlatStyle.Flat
            };
            btnClose.Click += (s, e) => Close();

            Controls.AddRange(new Control[] { lblVer, lblUrl, _txtUrl, lblHint, _btnCheck, _btnInstall, _btnOpenGitHub, _lblStatus, _txtNotes, btnClose });

            if (preloadedUpdate != null)
            {
                ApplyUpdateInfo(preloadedUpdate);
            }
        }

        private void ApplyUpdateInfo(UpdateInfo info)
        {
            _lastUpdate = info;
            if (info != null && info.IsNewer)
            {
                string shaNote = (!string.IsNullOrEmpty(info.Sha256Url) || !string.IsNullOrEmpty(info.ExpectedSha256))
                    ? " (včetně ověření SHA-256)"
                    : "";
                _lblStatus.Text = "Je dostupná nová verze " + info.Version + "!" + shaNote;
                _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
                _txtNotes.Text = string.IsNullOrEmpty(info.Notes)
                    ? "Nová verze je připravena ke stažení."
                    : info.Notes;
                _btnInstall.Enabled = true;
            }
            else
            {
                _lblStatus.Text = "Používáte nejnovější verzi (" + UpdateService.CurrentVersion + ").";
                _lblStatus.ForeColor = Color.FromArgb(37, 99, 235);
                _btnInstall.Enabled = false;
            }
        }

        private void OpenReleasePage()
        {
            try
            {
                string url = (_lastUpdate != null && !string.IsNullOrWhiteSpace(_lastUpdate.HtmlUrl))
                    ? _lastUpdate.HtmlUrl
                    : UpdateService.DefaultReleasePageUrl;
                if (!UpdateService.OpenSafeHttpsUrl(url))
                    _lblStatus.Text = "Neplatná URL adresa vydání.";
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Nelze otevřít prohlížeč: " + ex.Message;
                _lblStatus.ForeColor = Color.FromArgb(220, 38, 38);
            }
        }

        private async System.Threading.Tasks.Task CheckAsync()
        {
            _btnCheck.Enabled = false;
            _btnInstall.Enabled = false;
            _lblStatus.Text = "Kontroluji dostupnost nové verze...";
            _lblStatus.ForeColor = Color.FromArgb(51, 65, 85);
            _txtNotes.Text = "";

            try
            {
                var info = await UpdateService.CheckForUpdateAsync(_txtUrl.Text);
                ApplyUpdateInfo(info);
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Chyba kontroly: " + ex.Message;
                _lblStatus.ForeColor = Color.FromArgb(220, 38, 38);
            }
            finally
            {
                _btnCheck.Enabled = true;
            }
        }

        private async System.Threading.Tasks.Task DownloadAsync()
        {
            if (_lastUpdate == null || string.IsNullOrEmpty(_lastUpdate.DownloadUrl))
                return;

            string defaultPath = UpdateService.GetDefaultDownloadPath(_lastUpdate.Version);
            string targetPath = null;
            using (var sfd = new SaveFileDialog())
            {
                sfd.Title = "Uložit novou verzi MeteoBarbucha ČR";
                sfd.Filter = "Spustitelný soubor (*.exe)|*.exe";
                sfd.InitialDirectory = Path.GetDirectoryName(defaultPath);
                sfd.FileName = Path.GetFileName(defaultPath);
                if (sfd.ShowDialog(this) != DialogResult.OK)
                    return;
                targetPath = sfd.FileName;
            }

            _btnCheck.Enabled = false;
            _btnInstall.Enabled = false;
            _lblStatus.Text = "Stahuji a ověřuji novou verzi " + _lastUpdate.Version + "...";
            _lblStatus.ForeColor = Color.FromArgb(51, 65, 85);

            try
            {
                var res = await UpdateService.DownloadAndVerifyUpdateAsync(_lastUpdate, targetPath);
                string verifyText = res.VerifiedAgainstChecksum
                    ? "SHA-256 ověřeno proti GitHub Release"
                    : "SHA-256 vypočteno (vydání neobsahovalo SHA256SUMS.txt)";

                _lblStatus.Text = "✓ Staženo: " + Path.GetFileName(res.SavedPath) + " (" + verifyText + ")";
                _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
                _txtNotes.Text =
                    "Soubor byl bezpečně uložen do:\r\n" + res.SavedPath + "\r\n\r\n" +
                    "SHA-256: " + res.Sha256Hex + "\r\n" +
                    "Stav: " + verifyText + "\r\n\r\n" +
                    "Pro dokončení aktualizace zavřete tuto verzi aplikace a spusťte stažený soubor.\r\n\r\n" +
                    (_lastUpdate.Notes ?? "");

                try { UpdateService.RevealFileInExplorer(res.SavedPath); } catch { }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "Chyba aktualizace: " + ex.Message;
                _lblStatus.ForeColor = Color.FromArgb(220, 38, 38);
                _btnInstall.Enabled = true;
            }
            finally
            {
                _btnCheck.Enabled = true;
            }
        }
    }
}
