namespace LAdvancedConnect.Core;

/// <summary>A screen with the 1CBE protocol. The pictures are drawn at Width × Height; the panel wants them PanelWidth × PanelHeight.</summary>
/// <param name="ThemeFolder">Name L-Connect 3 gives to its theme folder.</param>
public sealed record ScreenModel(DeviceKind Kind, string Name, int Width, int Height, string ThemeFolder, string ImportFolder)
{
    public static readonly ScreenModel Universal = new(DeviceKind.UniversalScreen, "Universal Screen 8.8\"", 1920, 480, "universal-screen-8.8-inch", "themes");
    public static readonly ScreenModel HydroShift = new(DeviceKind.HydroShift2, "HydroShift II LCD-C", 480, 480, "hydroshift-ii-lcd-c", "themes-hydroshift");

    public bool IsRound => Width == Height;
    public int PanelWidth => Math.Min(Width, Height);
    public int PanelHeight => Math.Max(Width, Height);
    public bool Accepts(ThemeFile theme) => (theme.Width, theme.Height) == (Width, Height) || (theme.Width, theme.Height) == (Height, Width);
}

public enum ScreenSource { Sensors, Clock, Themes, Picture }

/// <summary>What the user chose for one screen.</summary>
public sealed class ScreenOptions
{
    public int Brightness { get; set; } = 80;
    /// <summary>Degrees: 0, 90, 180 or 270. The long screen only uses 0 and 180.</summary>
    public int Turn { get; set; }
    public string? Image { get; set; }
    public string? Theme { get; set; }
    /// <summary>What the screen was showing, so it returns at the next start. Null after the user stops it.</summary>
    public ScreenSource? Playing { get; set; }
}
