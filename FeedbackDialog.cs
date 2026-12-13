using System;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace MeteoSrazky
{
    public class FeedbackDialog : Form
    {
        private const string TargetEmail = "tom.kvapil89@gmail.com";

        private readonly ComboBox _cmbType;
        private readonly TextBox _txtSubject;
        private readonly TextBox _txtReplyEmail;
        private readonly TextBox _txtMessage;
        private readonly Label _lblStatus;

        public FeedbackDialog(string activeDataSourceLabel)
        {
            Text = "Máte návrh na změnu? — MeteoBarbucha ČR";
            Size = new Size(560, 490);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Color.White;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            int y = 16;

            var lblHeader = new Label
            {
                Text = "Odeslat návrh, nápad nebo hlášení chyby autorovi (" + TargetEmail + ")",
                Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                ForeColor = Color.FromArgb(15, 23, 42),
                Location = new Point(20, y),
                AutoSize = true
            };
            y += 28;

            var lblType = new Label { Text = "Typ zprávy:", Location = new Point(20, y + 3), AutoSize = true };
            _cmbType = new ComboBox
            {
                Location = new Point(145, y),
                Width = 375,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            _cmbType.Items.AddRange(new object[]
            {
                "Návrh na vylepšení aplikace",
                "Nahlášení chyby / problému",
                "Dotaz k funkcím nebo modelům"
            });
            _cmbType.SelectedIndex = 0;
            y += 32;

            var lblSubj = new Label { Text = "Předmět:", Location = new Point(20, y + 3), AutoSize = true };
            _txtSubject = new TextBox
            {
                Location = new Point(145, y),
                Width = 375,
                Text = "Návrh pro MeteoBarbucha ČR (v" + UpdateService.CurrentVersion + ")"
            };
            y += 32;

            var lblReply = new Label { Text = "Váš e-mail (volit.):", Location = new Point(20, y + 3), AutoSize = true };
            _txtReplyEmail = new TextBox
            {
                Location = new Point(145, y),
                Width = 375
            };
            y += 32;

            var lblMsg = new Label { Text = "Popis návrhu nebo chyby:", Location = new Point(20, y), AutoSize = true };
            y += 22;
            _txtMessage = new TextBox
            {
                Location = new Point(20, y),
                Size = new Size(500, 150),
                Multiline = true,
                ScrollBars = ScrollBars.Vertical
            };
            y += 158;

            var lblHint = new Label
            {
                Text = "Pozn.: Na firemních PC bez lokálního poštovního klienta použijte Gmail / Outlook v prohlížeči nebo Zkopírovat text.",
                Font = new Font("Segoe UI", 8.2f),
                ForeColor = Color.FromArgb(100, 116, 139),
                Location = new Point(20, y),
                Size = new Size(500, 30)
            };
            y += 34;

            var btnGmail = new Button
            {
                Text = "Otevřít v Gmailu (prohlížeč)",
                Location = new Point(20, y),
                Size = new Size(195, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(220, 38, 38),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnGmail.FlatAppearance.BorderSize = 0;
            btnGmail.Click += (s, e) => OpenGmailCompose(activeDataSourceLabel);

            var btnOutlookWeb = new Button
            {
                Text = "Outlook Web",
                Location = new Point(223, y),
                Size = new Size(118, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(37, 99, 235),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnOutlookWeb.FlatAppearance.BorderSize = 0;
            btnOutlookWeb.Click += (s, e) => OpenOutlookWebCompose(activeDataSourceLabel);

            var btnCopy = new Button
            {
                Text = "Zkopírovat text e-mailu",
                Location = new Point(349, y),
                Size = new Size(171, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnCopy.FlatAppearance.BorderSize = 0;
            btnCopy.Click += (s, e) => CopyToClipboard(activeDataSourceLabel);
            y += 40;

            var lnkMailto = new LinkLabel
            {
                Text = "Zkusit výchozí poštovní program (mailto)",
                Location = new Point(20, y),
                AutoSize = true,
                Font = new Font("Segoe UI", 8.4f)
            };
            lnkMailto.Click += (s, e) => TryMailto(activeDataSourceLabel);

            _lblStatus = new Label
            {
                Text = "",
                Location = new Point(265, y),
                Size = new Size(255, 20),
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Segoe UI", 8.4f, FontStyle.Bold),
                ForeColor = Color.FromArgb(5, 150, 105)
            };

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = Color.FromArgb(241, 245, 249) };
            var btnClose = new Button
            {
                Text = "Zavřít",
                Location = new Point(425, 8),
                Size = new Size(95, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnClose.Click += (s, e) => Close();
            bottom.Controls.Add(btnClose);

            Controls.AddRange(new Control[]
            {
                lblHeader, lblType, _cmbType, lblSubj, _txtSubject, lblReply, _txtReplyEmail,
                lblMsg, _txtMessage, lblHint, btnGmail, btnOutlookWeb, btnCopy, lnkMailto, _lblStatus, bottom
            });
        }

        private string BuildFormattedBody(string activeDataSourceLabel)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Typ: " + (_cmbType.SelectedItem != null ? _cmbType.SelectedItem.ToString() : "Návrh"));
            if (!string.IsNullOrWhiteSpace(_txtReplyEmail.Text))
                sb.AppendLine("Odpovědět na: " + _txtReplyEmail.Text.Trim());
            sb.AppendLine("Verze aplikace: MeteoBarbucha ČR v" + UpdateService.CurrentVersion + " (" + UpdateService.ReleaseDate + ")");
            sb.AppendLine("OS: " + Environment.OSVersion.VersionString);
            if (!string.IsNullOrEmpty(activeDataSourceLabel))
                sb.AppendLine("Zdroj dat: " + activeDataSourceLabel);
            sb.AppendLine("----------------------------------------");
            sb.AppendLine(_txtMessage.Text.Trim());
            return sb.ToString();
        }

        private void OpenGmailCompose(string activeDataSourceLabel)
        {
            string subj = (_txtSubject.Text ?? "").Trim();
            string body = BuildFormattedBody(activeDataSourceLabel);
            string url = "https://mail.google.com/mail/?view=cm&fs=1&to=" + Uri.EscapeDataString(TargetEmail) +
                         "&su=" + Uri.EscapeDataString(subj) +
                         "&body=" + Uri.EscapeDataString(body);
            LaunchUrl(url, "Otevřeno v Gmailu v prohlížeči.");
        }

        private void OpenOutlookWebCompose(string activeDataSourceLabel)
        {
            string subj = (_txtSubject.Text ?? "").Trim();
            string body = BuildFormattedBody(activeDataSourceLabel);
            string url = "https://outlook.office.com/mail/deeplink/compose?to=" + Uri.EscapeDataString(TargetEmail) +
                         "&subject=" + Uri.EscapeDataString(subj) +
                         "&body=" + Uri.EscapeDataString(body);
            LaunchUrl(url, "Otevřeno v Outlook Web.");
        }

        private void TryMailto(string activeDataSourceLabel)
        {
            string subj = (_txtSubject.Text ?? "").Trim();
            string body = BuildFormattedBody(activeDataSourceLabel);
            string url = "mailto:" + TargetEmail + "?subject=" + Uri.EscapeDataString(subj) + "&body=" + Uri.EscapeDataString(body);
            LaunchUrl(url, "Předáno poštovnímu klientovi.");
        }

        private void CopyToClipboard(string activeDataSourceLabel)
        {
            string full = "Komu: " + TargetEmail + Environment.NewLine +
                          "Předmět: " + (_txtSubject.Text ?? "").Trim() + Environment.NewLine + Environment.NewLine +
                          BuildFormattedBody(activeDataSourceLabel);
            Clipboard.SetText(full);
            _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
            _lblStatus.Text = "✓ Zkopírováno do schránky!";
        }

        private void LaunchUrl(string url, string okMsg)
        {
            try
            {
                if (!UpdateService.OpenSafeHttpsUrl(url))
                {
                    _lblStatus.ForeColor = Color.FromArgb(220, 38, 38);
                    _lblStatus.Text = "Neplatná HTTPS adresa.";
                    return;
                }
                _lblStatus.ForeColor = Color.FromArgb(5, 150, 105);
                _lblStatus.Text = "✓ " + okMsg;
            }
            catch (Exception ex)
            {
                _lblStatus.ForeColor = Color.FromArgb(220, 38, 38);
                _lblStatus.Text = "Nelze otevřít — použijte Zkopírovat.";
                AppLogger.Warn("Feedback launch failed: " + ex.Message);
            }
        }
    }
}
