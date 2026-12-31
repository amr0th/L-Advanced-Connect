namespace LAdvancedConnect.Core;

/// <summary>Driver for one screen. Not thread safe: <see cref="ScreenService"/> serialises the calls.</summary>
public sealed class LcdPanel(IBulkPipe pipe, byte[] transparentPng) : IDisposable
{
    public const int MaxJpeg = 512_000, MaxPng = 1 << 20;
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(2);
    private readonly LcdProtocol protocol = new();
    private bool ready, playing;

    public string Firmware()
    {
        var reply = Send(LcdCommand.GetVersion);
        return System.Text.Encoding.ASCII.GetString(reply, 8, 32).Split('\0')[0];
    }

    public void SetBrightness(int percent) => Send(LcdCommand.Brightness, (byte)Math.Clamp(percent, 0, 100));

    public void ShowJpeg(byte[] jpeg)
    {
        if (jpeg.Length > MaxJpeg) throw new ArgumentException($"The picture has {jpeg.Length} bytes; the maximum is {MaxJpeg}.");
        if (!ready || playing) Clear();
        var queued = Exchange(LcdCommand.PushJpg, protocol.WithPayload(LcdCommand.PushJpg, jpeg))[8];
        for (var i = 0; queued > 2 && i < 60; i++)
        {
            Thread.Sleep(50);
            queued = (byte)Queued();
        }
    }

    /// <summary>Clears the video, clock and overlay that this or another program left.</summary>
    private void Clear()
    {
        Send(LcdCommand.StopPlay);
        Send(LcdCommand.StopClock, 0);
        ShowOverlay(transparentPng);
        ready = true;
        playing = false;
    }

    /// <summary>A picture with transparency, laid over the video.</summary>
    public void ShowOverlay(byte[] png)
    {
        if (png.Length > MaxPng) throw new ArgumentException($"The overlay has {png.Length} bytes; the maximum is {MaxPng}.");
        Exchange(LcdCommand.PushPng, protocol.WithPayload(LcdCommand.PushPng, png));
    }

    public void StartVideo(byte framesPerSecond)
    {
        Clear();
        Send(LcdCommand.FrameRate, framesPerSecond);
        playing = true;
    }

    /// <summary>Sends a piece of the raw H.264 stream. Returns how many pieces the screen still has to play.</summary>
    public int SendVideo(byte[] piece, bool last) => Exchange(LcdCommand.PlayVideo, protocol.WithPayload(LcdCommand.PlayVideo, piece, last ? (byte)1 : (byte)0))[8];

    public int Queued() => Send(LcdCommand.QueryBlock)[8];

    private byte[] Send(LcdCommand command, params byte[] parameters) => Exchange(command, protocol.Command(command, parameters));

    /// <summary>The reply echoes the command in byte 0. Empty packets and stale replies are skipped.</summary>
    private byte[] Exchange(LcdCommand command, byte[] packet)
    {
        pipe.Write(packet);
        var deadline = DateTime.UtcNow + ReplyTimeout;
        while (deadline - DateTime.UtcNow is { TotalMilliseconds: >= 1 } left)
        {
            var reply = new byte[512];
            if (pipe.Read(reply, left) is not { } count) break;
            if (count > 0 && reply[0] == (byte)command) return reply;
        }
        throw new IOException($"The screen did not answer the command {command}.");
    }

    public void Dispose() => pipe.Dispose();
}
