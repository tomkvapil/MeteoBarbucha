using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MeteoBarbucha.Core.Infrastructure
{
    public sealed class OpenMeteoRateLimitException : Exception
    {
        public OpenMeteoRateLimitException(string message) : base(message) { }
        public OpenMeteoRateLimitException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>
    /// Shared process-wide rate limiter and 429 backoff coordinator for api.open-meteo.com.
    /// Prevents burst requests across CzechMaps, ShiftOverview, EuropeUpperAir, Thermodiagram,
    /// and ZeroIsotherm from tripping Open-Meteo's per-minute compute-weight quota.
    /// </summary>
    public static class OpenMeteoRateLimiter
    {
        private static readonly SemaphoreSlim ConcurrencyGate = new SemaphoreSlim(2, 2);
        private static readonly object TimingLock = new object();
        private static DateTime _lastRequestStartUtc = DateTime.MinValue;
        private static DateTime _cooldownUntilUtc = DateTime.MinValue;
        private const int MinSpacingMs = 120;

        /// <summary>
        /// Executes an HTTP GET against Open-Meteo with shared concurrency throttling,
        /// polite request spacing, fast Retry-After / short backoff on HTTP 429, and quick fallback handoff.
        /// </summary>
        public static async Task<string> GetStringWithBackoffAsync(
            HttpClient http,
            string url,
            CancellationToken ct = default,
            Action<string> log = null,
            int maxAttempts = 2)
        {
            if (http == null) throw new ArgumentNullException(nameof(http));
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentNullException(nameof(url));

            int attempts = Math.Max(1, Math.Min(2, maxAttempts));
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                await WaitForSlotAsync(ct).ConfigureAwait(false);
                try
                {
                    using (var resp = await http.GetAsync(url, ct).ConfigureAwait(false))
                    {
                        if (resp.StatusCode == (HttpStatusCode)429)
                        {
                            int waitMs = ComputeRetryWaitMs(resp, attempt);
                            RegisterCooldown(waitMs);

                            if (attempt + 1 < attempts)
                            {
                                double waitSec = Math.Round(waitMs / 1000.0, 1);
                                string msg = $"Open-Meteo HTTP 429 (Too Many Requests) — čekám {waitSec:0.0} s a opakuji ({attempt + 2}/{attempts})...";
                                log?.Invoke(msg);
                                AppLogger.Warn("[Open-Meteo] " + msg);
                                await Task.Delay(waitMs, ct).ConfigureAwait(false);
                                continue;
                            }

                            throw new OpenMeteoRateLimitException(
                                "Překročen limit bezplatného Open-Meteo API (HTTP 429 Too Many Requests). " +
                                "Aplikace zkouší záložní otevřené zdroje (GeoSphere AROME 1 km / Bright Sky / MET Norway).");
                        }

                        if (!resp.IsSuccessStatusCode)
                        {
                            string errBody = "";
                            try { errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
                            string reason = ExtractOpenMeteoReason(errBody);
                            string detail = string.IsNullOrEmpty(reason)
                                ? $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}"
                                : $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}: {reason}";
                            AppLogger.Warn("[Open-Meteo] " + detail);
                            throw new HttpRequestException(detail, null, resp.StatusCode);
                        }

                        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    ConcurrencyGate.Release();
                }
            }

            throw new OpenMeteoRateLimitException("Překročen limit bezplatného Open-Meteo API (HTTP 429).");
        }

        private static async Task WaitForSlotAsync(CancellationToken ct)
        {
            while (true)
            {
                int cooldownDelayMs = 0;
                lock (TimingLock)
                {
                    DateTime now = DateTime.UtcNow;
                    if (_cooldownUntilUtc > now)
                        cooldownDelayMs = (int)Math.Ceiling((_cooldownUntilUtc - now).TotalMilliseconds);
                }

                if (cooldownDelayMs > 0)
                {
                    await Task.Delay(Math.Min(cooldownDelayMs, 2000), ct).ConfigureAwait(false);
                    continue;
                }

                await ConcurrencyGate.WaitAsync(ct).ConfigureAwait(false);

                int spacingMs = 0;
                lock (TimingLock)
                {
                    DateTime now = DateTime.UtcNow;
                    if (_cooldownUntilUtc > now)
                    {
                        // Another concurrent request hit 429 while we were waiting; release and honour cooldown.
                        ConcurrencyGate.Release();
                        continue;
                    }

                    double elapsed = (now - _lastRequestStartUtc).TotalMilliseconds;
                    if (elapsed < MinSpacingMs)
                        spacingMs = (int)Math.Ceiling(MinSpacingMs - elapsed);
                    _lastRequestStartUtc = now.AddMilliseconds(spacingMs);
                }

                if (spacingMs > 0)
                {
                    try
                    {
                        await Task.Delay(spacingMs, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        ConcurrencyGate.Release();
                        throw;
                    }
                }

                return;
            }
        }

        private static int ComputeRetryWaitMs(HttpResponseMessage resp, int attempt)
        {
            if (resp?.Headers?.RetryAfter?.Delta is TimeSpan delta && delta.TotalMilliseconds > 0)
                return Math.Clamp((int)Math.Ceiling(delta.TotalMilliseconds), 500, 1800);

            if (resp?.Headers?.RetryAfter?.Date is DateTimeOffset retryAt)
            {
                double diffMs = (retryAt.UtcDateTime - DateTime.UtcNow).TotalMilliseconds;
                if (diffMs > 0)
                    return Math.Clamp((int)Math.Ceiling(diffMs), 500, 1800);
            }

            return attempt == 0 ? 750 : 1200;
        }

        private static void RegisterCooldown(int waitMs)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(Math.Clamp(waitMs, 600, 2200));
            lock (TimingLock)
            {
                if (until > _cooldownUntilUtc)
                    _cooldownUntilUtc = until;
            }
        }

        internal static void ResetForTest()
        {
            lock (TimingLock)
            {
                _lastRequestStartUtc = DateTime.MinValue;
                _cooldownUntilUtc = DateTime.MinValue;
            }
        }

        private static string ExtractOpenMeteoReason(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return "";
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("reason", out var reasonProp) &&
                    reasonProp.ValueKind == JsonValueKind.String)
                {
                    return reasonProp.GetString()?.Trim() ?? "";
                }
            }
            catch { }
            string trimmed = body.Trim();
            return trimmed.Length <= 180 ? trimmed : trimmed.Substring(0, 180) + "…";
        }
    }
}
