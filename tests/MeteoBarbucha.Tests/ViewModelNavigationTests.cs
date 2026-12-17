using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Core.Models;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using SkiaSharp;
using Xunit;

namespace MeteoBarbucha.Tests
{
    public class ViewModelNavigationTests
    {
        private static string CreateTempSettingsDir()
        {
            string dir = Path.Combine(
                Path.GetTempPath(),
                "MeteoBarbucha_Tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void CleanupDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        [Fact]
        public void DrawerVisibility_AutoShowsOnlyInCzechMapsAndShiftOverview_HiddenInOtherSevenModes()
        {
            string dir = CreateTempSettingsDir();
            try
            {
                using (var vm = new MainWindowViewModel(dir))
                {
                    // Initial default mode is CzechMaps -> drawer visible
                    Assert.Equal(WorkspaceMode.CzechMaps, vm.ActiveMode);
                    Assert.True(vm.SupportsFilterDrawer);
                    Assert.True(vm.IsFilterDrawerVisible);

                    // ShiftOverview -> drawer automatically visible
                    vm.SelectModeCommand.Execute(WorkspaceMode.ShiftOverview);
                    Assert.True(vm.SupportsFilterDrawer);
                    Assert.True(vm.IsFilterDrawerVisible);

                    // All other 7 operational modes -> drawer strictly hidden (100% width)
                    WorkspaceMode[] fullWidthModes =
                    {
                        WorkspaceMode.EuropeUpperAir,
                        WorkspaceMode.Synoptic,
                        WorkspaceMode.Soundings,
                        WorkspaceMode.StationsDiagnostics,
                        WorkspaceMode.Radar,
                        WorkspaceMode.Satellite,
                        WorkspaceMode.AlertsHydro
                    };

                    Assert.Equal(7, fullWidthModes.Length);

                    foreach (var mode in fullWidthModes)
                    {
                        vm.SelectModeCommand.Execute(mode);
                        Assert.False(vm.SupportsFilterDrawer);
                        Assert.False(vm.IsFilterDrawerVisible);

                        // Ctrl+B must NOT open drawer in full-width modes
                        vm.ToggleFilterDrawerCommand.Execute(null);
                        Assert.False(vm.IsFilterDrawerVisible);
                    }

                    // Returning to CzechMaps automatically restores drawer visibility
                    vm.SelectModeCommand.Execute(WorkspaceMode.CzechMaps);
                    Assert.True(vm.SupportsFilterDrawer);
                    Assert.True(vm.IsFilterDrawerVisible);

                    // Ctrl+B works inside drawer-supported modes
                    vm.ToggleFilterDrawerCommand.Execute(null);
                    Assert.False(vm.IsFilterDrawerVisible);
                    vm.ToggleFilterDrawerCommand.Execute(null);
                    Assert.True(vm.IsFilterDrawerVisible);
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public void ToggleThemeCommand_FlipsThemeAndPersistsViaSettingsManager()
        {
            string dir = CreateTempSettingsDir();
            try
            {
                var themeEvents = new List<bool>();
                using (var vm = new MainWindowViewModel(dir))
                {
                    vm.ThemeChanged += isDark => themeEvents.Add(isDark);

                    // Default theme is Dark Cockpit
                    Assert.True(vm.IsDarkTheme);

                    // Toggle to Light Daylight
                    vm.ToggleThemeCommand.Execute(null);
                    Assert.False(vm.IsDarkTheme);
                    Assert.Single(themeEvents);
                    Assert.False(themeEvents[0]);
                }

                // Reload settings from disk -> Light Daylight persisted
                var reloadedSettings = SettingsManager.Load(dir);
                Assert.False(reloadedSettings.IsDarkTheme);

                // New ViewModel instance restores Light Daylight and toggles back to Dark Cockpit
                using (var vm2 = new MainWindowViewModel(dir))
                {
                    Assert.False(vm2.IsDarkTheme);
                    vm2.ToggleThemeCommand.Execute(null);
                    Assert.True(vm2.IsDarkTheme);
                }

                var reloadedAgain = SettingsManager.Load(dir);
                Assert.True(reloadedAgain.IsDarkTheme);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public async Task RapidConcurrentRefreshAsync_CancelsPriorCancellationTokenCleanly()
        {
            string dir = CreateTempSettingsDir();
            try
            {
                using (var vm = new MainWindowViewModel(dir))
                {
                    var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var firstCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var allowSecondFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                    int callIndex = 0;
                    CancellationToken capturedFirstToken = default;
                    CancellationToken capturedSecondToken = default;

                    vm.WorkspaceRefreshHandler = async (mode, ct) =>
                    {
                        int current = Interlocked.Increment(ref callIndex);
                        if (current == 1)
                        {
                            capturedFirstToken = ct;
                            firstStarted.TrySetResult(true);
                            try
                            {
                                await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                firstCancelled.TrySetResult(true);
                                throw;
                            }
                        }
                        else
                        {
                            capturedSecondToken = ct;
                            await allowSecondFinish.Task.ConfigureAwait(false);
                            ct.ThrowIfCancellationRequested();
                        }
                    };

                    Task firstRefresh = vm.RefreshAsync();
                    await firstStarted.Task;
                    Assert.True(vm.IsRefreshing);

                    // Trigger second concurrent refresh while first is still running
                    Task secondRefresh = vm.RefreshAsync();

                    // Prior token must be cancelled cleanly
                    bool wasCancelled = await Task.WhenAny(firstCancelled.Task, Task.Delay(2000)) == firstCancelled.Task;
                    Assert.True(wasCancelled);
                    Assert.True(capturedFirstToken.IsCancellationRequested);

                    // Wait for first task to exit cleanly without throwing
                    await firstRefresh;

                    // Because generation guard protects newer refresh, IsRefreshing must remain true!
                    Assert.True(vm.IsRefreshing);
                    Assert.False(capturedSecondToken.IsCancellationRequested);

                    // Complete second refresh
                    allowSecondFinish.TrySetResult(true);
                    await secondRefresh;

                    Assert.False(vm.IsRefreshing);
                    Assert.Equal(1, vm.CancelledRefreshCount);
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public void KeyboardNavigationCommands_1Through9AndEscape_WorkAsSpecified()
        {
            string dir = CreateTempSettingsDir();
            try
            {
                using (var vm = new MainWindowViewModel(dir))
                {
                    var expectedModes = new[]
                    {
                        (1, WorkspaceMode.CzechMaps),
                        (2, WorkspaceMode.ShiftOverview),
                        (3, WorkspaceMode.EuropeUpperAir),
                        (4, WorkspaceMode.Synoptic),
                        (5, WorkspaceMode.Soundings),
                        (6, WorkspaceMode.StationsDiagnostics),
                        (7, WorkspaceMode.Radar),
                        (8, WorkspaceMode.Satellite),
                        (9, WorkspaceMode.AlertsHydro)
                    };

                    foreach (var (keyNum, expectedMode) in expectedModes)
                    {
                        vm.SelectModeByNumberCommand.Execute(keyNum);
                        Assert.Equal(expectedMode, vm.ActiveMode);
                        Assert.NotNull(vm.ActiveWorkspaceContent);
                    }

                    // Mode 10 maps to dedicated LiveLog workspace below Výstrahy
                    vm.SelectModeByNumberCommand.Execute(10);
                    Assert.Equal(WorkspaceMode.LiveLog, vm.ActiveMode);

                    // Out-of-range mode numbers must be ignored
                    vm.SelectModeByNumberCommand.Execute(0);
                    Assert.Equal(WorkspaceMode.LiveLog, vm.ActiveMode);
                    vm.SelectModeByNumberCommand.Execute(11);
                    Assert.Equal(WorkspaceMode.LiveLog, vm.ActiveMode);

                    // Open floating Point Inspector and verify Escape closes it cleanly
                    vm.OpenPointInspector("Praha (50,08°N 14,44°E)", "inspector-payload");
                    Assert.True(vm.IsPointInspectorOpen);
                    Assert.Equal("inspector-payload", vm.PointInspectorContent);

                    vm.CloseInspectorCommand.Execute(null);
                    Assert.False(vm.IsPointInspectorOpen);

                    // Timeline keyboard commands (Space, Left, Right)
                    vm.ConfigureTimeline(5, "Data: 06:00 – 11:00 (5 h)");
                    Assert.Equal(4, vm.TimelineMaxStepIndex);

                    vm.TogglePlayCommand.Execute(null);
                    Assert.True(vm.IsPlaying);

                    vm.StepForwardCommand.Execute(null);
                    Assert.False(vm.IsPlaying);
                    Assert.Equal(1, vm.TimelineStepIndex);

                    vm.StepBackCommand.Execute(null);
                    Assert.Equal(0, vm.TimelineStepIndex);

                    // Wrap-around stepping backward from 0 goes to max index
                    vm.StepBackCommand.Execute(null);
                    Assert.Equal(4, vm.TimelineStepIndex);
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Fact]
        public void SafeUrlLauncher_StrictlyValidatesHttpsUrlsOnly()
        {
            Assert.True(SafeUrlLauncher.IsValidHttpsUrl("https://github.com/tomkvapil/MeteoBarbucha/releases"));
            Assert.True(SafeUrlLauncher.IsValidHttpsUrl("https://mail.google.com/mail/?view=cm"));

            Assert.False(SafeUrlLauncher.IsValidHttpsUrl("http://github.com/tomkvapil/MeteoBarbucha"));
            Assert.False(SafeUrlLauncher.IsValidHttpsUrl("file:///etc/passwd"));
            Assert.False(SafeUrlLauncher.IsValidHttpsUrl("javascript:alert(1)"));
            Assert.False(SafeUrlLauncher.IsValidHttpsUrl(""));
            Assert.False(SafeUrlLauncher.IsValidHttpsUrl("   "));
            Assert.False(SafeUrlLauncher.IsValidHttpsUrl(null));
        }

        [Fact]
        public void SkiaViewportControl_FormatsCzechCoordinatesAndRejectsDisposedBitmapsSafely()
        {
            string formatted = SkiaViewportControl.FormatCoordinateCzech(new GeoPoint(14.4378f, 50.0755f));
            Assert.Contains("50,08°N", formatted);
            Assert.Contains("14,44°E", formatted);

            var bmp = new SKBitmap(64, 64);
            Assert.True(SkiaViewportControl.IsBitmapValid(bmp));
            bmp.Dispose();
            Assert.False(SkiaViewportControl.IsBitmapValid(bmp));
            Assert.False(SkiaViewportControl.IsBitmapValid(null));
        }
    }
}
