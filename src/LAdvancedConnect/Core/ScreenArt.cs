using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LAdvancedConnect.Core;

/// <summary>Draws what the screens show and converts it to the panel's portrait JPEG.</summary>
public static class ScreenArt
{
    public const int Width = 1920, Height = 480;
    private static readonly Typeface Regular = new("Segoe UI"), Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush Background = Frozen("#081436"), Dim = Frozen("#CCCCCC"), Track = Frozen("#2D3D59");

    private static Brush Frozen(string color)
    {
        var brush = (Brush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }

    public static BitmapSource Image(ScreenModel model, BitmapSource picture) => Render(model.Width, model.Height, dc =>
    {
        var scale = Math.Max((double)model.Width / picture.PixelWidth, (double)model.Height / picture.PixelHeight);
        double w = picture.PixelWidth * scale, h = picture.PixelHeight * scale;
        dc.DrawImage(picture, new Rect((model.Width - w) / 2, (model.Height - h) / 2, w, h));
    });

    public static BitmapSource Clock(ScreenModel model, DateTime now) => model.IsRound ? RoundClock(now) : Clock(now);
    public static BitmapSource Sensors(ScreenModel model, Reading r, Func<double?, string> temperature) => model.IsRound ? RoundSensors(r, temperature) : Sensors(r, temperature);

    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");

    private static BitmapSource RoundClock(DateTime now) => Render(480, 480, dc =>
    {
        Ring(dc, 222, 12, now.Second / 0.6, "#17BEFF");
        Text(dc, now.ToString("HH:mm"), 240, 130, 140, Brushes.White, Bold, TextAlignment.Center);
        Text(dc, now.ToString("dddd", English), 240, 300, 38, Frozen("#17BEFF"), Regular, TextAlignment.Center);
        Text(dc, now.ToString("MMMM d", English), 240, 345, 32, Dim, Regular, TextAlignment.Center);
    });

    private static BitmapSource RoundSensors(Reading r, Func<double?, string> temperature) => Render(480, 480, dc =>
    {
        Ring(dc, 222, 18, r.CpuLoad, "#00D5FF");
        Ring(dc, 194, 18, r.GpuLoad, "#00FF58");
        foreach (var (x, name, load, degrees, color) in new[] { (155, "CPU", r.CpuLoad, r.CpuTemperature, "#00D5FF"), (325, "GPU", r.GpuLoad, r.GpuTemperature, "#00FF58") })
        {
            Text(dc, name, x, 118, 30, Frozen(color), Bold, TextAlignment.Center);
            Text(dc, temperature(degrees), x, 158, 50, Brushes.White, Bold, TextAlignment.Center);
            Text(dc, load is { } v ? $"{v:F0}%" : "—", x, 228, 34, Dim, Regular, TextAlignment.Center);
        }
        Text(dc, "Pump", 240, 300, 24, Frozen("#17BEFF"), Regular, TextAlignment.Center);
        Text(dc, r.Pump is { } pump ? $"{pump:F0} RPM" : "—", 240, 330, 36, Brushes.White, Bold, TextAlignment.Center);
    });

    private static void Ring(DrawingContext dc, double radius, double width, double? percent, string color)
    {
        var center = new Point(240, 240);
        dc.DrawEllipse(null, new Pen(Track, width), center, radius, radius);
        if (percent is { } p && p > 0.5) dc.DrawGeometry(null, new Pen(Frozen(color), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(center, radius, p));
    }

    public static BitmapSource Clock(DateTime now) => Render(Width, Height, dc =>
    {
        Text(dc, now.ToString("HH:mm:ss"), Width / 2, 60, 230, Brushes.White, Bold, TextAlignment.Center);
        Text(dc, now.ToString("dddd, MMMM d", English), Width / 2, 350, 60, Frozen("#17BEFF"), Regular, TextAlignment.Center);
    });

    public static BitmapSource Sensors(Reading r, Func<double?, string> temperature) => Render(Width, Height, dc =>
    {
        Gauge(dc, 240, "CPU", r.CpuLoad, temperature(r.CpuTemperature), "#00D5FF");
        Gauge(dc, 720, "GPU", r.GpuLoad, temperature(r.GpuTemperature), "#00FF58");
        Gauge(dc, 1200, "RAM", r.RamLoad, r.RamUsedGb is { } used ? $"{used:F1} GB" : "—", "#F9D500");
        Text(dc, DateTime.Now.ToString("HH:mm"), 1680, 90, 130, Brushes.White, Bold, TextAlignment.Center);
        Text(dc, $"↓ {Rate(r.DownloadBytes)}", 1680, 270, 44, Dim, Regular, TextAlignment.Center);
        Text(dc, $"↑ {Rate(r.UploadBytes)}", 1680, 335, 44, Dim, Regular, TextAlignment.Center);
    });

    public static string Rate(double bytes) => bytes >= 1 << 20 ? $"{bytes / (1 << 20):F1} MB/s" : $"{bytes / 1024:F0} KB/s";

    private static void Gauge(DrawingContext dc, double x, string name, double? percent, string detail, string color)
    {
        var center = new Point(x, 215);
        const double radius = 165;
        dc.DrawEllipse(null, new Pen(Track, 26), center, radius, radius);
        if (percent is { } p && p > 0.5) dc.DrawGeometry(null, new Pen(Frozen(color), 26) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Arc(center, radius, p));
        Text(dc, name, x, 115, 46, Frozen(color), Bold, TextAlignment.Center);
        Text(dc, percent is { } v ? $"{v:F0}%" : "—", x, 165, 96, Brushes.White, Bold, TextAlignment.Center);
        Text(dc, detail, x, 402, 50, Dim, Regular, TextAlignment.Center);
    }

    /// <summary>Clockwise arc from the top.</summary>
    public static Geometry Arc(Point center, double radius, double percent)
    {
        var angle = Math.Clamp(percent, 0, 99.99) / 100 * 2 * Math.PI;
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        return new PathGeometry([new PathFigure(new Point(center.X, center.Y - radius),
            [new ArcSegment(end, new Size(radius, radius), 0, angle > Math.PI, SweepDirection.Clockwise, true)], false)]);
    }

    private static void Text(DrawingContext dc, string text, double x, double y, double size, Brush brush, Typeface face, TextAlignment align) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, 1) { TextAlignment = align }, new Point(x, y));

    private static BitmapSource Render(int width, int height, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new Rect(0, 0, width, height));
            draw(dc);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>The panel is portrait and takes at most 512 000 bytes.</summary>
    public static byte[] ToPanelJpeg(BitmapSource picture, int turn)
    {
        var turned = new TransformedBitmap(picture, new RotateTransform((picture.PixelWidth > picture.PixelHeight ? 90 : 0) + turn));
        for (var quality = 90; ; quality -= 10)
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(turned));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            if (stream.Length <= LcdPanel.MaxJpeg || quality <= 10) return stream.ToArray();
        }
    }

    public static byte[] TransparentPng(int width, int height)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, new byte[width * height * 4], width * 4)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
