#!/usr/bin/env bash
set -euo pipefail

# Linux ověřovací skript pro MeteoBarbucha ČR (Mono / mcs -langversion:5)
# Ověřuje:
#   1) Čistou kompilaci s 0 chybami a 0 varováními (C# 5)
#   2) Statickou kontrolu AV hygieny (žádné .bat dropper řetězce ani TLS 1.0/1.1)
#   3) Konzistenci verzí (AssemblyVersion, UpdateService, version.json)
#   4) Bezpečnostní validaci UpdateService + živé GitHub Releases API (TLS 1.2)
#   5) GRIB1 dekodér (otočená mřížka) + úklid osiřelých IMGW souborů + živý výpis IMGW-PIB
#   6) Živá data ČHMÚ OpenData a Open-Meteo nad reálnými souřadnicemi ČR
#      (Praha, Brno, Ostrava, Karlovy Vary) + vykreslení mapy přes MapRenderer (GDI+)
#
# Volitelný přepínač:
#   --full-imgw   stáhne a rozdekóduje i skutečný živý ~154 MB IMGW COSMO GRIB1 krok

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

FULL_IMGW=0
for arg in "$@"; do
    case "$arg" in
        --full-imgw) FULL_IMGW=1 ;;
        -h|--help)
            echo "Použití: $0 [--full-imgw]"
            exit 0
            ;;
        *)
            echo "Neznámý argument: $arg" >&2
            exit 2
            ;;
    esac
done

for tool in mono mcs python3; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "Chyba: chybí nástroj '$tool'." >&2
        exit 1
    fi
done

TMP_DIR="$(mktemp -d /tmp/meteobarbucha_verify.XXXXXX)"
cleanup() {
    rm -rf "$TMP_DIR"
}
trap cleanup EXIT

TEST_EXE="$TMP_DIR/MeteoBarbucha.verify.exe"
BUILD_LOG="$TMP_DIR/build.log"

echo "=== 1. Čistá kompilace (mcs -langversion:5) ==="
if ! ./build.sh "$TEST_EXE" >"$BUILD_LOG" 2>&1; then
    cat "$BUILD_LOG" >&2
    exit 1
fi
cat "$BUILD_LOG"
if grep -qE "warning CS[0-9]+" "$BUILD_LOG"; then
    echo "CHYBA: Kompilace obsahovala varování (pravidlo vyžaduje 0 varování)!" >&2
    exit 1
fi
echo "[OK] Kompilace prošla s 0 chybami a 0 varováními."

