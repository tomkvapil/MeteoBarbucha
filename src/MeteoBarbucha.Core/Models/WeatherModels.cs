using System;
using System.Collections.Generic;

namespace MeteoBarbucha.Core.Models
{
    public static class AppVersionInfo
    {
        public const string CurrentVersion = "2.0.0-dev.4";
        public const string ReleaseDate = "17.12.2026";
        public const string DefaultManifestUrl = "https://api.github.com/repos/tomkvapil/MeteoBarbucha/releases/latest";
    }

    public static class ModelIds
    {
        public const string AladinCz = "chmi_aladin_cz_1km";
        public const string AladinCe = "chmi_aladin_central_europe_2km";
        public const string ClaefAustria = "geosphere_claef_austria";
        public const string IconD2 = "icon_d2";
        public const string IconD2Ruc = "dwd_icon_d2_ruc_native";
        public const string IconEu = "icon_eu";
        public const string HarmonieArome = "knmi_harmonie_arome_europe";
        public const string ImgwCosmo = "imgw_cosmo_pl";
        public const string ArpegeEurope = "meteofrance_arpege_europe";
        public const string EcmwfIfs = "ecmwf_ifs025";
        public const string GfsGlobal = "gfs_global";
        public const string GemGlobal = "gem_global";
        public const string UkmoSeamless = "ukmo_seamless";
        public const string JmaSeamless = "jma_seamless";
        public const string MetNo = "metno_seamless";
        public const string BrightSky = "brightsky_dwd";
        public const string GeoSphereArome1km = "geosphere_arome_1km";
    }

