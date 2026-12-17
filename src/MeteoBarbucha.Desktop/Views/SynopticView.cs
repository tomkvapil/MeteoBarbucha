using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeteoBarbucha.Desktop.Controls;
using MeteoBarbucha.Desktop.ViewModels;
using MeteoBarbucha.Desktop.Views.Dialogs;

namespace MeteoBarbucha.Desktop.Views
{
    public sealed class SynopticView : UserControl
    {
        private readonly SynopticViewModel _vm;
        private readonly ScrollViewer _mapsScroll;
        private readonly Border _bulletinPanel;
        private readonly Button _btnAnalysis;
        private readonly Button _btnForecast;
        private readonly TextBlock _txtBulletinTitle;
        private readonly TextBlock _txtBulletinMeta;
        private readonly TextBox _txtBulletinBody;
        private string _lastCardsSignature = "";

        public SynopticView(SynopticViewModel vm)
        {
            _vm = vm ?? throw new ArgumentNullException(nameof(vm));
            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };

            var bar = new Border { Padding = new Thickness(12, 7), BorderThickness = new Thickness(0, 0, 0, 1) };
            bar[!Border.BackgroundProperty] = this.GetResourceObservable("PanelBgBrush").ToBinding();
            bar[!Border.BorderBrushProperty] = this.GetResourceObservable("BorderSubtleBrush").ToBinding();

            var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };

            var modeSeg = new Border { Classes = { "SegGroup" } };
            var modeStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            _btnAnalysis = new Button { Content = "🌐 Synoptická analýza", Classes = { "SegBtn", "active" } };
            _btnAnalysis.Click += (_, _) => _vm.SetMode(true);
            _btnForecast = new Button { Content = "🧭 Synoptická předpověď", Classes = { "SegBtn" } };
            _btnForecast.Click += (_, _) => _vm.SetMode(false);
            modeStack.Children.Add(_btnAnalysis);
            modeStack.Children.Add(_btnForecast);
            modeSeg.Child = modeStack;
            barGrid.Children.Add(modeSeg);

