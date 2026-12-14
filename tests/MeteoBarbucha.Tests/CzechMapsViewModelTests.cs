using System;
using System.Linq;
using MeteoBarbucha.Core.Geo;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class CzechMapsViewModelTests
    {
        [Fact]
        public void PeriodSelector_AllTenGroupsAndPreMidnightShiftRules()
        {
            // 21:00 evening shift before midnight
            var evening = new PeriodSelectorViewModel(() => new DateTime(2026, 12, 13, 21, 0, 0));
            Assert.Equal(10, evening.PresetGroupNames.Count);

            // Ranní (index 0) shifts +1d before midnight
            evening.SelectedGroupIndex = 0;
            Assert.True(evening.IsShiftedNextDay);
            Assert.Contains("[+1d]", evening.PeriodSummaryBadge);

            // Silnice — Noční shifts +1d before midnight
            int nightRoadIdx = evening.PresetGroupNames.IndexOf("Silnice — Noční");
            Assert.True(nightRoadIdx >= 0);
            evening.SelectedGroupIndex = nightRoadIdx;
            Assert.True(evening.IsShiftedNextDay);

            // Silnice — Ranní NEVER shifts +1d
            int morningRoadIdx = evening.PresetGroupNames.IndexOf("Silnice — Ranní");
            Assert.True(morningRoadIdx >= 0);
            evening.SelectedGroupIndex = morningRoadIdx;
            Assert.False(evening.IsShiftedNextDay);

            // Mode switching: Days & CustomHours
            evening.SelectDays(5);
            Assert.True(evening.IsDaysMode);
            Assert.Equal(5, evening.SelectedDays);

            evening.ApplyQuickCustomDuration(12);
            Assert.True(evening.IsCustomMode);
            var (s, e) = evening.ResolveRangeLocal();
            Assert.Equal(12.0, (e - s).TotalHours, 2);
        }

        [Fact]
        public void CzechMapsViewModel_HasExactly16ParamsAndHiResExcludesImgwCosmo()
        {
            using var tileCache = new CuzkTileCacheManager();
            var vm = new CzechMapsViewModel(new AppSettingsV2(), tileCache);

            Assert.Equal(16, vm.Parameters.Count);
            vm.SelectModelPreset("hires");

            var imgw = vm.Models.FirstOrDefault(m => m.Id == ModelIds.ImgwCosmo);
            Assert.NotNull(imgw);
            Assert.False(imgw.IsSelected);

            vm.SelectModelPreset("alt");
            Assert.True(imgw.IsSelected);
        }
    }
}
