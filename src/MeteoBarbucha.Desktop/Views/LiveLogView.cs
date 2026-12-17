using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Dedicated live operational log workspace (AppLogger) positioned below Výstrahy in the left rail.
    /// </summary>
    public sealed class LiveLogView : UserControl
    {
        public LiveLogView(StationsDiagnosticsViewModel vm)
        {
            if (vm == null) throw new ArgumentNullException(nameof(vm));

            var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Margin = new Thickness(12), RowSpacing = 10 };

            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

            var txtFilter = new TextBox
            {
                Watermark = "Filtrovat živý provozní log (WARN, ERROR, ČHMÚ, proxy, Open-Meteo)...",
                Text = vm.LogFilter
            };
            txtFilter.TextChanged += (_, _) =>
            {
                vm.LogFilter = txtFilter.Text ?? "";
                vm.RefreshLogs();
            };

            foreach (var (lbl, query) in new[]
            {
                ("Vše", ""),
                ("WARN", "WARN"),
                ("ERROR", "ERROR"),
                ("ČHMÚ", "ČHMÚ"),
                ("Proxy", "proxy")
            })
            {
                string q = query;
                var b = new Button { Content = lbl, Padding = new Thickness(8, 4), FontSize = 11.5, Classes = { "SegBtn" } };
                b.Click += (_, _) => txtFilter.Text = q;
                chips.Children.Add(b);
            }

            var btnRefresh = new Button { Content = "↻ Obnovit", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            btnRefresh.Click += (_, _) => vm.RefreshLogs();

            Grid.SetColumn(chips, 0);
            Grid.SetColumn(txtFilter, 1);
            Grid.SetColumn(btnRefresh, 2);
            bar.Children.Add(chips);
            bar.Children.Add(txtFilter);
            bar.Children.Add(btnRefresh);

            root.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10, 8), Child = bar });

            var logList = new ListBox
            {
                ItemsSource = vm.LogLines,
                FontSize = 11.5
            };
            var logCard = new Border { Classes = { "CockpitCard" }, Padding = new Thickness(8), Child = logList };
            Grid.SetRow(logCard, 1);
            root.Children.Add(logCard);

            Content = root;
        }
    }
}
