using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Core.Services
{
    public class UpdateInfo
    {
        public string Version { get; set; }
        public string DownloadUrl { get; set; }
        public string PortableZipUrl { get; set; }
        public string HtmlUrl { get; set; }
        public string Sha256Url { get; set; }
        public string ExpectedSha256 { get; set; }
        public string Notes { get; set; }
        public bool IsNewer { get; set; }
    }

    public class UpdateDownloadResult
    {
        public string SavedPath { get; set; }
        public string Sha256Hex { get; set; }
        public bool VerifiedAgainstChecksum { get; set; }
        public long BytesDownloaded { get; set; }
    }

    /// <summary>
    /// Secure HTTPS + SHA-256 update checker and downloader.
    /// Zero .bat droppers, strict TLS 1.2+, trusted GitHub HTTPS hosts only,
    /// supports both Windows single-file .exe and portable .zip (PE 0x4D 0x5A / ZIP 0x50 0x4B header checks).
    /// </summary>
    public static class UpdateService
    {
        public const string CurrentVersion = AppVersionInfo.CurrentVersion;
        public const string ReleaseDate = AppVersionInfo.ReleaseDate;
        public const string DefaultManifestUrl = AppVersionInfo.DefaultManifestUrl;
        public const string DefaultReleasePageUrl = "https://github.com/tomkvapil/MeteoBarbucha/releases/latest";

        private static readonly HttpClient _http = HttpNetworkHelper.CreateHttpClient(TimeSpan.FromSeconds(30));

        private static readonly string[] TrustedHosts = new[]
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "raw.githubusercontent.com"
        };

        public static bool IsTrustedDownloadUrl(string url, string manifestHost = null)
        {
            return IsAllowedHttpsUrl(url, manifestHost);
        }

        public static bool IsAllowedHttpsUrl(string url, string manifestHost)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            string host = uri.Host ?? "";
            for (int i = 0; i < TrustedHosts.Length; i++)
            {
                string trusted = TrustedHosts[i];
                if (string.Equals(host, trusted, StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("." + trusted, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (!string.IsNullOrWhiteSpace(manifestHost) &&
                string.Equals(host, manifestHost, StringComparison.OrdinalIgnoreCase))
                return true;

            return false;
        }

        public static async Task<UpdateInfo> CheckForUpdateAsync(string manifestUrl = null, CancellationToken ct = default)
        {
            string url = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl.Trim();

            Uri manifestUri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out manifestUri) ||
                !string.Equals(manifestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("URL adresa aktualizačního manifestu musí používat zabezpečený protokol HTTPS.");

            string json;
            using (var resp = await _http.GetAsync(manifestUri.AbsoluteUri, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }

            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new Exception("Neplatný formát JSON manifestu.");

            string remoteVer = null;
            string downloadUrl = null;
            string portableZipUrl = null;
            string htmlUrl = DefaultReleasePageUrl;
            string sha256Url = null;
            string expectedSha256 = null;
            string notes = "";

            if (HttpNetworkHelper.TryGetProperty(root, "tag_name", out _))
            {
                remoteVer = (HttpNetworkHelper.GetString(root, "tag_name") ?? "").TrimStart('v', 'V');
                notes = HttpNetworkHelper.GetString(root, "body", "");
                string h = HttpNetworkHelper.GetString(root, "html_url");
                if (!string.IsNullOrWhiteSpace(h))
                    htmlUrl = h;

                if (HttpNetworkHelper.TryGetProperty(root, "assets", out JsonElement assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement asset in assets.EnumerateArray())
                    {
                        string name = HttpNetworkHelper.GetString(asset, "name", "");
                        string assetUrl = HttpNetworkHelper.GetString(asset, "browser_download_url", "");
                        if (string.IsNullOrWhiteSpace(assetUrl))
                            continue;

                        if (downloadUrl == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = assetUrl;
                        }
                        else if (portableZipUrl == null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            portableZipUrl = assetUrl;
                        }
                        else if (sha256Url == null &&
                                 (name.IndexOf("sha256", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)))
                        {
                            sha256Url = assetUrl;
                        }
                    }
                }
            }
            else
            {
                remoteVer = (HttpNetworkHelper.GetString(root, "version") ?? "").TrimStart('v', 'V');
                downloadUrl = HttpNetworkHelper.GetString(root, "downloadUrl", "");
                portableZipUrl = HttpNetworkHelper.GetString(root, "portableZipUrl", "");
                notes = HttpNetworkHelper.GetString(root, "notes", "");
                string h = HttpNetworkHelper.GetString(root, "htmlUrl");
                if (!string.IsNullOrWhiteSpace(h))
                    htmlUrl = h;
                sha256Url = HttpNetworkHelper.GetString(root, "sha256Url");
                expectedSha256 = NormalizeSha256(HttpNetworkHelper.GetString(root, "sha256"));
            }

            if (string.IsNullOrWhiteSpace(remoteVer) || (string.IsNullOrWhiteSpace(downloadUrl) && string.IsNullOrWhiteSpace(portableZipUrl)))
                throw new Exception("Manifest neobsahuje platnou verzi nebo odkaz ke stažení (.exe / .zip).");

            if (!string.IsNullOrWhiteSpace(downloadUrl) && !IsAllowedHttpsUrl(downloadUrl, manifestUri.Host))
                throw new Exception("Odkaz ke stažení aktualizace nepoužívá důvěryhodnou HTTPS adresu.");

            if (!string.IsNullOrWhiteSpace(portableZipUrl) && !IsAllowedHttpsUrl(portableZipUrl, manifestUri.Host))
                portableZipUrl = null;

            if (!string.IsNullOrWhiteSpace(sha256Url) && !IsAllowedHttpsUrl(sha256Url, manifestUri.Host))
                sha256Url = null;

            if (!IsAllowedHttpsUrl(htmlUrl, manifestUri.Host))
                htmlUrl = DefaultReleasePageUrl;

            bool isNewer = CompareVersions(remoteVer, CurrentVersion) > 0;

            return new UpdateInfo
            {
                Version = remoteVer,
                DownloadUrl = downloadUrl ?? portableZipUrl,
                PortableZipUrl = portableZipUrl,
                HtmlUrl = htmlUrl,
                Sha256Url = sha256Url,
                ExpectedSha256 = expectedSha256,
                Notes = notes,
                IsNewer = isNewer
            };
        }

        public static int CompareVersions(string remoteVersion, string currentVersion)
        {
            string rCore = StripPrerelease(remoteVersion, out bool rPre);
            string cCore = StripPrerelease(currentVersion, out bool cPre);
            if (Version.TryParse(rCore, out Version remV) && Version.TryParse(cCore, out Version curV))
            {
                int cmp = remV.CompareTo(curV);
                if (cmp != 0) return cmp;
                if (rPre != cPre) return rPre ? -1 : 1; // stable > prerelease of same version
                return string.Compare(remoteVersion, currentVersion, StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(remoteVersion, currentVersion, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        }

        private static string StripPrerelease(string ver, out bool isPrerelease)
        {
            isPrerelease = false;
            if (string.IsNullOrWhiteSpace(ver)) return "";
            string s = ver.Trim().TrimStart('v', 'V');
            int dash = s.IndexOf('-');
            if (dash >= 0)
            {
                isPrerelease = true;
                return s.Substring(0, dash);
            }
            return s;
        }

        public static string GetDefaultDownloadPath(string version, bool isZip = false)
        {
            string safeVer = Regex.Replace(version ?? "new", "[^0-9A-Za-z._-]", "");
            if (string.IsNullOrEmpty(safeVer))
                safeVer = "new";
            string fileName = isZip
                ? "MeteoBarbucha-win-x64-portable_v" + safeVer + ".zip"
                : "MeteoBarbucha_v" + safeVer + ".exe";

            try
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                {
                    string downloads = Path.Combine(userProfile, "Downloads");
                    if (Directory.Exists(downloads))
                        return Path.Combine(downloads, fileName);
                }
            }
            catch { }

            try
            {
                string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrWhiteSpace(exeDir) && Directory.Exists(exeDir))
                    return Path.Combine(exeDir, fileName);
            }
            catch { }

            return fileName;
        }

        public static Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(UpdateInfo info, string destinationPath, CancellationToken ct = default)
        {
            return DownloadVerifiedAssetAsync(info, destinationPath, false, ct);
        }

        public static async Task<UpdateDownloadResult> DownloadVerifiedAssetAsync(
            UpdateInfo info,
            string destinationPath,
            bool preferPortableZip = false,
            CancellationToken ct = default)
        {
            if (info == null)
                throw new ArgumentException("Chybí informace o aktualizaci.");

            string targetUrl = (preferPortableZip && !string.IsNullOrWhiteSpace(info.PortableZipUrl))
                ? info.PortableZipUrl
                : info.DownloadUrl;

            if (string.IsNullOrWhiteSpace(targetUrl))
                throw new ArgumentException("Chybí URL adresa aktualizace.");
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Není zadána cílová cesta pro uložení souboru.");

            if (!IsAllowedHttpsUrl(targetUrl, null))
                throw new InvalidOperationException("Aktualizaci lze stáhnout pouze z ověřené HTTPS adresy GitHubu.");

            bool expectZip = targetUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            string assetFileName = Path.GetFileName(new Uri(targetUrl).AbsolutePath);

            string expectedHash = NormalizeSha256(info.ExpectedSha256);
            if (string.IsNullOrEmpty(expectedHash) && !string.IsNullOrWhiteSpace(info.Sha256Url))
            {
                if (IsAllowedHttpsUrl(info.Sha256Url, null))
                {
                    using (var sumResp = await _http.GetAsync(info.Sha256Url, ct).ConfigureAwait(false))
                    {
                        sumResp.EnsureSuccessStatusCode();
                        string sumsText = await sumResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        expectedHash = ParseSha256FromSums(sumsText, string.IsNullOrEmpty(assetFileName) ? "MeteoBarbucha.exe" : assetFileName);
                    }
                }
            }

            byte[] bytes;
            using (var resp = await _http.GetAsync(targetUrl, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            }

            if (expectZip)
            {
                if (bytes == null || bytes.Length < 10000 || bytes[0] != 0x50 || bytes[1] != 0x4B)
                    throw new Exception("Stažený soubor není platný přenosný archiv ZIP.");
            }
            else
            {
                if (bytes == null || bytes.Length < 50000 || bytes[0] != 0x4D || bytes[1] != 0x5A)
                    throw new Exception("Stažený soubor není platný spustitelný soubor Windows (.exe).");
            }

            string actualHash = ComputeSha256Hex(bytes);
            bool verified = false;
            if (!string.IsNullOrEmpty(expectedHash))
            {
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Kontrolní součet SHA-256 staženého souboru neodpovídá vydání na GitHubu!\n" +
                        "Očekáváno: " + expectedHash + "\n" +
                        "Staženo:   " + actualHash);
                }
                verified = true;
            }

            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            await File.WriteAllBytesAsync(destinationPath, bytes, ct).ConfigureAwait(false);

            return new UpdateDownloadResult
            {
                SavedPath = destinationPath,
                Sha256Hex = actualHash,
                VerifiedAgainstChecksum = verified,
                BytesDownloaded = bytes.Length
            };
        }

        public static string ComputeSha256Hex(byte[] data)
        {
            byte[] hash = SHA256.HashData(data);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }

        public static string ParseSha256FromSums(string text, string targetFileName)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string fallback = null;
            using (var sr = new StringReader(text))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length < 64)
                        continue;

                    var m = Regex.Match(trimmed, "^([0-9a-fA-F]{64})(?:\\s+\\*?(.+))?$");
                    if (!m.Success)
                        continue;

                    string hash = m.Groups[1].Value.ToLowerInvariant();
                    string file = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "";
                    if (string.IsNullOrEmpty(fallback))
                        fallback = hash;

                    if (!string.IsNullOrEmpty(targetFileName) &&
                        file.EndsWith(targetFileName, StringComparison.OrdinalIgnoreCase))
                        return hash;
                }
            }
            return fallback;
        }

        private static string NormalizeSha256(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;
            string s = value.Trim().ToLowerInvariant();
            return Regex.IsMatch(s, "^[0-9a-f]{64}$") ? s : null;
        }

        public static bool OpenSafeHttpsUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return false;

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }

        public static void RevealFileInExplorer(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return;
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + filePath + "\"") { UseShellExecute = true });
            }
            else
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir))
                    Process.Start(new ProcessStartInfo("xdg-open", dir) { UseShellExecute = true });
            }
        }
    }
}
