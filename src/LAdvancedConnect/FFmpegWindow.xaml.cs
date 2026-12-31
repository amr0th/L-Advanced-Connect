using System.Windows;
using System.Windows.Input;
using LAdvancedConnect.Core;

namespace LAdvancedConnect;

/// <summary>Asks before downloading ffmpeg, and shows the progress.</summary>
public partial class FFmpegWindow : Window
{
    private static FFmpegWindow? open;
    private readonly CancellationTokenSource stop = new();

    public FFmpegWindow()
    {
        InitializeComponent();
        details.Text = $"Version 9.1 from gyan.dev, a download of {FFmpegSetup.Megabytes} MB from GitHub. It has its own licence (GPL 3).";
        Closed += (_, _) => { stop.Cancel(); open = null; };
    }

    /// <summary>One at a time. It does not block the rest of the program.</summary>
    public static void Open()
    {
        open ??= new();
        open.Show();
        open.Activate();
    }

    private void Drag(object sender, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }
    private void LaterClicked(object sender, RoutedEventArgs e) => Close();

    private void NeverClicked(object sender, RoutedEventArgs e)
    {
        Settings.Current.AskForFFmpeg = false;
        Settings.Current.Save();
        Close();
    }

    private async void InstallClicked(object sender, RoutedEventArgs e)
    {
        install.IsEnabled = false;
        never.Visibility = Visibility.Collapsed;
        later.Content = "Cancel";
        bar.Value = 0;
        bar.Visibility = state.Visibility = Visibility.Visible;
        state.Text = "Downloading…";
        try
        {
            await FFmpegSetup.InstallAsync(new Progress<double>(done =>
            {
                bar.Value = done;
                if (!install.IsEnabled) state.Text = done < 1 ? $"Downloading… {done:P0}" : "Checking and installing…";
            }), stop.Token);
            Log.Write("FFmpeg installed: " + PanelVideo.FFmpeg());
            Close();
        }
        catch (OperationCanceledException) { } // the window is closed
        catch (Exception error)
        {
            Log.Write("FFmpeg: " + error.Message);
            bar.Visibility = Visibility.Collapsed;
            install.IsEnabled = true;
            install.Content = "Try again";
            later.Content = "Not now";
            state.Text = error.Message;
        }
    }
}
