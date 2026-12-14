using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Styling;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Desktop.Views;

namespace MeteoBarbucha.Desktop
{
    public partial class App : Application
    {
        private static readonly Uri DarkThemeUri =
            new Uri("avares://MeteoBarbucha.Desktop/Themes/DarkCockpit.axaml");

        private static readonly Uri LightThemeUri =
            new Uri("avares://MeteoBarbucha.Desktop/Themes/LightDaylight.axaml");

        private MainWindowViewModel _mainViewModel;
        private WorkspaceHostCoordinator _coordinator;

        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            AppSettingsV2 settings = SettingsManager.Load();
            ApplyTheme(settings.IsDarkTheme);

            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                _mainViewModel = new MainWindowViewModel(null, settings);
                _mainViewModel.ThemeChanged += ApplyTheme;

                var mainWindow = new MainWindow(_mainViewModel);
                _coordinator = new WorkspaceHostCoordinator(_mainViewModel, mainWindow);
                desktop.MainWindow = mainWindow;
                desktop.ShutdownRequested += OnShutdownRequested;
            }

            base.OnFrameworkInitializationCompleted();
        }

        public void ApplyTheme(bool isDark)
        {
            RequestedThemeVariant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;

            Uri targetUri = isDark ? DarkThemeUri : LightThemeUri;
            var newDict = new ResourceInclude(targetUri) { Source = targetUri };

            Resources.MergedDictionaries.Clear();
            Resources.MergedDictionaries.Add(newDict);
        }

        private void OnShutdownRequested(object sender, ShutdownRequestedEventArgs e)
        {
            if (_coordinator != null)
            {
                _coordinator.Dispose();
                _coordinator = null;
            }
            if (_mainViewModel != null)
            {
                _mainViewModel.ThemeChanged -= ApplyTheme;
                _mainViewModel.Dispose();
                _mainViewModel = null;
            }
        }
    }
}