    public class WeatherModelInfo
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Provider { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public class CzechRegion
    {
        public string Code { get; set; }
        public string Name { get; set; }
        public string CapitalCity { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
    }

    /// <summary>
    /// Exact 16 pure Czech grid parameters for Mode 1 (Mapy ČR).
    /// Excludes Synoptic* and UpperAirEurope which have dedicated workspaces (Modes 3 & 4).
    /// </summary>
    public enum CzechWeatherParameter
    {
        TotalPrecipitation,
        Snowfall,
        Temperature2mMax,
        Temperature2mMin,
        Temperature850hPa,
        DewPoint2m,
        CloudCover,
        SunshineDuration,
        WindGusts10m,
        WindSpeed10m,
        Cape,
        FreezingLevelHeight,
        UtciMax,
        UtciMin,
        WinterRoadIndex,
        SignificantWeather
    }

    public enum ComparisonMode
    {
        StandardValues = 0,
        DiffFromReferenceModel = 1,
        RunToRunTrend = 2
    }

    public class ChmiStationObservation
    {
        public string Wsi { get; set; }
        public string Name { get; set; }
        public string RegionCode { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double Elevation { get; set; }
        public DateTime ObservedAtLocal { get; set; }
        public double? CurrentValue { get; set; }
        public double? CurrentTempC { get; set; }
        public double? ObservedMin { get; set; }
        public DateTime? ObservedMinAtLocal { get; set; }
        public double? ObservedMax { get; set; }
        public DateTime? ObservedMaxAtLocal { get; set; }
        public Dictionary<string, double?> HourlyValues { get; set; }
        public List<KeyValuePair<DateTime, double>> RecentSeries { get; set; }

        public ChmiStationObservation()
        {
            HourlyValues = new Dictionary<string, double?>();
            RecentSeries = new List<KeyValuePair<DateTime, double>>();
        }
    }

    public enum TimeAggregation
    {
        Sum,
        Max,
        Min,
        Mean
    }

    public class WeatherParameterInfo
    {
        public CzechWeatherParameter Parameter { get; set; }
        public string DisplayName { get; set; }
        public string MapTitle { get; set; }
        public string LegendTitle { get; set; }
        public string Unit { get; set; }
        public string DailyVar { get; set; }
        public string HourlyVar { get; set; }
        public bool ForceHourly { get; set; }
        public TimeAggregation Aggregation { get; set; }
        public string FilePrefix { get; set; }

        public override string ToString()
        {
            return DisplayName;
        }
    }

    public class WarningPreset
    {
        public string Label { get; set; }
        public double Threshold { get; set; }

        public WarningPreset(string label, double threshold)
        {
            Label = label;
            Threshold = threshold;
        }

        public override string ToString()
        {
            return Label;
        }
    }

    public enum RegionAggregationMode
    {
        RegionAverage,
        RegionMax,
        RegionMin,
        PointValue
    }

    public enum DataSourcePreference
    {
        AutoMultiSource,
        AlternativeOpenOnly,
        PreferMeteologix,
        OpenMeteoOnly,
        MeteologixOnly
    }

    public class GeoGridPoint
    {
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public string RegionCode { get; set; }
        public Dictionary<string, double?> ModelValues { get; set; }
        public Dictionary<string, double?> BaseModelValues { get; set; }
        public Dictionary<string, double?[]> ModelSeries { get; set; }
        public Dictionary<string, double?> WindDirectionValues { get; set; }
        public Dictionary<string, double?[]> WindDirectionSeries { get; set; }
        public Dictionary<string, double?> GeopotentialValues { get; set; }
        public Dictionary<string, double?[]> GeopotentialSeries { get; set; }
        public Dictionary<string, double?> UpperWindSpeedValues { get; set; }
        public Dictionary<string, double?[]> UpperWindSpeedSeries { get; set; }
        public Dictionary<string, double?> PrevRunValues { get; set; }
        public Dictionary<string, double?[]> PrevRunSeries { get; set; }

        public GeoGridPoint()
        {
            ModelValues = new Dictionary<string, double?>();
            BaseModelValues = new Dictionary<string, double?>();
            ModelSeries = new Dictionary<string, double?[]>();
            WindDirectionValues = new Dictionary<string, double?>();
            WindDirectionSeries = new Dictionary<string, double?[]>();
            GeopotentialValues = new Dictionary<string, double?>();
            GeopotentialSeries = new Dictionary<string, double?[]>();
            UpperWindSpeedValues = new Dictionary<string, double?>();
            UpperWindSpeedSeries = new Dictionary<string, double?[]>();
            PrevRunValues = new Dictionary<string, double?>();
            PrevRunSeries = new Dictionary<string, double?[]>();
        }
    }

    public class ForecastResult
    {
        public DateTime FetchedAt { get; set; }
        public int ForecastDays { get; set; }
        public int RollingWindowHours { get; set; }
        public CzechWeatherParameter Parameter { get; set; }
        public string Unit { get; set; }
        public bool WindInMs { get; set; }
        public string DataSourceLabel { get; set; }
        public bool IsOfflineFallback { get; set; }
        public DateTime OfflineCachedAt { get; set; }
        public double? WarningThreshold { get; set; }
        public double EffectiveAgreementThreshold { get; set; }
        public string PeriodDescription { get; set; }
        public List<string> Dates { get; set; }
        public List<string> TimeSteps { get; set; }
        public int SelectedTimeStepIndex { get; set; }
        public List<WeatherModelInfo> Models { get; set; }
        public Dictionary<string, Dictionary<string, double?>> RegionModelSums { get; set; }
        public Dictionary<string, Dictionary<string, double?>> BaseRegionModelSums { get; set; }
        public Dictionary<string, Dictionary<string, double?[]>> RegionModelSeries { get; set; }
        public List<GeoGridPoint> GridPoints { get; set; }
        public Dictionary<string, string> ModelRunTimes { get; set; }
        public Dictionary<string, DateTime> ModelRunUtcTimes { get; set; }
        public Dictionary<string, string> ModelNotes { get; set; }
        public ComparisonMode ActiveComparisonMode { get; set; }
        public string ReferenceModelId { get; set; }
        public bool ShowChmiStations { get; set; }
        public List<ChmiStationObservation> ChmiStations { get; set; }
        public Dictionary<string, string> PreviousModelRunLabels { get; set; }
        public Dictionary<string, Dictionary<string, double?>> PrevRunRegionSums { get; set; }

        public ForecastResult()
        {
            Unit = "mm";
            SelectedTimeStepIndex = -1;
            EffectiveAgreementThreshold = 30.0;
            Dates = new List<string>();
            TimeSteps = new List<string>();
            Models = new List<WeatherModelInfo>();
            RegionModelSums = new Dictionary<string, Dictionary<string, double?>>();
            BaseRegionModelSums = new Dictionary<string, Dictionary<string, double?>>();
            RegionModelSeries = new Dictionary<string, Dictionary<string, double?[]>>();
            GridPoints = new List<GeoGridPoint>();
            ModelRunTimes = new Dictionary<string, string>();
            ModelRunUtcTimes = new Dictionary<string, DateTime>();
            ModelNotes = new Dictionary<string, string>();
            ChmiStations = new List<ChmiStationObservation>();
            PreviousModelRunLabels = new Dictionary<string, string>();
            PrevRunRegionSums = new Dictionary<string, Dictionary<string, double?>>();
        }
    }
}
