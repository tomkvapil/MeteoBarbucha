using System;
using System.Collections.Generic;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Services;
using MeteoBarbucha.Desktop.ViewModels;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class PointInspectorViewModelTests
    {
        [Fact]
        public void SetLocation_SelectsNearestChmiRadiosondeStation()
        {
            var vm = new PointInspectorViewModel(new AppSettingsV2(), standaloneMode: true);

            // Ostrava is closer to Prostějov (11747)
            vm.SetLocation(49.69, 18.11, "Ostrava");
            Assert.Equal(ChmiRadiosondeService.ProstejovCode, vm.RadiosondeStationCode);

            // Karlovy Vary is closer to Praha-Libuš (11520)
            vm.SetLocation(50.20, 12.92, "Karlovy Vary");
            Assert.Equal(ChmiRadiosondeService.PrahaLibusCode, vm.RadiosondeStationCode);
        }

        [Fact]
        public void RebuildIndicesTable_PopulatesRadiosondeAndModelRowsWithCzechDecimalCommas()
        {
            var vm = new PointInspectorViewModel(new AppSettingsV2(), standaloneMode: true);
            Assert.True(vm.ThermoModels.Count >= 6);

            var ms = new ModelSoundingData
            {
                ModelKey = "ecmwf_ifs025",
                ShortName = "ECMWF IFS",
                Times = new List<string> { "2026-12-14T12:00" },
                TimeIndex = new Dictionary<string, int> { ["2026-12-14T12:00"] = 0 },
                CapeSeries = new double?[] { 125.0 },
                FreezingSeries = new double?[] { 1420.0 }
            };
            ms.TempByLevel[1000] = new double?[] { 6.4 };
            ms.TempByLevel[850] = new double?[] { -1.2 };
            ms.TempByLevel[500] = new double?[] { -24.7 };
            ms.RhByLevel[1000] = new double?[] { 78.0 };
            ms.RhByLevel[850] = new double?[] { 85.0 };
            ms.RhByLevel[500] = new double?[] { 50.0 };

            vm.LoadedSoundings.Add(ms);
            vm.AvailableIsoTimes.Add("2026-12-14T12:00");
            vm.RebuildIndicesTable();

            Assert.Single(vm.IndexRows);
            Assert.Equal("ECMWF IFS", vm.IndexRows[0].SourceName);
            Assert.Equal("-1,2 °C", vm.IndexRows[0].T850);
            Assert.Equal("-24,7 °C", vm.IndexRows[0].T500);
            Assert.Equal("1420 m", vm.IndexRows[0].ZeroLevel);
        }
    }
}
