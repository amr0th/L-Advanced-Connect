namespace LAdvancedConnect.Core;

/// <summary>Keeps one connection to one screen and runs its commands one at a time, off the UI thread.</summary>
public sealed class ScreenService(ScreenModel model) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private LcdPanel? panel;

    public ScreenModel Model => model;
    public bool IsOpen => panel is not null;
    public string? Firmware { get; private set; }

    public Task ConnectAsync() => RunAsync(_ => { });
    public Task SetBrightnessAsync(int percent) => RunAsync(p => p.SetBrightness(percent));
    public async Task ShowAsync(byte[] jpeg)
    {
        await StopVideoAsync();
        await RunAsync(p => p.ShowJpeg(jpeg));
    }
    public Task ShowOverlayAsync(byte[] png) => RunAsync(p => p.ShowOverlay(png));

    /// <summary>Raised on a worker thread when a playing video stops by itself.</summary>
    public event Action<string>? VideoFailed;
    private const int VideoPiece = 202_752; // same as L-Connect
    private CancellationTokenSource? video;
    private Task playing = Task.CompletedTask;

    /// <summary>Repeats the video until <see cref="StopVideoAsync"/>.</summary>
    public async Task PlayVideoAsync(string path, byte framesPerSecond)
    {
        await StopVideoAsync();
        var file = File.OpenRead(path);
        try
        {
            if (file.Length == 0) throw new IOException("The video is empty.");
            await RunAsync(p => p.StartVideo(framesPerSecond));
        }
        catch { file.Dispose(); throw; }
        var stop = video = new CancellationTokenSource();
        playing = Task.Run(async () =>
        {
            using (file)
                try { await StreamAsync(file, stop.Token); }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { VideoFailed?.Invoke(e.Message); }
        });
    }

    private async Task StreamAsync(FileStream file, CancellationToken stop)
    {
        var buffer = new byte[VideoPiece];
        while (true)
        {
            var count = await file.ReadAtLeastAsync(buffer, VideoPiece, false, stop);
            var last = file.Position >= file.Length;
            if (last) file.Position = 0;
            if (count == 0) continue;
            var piece = buffer[..count];
            var queued = 0;
            await RunAsync(p => queued = p.SendVideo(piece, last));
            await Task.Delay(30, stop);
            if (queued <= 3) continue;
            for (var i = 0; queued > 2; i++)
            {
                if (i > 400) throw new IOException("The screen stopped playing the video.");
                await Task.Delay(50, stop);
                await RunAsync(p => queued = p.Queued());
            }
        }
    }

    public async Task StopVideoAsync()
    {
        video?.Cancel();
        await playing;
        video = null;
    }

    private async Task RunAsync(Action<LcdPanel> action)
    {
        await gate.WaitAsync();
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    if (panel is null)
                    {
                        var device = Devices.Scan().FirstOrDefault(d => d.Kind == model.Kind) ?? throw new IOException($"The {model.Name} is not connected.");
                        panel = new LcdPanel(new WinUsbPipe(device.Path), ScreenArt.TransparentPng(model.PanelWidth, model.PanelHeight));
                        Firmware = panel.Firmware();
                    }
                    action(panel);
                }
                catch (IOException) { Close(); throw; }
            });
        }
        finally { gate.Release(); }
    }

    public async Task DisconnectAsync()
    {
        await StopVideoAsync();
        await gate.WaitAsync();
        try { Close(); } finally { gate.Release(); }
    }

    private void Close()
    {
        panel?.Dispose();
        panel = null;
    }

    public void Dispose()
    {
        Task.Run(StopVideoAsync).Wait(3000);
        Close();
    }
}
