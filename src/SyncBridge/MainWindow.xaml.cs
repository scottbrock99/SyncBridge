using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using SyncBridge.Core;

namespace SyncBridge;

public partial class MainWindow : Window
{
    const string Host = "app.syncbridge";
    readonly Bridge bridge;
    readonly SyncService svc;
    bool initStarted;

    public MainWindow(Bridge bridge, SyncService svc)
    {
        InitializeComponent();
        this.bridge = bridge;
        this.svc = svc;
        ApplyTheme(svc.Settings.Theme);
        // WebView2 needs a real window handle, so it starts the first time the window is shown.
        IsVisibleChanged += async (_, _) => { if (IsVisible && !initStarted) { initStarted = true; await InitWebAsync(); } };
        SourceInitialized += (_, _) => ApplyTitleBar(svc.Settings.Theme);
    }

    async Task InitWebAsync()
    {
        try
        {
            string userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SyncBridge", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;

            var s = core.Settings;
            s.AreDevToolsEnabled = Debugger.IsAttached;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsPasswordAutosaveEnabled = false;

            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
            // Only our own page may load; anything else (a stray link) opens in the normal browser.
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
                }
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { } };

            core.WebMessageReceived += async (_, e) =>
            {
                string raw;
                try { raw = e.TryGetWebMessageAsString(); } catch { return; }
                string reply = await bridge.HandleAsync(raw);
                Post(reply);
            };
            bridge.Post = Post;
            core.Navigate($"https://{Host}/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var r = MessageBox.Show(this,
                "SyncBridge needs the Microsoft Edge WebView2 Runtime, which is normally part of Windows 10 and 11 but is missing here.\n\nOpen the download page now?",
                "SyncBridge", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
            initStarted = false;
        }
    }

    void Post(string json)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Post(json)); return; }
        try { Web.CoreWebView2?.PostWebMessageAsString(json); } catch { }
    }

    public void ApplyTheme(string theme)
    {
        bool dark = theme == "dark";
        var bg = dark ? Color.FromRgb(0x17, 0x20, 0x26) : Color.FromRgb(0xF5, 0xF7, 0xF8);
        Background = new SolidColorBrush(bg);
        try { Web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(bg.R, bg.G, bg.B); } catch { }
        ApplyTitleBar(theme);
    }

    void ApplyTitleBar(string theme)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int on = theme == "dark" ? 1 : 0;
        try { DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int)); } catch { }
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
