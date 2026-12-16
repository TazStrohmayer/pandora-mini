using System;
using WF = System.Windows.Forms;

namespace PandoraMini;

/// <summary>Notification-area icon: left click shows or hides the player, right click for a menu.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly WF.NotifyIcon icon;
    readonly WF.ToolStripMenuItem playItem;

    public TrayIcon(Action toggleWindow, Action playPause, Action next, Action quit)
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Show / hide player", null, (_, _) => toggleWindow());
        playItem = new WF.ToolStripMenuItem("Play", null, (_, _) => playPause());
        menu.Items.Add(playItem);
        menu.Items.Add("Next song", null, (_, _) => next());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => quit());

        icon = new WF.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
            Text = "Pandora Mini",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == WF.MouseButtons.Left) toggleWindow();
        };
    }

    public void SetPlaying(bool playing) => playItem.Text = playing ? "Pause" : "Play";

    public void SetText(string text) => icon.Text = text.Length > 127 ? text[..127] : text;

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
    }
}
