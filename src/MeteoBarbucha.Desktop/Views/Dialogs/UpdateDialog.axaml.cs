using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Infrastructure;

namespace MeteoBarbucha.Desktop.Views.Dialogs
{
    public sealed class UpdateCheckResultDto
    {
        public string Version { get; set; }
        public bool IsNewer { get; set; }
        public string Notes { get; set; }
        public string DownloadUrl { get; set; }
        public string HtmlUrl { get; set; }
        public string ExpectedSha256 { get; set; }
        public string Sha256Url { get; set; }
        public string SuggestedFileName { get; set; }
        public string ManifestHost { get; set; }
    }

    public sealed class UpdateDownloadResultDto
    {
        public string SavedPath { get; set; }
        public string Sha256Hex { get; set; }
        public bool VerifiedAgainstChecksum { get; set; }
    }

    /// <summary>
    /// Injected service callbacks so Wave 3 hooks Core.Services.UpdateService cleanly
    /// without tight compile-time coupling.
    /// </summary>
    public sealed class UpdateDialogCallbacks
    {
        public Func<string, CancellationToken, Task<UpdateCheckResultDto>> CheckForUpdateAsync { get; set; }
        public Func<UpdateCheckResultDto, string, CancellationToken, Task<UpdateDownloadResultDto>> DownloadAndVerifyAsync { get; set; }
    }

    public partial class UpdateDialog : Window
    {
        public const string DefaultReleasePageUrl = "https://github.com/tomkvapil/MeteoBarbucha/releases";

        private readonly UpdateDialogCallbacks _callbacks;
        private CancellationTokenSource _opCts;
        private UpdateCheckResultDto _lastUpdate;

        public string ManifestUrl => (TxtManifestUrl.Text ?? "").Trim();

        public UpdateDialog()
            : this(AppVersionInfo.DefaultManifestUrl, null, null)
        {
        }

        public UpdateDialog(
            string currentManifestUrl,
            UpdateDialogCallbacks callbacks = null,
            UpdateCheckResultDto preloadedUpdate = null)
        {
            _callbacks = callbacks;
            InitializeComponent();

            TxtCurrentVersion.Text = "Aktuální verze aplikace: " + AppVersionInfo.CurrentVersion;
            TxtManifestUrl.Text = string.IsNullOrWhiteSpace(currentManifestUrl)
                ? AppVersionInfo.DefaultManifestUrl
                : currentManifestUrl.Trim();

            if (preloadedUpdate != null)
                ApplyUpdateInfo(preloadedUpdate);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            CancelInFlight();
        }

