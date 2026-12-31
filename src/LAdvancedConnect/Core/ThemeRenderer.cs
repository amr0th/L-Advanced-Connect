using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Media.Imaging;

namespace LAdvancedConnect.Core;

/// <summary>Draws a theme with GDI+, like the original, so that text falls in the same place. Not thread safe.</summary>
public sealed class ThemeRenderer : IDisposable
{
    private const int MaxImageSide = 8192;
    private readonly Dictionary<ThemeElement, Bitmap?> images = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ThemeElement, Queue<double>> history = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ThemeElement, Font> fonts = new(ReferenceEqualityComparer.Instance);
    private readonly Bitmap? background;
    public ThemeFile Theme { get; }

    public ThemeRenderer(ThemeFile theme)
    {
        Theme = theme;
        background = Decode(theme.Background);
        foreach (var element in theme.Elements)
            if (element is ThemeImage image) images[element] = Decode(image.Image);
            else if (element is ThemeVideo video) images[element] = Decode(video.Frame);
            else if (element is ThemeText text)
                fonts[element] = ThemeFonts.Create(text.Font, text.Size, (text.Bold ? FontStyle.Bold : 0) | (text.Italic ? FontStyle.Italic : 0));
    }

    /// <summary>Fonts the theme asks for and this PC does not have. Arial takes their place.</summary>
    public IReadOnlyList<string> MissingFonts => [.. Theme.Elements.OfType<ThemeText>().Select(t => t.Font).Distinct().Where(f => !ThemeFonts.Has(f)).Order()];

