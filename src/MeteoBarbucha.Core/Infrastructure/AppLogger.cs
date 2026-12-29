using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Physics;

namespace MeteoBarbucha.Core.Infrastructure
{
    public static class AppLogger
    {
        private static readonly object _lock = new object();
        private static readonly List<string> _recentEntries = new List<string>();
        private static readonly List<string> _recentErrors = new List<string>();
        private const int MaxLogBytes = 1024 * 1024; // 1 MB
        private const int MaxRecentEntries = 500;
        private const int MaxRecentErrors = 25;

        public static event Action<string> LogEntryWritten;

        public static string GetLogDirectory()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "MeteoBarbucha", "logs");
        }

        public static string GetLogFilePath()
        {
            return Path.Combine(GetLogDirectory(), "meteobarbucha.log");
        }

        public static void Info(string message)
        {
            WriteEntry("INFO", message, false);
        }

        public static void Warn(string message)
        {
            WriteEntry("WARN", message, true);
        }

        public static void Error(string message)
        {
            WriteEntry("ERROR", message, true);
        }

        public static List<string> GetRecentEntries()
        {
            lock (_lock)
            {
                return new List<string>(_recentEntries);
            }
        }

        public static List<string> GetRecentErrors()
        {
            lock (_lock)
            {
                return new List<string>(_recentErrors);
            }
        }

        /// <summary>
        /// Builds a complete, upload-ready plain-text log dump containing application/environment
        /// metadata followed by the full persisted meteobarbucha.log file (falling back to in-memory entries).
        /// </summary>
        public static string GetFullLogExportText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== METEOBARBUCHA ČR — KOMPLETNÍ PROVOZNÍ LOG ===");
            sb.AppendLine("Čas exportu:    " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Verze aplikace: " + AppVersionInfo.CurrentVersion + " (" + AppVersionInfo.ReleaseDate + ")");
            sb.AppendLine("OS / .NET:      " + Environment.OSVersion + " | CLR " + Environment.Version);
            sb.AppendLine("Soubor logu:    " + GetLogFilePath());
            sb.AppendLine("=================================================");
            sb.AppendLine();

            string diskContent = null;
            lock (_lock)
            {
                try
                {
                    string path = GetLogFilePath();
                    if (File.Exists(path))
                        diskContent = File.ReadAllText(path, Encoding.UTF8);
                }
                catch
                {
                    diskContent = null;
                }

                if (!string.IsNullOrWhiteSpace(diskContent))
                {
                    sb.Append(diskContent);
                    if (!diskContent.EndsWith("\n", StringComparison.Ordinal))
                        sb.AppendLine();
                }
                else if (_recentEntries.Count > 0)
                {
                    foreach (string entry in _recentEntries)
                        sb.AppendLine(entry);
                }
                else
                {
                    sb.AppendLine("(Provozní log zatím neobsahuje žádné záznamy.)");
                }
            }

            return sb.ToString();
        }

        private static void WriteEntry(string level, string message, bool trackInDiag)
        {
            string line = string.Format(
                CultureInfo.InvariantCulture,
                "[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}",
                DateTime.Now, level, message ?? "");

            lock (_lock)
            {
                _recentEntries.Add(line);
                while (_recentEntries.Count > MaxRecentEntries)
                    _recentEntries.RemoveAt(0);

                if (trackInDiag)
                {
                    _recentErrors.Add(line);
                    while (_recentErrors.Count > MaxRecentErrors)
                        _recentErrors.RemoveAt(0);
                }

                try
                {
                    string dir = GetLogDirectory();
                    Directory.CreateDirectory(dir);
                    string path = GetLogFilePath();

                    if (File.Exists(path))
                    {
                        var fi = new FileInfo(path);
                        if (fi.Length > MaxLogBytes)
                        {
                            string oldPath = path + ".old";
                            if (File.Exists(oldPath))
                                File.Delete(oldPath);
                            File.Move(path, oldPath);
                        }
                    }

                    File.AppendAllText(path, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Ignore file I/O errors in logger
                }
            }

            try
            {
                LogEntryWritten?.Invoke(line);
            }
            catch
            {
            }
        }

        public static string BuildDiagnosticReport(ForecastResult lastResult, DataSourcePreference activeSource)
        {
            var sb = new StringBuilder();
            var cz = CultureInfo.GetCultureInfo("cs-CZ");

            sb.AppendLine("=== DIAGNOSTIKA APLIKACE METEOBARBUCHA ČR ===");
            sb.AppendLine("Čas vygenerování: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Verze aplikace:   " + AppVersionInfo.CurrentVersion + " (vydáno " + AppVersionInfo.ReleaseDate + ")");
            sb.AppendLine("OS / .NET:        " + Environment.OSVersion + " | CLR " + Environment.Version);
            sb.AppendLine("Zvolený zdroj:    " + activeSource);

            int cacheFiles;
            long cacheBytes;
            DiskCache.GetCacheStats(out cacheFiles, out cacheBytes);
            sb.AppendLine(string.Format(
                cz,
                "Disková cache:    {0} souborů ({1:0.00} MB) v {2}",
                cacheFiles, cacheBytes / (1024.0 * 1024.0), DiskCache.GetCacheDirectoryPath()));
            sb.AppendLine("Soubor logu:      " + GetLogFilePath());
            sb.AppendLine();

            if (lastResult != null)
            {
                sb.AppendLine("--- Poslední načtená předpověď ---");
                sb.AppendLine("Staženo:          " + lastResult.FetchedAt.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture));
                sb.AppendLine("Parametr:         " + CzechData.GetParameterInfo(lastResult.Parameter).DisplayName);
                sb.AppendLine("Skutečný zdroj:   " + (lastResult.DataSourceLabel ?? "N/A"));
                sb.AppendLine("Offline záloha:   " + (lastResult.IsOfflineFallback ? ("ANO (z " + lastResult.OfflineCachedAt.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ")") : "NE"));
                sb.AppendLine("Počet modelů:     " + lastResult.Models.Count);
                sb.AppendLine("Bodů sítě:        " + (lastResult.GridPoints != null ? lastResult.GridPoints.Count : 0));

                foreach (var m in lastResult.Models)
                {
                    string rt = "";
                    if (lastResult.ModelRunTimes != null && lastResult.ModelRunTimes.ContainsKey(m.Id))
                        rt = lastResult.ModelRunTimes[m.Id];
                    bool stale = EnsembleStats.IsModelRunStale(lastResult, m.Id);
                    string note = "";
                    if (lastResult.ModelNotes != null && lastResult.ModelNotes.ContainsKey(m.Id))
                        note = " [" + lastResult.ModelNotes[m.Id] + "]";
                    sb.AppendLine("  • " + m.DisplayName + ": běh " + (string.IsNullOrEmpty(rt) ? "neznámý" : rt) + (stale ? " [STARŠÍ >12h!]" : "") + note);
                }
                sb.AppendLine();
            }
            else
            {
                sb.AppendLine("--- Předpověď dosud nebyla v této relaci stažena ---");
                sb.AppendLine();
            }

            sb.AppendLine("--- Poslední varování a chyby v relaci ---");
            lock (_lock)
            {
                if (_recentErrors.Count == 0)
                {
                    sb.AppendLine("(Žádné varování ani chyby)");
                }
                else
                {
                    foreach (var err in _recentErrors)
                        sb.AppendLine(err);
                }
            }

            return sb.ToString();
        }
    }
}
