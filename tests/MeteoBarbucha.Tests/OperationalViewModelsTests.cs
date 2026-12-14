using System;
using System.Linq;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class OperationalViewModelsTests
    {
        [Fact]
        public void EuropeUpperAirViewModel_HasAll5EuropeanModelsAndDefaultsTwoSelected()
        {
            var vm = new EuropeUpperAirViewModel(new AppSettingsV2());
            Assert.Equal(5, vm.Models.Count);
            Assert.Equal(2, vm.Models.Count(m => m.IsSelected));
        }

        [Fact]
        public void SynopticViewModel_HasAll6ServicesAnd6TextBulletins()
        {
            using var vm = new SynopticViewModel();
            Assert.Equal(6, vm.Services.Count);
            Assert.Equal(6, vm.Bulletins.Count);
            Assert.True(vm.IsAnalysisMode);
            Assert.True(vm.IsBulletinPanelOpen);

            vm.ToggleBulletinPanel();
            Assert.False(vm.IsBulletinPanelOpen);
        }

        [Fact]
        public void RadarAndSatelliteViewModels_DefaultToEuropeanOperationalModes()
        {
            using var radar = new RadarViewModel();
            using var sat = new SatelliteViewModel();

            Assert.Equal(RadarSourceMode.CentralEuropeRainViewer, radar.SourceMode);
            Assert.Equal(SatelliteSourceMode.EumetsatEurope, sat.SourceMode);
            Assert.Equal(EumetSatLayer.MtgGeoColour, sat.EumetLayer);

            radar.SetSourceMode(RadarSourceMode.CzechChmiCzrad);
            Assert.Equal(RadarSourceMode.CzechChmiCzrad, radar.SourceMode);

            sat.SetSourceMode(SatelliteSourceMode.ChmiGeoChannels);
            Assert.Equal(SatelliteSourceMode.ChmiGeoChannels, sat.SourceMode);
        }

        [Fact]
        public void StationsDiagnosticsViewModel_FiltersLiveAppLoggerEntries()
        {
            AppLogger.Info("UNIQUE_DIAG_MARKER_2026_OK");
            var vm = new StationsDiagnosticsViewModel();
            vm.LogFilter = "UNIQUE_DIAG_MARKER_2026_OK";
            vm.RefreshLogs();

            Assert.Contains(vm.LogLines, line => line.Contains("UNIQUE_DIAG_MARKER_2026_OK"));
        }

        [Fact]
        public void UpdateCallbacks_FactoryIsNonNull()
        {
            var cb = WorkspaceHostCoordinator.BuildUpdateCallbacks();
            Assert.NotNull(cb);
            Assert.NotNull(cb.CheckForUpdateAsync);
            Assert.NotNull(cb.DownloadAndVerifyAsync);
        }
    }
}
