using System.Windows;
using Forms = System.Windows.Forms;

namespace LAdvancedConnect.Core;

/// <summary>The icon next to the clock, for when the window is closed and the program goes on.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private bool explained;

    public TrayIcon(Action open, Action exit)
    {
        var menu = new Forms.ContextMenuStrip();
        var first = menu.Items.Add("Open L-Advanced-Connect", null, (_, _) => open());
        first.Font = new System.Drawing.Font(first.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Close completely", null, (_, _) => exit());
        using var picture = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico")).Stream;
        icon = new() { Text = "L-Advanced-Connect", Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize), ContextMenuStrip = menu };
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        icon.BalloonTipClicked += (_, _) => open();
    }

    public bool IsVisible { get => icon.Visible; set => icon.Visible = value; }

    /// <summary>Once each time the program runs, because Windows may hide the icon.</summary>
    public void Explain()
    {
        if (explained) return;
        explained = true;
        icon.ShowBalloonTip(5000, "L-Advanced-Connect is still running", "Fans, lights and screens stay on. Right-click this icon to close completely.", Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
    }
}
