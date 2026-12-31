using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace LAdvancedConnect.Pages;

public partial class AboutPage : UserControl
{
    private static readonly string Licences = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY.txt");

    public AboutPage()
    {
        InitializeComponent();
        version.Text = "Version " + typeof(App).Assembly.GetName().Version!.ToString(3);
        licences.Visibility = File.Exists(Licences) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenLink(object sender, RequestNavigateEventArgs e) { Open(e.Uri.AbsoluteUri); e.Handled = true; }
    private void LicencesClicked(object sender, RoutedEventArgs e) => Open(Licences);

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Win32Exception e) { MessageBox.Show(e.Message, "L-Advanced-Connect", MessageBoxButton.OK, MessageBoxImage.Information); } // no browser, for example
    }
}
