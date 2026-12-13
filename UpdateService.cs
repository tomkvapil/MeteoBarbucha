using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace MeteoSrazky
{
    public class UpdateInfo
    {
        public string Version { get; set; }
        public string DownloadUrl { get; set; }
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

    public static class UpdateService
    {
        public const string CurrentVersion = "1.5.0";
        public const string ReleaseDate = "13.12.2026";
        public const string DefaultManifestUrl = "https://api.github.com/repos/tomkvapil/MeteoBarbucha/releases/latest";
        public const string DefaultReleasePageUrl = "https://github.com/tomkvapil/MeteoBarbucha/releases/latest";

        private static readonly HttpClient _http = CreateClient();

        private static readonly string[] TrustedHosts = new[]
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "raw.githubusercontent.com"
        };

        private static HttpClient CreateClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MeteoBarbuchaCZ/" + CurrentVersion);
            return c;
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

        public static async Task<UpdateInfo> CheckForUpdateAsync(string manifestUrl)
        {
            if (string.IsNullOrWhiteSpace(manifestUrl))
                throw new ArgumentException("Není nastavena URL adresa souboru version.json nebo GitHub Releases.");

            Uri manifestUri;
            if (!Uri.TryCreate(manifestUrl.Trim(), UriKind.Absolute, out manifestUri) ||
                !string.Equals(manifestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("URL adresa aktualizačního manifestu musí používat zabezpečený protokol HTTPS.");

            string json = await _http.GetStringAsync(manifestUri.AbsoluteUri).ConfigureAwait(false);
            var ser = new JavaScriptSerializer();
            var root = ser.DeserializeObject(json) as Dictionary<string, object>;
            if (root == null)
                throw new Exception("Neplatný formát JSON manifestu.");

            string remoteVer = null;
            string downloadUrl = null;
            string htmlUrl = DefaultReleasePageUrl;
            string sha256Url = null;
            string expectedSha256 = null;
            string notes = "";

            // Support both simple version.json AND GitHub Releases API (/releases/latest)
            if (root.ContainsKey("tag_name"))
            {
                remoteVer = Convert.ToString(root["tag_name"]).TrimStart('v', 'V');
                notes = root.ContainsKey("body") ? Convert.ToString(root["body"]) : "";
                if (root.ContainsKey("html_url"))
                {
                    string h = Convert.ToString(root["html_url"]);
                    if (!string.IsNullOrWhiteSpace(h))
                        htmlUrl = h;
                }
                if (root.ContainsKey("assets"))
                {
                    var assets = root["assets"] as object[];
                    if (assets != null)
                    {
                        foreach (Dictionary<string, object> asset in assets)
                        {
                            string name = asset.ContainsKey("name") ? Convert.ToString(asset["name"]) : "";
                            string assetUrl = asset.ContainsKey("browser_download_url") ? Convert.ToString(asset["browser_download_url"]) : "";
                            if (string.IsNullOrWhiteSpace(assetUrl))
                                continue;

                            if (downloadUrl == null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                downloadUrl = assetUrl;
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
            }
            else
            {
                remoteVer = root.ContainsKey("version") ? Convert.ToString(root["version"]).TrimStart('v', 'V') : "";
                downloadUrl = root.ContainsKey("downloadUrl") ? Convert.ToString(root["downloadUrl"]) : "";
                notes = root.ContainsKey("notes") ? Convert.ToString(root["notes"]) : "";
                if (root.ContainsKey("htmlUrl"))
                {
                    string h = Convert.ToString(root["htmlUrl"]);
                    if (!string.IsNullOrWhiteSpace(h))
                        htmlUrl = h;
                }
                if (root.ContainsKey("sha256Url"))
                    sha256Url = Convert.ToString(root["sha256Url"]);
                if (root.ContainsKey("sha256"))
                    expectedSha256 = NormalizeSha256(Convert.ToString(root["sha256"]));
            }

            if (string.IsNullOrWhiteSpace(remoteVer) || string.IsNullOrWhiteSpace(downloadUrl))
                throw new Exception("Manifest neobsahuje platnou verzi nebo odkaz ke stažení (.exe).");

            if (!IsAllowedHttpsUrl(downloadUrl, manifestUri.Host))
                throw new Exception("Odkaz ke stažení aktualizace nepoužívá důvěryhodnou HTTPS adresu.");

            if (!string.IsNullOrWhiteSpace(sha256Url) && !IsAllowedHttpsUrl(sha256Url, manifestUri.Host))
                sha256Url = null;

            if (!IsAllowedHttpsUrl(htmlUrl, manifestUri.Host))
                htmlUrl = DefaultReleasePageUrl;

            Version curV, remV;
            bool isNewer = Version.TryParse(CurrentVersion, out curV) && Version.TryParse(remoteVer, out remV)
                ? remV > curV
                : !string.Equals(CurrentVersion, remoteVer, StringComparison.OrdinalIgnoreCase);

            return new UpdateInfo
            {
                Version = remoteVer,
                DownloadUrl = downloadUrl,
                HtmlUrl = htmlUrl,
                Sha256Url = sha256Url,
                ExpectedSha256 = expectedSha256,
                Notes = notes,
                IsNewer = isNewer
            };
        }

        public static string GetDefaultDownloadPath(string version)
        {
            string safeVer = Regex.Replace(version ?? "new", "[^0-9A-Za-z._-]", "");
            if (string.IsNullOrEmpty(safeVer))
                safeVer = "new";
            string fileName = "MeteoBarbucha_v" + safeVer + ".exe";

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

        public static async Task<UpdateDownloadResult> DownloadAndVerifyUpdateAsync(UpdateInfo info, string destinationPath)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.DownloadUrl))
                throw new ArgumentException("Chybí URL adresa aktualizace.");
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Není zadána cílová cesta pro uložení souboru.");

            if (!IsAllowedHttpsUrl(info.DownloadUrl, null))
                throw new InvalidOperationException("Aktualizaci lze stáhnout pouze z ověřené HTTPS adresy GitHubu.");

            string expectedHash = NormalizeSha256(info.ExpectedSha256);
            if (string.IsNullOrEmpty(expectedHash) && !string.IsNullOrWhiteSpace(info.Sha256Url))
            {
                if (IsAllowedHttpsUrl(info.Sha256Url, null))
                {
                    string sumsText = await _http.GetStringAsync(info.Sha256Url).ConfigureAwait(false);
                    expectedHash = ParseSha256FromSums(sumsText, "MeteoBarbucha.exe");
                }
            }

            byte[] bytes = await _http.GetByteArrayAsync(info.DownloadUrl).ConfigureAwait(false);
            if (bytes == null || bytes.Length < 50000 || bytes[0] != 0x4D || bytes[1] != 0x5A)
                throw new Exception("Stažený soubor není platný spustitelný soubor Windows (.exe).");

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

            File.WriteAllBytes(destinationPath, bytes);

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
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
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
            Process.Start("explorer.exe", "/select,\"" + filePath + "\"");
        }
    }
}
