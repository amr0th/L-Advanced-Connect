using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using LAdvancedConnect.Core;

namespace LAdvancedConnect.Controls;

/// <summary>Temperature/speed curve. Points are dragged; a fixed profile is one horizontal line.</summary>
public sealed class FanChart : FrameworkElement
{
    private const double Left = 46, Bottom = 28, Top = 10, Right = 16;
    private FanProfile? profile;
    private double? temperature;
    private int dragged = -1;

    public event Action? Edited;
    public FanProfile? Profile { get => profile; set { profile = value; InvalidateVisual(); } }
    public double? Temperature { get => temperature; set { temperature = value; InvalidateVisual(); } }

    private Point ToScreen(double t, double speed) => new(Left + t / 100 * (ActualWidth - Left - Right), Top + (100 - speed) / 100 * (ActualHeight - Top - Bottom));

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // receives the mouse everywhere
        var line = new Pen((Brush)FindResource("CardLine"), 1);
        for (var i = 0; i <= 100; i += 20)
        {
            dc.DrawLine(line, ToScreen(0, i), ToScreen(100, i));
            dc.DrawLine(line, ToScreen(i, 0), ToScreen(i, 100));
            Label(dc, $"{i}%", new Point(Left - 10, ToScreen(0, i).Y - 9), TextAlignment.Right);
            Label(dc, $"{i}°", new Point(ToScreen(i, 0).X, ActualHeight - Bottom + 8), TextAlignment.Center);
        }
        if (profile is null) return;
        var accent = (Brush)FindResource("Cerulean");
        var pen = new Pen(accent, 2);
        if (profile.Fixed) dc.DrawLine(pen, ToScreen(0, profile.FixedPercent), ToScreen(100, profile.FixedPercent));
        else if (profile.Points.Count > 0)
        {
            var points = profile.Points.Select(p => ToScreen(p[0], p[1])).ToList();
            points.Insert(0, ToScreen(0, profile.Points[0][1]));
            points.Add(ToScreen(100, profile.Points[^1][1]));
            for (var i = 1; i < points.Count; i++) dc.DrawLine(pen, points[i - 1], points[i]);
            foreach (var p in points.Skip(1).SkipLast(1)) dc.DrawEllipse(Brushes.White, pen, p, 7, 7);
        }
        if (temperature is { } t)
        {
            var now = ToScreen(Math.Clamp(t, 0, 100), profile.SpeedAt(t));
            dc.DrawLine(new Pen((Brush)FindResource("Warning"), 1) { DashStyle = DashStyles.Dash }, new Point(now.X, Top), new Point(now.X, ActualHeight - Bottom));
            dc.DrawEllipse((Brush)FindResource("Warning"), null, now, 5, 5);
        }
    }

    private void Label(DrawingContext dc, string text, Point at, TextAlignment align) =>
        dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, (Brush)FindResource("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip) { TextAlignment = align }, at);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (profile is null) return;
        var mouse = e.GetPosition(this);
        dragged = profile.Fixed ? 0 : profile.Points.FindIndex(p => (ToScreen(p[0], p[1]) - mouse).Length < 16);
        if (dragged >= 0) { CaptureMouse(); Move(mouse); }
    }

    protected override void OnMouseMove(MouseEventArgs e) { if (dragged >= 0) Move(e.GetPosition(this)); }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (dragged >= 0) ReleaseMouseCapture(); }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (dragged < 0) return;
        dragged = -1;
        Edited?.Invoke();
    }

    private void Move(Point mouse)
    {
        var speed = Math.Round(Math.Clamp(100 - (mouse.Y - Top) / (ActualHeight - Top - Bottom) * 100, 0, 100));
        if (profile!.Fixed) profile.FixedPercent = (int)speed;
        else
        {
            // A point stays between its neighbours, so the curve remains sorted.
            double low = dragged > 0 ? profile.Points[dragged - 1][0] + 1 : 0, high = dragged < profile.Points.Count - 1 ? profile.Points[dragged + 1][0] - 1 : 100;
            profile.Points[dragged] = [Math.Round(Math.Clamp((mouse.X - Left) / (ActualWidth - Left - Right) * 100, low, high)), speed];
        }
        InvalidateVisual();
    }
}
