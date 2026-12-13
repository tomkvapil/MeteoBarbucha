using Avalonia.Controls;
using Avalonia.Interactivity;
using MeteoBarbucha.Core.Models;

namespace MeteoBarbucha.Desktop.Views.Dialogs
{
    public partial class HelpDialog : Window
    {
        public HelpDialog()
        {
            InitializeComponent();
            TxtTitle.Text = "MeteoBarbucha ČR (v" + AppVersionInfo.CurrentVersion + ") — Návod k použití";
            TxtVersionFooter.Text = "Verze " + AppVersionInfo.CurrentVersion + " • Vydáno " + AppVersionInfo.ReleaseDate;
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
