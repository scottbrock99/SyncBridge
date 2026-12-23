using WinForms = System.Windows.Forms;

namespace SyncBridge;

/// <summary>The notification-area icon that keeps SyncBridge reachable while the window is closed.</summary>
public sealed class Tray : IDisposable
{
    readonly WinForms.NotifyIcon icon;
    readonly WinForms.ToolStripMenuItem pauseItem;

    public event Action? OpenRequested;
    public event Action? SyncAllRequested;
    public event Action<bool>? PauseToggled;
    public event Action? AboutRequested;
    public event Action? UpdatesRequested;
    public event Action? ExitRequested;

    public Tray(string iconPath)
    {
        var menu = new WinForms.ContextMenuStrip();
        var open = new WinForms.ToolStripMenuItem("Open SyncBridge", null, (_, _) => OpenRequested?.Invoke()) { Font = new System.Drawing.Font(WinForms.Control.DefaultFont, System.Drawing.FontStyle.Bold) };
        menu.Items.Add(open);
        menu.Items.Add(new WinForms.ToolStripMenuItem("Sync all jobs now", null, (_, _) => SyncAllRequested?.Invoke()));
        pauseItem = new WinForms.ToolStripMenuItem("Pause automatic runs", null, (_, _) => PauseToggled?.Invoke(!pauseItem!.Checked));
        menu.Items.Add(pauseItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Check for updates", null, (_, _) => UpdatesRequested?.Invoke()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("About SyncBridge", null, (_, _) => AboutRequested?.Invoke()));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke()));

        icon = new WinForms.NotifyIcon
        {
            Icon = File.Exists(iconPath) ? new System.Drawing.Icon(iconPath) : System.Drawing.SystemIcons.Application,
            Text = "SyncBridge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke(); };
        icon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke();
    }

    public void SetPaused(bool paused) => pauseItem.Checked = paused;

    public void SetBusy(string? text) => icon.Text = Truncate(text == null ? "SyncBridge" : "SyncBridge: " + text, 127);

    public void Notify(string title, string text, bool error = false) =>
        icon.ShowBalloonTip(5000, title, Truncate(text, 250), error ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";

    public void Dispose() { icon.Visible = false; icon.Dispose(); }
}
