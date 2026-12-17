using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Rendering;

namespace MeteoBarbucha.Desktop.ViewModels
{
    public partial class EuropeModelToggle : ObservableObject
    {
        public WeatherModelInfo Info { get; }
        public string Id => Info.Id;
        public string DisplayName => Info.DisplayName;
        public RgbaColor Accent => EuropeUpperAirService.GetModelAccentColor(Info.Id);
        [ObservableProperty] private bool _isSelected;

        public EuropeModelToggle(WeatherModelInfo info, bool selected)
        {
            Info = info;
            _isSelected = selected;
        }
    }

    public partial class EuropeUpperAirViewModel : ObservableObject
    {
        private readonly AppSettingsV2 _settings;

        public ObservableCollection<EuropeModelToggle> Models { get; } = new();
        public List<EuropeUpperAirData> LoadedModels { get; } = new();

        public event Action DataUpdated;
        public event Action StepUpdated;
        public event Action<string> StatusReported;
        public event Action<string> CursorHoverReported;
        public event Action<int, string, string> TimelineUpdated;

        public string OutputDir => _settings?.OutputDir;

        [ObservableProperty] private int _timeIndex;
        [ObservableProperty] private int _forecastDays = 4;

        public EuropeUpperAirViewModel(AppSettingsV2 settings)
        {
            _settings = settings ?? new AppSettingsV2();
            var list = EuropeUpperAirService.SupportedEuropeModels;
            for (int i = 0; i < list.Length; i++)
            {
                bool defaultOn = list[i].Id == ModelIds.EcmwfIfs || list[i].Id == ModelIds.IconEu;
                Models.Add(new EuropeModelToggle(list[i], defaultOn));
            }
        }

        [RelayCommand]
        public void SetForecastDays(int days)
        {
            ForecastDays = Math.Clamp(days, 2, 7);
        }

        [RelayCommand]
        public void ClearModelSelection()
        {
            foreach (var m in Models)
                m.IsSelected = false;
            LoadedModels.Clear();
            StatusReported?.Invoke("Výběr modelů výškovek zrušen — vyberte alespoň jeden model.");
            DataUpdated?.Invoke();
        }

        public void ReportCursorHover(string text) => CursorHoverReported?.Invoke(text ?? "");

        public async Task FetchAsync(CancellationToken ct = default)
        {
            var selected = Models.Where(m => m.IsSelected).ToList();
            if (selected.Count == 0)
            {
                LoadedModels.Clear();
                StatusReported?.Invoke("Není vybrán žádný model — zaškrtněte 1 až 5 modelů v horní liště.");
                DataUpdated?.Invoke();
                return;
            }

            StatusReported?.Invoke("Stahuji výškovky (850 / 700 / 500 hPa)...");
            var tasks = selected.Select(m => EuropeUpperAirService.FetchAsync(
                m.Id, ForecastDays, _settings.OpenMeteoCustomKeyOrUrl,
                msg => AppLogger.Info("[Evropa] " + msg), ct)).ToList();

            await Task.WhenAll(tasks);

            LoadedModels.Clear();
            foreach (var t in tasks)
            {
                if (t.Result != null && t.Result.Times != null && t.Result.Times.Count > 0)
                    LoadedModels.Add(t.Result);
            }

            TimeIndex = 0;
            int maxSteps = LoadedModels.Count > 0 ? LoadedModels.Max(d => d.Times.Count) : 1;
            string firstLabel = LoadedModels.Count > 0 && LoadedModels[0].Times.Count > 0 ? LoadedModels[0].Times[0] : "—";
            string span = LoadedModels.Count > 0 && LoadedModels[0].Times.Count > 1
                ? "Evropa: " + LoadedModels[0].Times[0] + " – " + LoadedModels[0].Times[LoadedModels[0].Times.Count - 1]
                : "Výšková analýza Evropy";

            TimelineUpdated?.Invoke(maxSteps, span, firstLabel);
            StatusReported?.Invoke(string.Format(ColorRamps.CzCulture, "Výšková Evropa: načteno {0} modelů ({1} kroků)", LoadedModels.Count, maxSteps));
            DataUpdated?.Invoke();
        }

        public void SetTimelineStep(int index)
        {
            TimeIndex = Math.Max(0, index);
            StepUpdated?.Invoke();
        }

        public string GetStepLabel(int index)
        {
            if (LoadedModels.Count == 0) return "—";
            var times = LoadedModels[0].Times;
            if (times == null || times.Count == 0) return "—";
            int ti = Math.Clamp(index, 0, times.Count - 1);
            return times[ti].Replace("T", " ");
        }
    }
}
