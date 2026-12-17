using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Desktop.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Desktop.Views.Dialogs;

namespace MeteoBarbucha.Desktop.Views
{
    public partial class MainWindow : Window
    {
        private MainWindowViewModel _vm;

        /// <summary>
        /// Optional callbacks wired by Wave 3 to connect UpdateDialog to Core.Services.UpdateService.
        /// </summary>
        public UpdateDialogCallbacks UpdateCallbacks { get; set; }

        public MainWindow()
        {
            InitializeComponent();
        }

        public MainWindow(MainWindowViewModel viewModel)
            : this()
        {
            AttachViewModel(viewModel);
        }

        public void AttachViewModel(MainWindowViewModel viewModel)
        {
            if (_vm != null)
            {
                _vm.SettingsRequested -= OnSettingsRequested;
                _vm.HelpRequested -= OnHelpRequested;
                _vm.UpdateRequested -= OnUpdateRequested;
                _vm.FeedbackRequested -= OnFeedbackRequested;
            }

            _vm = viewModel;
            DataContext = viewModel;

            if (_vm != null)
            {
                _vm.SettingsRequested += OnSettingsRequested;
                _vm.HelpRequested += OnHelpRequested;
                _vm.UpdateRequested += OnUpdateRequested;
                _vm.FeedbackRequested += OnFeedbackRequested;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (_vm != null)
            {
                _vm.SettingsRequested -= OnSettingsRequested;
                _vm.HelpRequested -= OnHelpRequested;
                _vm.UpdateRequested -= OnUpdateRequested;
                _vm.FeedbackRequested -= OnFeedbackRequested;
                _vm.Dispose();
                _vm = null;
            }
        }

        private void OnModalBackdropPointerPressed(object sender, PointerPressedEventArgs e)
        {
            if (_vm != null && _vm.IsPointInspectorOpen)
            {
                _vm.CloseInspectorCommand.Execute(null);
                e.Handled = true;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || _vm == null)
                return;

            // Escape always closes the floating Point Inspector modal
            if (e.Key == Key.Escape && _vm.IsPointInspectorOpen)
            {
                _vm.CloseInspectorCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // F5 refreshes active workspace
            if (e.Key == Key.F5)
            {
                if (_vm.RefreshCommand.CanExecute(null))
                    _vm.RefreshCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // Ctrl+B toggles contextual left filter drawer
            if (e.Key == Key.B && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _vm.ToggleFilterDrawerCommand.Execute(null);
                e.Handled = true;
                return;
            }

            // Do not hijack single-key shortcuts while typing into a TextBox or ComboBox
            if (IsTextInputFocused())
                return;

            if (e.KeyModifiers != KeyModifiers.None)
                return;

            switch (e.Key)
            {
                case Key.D1:
                case Key.NumPad1:
                    _vm.SelectModeByNumberCommand.Execute(1);
                    e.Handled = true;
                    break;
                case Key.D2:
                case Key.NumPad2:
                    _vm.SelectModeByNumberCommand.Execute(2);
                    e.Handled = true;
                    break;
                case Key.D3:
                case Key.NumPad3:
                    _vm.SelectModeByNumberCommand.Execute(3);
                    e.Handled = true;
                    break;
                case Key.D4:
                case Key.NumPad4:
                    _vm.SelectModeByNumberCommand.Execute(4);
                    e.Handled = true;
                    break;
                case Key.D5:
                case Key.NumPad5:
                    _vm.SelectModeByNumberCommand.Execute(5);
                    e.Handled = true;
                    break;
                case Key.D6:
                case Key.NumPad6:
                    _vm.SelectModeByNumberCommand.Execute(6);
                    e.Handled = true;
                    break;
                case Key.D7:
                case Key.NumPad7:
                    _vm.SelectModeByNumberCommand.Execute(7);
                    e.Handled = true;
                    break;
                case Key.D8:
                case Key.NumPad8:
                    _vm.SelectModeByNumberCommand.Execute(8);
                    e.Handled = true;
                    break;
                case Key.D9:
                case Key.NumPad9:
                    _vm.SelectModeByNumberCommand.Execute(9);
                    e.Handled = true;
                    break;
                case Key.D0:
                case Key.NumPad0:
                    _vm.SelectModeByNumberCommand.Execute(10);
                    e.Handled = true;
                    break;
                case Key.T:
                    _vm.ToggleThemeCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Space:
                    if (!(FocusManager?.GetFocusedElement() is Button))
                    {
                        _vm.TogglePlayCommand.Execute(null);
                        e.Handled = true;
                    }
                    break;
                case Key.Left:
                    _vm.StepBackCommand.Execute(null);
                    e.Handled = true;
                    break;
                case Key.Right:
                    _vm.StepForwardCommand.Execute(null);
                    e.Handled = true;
                    break;
            }
        }

        private bool IsTextInputFocused()
        {
            var focused = FocusManager?.GetFocusedElement();
            return focused is TextBox;
        }

        private async void OnSettingsRequested()
        {
            if (_vm == null) return;
            var dlg = new SettingsDialog(_vm.Settings);
            bool? saved = await dlg.ShowDialog<bool?>(this);
            if (saved == true)
            {
                _vm.ApplySavedSettings(_vm.Settings);
            }
        }

        private async void OnHelpRequested()
        {
            var dlg = new HelpDialog();
            await dlg.ShowDialog(this);
        }

        private async void OnUpdateRequested()
        {
            if (_vm == null) return;
            var dlg = new UpdateDialog(_vm.Settings.UpdateManifestUrl, UpdateCallbacks);
            await dlg.ShowDialog(this);
            if (!string.IsNullOrWhiteSpace(dlg.ManifestUrl) &&
                !string.Equals(dlg.ManifestUrl, _vm.Settings.UpdateManifestUrl, StringComparison.Ordinal))
            {
                _vm.Settings.UpdateManifestUrl = dlg.ManifestUrl;
                _vm.ApplySavedSettings(_vm.Settings);
            }
        }

        private async void OnFeedbackRequested()
        {
            string sourceLabel = _vm?.Settings?.DataSourcePreferenceKey ?? "AutoMultiSource";
            var dlg = new FeedbackDialog(sourceLabel);
            await dlg.ShowDialog(this);
        }

        private async void OnExportPngClick(object sender, RoutedEventArgs e)
        {
            if (_vm == null)
                return;

            try
            {
                Control target = (_vm.IsPointInspectorOpen && PointInspectorHostControl != null)
                    ? PointInspectorHostControl
                    : WorkspaceHostControl;
                string prefix = _vm.IsPointInspectorOpen
                    ? "BodovyInspektor"
                    : _vm.ActiveMode.ToString();

                string savedPath = await PngExportHelper.ExportControlToPngAsync(
                    target,
                    this,
                    prefix,
                    _vm.Settings?.OutputDir);

                if (!string.IsNullOrEmpty(savedPath))
                {
                    string msg = $"PNG uloženo: {Path.GetFileName(savedPath)}";
                    _vm.RefreshStatusText = msg;
                    _vm.FooterStatusText = msg;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[Export] Chyba při exportu PNG: {ex.Message}");
                string err = "Chyba exportu PNG: " + ex.Message;
                _vm.RefreshStatusText = err;
                _vm.FooterStatusText = err;
            }
        }
    }
}
