using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace LAdvancedConnect.Controls;

/// <summary>A small fan that turns as fast as the real one is running, for its size, and the speed in RPM, which glides to each new value.</summary>
public sealed class FanSpeed : StackPanel
{
    private const double Tick = 0.04, RpmPerTurn = 1500; // on the screen, 1500 RPM is one turn a second
    private static readonly List<FanSpeed> Shown = [];
    private static readonly DispatcherTimer Timer = Create();
    private static readonly Geometry Blades = Geometry.Parse("M0,-1.5 C-1,-5 1,-9 5,-8.5 C6,-5 4,-2 1.5,0 Z M1.43,-0.46 C4.45,-2.5 8.87,-1.83 9.63,2.13 C6.61,4.16 3.14,3.19 0.46,1.43 Z M0.88,1.21 C3.75,3.46 4.48,7.87 0.95,9.82 C-1.91,7.57 -2.06,3.97 -1.21,0.88 Z M-0.88,1.21 C-2.13,4.64 -6.1,6.69 -9.04,3.94 C-7.79,0.52 -4.41,-0.74 -1.21,-0.88 Z M-1.43,-0.46 C-5.07,-0.59 -8.25,-3.73 -6.54,-7.38 C-2.9,-7.26 -0.67,-4.43 0.46,-1.43 Z");
    private readonly RotateTransform turn = new();
    private readonly Path rotor;
    private readonly TextBlock text = new() { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Text = "—" };
    private double? rpm;
    private double shown;

    public FanSpeed()
    {
        Orientation = Orientation.Horizontal;
        rotor = new Path { Data = Blades, RenderTransform = turn, Opacity = 0.35 };
        rotor.SetResourceReference(Shape.FillProperty, "Cerulean");
        var box = new Canvas { Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Canvas.SetLeft(rotor, 10);
        Canvas.SetTop(rotor, 10);
        box.Children.Add(rotor);
        Children.Add(box);
        Children.Add(text);
        Loaded += (_, _) => { if (!Shown.Contains(this)) Shown.Add(this); Timer.Start(); };
        Unloaded += (_, _) => { Shown.Remove(this); if (Shown.Count == 0) Timer.Stop(); };
    }

    /// <summary>Null when the speed is not known.</summary>
    public double? Rpm
    {
        get => rpm;
        set
        {
            var first = rpm is null || !SystemParameters.ClientAreaAnimation; // Windows can be set to show no animations
            rpm = value;
            rotor.Opacity = value > 0 ? 1 : 0.35;
            if (first || value is null) { shown = value ?? 0; Write(); }
        }
    }

    private void Write() => text.Text = rpm is null ? "—" : $"{shown:F0} RPM";

    private static DispatcherTimer Create()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(Tick) };
        timer.Tick += (_, _) => { foreach (var fan in Shown) fan.Step(); };
        return timer;
    }

    private void Step()
    {
        if (!SystemParameters.ClientAreaAnimation || !IsVisible || Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;
        if (rpm is { } target && shown != target)
        {
            shown = Math.Abs(target - shown) < 1 ? target : shown + (target - shown) * 0.12;
            Write();
        }
        if (shown > 0) turn.Angle = (turn.Angle + shown / RpmPerTurn * 360 * Tick) % 360;
    }
}

/// <summary>Several speeds side by side. The fans keep turning when the values change.</summary>
public sealed class FanStrip : WrapPanel
{
    public void Set(IReadOnlyList<(string Label, double? Rpm)> values)
    {
        while (Children.Count > values.Count) Children.RemoveAt(Children.Count - 1);
        for (var i = 0; i < values.Count; i++)
        {
            if (i == Children.Count)
            {
                var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 20, 4), Children = { label, new FanSpeed() } });
            }
            var item = (StackPanel)Children[i];
            var name = (TextBlock)item.Children[0];
            name.Text = values[i].Label;
            name.Margin = new Thickness(0, 0, values[i].Label.Length > 0 ? 8 : 0, 0);
            ((FanSpeed)item.Children[1]).Rpm = values[i].Rpm;
        }
    }
}