    private static Bitmap? Decode(byte[]? data)
    {
        if (data is null) return null;
        try
        {
            using var stream = new MemoryStream(data);
            using var source = Image.FromStream(stream, false, false); // reads the size without decoding the pixels
            if (source.Width > MaxImageSide || source.Height > MaxImageSide) return null;
            var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            copy.SetResolution(96, 96);
            using var g = Graphics.FromImage(copy);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(source, new Rectangle(0, 0, copy.Width, copy.Height));
            return copy;
        }
        catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <param name="overVideo">Leaves the video area transparent, to lay the picture over the playing video.</param>
    /// <param name="advance">Adds the values to the charts. False when only redrawing.</param>
    public Bitmap Render(Reading reading, DateTime now, bool fahrenheit, bool overVideo, bool advance = true)
    {
        var bitmap = new Bitmap(Theme.Width, Theme.Height, PixelFormat.Format32bppPArgb);
        bitmap.SetResolution(96, 96);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.CompositingQuality = CompositingQuality.AssumeLinear;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        if (!overVideo)
        {
            g.Clear(Color.Black);
            if (background is not null && !Theme.HasVideo) g.DrawImage(background, 0, 0);
        }
        foreach (var element in Theme.Elements)
        {
            if (element is ThemeVideo && overVideo) continue;
            if (element is ThemeVideo or ThemeImage)
            {
                if (images[element] is { } image) g.DrawImage(image, element.X, element.Y);
                continue;
            }
            var value = element.Data is "StaticText" or "Text" or "" ? new ThemeValue((element as ThemeText)?.Text ?? "", 0, 0, true) : ThemeData.Get(element.Data, element.Sub, reading, now, fahrenheit);
            switch (element)
            {
                case ThemeText text: Draw(g, text, value.Text); break;
                case ThemeBar bar: Draw(g, bar, value.Rate); break;
                case ThemeRing ring: Draw(g, ring, value.Rate); break;
                case ThemeChart chart: Draw(g, chart, value.Number, element.Data, advance); break;
            }
        }
        return bitmap;
    }

    private void Draw(Graphics g, ThemeText t, string text)
    {
        if (text.Length == 0) return;
        var font = fonts[t];
        using var format = new StringFormat { Alignment = (StringAlignment)t.Align };
        Brush brush = new SolidBrush(t.Color);
        if (t.Gradient > 0)
        {
            var area = new RectangleF(new PointF(t.X, t.Y), g.MeasureString(text, font));
            if (t.Align == 1) area.X -= area.Width / 2;
            if (t.Align == 2) area.X -= area.Width;
            if (area is { Width: > 0, Height: > 0 }) { brush.Dispose(); brush = new LinearGradientBrush(area, t.Color, t.SecondColor, (LinearGradientMode)(t.Gradient - 1)); }
        }
        using (brush)
        {
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            var height = t.LineHeight > 0 ? t.LineHeight : font.GetHeight(g);
            var x = lines.Length == 1 && t.Align == 2 && t.Size < t.OriginalSize ? t.X - 16 : t.X; // the original does this to shrunken text
            for (var i = 0; i < lines.Length; i++) g.DrawString(lines[i], font, brush, new PointF(x, t.Y + i * height), format);
        }
    }

    private static void Draw(Graphics g, ThemeBar b, double rate)
    {
        if (b.Length <= 0 || b.Thickness <= 0) return;
        if (b.Reverse) rate = 1 - rate;
        var filled = (int)(b.Length * (b.Radius > 0 && rate is > 0 and < 0.08 ? 0.08 : rate));
        int block = b.Block <= 0 ? 10 : b.Block, gap = b.Gap <= 0 ? 2 : b.Gap;
        using var back = new SolidBrush(b.Back);
        if (!b.HideBack)
        {
            if (b.Blocks && b.Block > 0)
            {
                using var pen = new Pen(b.Back);
                foreach (var r in Pieces(b, b.Length, block, gap, b.Border))
                    if (b.FillBack) g.FillRectangle(back, r); else g.DrawRectangle(pen, r);
            }
            else if (b.FillBack) Fill(g, back, Rectangle.Inflate(Area(b, 0, b.Length), b.Border, b.Border), b.Radius);
        }
        if (filled > 0)
        {
            var state = g.Save();
            if (b.Radius > 0)
            {
                using var clip = Rounded(Area(b, 0, b.Length), b.Radius);
                g.SetClip(clip);
            }
            var area = Area(b, 0, filled);
            if (b.Gradient)
            {
                using var brush = new LinearGradientBrush(area, b.Front, Color.FromArgb(b.Front.A, b.Second), LinearGradientMode.Horizontal);
                Fill(g, brush, area, b.Radius);
            }
            else
            {
                using var brush = new SolidBrush(b.Front);
                if (b.Blocks) foreach (var r in Pieces(b, filled, block, gap, 0)) g.FillRectangle(brush, r);
                else Fill(g, brush, area, b.Radius);
            }
            g.Restore(state);
        }
        if (!b.HideBack && !b.FillBack && b.Border > 0)
        {
            using var pen = new Pen(b.Back, b.Border * 2);
            using var path = Rounded(Area(b, 0, b.Length), b.Radius);
            g.DrawPath(pen, path);
        }
    }

    /// <summary>The part of the bar between two distances from the end where it starts to fill.</summary>
    private static Rectangle Area(ThemeBar b, int from, int to) => b.Direction switch
    {
        1 => new(b.X + b.Length - to, b.Y, to - from, b.Thickness),
        2 => new(b.X, b.Y + from, b.Thickness, to - from),
        3 => new(b.X, b.Y + b.Length - to, b.Thickness, to - from),
        _ => new(b.X + from, b.Y, to - from, b.Thickness),
    };

    private static IEnumerable<Rectangle> Pieces(ThemeBar b, int length, int block, int gap, int grow)
    {
        for (var at = 0; at < length; at += block + gap)
        {
            var r = Area(b, at, Math.Min(at + block, length));
            yield return b.Direction >= 2 ? Rectangle.Inflate(r, grow, 0) : Rectangle.Inflate(r, 0, grow);
        }
    }

    private static void Fill(Graphics g, Brush brush, Rectangle area, int radius)
    {
        using var path = Rounded(area, radius);
        g.FillPath(brush, path);
    }

    private static GraphicsPath Rounded(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = 2 * Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        if (d <= 0) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static void Draw(Graphics g, ThemeRing r, double rate)
    {
        if (r.Diameter <= 0 || r.Thickness <= 0) return;
        if (r.Reverse) rate = 1 - rate;
        int width = r.Thickness | 1, total = r.Sweep == 0 ? 360 : r.Sweep, sweep = (int)(total * rate);
        float begin = (int)(r.StartPercent * 3.6) - 90, start = r.Reverse ? begin + total - sweep : begin;
        int block = r.Block <= 0 ? 15 : r.Block, gap = r.Gap <= 0 ? 4 : r.Gap;
        var box = new Rectangle(r.X, r.Y, r.Diameter, r.Diameter);
        void Arc(Color color, float from, float angle)
        {
            if (angle <= 0) return;
            using var pen = new Pen(color, width);
            g.DrawArc(pen, box, from, angle);
        }
        void Cap(Color color, float angle)
        {
            double a = angle * Math.PI / 180, radius = r.Diameter / 2.0;
            using var brush = new SolidBrush(color);
            g.FillEllipse(brush, (float)(r.X + radius + Math.Cos(a) * radius - width / 2.0), (float)(r.Y + radius + Math.Sin(a) * radius - width / 2.0), width, width);
        }
        if (!r.HideBack)
        {
            if (r.Blocks) for (var at = 0; at + block <= total; at += block + gap) Arc(r.Back, begin + at, block);
            else Arc(r.Back, begin, total);
            if (r.Round && !r.Blocks) { Cap(r.Back, begin); Cap(r.Back, begin + total); }
        }
        if (r.Blocks)
        {
            for (var at = 0; at < sweep; at += block + gap) Arc(r.Gradient ? Mix(r.Front, r.Second, (double)at / sweep) : r.Front, start + at, Math.Min(block, sweep - at));
        }
        else if (sweep > 0)
        {
            const int step = 3; // the colour changes over 360 degrees, however long the arc is
            if (r.Gradient) for (var at = 0; at < sweep; at += step) Arc(Mix(r.Front, r.Second, at / 360.0), start + at, Math.Min(step + 0.5f, sweep - at));
            else Arc(r.Front, start, sweep);
            if (r.Round) { Cap(r.Front, start); Cap(r.Gradient ? Mix(r.Front, r.Second, sweep / 360.0) : r.Front, start + sweep); }
        }
        if (r.Outline)
        {
            using var pen = new Pen(r.Front);
            g.DrawEllipse(pen, Rectangle.Inflate(box, width / 2, width / 2));
            g.DrawEllipse(pen, Rectangle.Inflate(box, -width / 2, -width / 2));
        }
    }

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(a.A, (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    private void Draw(Graphics g, ThemeChart c, double value, string data, bool advance)
    {
        if (c.Width <= 0 || c.Height <= 0) return;
        var step = Math.Max(1, c.Step);
        if (!history.TryGetValue(c, out var values)) history[c] = values = new(new double[c.Width / step + 1]);
        if (advance) { values.Dequeue(); values.Enqueue(value); }
        var max = data.EndsWith("TEMP") ? 110 : c.Max > 0 ? c.Max : 100;
        var bottom = c.Y + c.Height;
        var points = values.Select((v, i) => new PointF(c.ToRight ? c.X + i * step : c.X + (values.Count - 1 - i) * step, bottom - (float)(Math.Clamp(v / max, 0, 1) * c.Height))).ToArray();
        if (points.Length > 1)
        {
            using (var fill = new SolidBrush(c.FillColor)) g.FillPolygon(fill, [new PointF(points[0].X, bottom), .. points, new PointF(points[^1].X, bottom)]);
            if (c.Line > 0)
            {
                using var pen = new Pen(c.LineColor, c.Line);
                g.DrawLines(pen, points);
            }
        }
        if (c.Border > 0)
        {
            using var pen = new Pen(c.BorderColor, c.Border);
            g.DrawRectangle(pen, c.X, c.Y, c.Width, c.Height);
        }
    }

    public static BitmapSource ToSource(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var source = BitmapSource.Create(data.Width, data.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, data.Scan0, data.Stride * data.Height, data.Stride);
            source.Freeze();
            return source;
        }
        finally { bitmap.UnlockBits(data); }
    }

    /// <summary>Turns the picture to the portrait panel. The bitmap itself is turned.</summary>
    public static byte[] ToPanelPng(Bitmap bitmap, int turn)
    {
        bitmap.RotateFlip((((bitmap.Width > bitmap.Height ? 90 : 0) + turn) % 360) switch
        {
            90 => RotateFlipType.Rotate90FlipNone,
            180 => RotateFlipType.Rotate180FlipNone,
            270 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        });
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public void Dispose()
    {
        background?.Dispose();
        foreach (var image in images.Values) image?.Dispose();
        foreach (var font in fonts.Values) font.Dispose();
    }
}