            var svcPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0) };
            foreach (var s in _vm.Services)
            {
                var item = s;
                var cb = new CheckBox { Content = item.ShortName, IsChecked = item.IsSelected, Margin = new Thickness(0, 0, 10, 0), FontSize = 11.5 };
                cb.IsCheckedChanged += (_, _) =>
                {
                    bool v = cb.IsChecked == true;
                    if (item.IsSelected != v)
                    {
                        item.IsSelected = v;
                        _ = _vm.RebuildActiveCardsAsync();
                    }
                };
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(SynopticServiceToggle.IsSelected))
                        Dispatcher.UIThread.Post(() => cb.IsChecked = item.IsSelected);
                };
                svcPanel.Children.Add(cb);
            }
            var btnClearSvc = new Button
            {
                Content = "Zrušit výběr",
                Padding = new Thickness(8, 3),
                FontSize = 11,
                Margin = new Thickness(4, 0, 0, 0),
                Classes = { "SegBtn" }
            };
            btnClearSvc.Click += (_, _) => _vm.ClearServiceSelection();
            svcPanel.Children.Add(btnClearSvc);
            Grid.SetColumn(svcPanel, 1);
            barGrid.Children.Add(svcPanel);

            var btnText = new Button { Content = "📄 Textová synoptika", Padding = new Thickness(10, 4), Classes = { "SegBtn" } };
            btnText.Click += (_, _) => _vm.ToggleBulletinPanel();
            Grid.SetColumn(btnText, 2);
            barGrid.Children.Add(btnText);
            bar.Child = barGrid;

            var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(10) };
            _mapsScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            body.Children.Add(_mapsScroll);

            // Collapsible right panel with 6 live text bulletins
            var bStack = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), RowSpacing = 6 };
            var bHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            var cmbBul = new ComboBox
            {
                ItemsSource = _vm.Bulletins,
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cmbBul.SelectionChanged += (_, _) =>
            {
                if (cmbBul.SelectedIndex >= 0 && cmbBul.SelectedIndex != _vm.SelectedBulletinIndex)
                {
                    _vm.SelectedBulletinIndex = cmbBul.SelectedIndex;
                    _ = _vm.LoadSelectedBulletinAsync();
                }
            };
            var btnCopy = new Button { Content = "📋 Kopírovat", Padding = new Thickness(8, 4), FontSize = 11, Classes = { "SegBtn" } };
            btnCopy.Click += async (_, _) =>
            {
                var top = TopLevel.GetTopLevel(this);
                if (top?.Clipboard != null && !string.IsNullOrEmpty(_vm.BulletinBody))
                {
                    await top.Clipboard.SetTextAsync(_vm.BulletinBody);
                    btnCopy.Content = "✓ Zkopírováno";
                }
            };
            Grid.SetColumn(btnCopy, 1);
            bHeader.Children.Add(cmbBul);
            bHeader.Children.Add(btnCopy);

            _txtBulletinTitle = new TextBlock { Text = _vm.BulletinTitle, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            _txtBulletinMeta = new TextBlock { Text = _vm.BulletinMeta, FontSize = 11, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
            _txtBulletinBody = new TextBox
            {
                Text = _vm.BulletinBody,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12
            };
            Grid.SetRow(_txtBulletinTitle, 1);
            Grid.SetRow(_txtBulletinMeta, 2);
            Grid.SetRow(_txtBulletinBody, 3);
            bStack.Children.Add(bHeader);
            bStack.Children.Add(_txtBulletinTitle);
            bStack.Children.Add(_txtBulletinMeta);
            bStack.Children.Add(_txtBulletinBody);

            _bulletinPanel = new Border
            {
                Classes = { "CockpitCard" },
                Width = 370,
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(10),
                Child = bStack
            };
            Grid.SetColumn(_bulletinPanel, 1);
            body.Children.Add(_bulletinPanel);

            Grid.SetRow(body, 1);
            root.Children.Add(bar);
            root.Children.Add(body);
            Content = root;

            _vm.DataUpdated += () => Dispatcher.UIThread.Post(Refresh);
            Refresh();
        }

        private void Refresh()
        {
            if (_vm.IsAnalysisMode) { _btnAnalysis.Classes.Add("active"); _btnForecast.Classes.Remove("active"); }
            else { _btnForecast.Classes.Add("active"); _btnAnalysis.Classes.Remove("active"); }

            _bulletinPanel.IsVisible = _vm.IsBulletinPanelOpen;
            _txtBulletinTitle.Text = _vm.BulletinTitle;
            _txtBulletinMeta.Text = _vm.BulletinMeta;
            _txtBulletinBody.Text = _vm.BulletinBody;

            if (_vm.ActiveCards.Count == 0)
            {
                if (_lastCardsSignature != "__empty__")
                {
                    _lastCardsSignature = "__empty__";
                    _mapsScroll.Content = new Border
                    {
                        Classes = { "CockpitCard" },
                        Padding = new Thickness(18),
                        Child = new TextBlock { Text = "Synoptické mapy (ČHMÚ, DWD, Met Office, KNMI, Met Éireann) — stiskněte Načíst (F5).", Classes = { "muted" } }
                    };
                }
                return;
            }

            // Avoid rebuilding the ScrollViewer and viewports when only the text bulletin changed
            var sigParts = new string[_vm.ActiveCards.Count];
            for (int i = 0; i < _vm.ActiveCards.Count; i++)
            {
                var c = _vm.ActiveCards[i];
                sigParts[i] = $"{c.ServiceId}|{c.Tag}|{c.Bitmap?.Handle.ToInt64() ?? 0}";
            }
            string signature = string.Join(";", sigParts);
            if (signature == _lastCardsSignature)
                return;
            _lastCardsSignature = signature;

            var grid = new UniformGrid { Columns = _vm.ActiveCards.Count == 1 ? 1 : 2 };
            foreach (var card in _vm.ActiveCards)
            {
                var panel = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
                var cardHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(6, 4) };
                cardHeader.Children.Add(new TextBlock
                {
                    Text = card.ServiceName + " — " + card.Tag,
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var hint = new TextBlock
                {
                    Text = "Klik: zvětšit • Ctrl+kolečko: zoom",
                    FontSize = 10,
                    Classes = { "muted" },
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(hint, 1);
                cardHeader.Children.Add(hint);
                panel.Children.Add(cardHeader);

                var cardRef = card;
                var vp = new SkiaViewportControl
                {
                    MinHeight = 320,
                    RequireCtrlForWheelZoom = true
                };
                vp.SetBitmap(cardRef.Bitmap, takeOwnership: false);
                vp.ViewportClicked += (_, _) =>
                {
                    if (cardRef.Bitmap == null) return;
                    var dlg = new MapZoomDialog(
                        title: cardRef.ServiceName + " — " + cardRef.Tag,
                        bitmap: cardRef.Bitmap,
                        exportPrefix: "Synoptika_" + cardRef.ServiceId);
                    var owner = TopLevel.GetTopLevel(this) as Window;
                    if (owner != null) dlg.Show(owner);
                    else dlg.Show();
                };
                Grid.SetRow(vp, 1);
                panel.Children.Add(vp);
                grid.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(4), Margin = new Thickness(4), Child = panel });
            }

            _mapsScroll.Content = grid;
        }
    }
}