        private void CancelInFlight()
        {
            var cts = _opCts;
            _opCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private void ApplyUpdateInfo(UpdateCheckResultDto info)
        {
            _lastUpdate = info;
            if (info != null && info.IsNewer)
            {
                string shaNote = (!string.IsNullOrEmpty(info.Sha256Url) || !string.IsNullOrEmpty(info.ExpectedSha256))
                    ? " (včetně ověření SHA-256)"
                    : "";
                TxtStatus.Text = "✓ Je dostupná nová verze " + info.Version + "!" + shaNote;
                TxtNotes.Text = string.IsNullOrWhiteSpace(info.Notes)
                    ? "Nová verze je připravena ke stažení."
                    : info.Notes;
                BtnDownload.IsEnabled = _callbacks?.DownloadAndVerifyAsync != null &&
                                        SafeUrlLauncher.IsValidHttpsUrl(info.DownloadUrl);
            }
            else
            {
                TxtStatus.Text = "Používáte nejnovější verzi (" + AppVersionInfo.CurrentVersion + ").";
                BtnDownload.IsEnabled = false;
            }
        }

        private async void OnCheckClick(object sender, RoutedEventArgs e)
        {
            string url = ManifestUrl;
            if (!SafeUrlLauncher.IsValidHttpsUrl(url))
            {
                TxtStatus.Text = "Neplatná adresa manifestu — vyžadován je zabezpečený protokol https://.";
                return;
            }

            if (_callbacks?.CheckForUpdateAsync == null)
            {
                TxtStatus.Text = "Automatická kontrola aktualizací ještě není připojena — použijte „Otevřít na GitHubu“.";
                return;
            }

            CancelInFlight();
            _opCts = new CancellationTokenSource();
            var ct = _opCts.Token;

            BtnCheck.IsEnabled = false;
            BtnDownload.IsEnabled = false;
            TxtStatus.Text = "Kontroluji dostupnost nové verze...";
            TxtNotes.Text = "";

            try
            {
                var info = await _callbacks.CheckForUpdateAsync(url, ct);
                ApplyUpdateInfo(info);
            }
            catch (OperationCanceledException)
            {
                TxtStatus.Text = "Kontrola aktualizací byla zrušena.";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "Chyba kontroly: " + ex.Message;
            }
            finally
            {
                BtnCheck.IsEnabled = true;
            }
        }

        private async void OnDownloadClick(object sender, RoutedEventArgs e)
        {
            if (_lastUpdate == null ||
                _callbacks?.DownloadAndVerifyAsync == null ||
                !SafeUrlLauncher.IsValidHttpsUrl(_lastUpdate.DownloadUrl))
            {
                TxtStatus.Text = "Adresa souboru ke stažení není platná HTTPS adresa.";
                return;
            }

            string suggestedName = !string.IsNullOrWhiteSpace(_lastUpdate.SuggestedFileName)
                ? _lastUpdate.SuggestedFileName
                : "MeteoBarbucha-" + (_lastUpdate.Version ?? "latest") + ".exe";

            string targetPath = null;
            var sp = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (sp != null)
            {
                var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Uložit novou verzi MeteoBarbucha ČR",
                    SuggestedFileName = suggestedName,
                    FileTypeChoices = new List<FilePickerFileType>
                    {
                        new FilePickerFileType("Spustitelný soubor / archiv")
                        {
                            Patterns = new[] { "*.exe", "*.zip" }
                        }
                    }
                });

                if (file == null)
                    return;

                targetPath = file.Path.LocalPath;
            }

            if (string.IsNullOrWhiteSpace(targetPath))
                return;

            CancelInFlight();
            _opCts = new CancellationTokenSource();
            var ct = _opCts.Token;

            BtnCheck.IsEnabled = false;
            BtnDownload.IsEnabled = false;
            TxtStatus.Text = "Stahuji a ověřuji novou verzi " + _lastUpdate.Version + "...";

            try
            {
                var res = await _callbacks.DownloadAndVerifyAsync(_lastUpdate, targetPath, ct);
                string verifyText = res.VerifiedAgainstChecksum
                    ? "SHA-256 ověřeno proti GitHub Release"
                    : "SHA-256 vypočteno (vydání neobsahovalo SHA256SUMS.txt)";

                TxtStatus.Text = "✓ Staženo: " + Path.GetFileName(res.SavedPath) + " (" + verifyText + ")";
                TxtNotes.Text =
                    "Soubor byl bezpečně uložen do:\n" + res.SavedPath + "\n\n" +
                    "SHA-256: " + (res.Sha256Hex ?? "") + "\n" +
                    "Stav ověření: " + verifyText;
            }
            catch (OperationCanceledException)
            {
                TxtStatus.Text = "Stahování aktualizace bylo zrušeno.";
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "Chyba stahování: " + ex.Message;
                BtnDownload.IsEnabled = true;
            }
            finally
            {
                BtnCheck.IsEnabled = true;
            }
        }

        private void OnOpenGitHubClick(object sender, RoutedEventArgs e)
        {
            string url = (_lastUpdate != null && SafeUrlLauncher.IsValidHttpsUrl(_lastUpdate.HtmlUrl))
                ? _lastUpdate.HtmlUrl
                : DefaultReleasePageUrl;

            if (!SafeUrlLauncher.TryOpenHttpsUrl(url, out string err))
                TxtStatus.Text = "Nelze otevřít prohlížeč: " + (err ?? "neplatná HTTPS adresa");
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
