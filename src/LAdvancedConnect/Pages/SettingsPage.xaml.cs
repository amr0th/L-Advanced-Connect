using System.Windows;
using System.Windows.Controls;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Pages;

public partial class SettingsPage : UserControl
{
    private bool ready;

    public SettingsPage()
    {
        InitializeComponent();
        FFmpegSetup.Installed += () => Dispatcher.BeginInvoke(ShowFFmpeg);
        Loaded += (_, _) =>
        {
            autorun.IsChecked = Settings.RunsAtLogon;
            startMinimized.IsChecked = Settings.Current.StartMinimized;
            keepRunning.IsChecked = Settings.Current.KeepInTray;
            closeAll.IsChecked = !Settings.Current.KeepInTray;
            administrator.IsChecked = Settings.Current.RunAsAdministrator;
            fahrenheit.IsChecked = Settings.Current.Fahrenheit;
            celsius.IsChecked = !Settings.Current.Fahrenheit;
            emergency.IsChecked = Settings.Current.EmergencyMode;
            ready = false;
            cpuLimit.Value = Settings.Current.EmergencyCpu;
            gpuLimit.Value = Settings.Current.EmergencyGpu;
            log.IsChecked = Settings.Current.LogOn;
            logSize.Value = Settings.Current.LogKilobytes;
            logLines.Value = Settings.Current.LogLines;
            ready = true;
            ShowLimits();
            ShowLogLimits();
            ShowFFmpeg();
        };
    }

    private void AutorunClicked(object sender, RoutedEventArgs e) => Settings.RunsAtLogon = autorun.IsChecked == true;

    private void StartMinimizedClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.StartMinimized = startMinimized.IsChecked == true;
        Settings.Current.Save();
    }

    private void ClosingClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.KeepInTray = keepRunning.IsChecked == true;
        Settings.Current.Save();
        App.UpdateTray();
    }

    private void AdministratorClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.RunAsAdministrator = administrator.IsChecked == true;
        Settings.Current.Save();
    }

    private void UnitClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.Fahrenheit = fahrenheit.IsChecked == true;
        Settings.Current.Save();
        ShowLimits();
    }

    private void EmergencyClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.EmergencyMode = emergency.IsChecked == true;
        Settings.Current.Save();
    }

    private void LimitChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        (Settings.Current.EmergencyCpu, Settings.Current.EmergencyGpu) = ((int)cpuLimit.Value, (int)gpuLimit.Value);
        Settings.Current.Save();
        ShowLimits();
    }

    private void ShowLimits()
    {
        cpuLimitText.Text = "CPU limit: " + Settings.Current.Temperature(Settings.Current.EmergencyCpu);
        gpuLimitText.Text = "GPU limit: " + Settings.Current.Temperature(Settings.Current.EmergencyGpu);
    }

    private void LogClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.LogOn = log.IsChecked == true;
        Settings.Current.Save();
        ShowLogLimits();
    }

    private void LogLimitChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        (Settings.Current.LogKilobytes, Settings.Current.LogLines) = ((int)logSize.Value, (int)logLines.Value);
        Settings.Current.Save();
        ShowLogLimits();
    }

    private void ShowLogLimits()
    {
        logLimits.IsEnabled = Settings.Current.LogOn;
        logSizeText.Text = $"Largest file: {Settings.Current.LogKilobytes} KB";
        logLinesText.Text = $"Most lines in 10 minutes: {Settings.Current.LogLines}";
    }

    private void ShowFFmpeg()
    {
        var path = PanelVideo.FFmpeg();
        installFFmpeg.Visibility = path is null ? Visibility.Visible : Visibility.Collapsed;
        ffmpegState.Text = path is null ? "Not installed. The screens need it to play videos, animated GIFs and some themes." : "Installed: " + path;
    }

    private void InstallFFmpegClicked(object sender, RoutedEventArgs e) => FFmpegWindow.Open();

    private void TestClicked(object sender, RoutedEventArgs e) => App.Alarm.Test(DateTime.Now);
}
