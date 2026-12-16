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
        public string ManifestHost { get; set; }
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

        private const long MaxManifestBytes = 1024 * 1024;
        private const long MaxChecksumBytes = 128 * 1024;
        private const long MaxUpdateBytes = 256L * 1024 * 1024;
        private const int MaxRedirects = 5;

        private static readonly HttpClient _http = CreateUpdateHttpClient();

        private static HttpClient CreateUpdateHttpClient()
        {
            // Redirects are followed manually below so an HTTPS download cannot silently
            // redirect to HTTP or to a host outside the explicit allow-list.
            var handler = HttpNetworkHelper.CreateHandler();
            handler.AllowAutoRedirect = false;
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(HttpNetworkHelper.DefaultUserAgent);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/json, application/octet-stream, text/plain");
            return client;
        }

        private static async Task<HttpResponseMessage> GetTrustedResponseAsync(
            Uri initialUri,
            string manifestHost,
            CancellationToken ct)
        {
            if (initialUri == null || !IsAllowedHttpsUrl(initialUri.AbsoluteUri, manifestHost))
                throw new InvalidOperationException("Požadavek na aktualizaci obsahuje nedůvěryhodnou HTTPS adresu.");

            Uri current = initialUri;
            for (int redirect = 0; redirect <= MaxRedirects; redirect++)
            {
                var response = await _http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int statusCode = (int)response.StatusCode;
                bool isRedirect = statusCode == 301 || statusCode == 302 || statusCode == 303 ||
                                  statusCode == 307 || statusCode == 308;
                if (!isRedirect)
                    return response;

                Uri location = response.Headers.Location;
                response.Dispose();
                if (location == null)
                    throw new InvalidOperationException("Server aktualizace vrátil přesměrování bez cílové adresy.");

                Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!IsAllowedHttpsUrl(next.AbsoluteUri, manifestHost))
                    throw new InvalidOperationException("Přesměrování aktualizace vede mimo povolené HTTPS hostitele.");

                current = next;
            }

            throw new InvalidOperationException("Server aktualizace překročil maximální počet přesměrování.");
        }

        private static async Task<byte[]> ReadBoundedBytesAsync(
            HttpContent content,
            long maxBytes,
            CancellationToken ct)
        {
            if (content == null)
                throw new InvalidOperationException("HTTP odpověď neobsahuje tělo.");

            long? declaredLength = content.Headers.ContentLength;
            if (declaredLength.HasValue && declaredLength.Value > maxBytes)
                throw new InvalidOperationException("Odpověď serveru překračuje povolenou velikost.");

            using Stream input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[81920];
            long total = 0;

            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0) break;

                total += read;
                if (total > maxBytes)
                    throw new InvalidOperationException("Odpověď serveru překročila povolený limit velikosti.");

                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }

            return output.ToArray();
        }

        private static async Task<string> ReadBoundedTextAsync(HttpContent content, long maxBytes, CancellationToken ct)
        {
            string value = Encoding.UTF8.GetString(await ReadBoundedBytesAsync(content, maxBytes, ct).ConfigureAwait(false));
            return value.TrimStart('\uFEFF');
        }

        private static async Task WriteBytesAtomicallyAsync(string destinationPath, byte[] bytes, CancellationToken ct)
        {
            string directory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var stream = new FileStream(
                    tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, options: FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await stream.WriteAsync(bytes.AsMemory(0, bytes.Length), ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(tempPath, destinationPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }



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
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                uri.Port != 443 ||
                !string.IsNullOrEmpty(uri.UserInfo))
                return false;

            string host = uri.Host ?? "";
            for (int i = 0; i < TrustedHosts.Length; i++)
            {
                string trusted = TrustedHosts[i];
                if (string.Equals(host, trusted, StringComparison.OrdinalIgnoreCase))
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
            using (var resp = await GetTrustedResponseAsync(manifestUri, manifestUri.Host, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                json = await ReadBoundedTextAsync(resp.Content, MaxManifestBytes, ct).ConfigureAwait(false);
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
                ManifestHost = manifestUri.Host,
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
                string exeDir = AppContext.BaseDirectory;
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

            if (!IsAllowedHttpsUrl(targetUrl, info.ManifestHost))
                throw new InvalidOperationException("Aktualizaci lze stáhnout pouze z důvěryhodné HTTPS adresy GitHubu nebo přesně stejného hostitele manifestu.");

            bool expectZip = targetUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            string assetFileName = Path.GetFileName(new Uri(targetUrl).AbsolutePath);

            string expectedHash = NormalizeSha256(info.ExpectedSha256);
            if (string.IsNullOrEmpty(expectedHash) && !string.IsNullOrWhiteSpace(info.Sha256Url))
            {
                if (IsAllowedHttpsUrl(info.Sha256Url, info.ManifestHost))
                {
                    using (var sumResp = await GetTrustedResponseAsync(new Uri(info.Sha256Url), info.ManifestHost, ct).ConfigureAwait(false))
                    {
                        sumResp.EnsureSuccessStatusCode();
                        string sumsText = await ReadBoundedTextAsync(sumResp.Content, MaxChecksumBytes, ct).ConfigureAwait(false);
                        expectedHash = ParseSha256FromSums(sumsText, string.IsNullOrEmpty(assetFileName) ? "MeteoBarbucha.exe" : assetFileName);
                    }
                }
            }

            byte[] bytes;
            using (var resp = await GetTrustedResponseAsync(new Uri(targetUrl), info.ManifestHost, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                bytes = await ReadBoundedBytesAsync(resp.Content, MaxUpdateBytes, ct).ConfigureAwait(false);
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

            await WriteBytesAtomicallyAsync(destinationPath, bytes, ct).ConfigureAwait(false);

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
