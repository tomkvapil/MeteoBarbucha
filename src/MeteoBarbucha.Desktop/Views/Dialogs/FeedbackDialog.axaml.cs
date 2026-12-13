using System;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Infrastructure;

namespace MeteoBarbucha.Desktop.Views.Dialogs
{
    public partial class FeedbackDialog : Window
    {
        private const string TargetEmail = "tom.kvapil89@gmail.com";
        private readonly string _activeDataSourceLabel;

        public FeedbackDialog()
            : this("AutoMultiSource")
        {
        }

        public FeedbackDialog(string activeDataSourceLabel)
        {
            _activeDataSourceLabel = activeDataSourceLabel ?? "";
            InitializeComponent();
            TxtHeader.Text = "Odeslat návrh, nápad nebo hlášení chyby autorovi (" + TargetEmail + ")";
            TxtSubject.Text = "Návrh pro MeteoBarbucha ČR (v" + AppVersionInfo.CurrentVersion + ")";
        }

        private string BuildFormattedBody()
        {
            string msgType = (CmbType.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Návrh";
            var sb = new StringBuilder();
            sb.AppendLine("Typ: " + msgType);
            if (!string.IsNullOrWhiteSpace(TxtReplyEmail.Text))
                sb.AppendLine("Odpovědět na: " + TxtReplyEmail.Text.Trim());
            sb.AppendLine("Verze aplikace: MeteoBarbucha ČR v" + AppVersionInfo.CurrentVersion + " (" + AppVersionInfo.ReleaseDate + ")");
            sb.AppendLine("OS: " + Environment.OSVersion.VersionString);
            if (!string.IsNullOrEmpty(_activeDataSourceLabel))
                sb.AppendLine("Zdroj dat: " + _activeDataSourceLabel);
            sb.AppendLine("----------------------------------------");
            sb.AppendLine((TxtMessage.Text ?? "").Trim());
            return sb.ToString();
        }

        private void OnGmailClick(object sender, RoutedEventArgs e)
        {
            string subj = (TxtSubject.Text ?? "").Trim();
            string body = BuildFormattedBody();
            string url = "https://mail.google.com/mail/?view=cm&fs=1&to=" + Uri.EscapeDataString(TargetEmail) +
                         "&su=" + Uri.EscapeDataString(subj) +
                         "&body=" + Uri.EscapeDataString(body);
            LaunchHttps(url, "✓ Otevřeno v Gmailu v prohlížeči.");
        }

        private void OnOutlookClick(object sender, RoutedEventArgs e)
        {
            string subj = (TxtSubject.Text ?? "").Trim();
            string body = BuildFormattedBody();
            string url = "https://outlook.office.com/mail/deeplink/compose?to=" + Uri.EscapeDataString(TargetEmail) +
                         "&subject=" + Uri.EscapeDataString(subj) +
                         "&body=" + Uri.EscapeDataString(body);
            LaunchHttps(url, "✓ Otevřeno v Outlook Web.");
        }

        private async void OnCopyClick(object sender, RoutedEventArgs e)
        {
            string full = "Komu: " + TargetEmail + Environment.NewLine +
                          "Předmět: " + (TxtSubject.Text ?? "").Trim() + Environment.NewLine + Environment.NewLine +
                          BuildFormattedBody();

            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(full);
                TxtStatus.Text = "✓ Zkopírováno do schránky!";
            }
            else
            {
                TxtStatus.Text = "Schránka není dostupná.";
            }
        }

        private void LaunchHttps(string url, string okMsg)
        {
            if (SafeUrlLauncher.TryOpenHttpsUrl(url, out string err))
            {
                TxtStatus.Text = okMsg;
            }
            else
            {
                TxtStatus.Text = "Nelze otevřít (" + (err ?? "neplatná HTTPS adresa") + ") — použijte Zkopírovat.";
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
