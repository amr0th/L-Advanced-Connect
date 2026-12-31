using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Controls;

/// <summary>Draws one device with every light in its real place, glowing on a dark stage.</summary>
public sealed class LightStage : FrameworkElement
{
    private const double Gap = 24, LabelHeight = 24;
    private static readonly Brush Body = Frozen(Color.FromRgb(0x16, 0x16, 0x1D)), Unlit = Frozen(Color.FromRgb(0x2A, 0x2A, 0x32)), Text = Frozen(Color.FromArgb(0xBF, 0xE8, 0xE8, 0xEE));
    private static readonly Pen Edge = FrozenEdge();
    private LightLayout? layout;
    private IReadOnlyList<uint> colors = [];

    public LightLayout? Layout { get => layout; set { layout = value; InvalidateVisual(); } }
    /// <summary>0xRRGGBB for each LED, in the order of the device.</summary>
    public IReadOnlyList<uint> Colors { get => colors; set { colors = value; InvalidateVisual(); } }

    private static Brush Frozen(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }
    private static Pen FrozenEdge() { var pen = new Pen(Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)), 1); pen.Freeze(); return pen; }

    protected override void OnRender(DrawingContext dc)
    {
        if (layout is null || layout.Parts.Count == 0 || ActualWidth < 40 || ActualHeight < 60) return;
        var hasLabels = layout.Parts.Any(p => Caption(p.Shape, 1).Length > 0);
        const double pad = 14; // room for the glow
        var gaps = Gap * (layout.Parts.Count - 1);
        var height = Math.Min(ActualHeight - 2 * pad - (hasLabels ? LabelHeight : 0), (ActualWidth - 2 * pad - gaps) / layout.Parts.Sum(p => p.Aspect));
        if (height <= 0) return;
        var x = (ActualWidth - layout.Parts.Sum(p => p.Aspect) * height - gaps) / 2;
        var top = (ActualHeight - height - (hasLabels ? LabelHeight : 0)) / 2;
        var boxes = new List<Rect>();
        var fan = 0;
        foreach (var (shape, aspect) in layout.Parts)
        {
            var box = new Rect(x, top, aspect * height, height);
            boxes.Add(box);
            x += box.Width + Gap;
            if (shape is LightShape.Fan or LightShape.Pump) dc.DrawEllipse(Body, Edge, Middle(box), height / 2, height / 2);
            else dc.DrawRoundedRectangle(Body, Edge, box, Math.Min(18, height / 5), Math.Min(18, height / 5));
            if (shape is LightShape.Fan or LightShape.SquareFan) fan++;
            if (Caption(shape, fan) is { Length: > 0 } name)
            {
                var label = new FormattedText(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 12, Text, VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = TextAlignment.Center };
                dc.DrawText(label, new Point(Middle(box).X, box.Bottom + 8));
            }
        }
        // All the glows first, so that none covers a neighbour.
        var size = Math.Clamp(height / 26, 2.5, 6);
        var lights = layout.Lights.Select((l, i) => (At: new Point(boxes[l.Part].X + l.X * boxes[l.Part].Width, boxes[l.Part].Y + l.Y * height), Color: i < colors.Count ? colors[i] : 0)).ToList();
        var brushes = new Dictionary<uint, (Brush Light, Brush Glow)>();
        foreach (var color in lights.Select(l => l.Color).Distinct().Where(IsLit)) brushes[color] = Brushes(color);
        foreach (var (at, color) in lights) if (brushes.TryGetValue(color, out var brush)) dc.DrawEllipse(brush.Glow, null, at, size * 3.4, size * 3.4);
        foreach (var (at, color) in lights) dc.DrawEllipse(brushes.TryGetValue(color, out var brush) ? brush.Light : Unlit, null, at, size, size);
    }

    private static string Caption(LightShape shape, int number) => shape switch { LightShape.Fan or LightShape.SquareFan => $"Fan {number}", LightShape.Pump => "Pump", _ => "" };
    private static Point Middle(Rect box) => new(box.X + box.Width / 2, box.Y + box.Height / 2);
    private static bool IsLit(uint c) => (c >> 16 & 255) + (c >> 8 & 255) + (c & 255) > 24;

    private static (Brush, Brush) Brushes(uint c)
    {
        Color Fade(byte alpha) => Color.FromArgb(alpha, (byte)(c >> 16), (byte)(c >> 8), (byte)c);
        var glow = new RadialGradientBrush([new(Fade(0x90), 0.2), new(Fade(0x38), 0.55), new(Fade(0), 1)]);
        glow.Freeze();
        return (Frozen(Fade(255)), glow);
    }
}
