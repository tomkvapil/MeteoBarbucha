using System;
using System.IO;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MeteoBarbucha.Core.Infrastructure;
using MeteoBarbucha.Desktop.ViewModels;

namespace MeteoBarbucha.Desktop.Views
{
    /// <summary>
    /// Dedicated live operational log workspace (AppLogger) positioned below Výstrahy in the left rail.
    /// Includes quick filter chips, clipboard copy, and one-click export of the complete log file (.log/.txt).
    /// </summary>
    public sealed class LiveLogView : UserControl
    {
        public LiveLogView(StationsDiagnosticsViewModel vm)
        {
            if (vm == null) throw new ArgumentNullException(nameof(vm));

            var root = new Grid
            {
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                Margin = new Thickness(12),
                RowSpacing = 8
            };

            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

            var txtFilter = new TextBox
            {
                Watermark = "Filtrovat živý provozní log (WARN, ERROR, ČHMÚ, proxy, Open-Meteo, GeoSphere)...",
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

            var statusText = new TextBlock
            {
                Text = "Soubor logu: " + AppLogger.GetLogFilePath(),
                FontSize = 11,
                Classes = { "muted", "tabular" },
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            var btnRefresh = new Button { Content = "↻ Obnovit", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            btnRefresh.Click += (_, _) =>
            {
                vm.RefreshLogs();
                statusText.Text = $"Log obnoven ({vm.LogLines.Count} zobrazených řádků) • {AppLogger.GetLogFilePath()}";
            };
            actions.Children.Add(btnRefresh);

            var btnCopy = new Button { Content = "📋 Kopírovat", Padding = new Thickness(9, 4), FontSize = 11.5, Classes = { "SegBtn" } };
            ToolTip.SetTip(btnCopy, "Zkopírovat posledních 250 řádků provozního logu do schránky (vhodné pro vložení do chatu; plný soubor uloží 'Stáhnout log')");
            btnCopy.Click += async (_, _) =>
            {
                try
                {
                    var top = TopLevel.GetTopLevel(this);
                    if (top?.Clipboard != null)
                    {
                        string recentLog = AppLogger.GetRecentLogExportText(250);
                        await top.Clipboard.SetTextAsync(recentLog);
                        statusText.Text = $"✓ Posledních 250 řádků logu zkopírováno do schránky ({recentLog.Length:N0} znaků).";
                    }
                }
                catch (Exception ex)
                {
                    statusText.Text = "Chyba kopírování logu: " + ex.Message;
                }
            };
            actions.Children.Add(btnCopy);

            var btnExport = new Button { Content = "💾 Stáhnout log", Padding = new Thickness(10, 4), FontSize = 11.5, Classes = { "PrimaryBtn" } };
            ToolTip.SetTip(btnExport, "Uložit kompletní výpis provozního logu do souboru (.log / .txt) pro snadné sdílení");
            btnExport.Click += async (_, _) =>
            {
                try
                {
                    var top = TopLevel.GetTopLevel(this);
                    if (top?.StorageProvider == null)
                    {
                        statusText.Text = "Dialog uložení není v tomto prostředí dostupný.";
                        return;
                    }

                    string suggested = $"MeteoBarbucha_log_{DateTime.Now:yyyyMMdd_HHmm}.log";
                    IStorageFile file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        Title = "Uložit kompletní provozní log MeteoBarbucha",
                        SuggestedFileName = suggested,
                        DefaultExtension = "log",
                        ShowOverwritePrompt = true,
                        FileTypeChoices = new[]
                        {
                            new FilePickerFileType("Provozní log (*.log)") { Patterns = new[] { "*.log" } },
                            new FilePickerFileType("Textový soubor (*.txt)") { Patterns = new[] { "*.txt" } }
                        }
                    });

                    if (file == null)
                        return;

                    string fullLog = AppLogger.GetFullLogExportText();
                    await using Stream stream = await file.OpenWriteAsync();
                    stream.SetLength(0);
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                    await writer.WriteAsync(fullLog);
                    await writer.FlushAsync();

                    string savedPath = file.Path?.LocalPath ?? file.Name;
                    statusText.Text = $"✓ Kompletní log uložen: {savedPath}";
                    AppLogger.Info($"[Log] Exportován kompletní výpis logu ({fullLog.Length} znaků): {savedPath}");
                }
                catch (Exception ex)
                {
                    AppLogger.Error("[Log] Chyba při ukládání logu: " + ex.Message);
                    statusText.Text = "Chyba při ukládání logu: " + ex.Message;
                }
            };
            actions.Children.Add(btnExport);

            Grid.SetColumn(chips, 0);
            Grid.SetColumn(txtFilter, 1);
            Grid.SetColumn(actions, 2);
            bar.Children.Add(chips);
            bar.Children.Add(txtFilter);
            bar.Children.Add(actions);

            root.Children.Add(new Border { Classes = { "CockpitCard" }, Padding = new Thickness(10, 8), Child = bar });

            var logList = new ListBox
            {
                ItemsSource = vm.LogLines,
                FontSize = 11.5
            };
            var logCard = new Border { Classes = { "CockpitCard" }, Padding = new Thickness(8), Child = logList };
            Grid.SetRow(logCard, 1);
            root.Children.Add(logCard);

            Grid.SetRow(statusText, 2);
            root.Children.Add(statusText);

            Content = root;
        }
    }
}
