using System;
using System.Diagnostics;
using MeteoBarbucha.Core.Infrastructure;

namespace MeteoBarbucha.Desktop.Infrastructure
{
    /// <summary>
    /// Security-hardened browser launcher that strictly permits HTTPS URLs
    /// before invoking OS shell handlers.
    /// </summary>
    public static class SafeUrlLauncher
    {
        public static bool IsValidHttpsUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;

            string trimmed = url.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
                return false;

            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.IsNullOrWhiteSpace(uri.Host))
                return false;

            return true;
        }

        public static bool TryOpenHttpsUrl(string url, out string errorMessage)
        {
            errorMessage = null;
            if (!IsValidHttpsUrl(url))
            {
                errorMessage = "Odkaz musí používat zabezpečený protokol https://.";
                return false;
            }

            try
            {
                string safeUrl = new Uri(url.Trim(), UriKind.Absolute).AbsoluteUri;
                var psi = new ProcessStartInfo
                {
                    FileName = safeUrl,
                    UseShellExecute = true
                };
                Process.Start(psi);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                AppLogger.Warn("Nelze otevřít HTTPS odkaz v prohlížeči: " + ex.Message);
                return false;
            }
        }
    }
}
