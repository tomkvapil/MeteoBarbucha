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
        public bool IsCooldownSkip { get; }
        public string ProviderReason { get; }

        public OpenMeteoRateLimitException(string message, bool isCooldownSkip = false, string providerReason = null)
            : base(message)
        {
            IsCooldownSkip = isCooldownSkip;
            ProviderReason = providerReason ?? "";
        }

        public OpenMeteoRateLimitException(string message, Exception inner, bool isCooldownSkip = false, string providerReason = null)
            : base(message, inner)
        {
            IsCooldownSkip = isCooldownSkip;
            ProviderReason = providerReason ?? "";
        }
    }

    /// <summary>
    /// Shared process-wide rate limiter and 429 backoff + circuit-breaker coordinator for api.open-meteo.com.
    /// Prevents burst requests across CzechMaps, ShiftOverview, EuropeUpperAir, Thermodiagram,
    /// and ZeroIsotherm from repeatedly hammering Open-Meteo on shared corporate IPs (e.g. ČHMÚ proxy).
    /// </summary>
    public static class OpenMeteoRateLimiter
    {
        private static readonly SemaphoreSlim ConcurrencyGate = new SemaphoreSlim(2, 2);
        private static readonly object TimingLock = new object();
        private static DateTime _lastRequestStartUtc = DateTime.MinValue;
        private static DateTime _cooldownUntilUtc = DateTime.MinValue;
        private static DateTime _freeHostBreakerUntilUtc = DateTime.MinValue;
        private static string _freeHostBreakerReason = "";
        private const int MinSpacingMs = 120;

        public static bool IsFreeHostRateLimited
        {
            get
            {
                lock (TimingLock) return DateTime.UtcNow < _freeHostBreakerUntilUtc;
            }
        }

        public static TimeSpan FreeHostRemainingCooldown
        {
            get
            {
                lock (TimingLock)
                {
                    TimeSpan rem = _freeHostBreakerUntilUtc - DateTime.UtcNow;
                    return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
                }
            }
        }

        public static void ResetBreaker()
        {
            lock (TimingLock)
            {
                _freeHostBreakerUntilUtc = DateTime.MinValue;
                _freeHostBreakerReason = "";
                _cooldownUntilUtc = DateTime.MinValue;
            }
        }

        public static bool IsFreePublicOpenMeteoUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            return Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                   string.Equals(uri.Host, "api.open-meteo.com", StringComparison.OrdinalIgnoreCase);
        }

        public static TimeSpan ComputeBreakerDurationForReason(string reason)
        {
            if (!string.IsNullOrWhiteSpace(reason))
            {
                string lower = reason.ToLowerInvariant();
                if (lower.Contains("daily") || lower.Contains("day"))
                    return TimeSpan.FromMinutes(15);
                if (lower.Contains("hourly") || lower.Contains("hour"))
                    return TimeSpan.FromMinutes(5);
            }
            return TimeSpan.FromSeconds(65);
        }

        /// <summary>
        /// Executes an HTTP GET against Open-Meteo with shared concurrency throttling,
        /// polite request spacing, fast Retry-After / short backoff on HTTP 429,
        /// and automatic free-host circuit-breaker so fallback providers engage in 0 ms.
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

            bool isFreeHost = IsFreePublicOpenMeteoUrl(url);
            if (isFreeHost)
            {
                TimeSpan remaining;
                string cachedReason;
                lock (TimingLock)
                {
                    remaining = _freeHostBreakerUntilUtc - DateTime.UtcNow;
                    cachedReason = _freeHostBreakerReason;
                }
                if (remaining > TimeSpan.Zero)
                {
                    int remSec = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
                    string reasonSuffix = string.IsNullOrWhiteSpace(cachedReason) ? "" : $" ({cachedReason})";
                    throw new OpenMeteoRateLimitException(
                        $"Open-Meteo HTTP 429 v ochranné pauze ještě {remSec} s{reasonSuffix} — rovnou používám záložní zdroje (Bright Sky / MET Norway).",
                        isCooldownSkip: true,
                        providerReason: cachedReason);
                }
            }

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
                            string errBody = "";
                            try { errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
                            string reason = ExtractOpenMeteoReason(errBody);
                            TimeSpan breakerDur = ComputeBreakerDurationForReason(reason);
                            bool isLongQuotaLimit = breakerDur >= TimeSpan.FromMinutes(5);

                            int waitMs = ComputeRetryWaitMs(resp, attempt);
                            RegisterCooldown(waitMs);

                            if (!isLongQuotaLimit && attempt + 1 < attempts)
                            {
                                double waitSec = Math.Round(waitMs / 1000.0, 1);
                                string rNote = string.IsNullOrWhiteSpace(reason) ? "" : $" [{reason}]";
                                string msg = $"Open-Meteo HTTP 429{rNote} — čekám {waitSec:0.0} s a opakuji ({attempt + 2}/{attempts})...";
                                log?.Invoke(msg);
                                AppLogger.Warn("[Open-Meteo] " + msg);
                                await Task.Delay(waitMs, ct).ConfigureAwait(false);
                                continue;
                            }

                            if (isFreeHost)
                                TripFreeHostBreaker(breakerDur, reason);

                            string detailSuffix = string.IsNullOrWhiteSpace(reason) ? "" : $" [{reason}]";
                            throw new OpenMeteoRateLimitException(
                                $"Překročen limit bezplatného Open-Meteo API (HTTP 429 Too Many Requests{detailSuffix}). " +
                                $"Aktivuji pauzu {(int)Math.Round(breakerDur.TotalSeconds)} s a přepínám na záložní otevřené zdroje (Bright Sky / MET Norway / GeoSphere).",
                                isCooldownSkip: false,
                                providerReason: reason);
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

        private static void TripFreeHostBreaker(TimeSpan duration, string reason)
        {
            bool shouldWarn = false;
            lock (TimingLock)
            {
                DateTime now = DateTime.UtcNow;
                if (now >= _freeHostBreakerUntilUtc)
                    shouldWarn = true;
                DateTime until = now.Add(duration);
                if (until > _freeHostBreakerUntilUtc)
                    _freeHostBreakerUntilUtc = until;
                if (!string.IsNullOrWhiteSpace(reason))
                    _freeHostBreakerReason = reason;
            }
            if (shouldWarn)
            {
                string rNote = string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason})";
                string durLabel = duration.TotalMinutes >= 2
                    ? $"{(int)Math.Round(duration.TotalMinutes)} min"
                    : $"{(int)Math.Round(duration.TotalSeconds)} s";
                AppLogger.Warn($"[Open-Meteo] Limit HTTP 429{rNote} — aktivuji {durLabel} ochranu proti opakovanému čekání, data dodají Bright Sky + MET Norway.");
            }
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
                _freeHostBreakerUntilUtc = DateTime.MinValue;
                _freeHostBreakerReason = "";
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