echo "=== 2. Statická kontrola AV hygieny, TLS 1.2 a formátu desetinných čísel ==="
if grep -rnE 'CreateNoWindow|ping 127|del "%~f0"|SecurityProtocolType\.Tls11|SecurityProtocolType\.Tls([^1]|$)' ./*.cs; then
    echo "CHYBA: Nalezen nepovolený řetězec nebo zastaralý TLS protokol!" >&2
    exit 1
fi
if grep -rnE '"0\.1"|:0\.1\}' ./*.cs; then
    echo "CHYBA: Nalezen chybný C# formát '0.1' (místo '0.0')!" >&2
    exit 1
fi
echo "[OK] Žádné dropper vzory, TLS 1.0/1.1 ani chybný formát '0.1'."

echo "=== 3. Kontrola version.json ==="
VJSON_VER="$(python3 -c "import json; d=json.load(open('version.json', encoding='utf-8')); print(d['version'])")"
echo "version.json = $VJSON_VER"

echo "=== 4. Spouštím živé testy nad zkompilovanou binárkou ==="
cat <<'EOF' > "$TMP_DIR/VerifyRunner.cs"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using MeteoSrazky;

internal static class VerifyRunner
{
    private static int Main(string[] args)
    {
        string expectedJsonVer = args.Length > 0 ? args[0] : "";
        bool fullImgw = args.Length > 1 && args[1] == "1";

        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

        // 1) Version consistency
        string curVer = UpdateService.CurrentVersion;
        Version asmVer = typeof(UpdateService).Assembly.GetName().Version;
        Console.WriteLine("[INFO] CurrentVersion=" + curVer + ", AssemblyVersion=" + asmVer + ", version.json=" + expectedJsonVer);
        if (!string.Equals(curVer, expectedJsonVer, StringComparison.Ordinal))
            throw new Exception("Nesoulad verze mezi UpdateService (" + curVer + ") a version.json (" + expectedJsonVer + ")!");
        if (!asmVer.ToString().StartsWith(curVer + ".", StringComparison.Ordinal))
            throw new Exception("Nesoulad AssemblyVersion (" + asmVer + ") vůči " + curVer + "!");
        Console.WriteLine("[OK] Verze jsou sjednocené.");

        // 2) UpdateService security + live GitHub API
        if (UpdateService.IsAllowedHttpsUrl("http://github.com/tomkvapil/MeteoBarbucha/releases/download/v1.4.6/MeteoBarbucha.exe", null))
            throw new Exception("HTTP URL musí být odmítnuta!");
        if (UpdateService.IsAllowedHttpsUrl("https://evil.example.com/MeteoBarbucha.exe", null))
            throw new Exception("Nedůvěryhodná doména musí být odmítnuta!");
        if (!UpdateService.IsAllowedHttpsUrl("https://github.com/tomkvapil/MeteoBarbucha/releases/download/v1.4.6/MeteoBarbucha.exe", null))
            throw new Exception("GitHub HTTPS URL musí být povolena!");

        string sampleHash = UpdateService.ComputeSha256Hex(Encoding.ASCII.GetBytes("meteo-check"));
        string parsedHash = UpdateService.ParseSha256FromSums(sampleHash + "  MeteoBarbucha.exe\n", "MeteoBarbucha.exe");
        if (!string.Equals(sampleHash, parsedHash, StringComparison.OrdinalIgnoreCase))
            throw new Exception("Chyba parsování SHA256SUMS.txt!");

        var upd = UpdateService.CheckForUpdateAsync(UpdateService.DefaultManifestUrl).GetAwaiter().GetResult();
        if (upd == null || string.IsNullOrEmpty(upd.Version) || string.IsNullOrEmpty(upd.DownloadUrl))
            throw new Exception("GitHub Releases API nevrátilo platná data!");
        Console.WriteLine("[OK] UpdateService + živé GitHub Releases API: latest=" + upd.Version + ", isNewer=" + upd.IsNewer);

        // 3) GRIB1 decoder + IMGW orphan cleanup
        TestGrib1DecoderAndCleanup();

        // 4) Real Czech coordinates for live tests
        var cities = new[]
        {
            Tuple.Create("Praha", 50.0755, 14.4378),
            Tuple.Create("Brno", 49.1951, 16.6068),
            Tuple.Create("Ostrava", 49.8209, 18.2625),
            Tuple.Create("Karlovy Vary", 50.2327, 12.8712)
        };

        // 5) Live CHMI OpenData (10-min observations, forceRefresh=true to test live transport)
        string chmiLog = "";
        var chmi = ChmiOpenDataService.FetchObservationsAsync(
            WeatherParameter.Temperature2mMax,
            delegate(string s) { chmiLog = s; },
            CancellationToken.None,
            true).GetAwaiter().GetResult();
        if (chmi == null || chmi.Count < 25)
            throw new Exception("ČHMÚ OpenData vrátilo příliš málo stanic: " + (chmi == null ? 0 : chmi.Count) + " (" + ChmiOpenDataService.LastErrorSummary + ")");
        Console.WriteLine("[OK] " + chmiLog);
        foreach (var c in cities)
        {
            var nearest = chmi.OrderBy(s => Math.Pow(s.Latitude - c.Item2, 2) + Math.Pow(s.Longitude - c.Item3, 2)).First();
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "     • {0,-13} -> {1} ({2}): {3:0.0} °C ({4:HH:mm})",
                c.Item1, nearest.Name, nearest.RegionCode, nearest.CurrentValue, nearest.ObservedAtLocal));
        }

        // 6) Live Open-Meteo (real forecast series for Praha, Brno, Ostrava, Karlovy Vary) + live Bias/MAE verification vs CHMI + calculators sanity
        string omJson = null;
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "MeteoBarbuchaCZ/" + curVer);
            string lats = string.Join(",", cities.Select(c => c.Item2.ToString("0.####", CultureInfo.InvariantCulture)).ToArray());
            string lons = string.Join(",", cities.Select(c => c.Item3.ToString("0.####", CultureInfo.InvariantCulture)).ToArray());
            string q = "latitude=" + lats + "&longitude=" + lons + "&hourly=temperature_2m&models=chmi_aladin_cz_1km,icon_d2,ecmwf_ifs025&past_hours=6&forecast_hours=6&timezone=Europe%2FPrague";
            string url = WeatherService.BuildOpenMeteoForecastUrl(q, null);
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try { omJson = wc.DownloadString(url); break; }
                catch { if (attempt == 2) throw; Thread.Sleep(1000); }
            }
            if (string.IsNullOrEmpty(omJson) || omJson.IndexOf("temperature_2m", StringComparison.Ordinal) < 0)
                throw new Exception("Open-Meteo nevrátilo temperature_2m pro města ČR!");
        }
        VerifyLiveBiasMae(omJson, cities, chmi);
        double noonDaylight = SunshineCalculator.GetFollowingHourDaylightFraction(DateTime.Today.AddHours(12), 50.0755, 14.4378);
        if (noonDaylight < 0.9)
            throw new Exception("Neočekávaný podíl denního světla v poledne (Praha): " + noonDaylight);
        double utci = UtciCalculator.Compute(2.0, 80.0, 15.0, 150.0);
        if (double.IsNaN(utci) || utci < -60.0 || utci > 60.0)
            throw new Exception("Neočekávaná hodnota UTCI: " + utci);
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Živý Open-Meteo (ALADIN/ICON-D2/ECMWF) pro 4 města ČR + výpočty (polední svit Praha={0:0.00}, UTCI={1:0.0} °C).",
            noonDaylight, utci));

        // 7) Live IMGW-PIB COSMO endpoint check (+ optional full GRIB1 decode)
        using (var wc = new WebClient())
        {
            wc.Headers.Add("User-Agent", "MeteoBarbuchaCZ/" + curVer);
            string imgwIndex = wc.DownloadString("https://danepubliczne.imgw.pl/datastore/getfiledown/Arch/Telemetria/Meteo/");
            if (string.IsNullOrEmpty(imgwIndex))
                throw new Exception("IMGW-PIB server neodpověděl.");
        }
        Console.WriteLine("[OK] Živý server IMGW-PIB dosažitelný přes TLS 1.2.");

        if (fullImgw)
        {
            Console.WriteLine("[INFO] Spouštím plný živý test IMGW COSMO GRIB1 (--full-imgw)...");
            var paramInfo = CzechData.GetParameterInfo(WeatherParameter.Temperature2mMax);
            var reqRes = new ForecastResult
            {
                Parameter = WeatherParameter.Temperature2mMax,
                Unit = "°C",
                FetchedAt = DateTime.Now
            };
            var imgwModel = CzechData.AvailableModels.First(m => m.Id == ImgwCosmoService.ModelId);
            reqRes.Models.Add(imgwModel);

            ImgwCosmoService.PopulateImgwCosmoAsync(
                imgwModel, reqRes, DateTime.Now, DateTime.Now.AddHours(6), paramInfo,
                true, false,
                delegate(string logLine) { Console.WriteLine("     [IMGW] " + logLine); },
                null,
                CancellationToken.None).GetAwaiter().GetResult();

            if (!reqRes.ModelRunTimes.ContainsKey(imgwModel.Id))
                throw new Exception("IMGW COSMO nevrátilo čas běhu modelu!");
            Console.WriteLine("[OK] Plný živý IMGW COSMO GRIB1 test prošel (běh: " + reqRes.ModelRunTimes[imgwModel.Id] + ").");
        }

        // 8) MapRenderer GDI+ smoke test
        var mapRes = new ForecastResult
        {
            Parameter = WeatherParameter.Temperature2mMax,
            Unit = "°C",
            FetchedAt = DateTime.Now,
            ChmiStations = chmi
        };
        var vals = new Dictionary<string, double?>();
        foreach (var r in CzechData.Regions)
            vals[r.Code] = 2.5;
        using (Bitmap bmp = MapRenderer.RenderMapBitmap("Ověření ČR", mapRes, vals))
        {
            if (bmp == null || bmp.Width != 1200 || bmp.Height != 760)
                throw new Exception("MapRenderer nevrátil platnou 1200x760 bitmapu!");
        }
        Console.WriteLine("[OK] MapRenderer (GDI+ / libgdiplus) vykreslil a uvolnil mapu 1200x760 bez chyby.");

        // 9) Exact period slicing, rolling window & model run labels
        VerifyRollingWindowAndRunLabels();

        // 10) ZeroIsotherm physics (Tw, T=0°C, Tw=0°C, CCL) on live Open-Meteo upper-air profile (Praha)
        VerifyLiveZeroIsothermProfile();

        // 11) Live Upper-Air Analysis (850 / 700 / 500 hPa: Z + T/RH + wind) + MapRenderer with isohypses & barbs
        VerifyLiveUpperAirAndOverview();

        return 0;
    }

    private static void TestGrib1DecoderAndCleanup()
    {
        var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.ASCII, true))
        {
            bw.Write(new byte[] { 0x47, 0x52, 0x49, 0x42, 0x00, 0x00, 0x7E, 0x01 });
            byte[] pds = new byte[28];
            pds[2] = 28; pds[3] = 2; pds[7] = 0x80; pds[8] = 11; pds[9] = 105; pds[11] = 2;
            pds[12] = 26; pds[13] = 12; pds[14] = 11; pds[15] = 12; pds[24] = 21;
            bw.Write(pds);
            byte[] gds = new byte[42];
            gds[2] = 42; gds[4] = 255; gds[5] = 10;
            gds[6] = 0x01; gds[7] = 0x9F; gds[8] = 0x01; gds[9] = 0xCC;
            gds[10] = 0x80; gds[11] = 0x4A; gds[12] = 0x38;
            gds[13] = 0x80; gds[14] = 0x27; gds[15] = 0x10;
            gds[23] = 0x00; gds[24] = 0x3E; gds[25] = 0x00; gds[26] = 0x3E;
            gds[32] = 0x80; gds[33] = 0x7E; gds[34] = 0xF4;
            gds[35] = 0x00; gds[36] = 0x27; gds[37] = 0x10;
            bw.Write(gds);
            byte[] bds = new byte[12];
            bds[2] = 12; bds[3] = 0x08; bds[6] = 0x43; bds[7] = 0x11; bds[8] = 0x30;
            bw.Write(bds);
            bw.Write(new byte[] { 0x37, 0x37, 0x37, 0x37 });
        }
        byte[] buf = ms.ToArray();
        buf[4] = (byte)((buf.Length >> 16) & 0xFF);
        buf[5] = (byte)((buf.Length >> 8) & 0xFF);
        buf[6] = (byte)(buf.Length & 0xFF);

        var keys = new List<Grib1RecordKey> { new Grib1RecordKey(11, 105, 2) };
        Grib1GridDef gridOut;
        DateTime refOut;
        var decoded = Grib1Decoder.DecodeMatchingRecords(new MemoryStream(buf), keys, out gridOut, out refOut);
        if (!decoded.ContainsKey(0))
            throw new Exception("Grib1Decoder nedekódoval záznam!");
        double? val = Grib1Decoder.SampleBilinear(decoded[0], gridOut, 50.0755, 14.4378);
        if (!val.HasValue || Math.Abs(val.Value - 275.0) > 0.1)
            throw new Exception("Neočekávaná hodnota GRIB1 pro Prahu: " + val);

        string imgwTmp = Path.Combine(Path.GetTempPath(), "MeteoBarbucha_imgw");
        Directory.CreateDirectory(imgwTmp);
        string oldPath = Path.Combine(imgwTmp, "verify_old_orphan.grb1");
        string freshPath = Path.Combine(imgwTmp, "verify_fresh_keep.grb1");
        File.WriteAllText(oldPath, "old");
        File.WriteAllText(freshPath, "fresh");
        File.SetLastWriteTimeUtc(oldPath, DateTime.UtcNow.AddHours(-3));
        int cleaned = ImgwCosmoService.CleanupOrphanTempFiles(TimeSpan.FromHours(2));
        bool ok = !File.Exists(oldPath) && File.Exists(freshPath) && cleaned >= 1;
        try { File.Delete(freshPath); } catch { }
        if (!ok)
            throw new Exception("ImgwCosmoService.CleanupOrphanTempFiles selhal!");

        Console.WriteLine("[OK] Grib1Decoder (Praha=" + val.Value.ToString("0.0", CultureInfo.InvariantCulture) + " K) + úklid osiřelých .grb1 souborů.");
    }

    private static void VerifyLiveBiasMae(
        string omJson,
        Tuple<string, double, double>[] cities,
        List<ChmiStationObservation> chmi)
    {
        var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
        var arr = ser.DeserializeObject(omJson) as object[];
        if (arr == null || arr.Length != cities.Length)
            throw new Exception("Open-Meteo batch nevrátil 4 města pro verifikaci!");

        string[] modelIds = { "chmi_aladin_cz_1km", "icon_d2", "ecmwf_ifs025" };
        string[] modelNames = { "ALADIN CZ", "ICON-D2", "ECMWF IFS" };
        string[] regCodes = { "PH", "JM", "MS", "KV" };

        var res = new ForecastResult
        {
            Parameter = WeatherParameter.Temperature2mMax,
            Unit = "°C",
            FetchedAt = DateTime.Now,
            ShowChmiStations = true,
            ChmiStations = chmi
        };
        for (int i = 0; i < modelIds.Length; i++)
            res.Models.Add(new WeatherModelInfo { Id = modelIds[i], DisplayName = modelNames[i] });

        for (int ci = 0; ci < arr.Length; ci++)
        {
            var obj = arr[ci] as Dictionary<string, object>;
            var hourly = obj["hourly"] as Dictionary<string, object>;
            var times = hourly["time"] as object[];
            if (ci == 0)
            {
                for (int t = 0; t < times.Length; t++)
                    res.TimeSteps.Add(Convert.ToString(times[t], CultureInfo.InvariantCulture));
            }
            var gp = new GeoGridPoint
            {
                Latitude = cities[ci].Item2,
                Longitude = cities[ci].Item3,
                RegionCode = regCodes[ci]
            };
            for (int mi = 0; mi < modelIds.Length; mi++)
            {
                string key = "temperature_2m_" + modelIds[mi];
                if (!hourly.ContainsKey(key)) continue;
                var valsObj = hourly[key] as object[];
                var series = new double?[valsObj.Length];
                for (int t = 0; t < valsObj.Length; t++)
                    if (valsObj[t] != null)
                        series[t] = Convert.ToDouble(valsObj[t], CultureInfo.InvariantCulture);
                gp.ModelSeries[modelIds[mi]] = series;
                gp.ModelValues[modelIds[mi]] = series[series.Length - 1];
            }
            res.GridPoints.Add(gp);
        }

        var verif = EnsembleStats.ComputeChmiVerification(res);
        if (verif == null || verif.ByModel.Count == 0 || verif.MatchedStations < 4)
            throw new Exception("Live Bias/MAE verifikace nevrátila očekávané výsledky!");

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Živá verifikace modelů vs. ČHMÚ ({0} stanic, {1} h): nejpřesnější ★ {2}",
            verif.MatchedStations, verif.MatchedHours, verif.BestModelName));
        foreach (var m in res.Models)
        {
            ModelVerificationStats st;
            if (verif.ByModel.TryGetValue(m.Id, out st))
            {
                if (st.Mae < 0 || st.Rmse + 0.02 < st.Mae)
                    throw new Exception("Nekonzistentní MAE/RMSE pro " + m.DisplayName);
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "     • {0,-10} Bias={1:+0.00;-0.00;0.00} °C | MAE={2:0.00} °C | RMSE={3:0.00} °C (n={4}){5}",
                    m.DisplayName, st.Bias, st.Mae, st.Rmse, st.SampleCount, st.IsBestMae ? " ★" : ""));
            }
        }

        // Verify far-future forecast window does NOT produce spurious verification
        var futureRes = new ForecastResult
        {
            Parameter = WeatherParameter.Temperature2mMax,
            Unit = "°C",
            ShowChmiStations = true,
            ChmiStations = chmi,
            Models = res.Models,
            GridPoints = res.GridPoints
        };
        DateTime futStart = DateTime.Now.AddDays(2);
        for (int h = 0; h < res.TimeSteps.Count; h++)
            futureRes.TimeSteps.Add(futStart.AddHours(h).ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture));
        if (EnsembleStats.ComputeChmiVerification(futureRes) != null)
            throw new Exception("Budoucí předpověď (+48h) nesmí být verifikována proti dnešním měřením!");
    }

    private static void VerifyRollingWindowAndRunLabels()
    {
        DateTime baseDay = new DateTime(2026, 12, 13, 0, 0, 0);
        var master = new ForecastResult
        {
            Parameter = WeatherParameter.Temperature2mMax,
            Unit = "°C",
            Models = new List<WeatherModelInfo>
            {
                new WeatherModelInfo { Id = "chmi_aladin_cz_1km", DisplayName = "ALADIN CZ" }
            }
        };
        DateTime utcRun = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day, 6, 0, 0, DateTimeKind.Utc);
        master.ModelRunUtcTimes["chmi_aladin_cz_1km"] = utcRun;
        master.ModelRunTimes["chmi_aladin_cz_1km"] = "13.12.2026 07:00 (06Z)";

        string lblFull = EnsembleStats.FormatModelNameWithRun(master, "chmi_aladin_cz_1km", "ALADIN CZ", true);
        if (!lblFull.Contains("06Z"))
            throw new Exception("FormatModelNameWithRun neobsahuje běh modelu: " + lblFull);

        var ser = new double?[48];
        for (int h = 0; h < 48; h++)
        {
            master.TimeSteps.Add(baseDay.AddHours(h).ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture));
            ser[h] = (h == 14) ? 20.0 : 10.0;
        }
        var gp = new GeoGridPoint { Latitude = 50.08, Longitude = 14.44, RegionCode = "PH" };
        gp.ModelSeries["chmi_aladin_cz_1km"] = ser;
        gp.ModelValues["chmi_aladin_cz_1km"] = 20.0;
        master.GridPoints.Add(gp);
        foreach (var r in CzechData.Regions)
        {
            master.RegionModelSums[r.Code] = new Dictionary<string, double?> { { "chmi_aladin_cz_1km", 20.0 } };
            master.RegionModelSeries[r.Code] = new Dictionary<string, double?[]> { { "chmi_aladin_cz_1km", ser } };
        }
        EnsembleStats.SnapshotBaseValues(master);

        // Exact [06:00, 22:00) slice = 16 steps (06:00 .. 21:00), no off-by-one 22:00
        var daySlice = WeatherService.SliceResultForTimeWindow(master, baseDay.AddHours(6), baseDay.AddHours(22));
        if (daySlice == null || daySlice.TimeSteps.Count != 16 || daySlice.TimeSteps[0] != "2026-12-13T06:00" || daySlice.TimeSteps[15] != "2026-12-13T21:00")
            throw new Exception("SliceResultForTimeWindow (06–22h) měl mít přesně 16 hodin, má: " + (daySlice != null ? daySlice.TimeSteps.Count : -1));
        if (!daySlice.PeriodDescription.Contains("(16 h)"))
            throw new Exception("PeriodDescription nesedí: " + daySlice.PeriodDescription);

        // Exact 3h adjacent Silnice slices must have 3 steps each and zero overlap
        var s1 = WeatherService.SliceResultForTimeWindow(master, baseDay.AddHours(10), baseDay.AddHours(13));
        var s2 = WeatherService.SliceResultForTimeWindow(master, baseDay.AddHours(13), baseDay.AddHours(16));
        if (s1.TimeSteps.Count != 3 || s2.TimeSteps.Count != 3 || s1.TimeSteps[2] == s2.TimeSteps[0])
            throw new Exception("Sousední 3h úseky se překrývají nebo nemají 3 kroky!");

        // Rolling 6h mean on Tmax (spike 20°C at 14h surrounded by 10°C -> 6h mean = (20+5*10)/6 = 11.67°C, NOT 20°C!)
        EnsembleStats.ApplyRollingWindow(daySlice, 6);
        double? rolled = daySlice.GridPoints[0].ModelValues["chmi_aladin_cz_1km"];
        if (!rolled.HasValue || Math.Abs(rolled.Value - 11.67) > 0.05)
            throw new Exception("6h klouzavý průměr teploty měl být ~11.67 °C, je: " + rolled);

        // Restoring full period (windowHours = 0) restores 20.0°C
        EnsembleStats.ApplyRollingWindow(daySlice, 0);
        double? restored = daySlice.GridPoints[0].ModelValues["chmi_aladin_cz_1km"];
        if (!restored.HasValue || Math.Abs(restored.Value - 20.0) > 0.01)
            throw new Exception("Obnovení celého období po klouzavém okně selhalo: " + restored);

        // Sparse 3h precipitation series (e.g. IMGW COSMO) must not return null in 6h rolling sum
        var sparseTimes = new DateTime[12];
        var sparsePrecip = new double?[12];
        for (int h = 0; h < 12; h++)
        {
            sparseTimes[h] = baseDay.AddHours(h);
            sparsePrecip[h] = (h % 3 == 0) ? (double?)4.0 : null;
        }
        double? sparse6h = EnsembleStats.ComputeMaxSlidingWindow(sparsePrecip, sparseTimes, 6, TimeAggregation.Sum, false);
        if (!sparse6h.HasValue || Math.Abs(sparse6h.Value - 8.0) > 0.01)
            throw new Exception("6h klouzavý úhrn na řídké 3h řadě měl být 8.0 mm, je: " + sparse6h);

        Console.WriteLine("[OK] Časové úseky (06–22h = 16h, bez překryvu), klouzavé okno (6h průměr=" + rolled.Value.ToString("0.00", CultureInfo.InvariantCulture) + " °C, řídký 3h úhrn=8.0 mm) i štítek běhu (" + lblFull + ").");
    }

    private static void VerifyLiveZeroIsothermProfile()
    {
        // Sanity check exact isobaric wet-bulb physics: at T=+2°C, RH=60%, p=950 hPa -> Tw must be < 0°C and Td < Tw < T
        double twTest = ZeroIsothermPhysics.ComputeIsobaricWetBulbC(2.0, 60.0, 950.0);
        if (twTest >= 0.0 || twTest < -4.0)
            throw new Exception("Izobarická vlhká teplota mimo fyzikální rozsah (T=+2°C, RH=60%, 950 hPa): " + twTest);
        double twSat = ZeroIsothermPhysics.ComputeIsobaricWetBulbC(5.0, 100.0, 850.0);
        if (Math.Abs(twSat - 5.0) > 0.05)
            throw new Exception("Při RH=100% musí Tw == T, je: " + twSat);

        // Live upper-air fetch for Praha (ECMWF IFS, 1000-500 hPa)
        var vars = new List<string> { "surface_pressure", "dew_point_2m" };
        foreach (int p in ZeroIsothermPhysics.Levels)
        {
            vars.Add("temperature_" + p + "hPa");
            vars.Add("relative_humidity_" + p + "hPa");
            vars.Add("geopotential_height_" + p + "hPa");
        }
        string url = "https://api.open-meteo.com/v1/forecast?latitude=50.08&longitude=14.44&hourly="
            + string.Join(",", vars) + "&models=ecmwf_ifs025&forecast_days=5&timezone=Europe%2FPrague";

        string json;
        using (var wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = "MeteoBarbuchaCZ/" + UpdateService.CurrentVersion;
            json = wc.DownloadString(url);
        }

        var ser = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        var root = ser.DeserializeObject(json) as Dictionary<string, object>;
        var hourly = root["hourly"] as Dictionary<string, object>;
        var times = hourly["time"] as object[];
        if (times == null || times.Length < 48)
            throw new Exception("Živý profil nulové izotermy vrátil málo kroků!");

        int ti = 12;
        var tMap = new Dictionary<int, double?>();
        var twMap = new Dictionary<int, double?>();
        var gphMap = new Dictionary<int, double?>();
        foreach (int p in ZeroIsothermPhysics.Levels)
        {
            var ta = (hourly.ContainsKey("temperature_" + p + "hPa_ecmwf_ifs025") ? hourly["temperature_" + p + "hPa_ecmwf_ifs025"] : hourly["temperature_" + p + "hPa"]) as object[];
            var ra = (hourly.ContainsKey("relative_humidity_" + p + "hPa_ecmwf_ifs025") ? hourly["relative_humidity_" + p + "hPa_ecmwf_ifs025"] : hourly["relative_humidity_" + p + "hPa"]) as object[];
            var ga = (hourly.ContainsKey("geopotential_height_" + p + "hPa_ecmwf_ifs025") ? hourly["geopotential_height_" + p + "hPa_ecmwf_ifs025"] : hourly["geopotential_height_" + p + "hPa"]) as object[];
            if (ta != null && ta[ti] != null) tMap[p] = Convert.ToDouble(ta[ti], CultureInfo.InvariantCulture);
            if (ga != null && ga[ti] != null) gphMap[p] = Convert.ToDouble(ga[ti], CultureInfo.InvariantCulture);
            if (tMap.ContainsKey(p) && tMap[p].HasValue && ra != null && ra[ti] != null)
            {
                double rh = Convert.ToDouble(ra[ti], CultureInfo.InvariantCulture);
                double tw = ZeroIsothermPhysics.ComputeIsobaricWetBulbC(tMap[p].Value, rh, p);
                if (tw > tMap[p].Value + 0.05)
                    throw new Exception("Fyzikální chyba: Tw > T na hladině " + p + " hPa!");
                twMap[p] = tw;
            }
        }

        if (!gphMap.ContainsKey(850) || !gphMap.ContainsKey(500) || gphMap[850].Value < 1100 || gphMap[500].Value < 4800)
            throw new Exception("Geopotenciální výšky 850/500 hPa mimo reálný rozsah!");

        bool warmNose, twWarm;
        double? z0 = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(p => tMap.ContainsKey(p) ? tMap[p] : null, out warmNose);
        double? tw0 = ZeroIsothermPhysics.FindPrimaryZeroCrossingHpa(p => twMap.ContainsKey(p) ? twMap[p] : null, out twWarm);

        var spArr = (hourly.ContainsKey("surface_pressure_ecmwf_ifs025") ? hourly["surface_pressure_ecmwf_ifs025"] : hourly["surface_pressure"]) as object[];
        var tdArr = (hourly.ContainsKey("dew_point_2m_ecmwf_ifs025") ? hourly["dew_point_2m_ecmwf_ifs025"] : hourly["dew_point_2m"]) as object[];
        double pSurf = (spArr != null && spArr[ti] != null) ? Convert.ToDouble(spArr[ti], CultureInfo.InvariantCulture) : 985.0;
        double tdSurf = (tdArr != null && tdArr[ti] != null) ? Convert.ToDouble(tdArr[ti], CultureInfo.InvariantCulture) : 0.0;
        double? tc;
        double? cclP = ZeroIsothermPhysics.ComputeCclHpa(pSurf, tdSurf, pTarget =>
        {
            int[] lvls = ZeroIsothermPhysics.Levels;
            for (int i = 0; i < lvls.Length - 1; i++)
            {
                if (pTarget <= lvls[i] && pTarget >= lvls[i + 1] && tMap.ContainsKey(lvls[i]) && tMap.ContainsKey(lvls[i + 1]))
                {
                    double frac = (Math.Log(lvls[i]) - Math.Log(pTarget)) / (Math.Log(lvls[i]) - Math.Log(lvls[i + 1]));
                    return tMap[lvls[i]].Value + frac * (tMap[lvls[i + 1]].Value - tMap[lvls[i]].Value);
                }
            }
            return null;
        }, out tc);

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Živý profil nulové izotermy Praha (ECMWF, {0} kroků): Z850={1:0} m, Z500={2:0} m, T0={3}, Tw0={4}, CCL={5}.",
            times.Length,
            gphMap[850].Value,
            gphMap[500].Value,
            z0.HasValue ? (z0.Value.ToString("0", CultureInfo.InvariantCulture) + " hPa") : "pod 1000 hPa",
            tw0.HasValue ? (tw0.Value.ToString("0", CultureInfo.InvariantCulture) + " hPa") : "pod 1000 hPa",
            cclP.HasValue ? (cclP.Value.ToString("0", CultureInfo.InvariantCulture) + " hPa") : "nad 500 hPa"));
    }

    private static void VerifyLiveUpperAirAndOverview()
    {
        var models = new List<WeatherModelInfo>
        {
            new WeatherModelInfo { Id = "ecmwf_ifs025", DisplayName = "ECMWF IFS 0.25°", Provider = "ECMWF" }
        };
        DateTime start = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, 0, 0);
        DateTime end = start.AddHours(24);

        // Verify IMGW COSMO is excluded from Hi-Res and Okolní presets and stays strictly in Alternativní zdroje
        if (CzechData.IsHighResModel(ImgwCosmoService.ModelId) || CzechData.IsNeighborCountryModel(ImgwCosmoService.ModelId))
            throw new Exception("IMGW COSMO nesmí být v předvolbě Hi-Res ani Okolní!");
        if (CzechData.IsOpenMeteoModel(ImgwCosmoService.ModelId))
            throw new Exception("IMGW COSMO musí zůstat v předvolbě Alternativní zdroje!");
        Console.WriteLine("[OK] Předvolby modelů: IMGW COSMO vyřazen z Hi-Res i Okolní, ponechán pouze v Alternativních zdrojích.");

        // Test unified pan-European Upper-Air Analysis (multi-model ECMWF + GFS, conformal Mercator, bicubic contours)
        var eu = EuropeUpperAirService.FetchAsync("ecmwf_ifs025", 3, null, delegate(string s) { }, CancellationToken.None).GetAwaiter().GetResult();
        var euGfs = EuropeUpperAirService.FetchAsync("gfs_global", 3, null, delegate(string s) { }, CancellationToken.None).GetAwaiter().GetResult();
        if (eu == null || eu.Times == null || eu.Times.Count < 48 || euGfs == null || euGfs.Times == null || euGfs.Times.Count < 48)
            throw new Exception("Výšková analýza Evropy nevrátila dostatek časových kroků!");

        int ti = Math.Min(12, eu.Times.Count - 1);
        int tiGfs = euGfs.GetTimeIndexForIso(eu.Times[ti]);
        if (tiGfs < 0)
            throw new Exception("Časové zarovnání srovnávaných evropských modelů (ECMWF vs. GFS) selhalo!");

        double? prahaT850 = eu.SampleBicubic(eu.T850, 50.08, 14.44, ti);
        double? prahaZ850 = eu.SampleBicubic(eu.Z850, 50.08, 14.44, ti);
        double? prahaRh700 = eu.SampleBicubic(eu.Rh700, 50.08, 14.44, ti);
        double? prahaZ700 = eu.SampleBicubic(eu.Z700, 50.08, 14.44, ti);
        double? prahaT500 = eu.SampleBicubic(eu.T500, 50.08, 14.44, ti);
        double? prahaZ500 = eu.SampleBicubic(eu.Z500, 50.08, 14.44, ti);
        if (!prahaT850.HasValue || !prahaZ850.HasValue || !prahaRh700.HasValue || !prahaZ700.HasValue || !prahaT500.HasValue || !prahaZ500.HasValue)
            throw new Exception("Výšková analýza Evropy nemá kompletní data nad ČR!");

        Rectangle mr = EuropeUpperAirRenderer.GetMapRect(980, 670, false);
        double rectAspect = (double)mr.Width / mr.Height;
        if (Math.Abs(rectAspect - EuropeUpperAirRenderer.ConformalAspect) > 0.02)
            throw new Exception("Konformní Mercator poměr stran mapy nesedí: " + rectAspect + " vs " + EuropeUpperAirRenderer.ConformalAspect);

        foreach (int lvl in new[] { 850, 700, 500 })
        {
            using (Bitmap bmp = EuropeUpperAirRenderer.RenderLevelMap(eu, lvl, ti, 980, 670, false))
            {
                if (bmp == null || bmp.Width != 980 || bmp.Height != 670)
                    throw new Exception("EuropeUpperAirRenderer selhal pro hladinu " + lvl + " hPa!");
            }
            using (Bitmap bmpC = EuropeUpperAirRenderer.RenderLevelMap(euGfs, lvl, tiGfs, 520, 380, true))
            {
                if (bmpC == null || bmpC.Width != 520 || bmpC.Height != 380)
                    throw new Exception("EuropeUpperAirRenderer (kompaktní srovnání) selhal pro hladinu " + lvl + " hPa!");
            }
        }
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Živá výšková analýza Evropy (ECMWF + GFS, 165 bodů, Mercator {0:0.00}:1, {1} h): 850 hPa ({2:0.0}°C / {3:0.0} gpdm), 700 hPa ({4:0}% / {5:0.0} gpdm), 500 hPa ({6:0.0}°C / {7:0.0} gpdm) — 6 map OK.",
            rectAspect, eu.Times.Count, prahaT850.Value, prahaZ850.Value, prahaRh700.Value, prahaZ700.Value, prahaT500.Value, prahaZ500.Value));

        // Test live 6-parameter ForecastOverviewBundle
        var ov = ForecastOverviewService.FetchOverviewAsync(
            models, start, end, true, null, delegate(string s) { }, CancellationToken.None).GetAwaiter().GetResult();
        if (ov == null || ov.Tmin == null || ov.Tmax == null || ov.Precip == null || ov.Snow == null || ov.Wind == null || ov.Weather == null)
            throw new Exception("ForecastOverviewService nevrátil všech 6 parametrů!");

        double? phMin = ov.Tmin.RegionModelSums["PH"]["ecmwf_ifs025"];
        double? phMax = ov.Tmax.RegionModelSums["PH"]["ecmwf_ifs025"];
        double? phPrec = ov.Precip.RegionModelSums["PH"]["ecmwf_ifs025"];
        double? phSnow = ov.Snow.RegionModelSums["PH"]["ecmwf_ifs025"];
        double? phWind = ov.Wind.RegionModelSums["PH"]["ecmwf_ifs025"];
        double? phWx = ov.Weather.RegionModelSums["PH"]["ecmwf_ifs025"];
        if (!phMin.HasValue || !phMax.HasValue || !phPrec.HasValue || !phWind.HasValue || !phWx.HasValue)
            throw new Exception("Přehled 6 parametrů nemá kompletní hodnoty pro Prahu!");
        if (phMin.Value > phMax.Value + 0.01)
            throw new Exception("Fyzikální chyba přehledu: Tmin > Tmax!");

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Živý přehled 6 parametrů Praha (24h ECMWF): Tmin={0:0.0} °C, Tmax={1:0.0} °C, Srážky={2:0.0} mm, Sníh={3:0.0} cm, Vítr={4:0.0} m/s, Počasí={5}.",
            phMin.Value, phMax.Value, phPrec.Value, phSnow ?? 0.0, phWind.Value, CzechData.GetWmoShortLabel(phWx.Value)));

        // Verify 1-minute astronomical daylight accuracy (Praha 19.12.2026 -> ~8.08 h) + sunrise-hour relative % consistency
        var daySteps = new List<string>();
        var clearSeries = new double?[24];
        DateTime d19 = new DateTime(2026, 12, 19, 0, 0, 0);
        for (int h = 0; h < 24; h++)
        {
            DateTime dt = d19.AddHours(h);
            daySteps.Add(dt.ToString("yyyy-MM-ddTHH:00", CultureInfo.InvariantCulture));
            double df = SunshineCalculator.GetPrecedingHourDaylightFraction(dt, 50.08, 14.44);
            clearSeries[h] = Math.Round(df * 100.0, 2);
        }
        double sunHOut, dayHOut;
        double? clearPct = SunshineCalculator.AggregateWindowSunshinePct(clearSeries, daySteps, 0, 24, 50.08, 14.44, out sunHOut, out dayHOut);
        if (!clearPct.HasValue || Math.Abs(dayHOut - 8.08) > 0.05 || Math.Abs(clearPct.Value - 100.0) > 0.5)
            throw new Exception("SunshineCalculator 1-min integrace selhala: dayH=" + dayHOut + ", pct=" + clearPct);

        // Sunrise-hour normalization check (2026-03-15 07:00 Prague -> ~45 min daylight; 45 min sun must be 100%, not 75%)
        var sunRes = new ForecastResult { Parameter = WeatherParameter.SunshineDuration, TimeSteps = new List<string> { "2026-03-15T07:00" } };
        double marFrac = SunshineCalculator.GetPrecedingHourDaylightFraction(new DateTime(2026, 3, 15, 7, 0, 0), 50.08, 14.44);
        var sunGp = new GeoGridPoint { Latitude = 50.08, Longitude = 14.44, RegionCode = "PH" };
        sunGp.ModelSeries["m"] = new double?[] { Math.Round(marFrac * 100.0, 2) };
        double? normStep = WeatherService.GetEffectiveGridPointValue(sunRes, sunGp, "m", 0);
        if (!normStep.HasValue || Math.Abs(normStep.Value - 100.0) > 0.5)
            throw new Exception("Hodinová normalizace slunečního svitu při východu selhala: " + normStep);

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] SunshineCalculator (1-min integrace): délka dne Praha 19.12. = {0:0.00} h (jasný den = {1:0.0} %, ranní hodina po východu = {2:0.0} %).",
            dayHOut, clearPct.Value, normStep.Value));

        // Verify multi-model Thermodiagram sounding fetch & timestamp alignment (ICON-EU + ECMWF IFS on Praha)
        var tIcon = ThermodiagramDialog.FetchModelSoundingAsync(
            50.08, 14.44, "icon_eu", "icon_eu", "ICON-EU", "ICON-EU", null, Color.Red, 5, null, CancellationToken.None).GetAwaiter().GetResult();
        var tEcmwf = ThermodiagramDialog.FetchModelSoundingAsync(
            50.08, 14.44, "ecmwf_ifs025", "ecmwf_ifs025", "ECMWF IFS", "ECMWF", null, Color.Blue, 10, null, CancellationToken.None).GetAwaiter().GetResult();
        if (tIcon == null || tEcmwf == null || tIcon.Times.Count < 48 || tEcmwf.Times.Count < 120)
            throw new Exception("Více-modelová sondáž vrátila nedostatečný horizont! ICON=" + (tIcon != null ? (tIcon.Times.Count + " err=" + tIcon.LoadError) : "null") + ", ECMWF=" + (tEcmwf != null ? (tEcmwf.Times.Count + " err=" + tEcmwf.LoadError) : "null"));
        string commonIso = tIcon.Times[12];
        int i1 = tIcon.GetTimeIndexForIso(commonIso);
        int i2 = tEcmwf.GetTimeIndexForIso(commonIso);
        if (i1 < 0 || i2 < 0 || !tIcon.GetTemp(850, i1).HasValue || !tEcmwf.GetTemp(850, i2).HasValue)
            throw new Exception("Časové zarovnání více-modelového termodiagramu selhalo!");

        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "[OK] Více-modelový termodiagram Praha ({0}): ICON-EU ({1} h, T850={2:0.0} °C, Z850={3} m) vs. ECMWF ({4} h, T850={5:0.0} °C, Z850={6} m).",
            commonIso,
            tIcon.Times.Count, tIcon.GetTemp(850, i1).Value, tIcon.GetAltitudeMeters(850, i1),
            tEcmwf.Times.Count, tEcmwf.GetTemp(850, i2).Value, tEcmwf.GetAltitudeMeters(850, i2)));

        // Verify night-shift dynamic day shifting before midnight vs after midnight for Ranní & Silnice — Noční / Ranní
        DateTime evening = new DateTime(2026, 12, 13, 20, 30, 0);     // ne 13.12. 20:30 -> must target po 14.12. (+1d)
        DateTime afterMid = new DateTime(2026, 12, 14, 1, 15, 0);     // po 14.12. 01:15 -> must target po 14.12. (same day!)
        var gEve = ForecastPeriodPresets.GetGroups(evening);
        var gMid = ForecastPeriodPresets.GetGroups(afterMid);

        var ranniEve = gEve[0].Items[0].RangeFactory(evening);
        var ranniMid = gMid[0].Items[0].RangeFactory(afterMid);
        if (ranniEve.Item1 != new DateTime(2026, 12, 14, 6, 0, 0) || ranniMid.Item1 != new DateTime(2026, 12, 14, 6, 0, 0))
            throw new Exception("Ranní předpověď nemá správný posun před/po půlnoci!");
        if (!gEve[0].Items[0].Label.Contains("po 14.12.") || !gEve[0].Items[0].Label.Contains("[+1d]") || gMid[0].Items[0].Label.Contains("[+1d]"))
            throw new Exception("Popisek Ranní nesedí: eve=" + gEve[0].Items[0].Label + ", mid=" + gMid[0].Items[0].Label);

        ForecastPresetGroup nocSilEve = null, nocSilMid = null, ranSilEve = null, ranSilMid = null;
        foreach (var g in gEve) { if (g.Name == "Silnice — Noční") nocSilEve = g; if (g.Name == "Silnice — Ranní") ranSilEve = g; }
        foreach (var g in gMid) { if (g.Name == "Silnice — Noční") nocSilMid = g; if (g.Name == "Silnice — Ranní") ranSilMid = g; }

        if (nocSilEve.Items[0].RangeFactory(evening).Item1 != new DateTime(2026, 12, 14, 4, 0, 0) ||
            nocSilMid.Items[0].RangeFactory(afterMid).Item1 != new DateTime(2026, 12, 14, 4, 0, 0))
            throw new Exception("Silnice — Noční nemá správný posun před/po půlnoci!");
        if (ranSilEve.Items[0].RangeFactory(evening).Item1 != new DateTime(2026, 12, 13, 10, 0, 0) ||
            ranSilMid.Items[0].RangeFactory(afterMid).Item1 != new DateTime(2026, 12, 14, 10, 0, 0))
            throw new Exception("Silnice — Ranní má zůstat na standardním aktuálním dni bez +1d posunu!");

        Console.WriteLine("[OK] Předpovědi (noční směna): před půlnocí 13.12. 20:30 -> " + nocSilEve.Items[0].Label + " | po půlnoci 14.12. 01:15 -> " + nocSilMid.Items[0].Label + ".");

        // Verify zoom detail catalog (district towns + secondary ORP towns + pixel projection)
        var districts = OrpCatalog.GetDistrictTowns();
        var secOrps = OrpCatalog.GetSecondaryOrpTowns();
        PointF pxPrague = MapRenderer.LatLonToMapPixel(50.0755, 14.4378);
        if (districts.Count < 55 || secOrps.Count < 120 || pxPrague.X < 200 || pxPrague.X > 1000 || pxPrague.Y < 100 || pxPrague.Y > 650)
            throw new Exception("Katalog okresních měst/ORP nebo projekce selhala!");
        Console.WriteLine("[OK] Detailní vrstva při přiblížení: " + districts.Count + " okresních měst + " + secOrps.Count + " dalších ORP měst.");

        // Verify live OpenData Synoptic Analysis & Forecast catalog + real image decode (ČHMÚ, DWD, UK Met Office, KNMI, Met Éireann)
        var synCat = SynopticChartsService.FetchCatalogAsync(false, null, CancellationToken.None).GetAwaiter().GetResult();
        if (synCat == null || synCat.Analyses.Count < 5 || synCat.Forecasts.Count < 8)
            throw new Exception("Synoptický katalog vrátil málo map! Analýz=" + (synCat != null ? synCat.Analyses.Count : 0) + ", předpovědí=" + (synCat != null ? synCat.Forecasts.Count : 0));

        SynopticChartItem chmiAna = null, chmiFcst = null, dwdFcst = null, ukmoFcst = null, knmiAna = null, metIeAna = null;
        foreach (var it in synCat.Forecasts)
        {
            if (chmiFcst == null && it.ServiceId == SynopticChartsService.ChmiId) chmiFcst = it;
            if (dwdFcst == null && it.ServiceId == SynopticChartsService.DwdEuropeId) dwdFcst = it;
            if (ukmoFcst == null && it.ServiceId == SynopticChartsService.UkmoId) ukmoFcst = it;
        }
        foreach (var it in synCat.Analyses)
        {
            if (chmiAna == null && it.ServiceId == SynopticChartsService.ChmiId) chmiAna = it;
            if (knmiAna == null && it.ServiceId == SynopticChartsService.KnmiId) knmiAna = it;
            if (metIeAna == null && it.ServiceId == SynopticChartsService.MetEireannId) metIeAna = it;
        }
        if (chmiAna == null || chmiFcst == null || dwdFcst == null || ukmoFcst == null || knmiAna == null)
            throw new Exception("V synoptickém katalogu chybí některá z hlavních služeb (ČHMÚ/DWD/UKMO/KNMI)!");

        using (Bitmap bChmi = SynopticChartsService.DownloadChartBitmapAsync(chmiAna.ImageUrl, 1280, CancellationToken.None).GetAwaiter().GetResult())
        using (Bitmap bDwd = SynopticChartsService.DownloadChartBitmapAsync(dwdFcst.ImageUrl, 1280, CancellationToken.None).GetAwaiter().GetResult())
        using (Bitmap bUkmo = SynopticChartsService.DownloadChartBitmapAsync(ukmoFcst.ImageUrl, 1280, CancellationToken.None).GetAwaiter().GetResult())
        using (Bitmap bKnmi = SynopticChartsService.DownloadChartBitmapAsync(knmiAna.ImageUrl, 1280, CancellationToken.None).GetAwaiter().GetResult())
        {
            if (bChmi == null || bChmi.Width < 500 || bDwd == null || bDwd.Width < 500 || bUkmo == null || bUkmo.Width < 500 || bKnmi == null || bKnmi.Width < 500)
                throw new Exception("Dekódování živé synoptické mapy selhalo!");
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "[OK] Živé synoptické mapy OpenData: {0} analýz + {1} předpovědí | ČHMÚ ({2}x{3}), DWD ({4}x{5}), UKMO ({6}x{7}), KNMI ({8}x{9}){10}.",
                synCat.Analyses.Count, synCat.Forecasts.Count,
                bChmi.Width, bChmi.Height, bDwd.Width, bDwd.Height, bUkmo.Width, bUkmo.Height, bKnmi.Width, bKnmi.Height,
                metIeAna != null ? ", Met Éireann OK" : ""));
        }

        // Verify live official text synoptic situation bulletins across all 5 services (6 bulletins)
        int okTexts = 0;
        var textSummary = new List<string>();
        foreach (var bd in SynopticChartsService.BulletinDescriptors)
        {
            var tb = SynopticChartsService.FetchTextBulletinAsync(bd.Id, false, CancellationToken.None).GetAwaiter().GetResult();
            if (tb == null || !string.IsNullOrEmpty(tb.Error) || string.IsNullOrEmpty(tb.BodyText) || tb.BodyText.Length < 80)
                throw new Exception("Textová synoptická situace selhala pro " + bd.Id + ": " + (tb != null ? tb.Error : "null"));
            okTexts++;
            textSummary.Add(bd.Id.Replace("txt_", "").ToUpperInvariant() + " (" + tb.BodyText.Length + " zn.)");
        }
        Console.WriteLine("[OK] Živé textové synoptické situace (" + okTexts + "/6): " + string.Join(", ", textSummary) + ".");
    }
}
EOF

mcs -nologo \
    -langversion:5 \
    -r:"$TEST_EXE" \
    -r:System.Drawing.dll \
    -r:System.Web.Extensions.dll \
    -r:System.Windows.Forms.dll \
    "$TMP_DIR/VerifyRunner.cs" \
    -out:"$TMP_DIR/VerifyRunner.exe"

MONO_PATH="$TMP_DIR" mono "$TMP_DIR/VerifyRunner.exe" "$VJSON_VER" "$FULL_IMGW"
echo "=== VŠECHNY OVĚŘOVACÍ TESTY PROŠLY ==="
