using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Controls;

/// <summary>Round load gauge.</summary>
public sealed class Ring : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double?), typeof(Ring), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Brush), typeof(Ring), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Color { get => (Brush)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = Math.Min(center.X, center.Y) - 6;
        if (radius <= 0) return;
        dc.DrawEllipse(null, new Pen((Brush)FindResource("ProgressTrack"), 11), center, radius, radius);
        if (Value > 0.5) dc.DrawGeometry(null, new Pen(Color, 11) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, ScreenArt.Arc(center, radius, Value.Value));
        var text = new FormattedText(Value is { } v ? $"{v:F0}%" : "—", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), radius * 0.45, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }
}
