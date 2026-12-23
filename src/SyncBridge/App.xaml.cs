using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using SyncBridge.Core;
using SyncBridge.Platform;

namespace SyncBridge;

public partial class App : Application
{
    SingleInstance? single;
    SyncService? svc;
    Scheduler? scheduler;
    Tray? tray;
    Bridge? bridge;
    MainWindow? window;
    DispatcherTimer? updateTimer;
    bool exiting;

    public static string DataDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SyncBridge");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) => { LogCrash(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => LogCrash(ex.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ex) => { LogCrash(ex.Exception); ex.SetObserved(); };

        single = new SingleInstance();
        if (!single.IsFirst)
        {
            SingleInstance.SendToRunning("show");
            Shutdown();
            return;
        }
        single.MessageReceived += _ => Dispatcher.BeginInvoke(ShowWindow);
        single.StartListening();

        svc = new SyncService(new DataStore(DataDir), (ep, ct) => NetworkConnector.ConnectAsync(ep, ct));
        StartupRegistration.Apply(svc.Settings.StartWithWindows);

        bridge = new Bridge(svc, new UpdateChecker(Assembly.GetExecutingAssembly().GetName().Version!), BrowseFolder, OnSettingsChanged);
        window = new MainWindow(bridge, svc);
        window.Closing += (_, ev) =>
        {
            if (exiting) return;
            ev.Cancel = true;
            if (svc.Settings.CloseToTray) { window.Hide(); ShowTrayHintOnce(); }
            else Dispatcher.BeginInvoke(QuitApp); // a window can't be closed again while it's still handling this close
        };

        tray = new Tray(Path.Combine(AppContext.BaseDirectory, "assets", "AppIcon.ico"));
        tray.OpenRequested += ShowWindow;
        tray.SyncAllRequested += () => { foreach (var j in svc.Jobs.Where(j => j.Enabled && !svc.IsBusy(j.Id)).ToList()) _ = Task.Run(() => svc.RunAsync(j.Id, "Manual")); };
        tray.PauseToggled += paused => { svc.Settings.SchedulesPaused = paused; svc.SaveSettings(svc.Settings); OnSettingsChanged(svc.Settings); bridge.Emit("settings", svc.Settings); };
        tray.AboutRequested += () => ShowAbout(checkForUpdates: false);
        tray.UpdatesRequested += () => ShowAbout(checkForUpdates: true);
        tray.ExitRequested += QuitApp;
        tray.SetPaused(svc.Settings.SchedulesPaused);

        svc.RuntimeChanged += _ => Dispatcher.BeginInvoke(UpdateTrayTip);
        svc.RunFinished += rec => Dispatcher.BeginInvoke(() =>
        {
            if (!svc.Settings.NotifyOnErrors) return;
            if (rec.Status == "Failed") tray.Notify($"{rec.JobName} failed", rec.Message, true);
            else if (rec.Status == "NeedsReview") tray.Notify($"{rec.JobName} needs review", rec.Message, true);
            else if (rec.Status == "Warnings" && rec.Trigger != "Manual") tray.Notify($"{rec.JobName} finished with problems", rec.Message, true);
        });

        scheduler = new Scheduler(svc);
        scheduler.Error += msg => LogLine(msg);
        scheduler.Start();

        // Looks every hour whether the daily check is due (it's off unless switched on in Settings).
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        updateTimer.Tick += async (_, _) => { updateTimer.Interval = TimeSpan.FromHours(1); await CheckForUpdatesQuietlyAsync(); };
        updateTimer.Start();

        bool toTray = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase)) || svc.Settings.StartMinimized;
        if (!toTray) ShowWindow();
    }

    void ShowWindow()
    {
        if (window == null) return;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    void ShowAbout(bool checkForUpdates)
    {
        ShowWindow();
        bridge?.ShowAbout(checkForUpdates);
    }

    async Task CheckForUpdatesQuietlyAsync()
    {
        if (svc == null || bridge == null || !UpdateChecker.IsDue(svc.Settings, DateTime.UtcNow)) return;
        svc.Settings.LastUpdateCheckUtc = DateTime.UtcNow; // before asking, so problems don't cause more than one try a day
        try { svc.SaveSettings(svc.Settings); } catch (Exception ex) { LogLine("Couldn't save settings: " + ex.Message); }
        var r = await bridge.CheckForUpdatesAsync();
        if (r.Status == UpdateStatus.Newer && !exiting) tray?.Notify("SyncBridge " + r.Version + " is available", "Click to open SyncBridge, then About for details.");
    }

    bool trayHintShown;
    void ShowTrayHintOnce()
    {
        if (trayHintShown) return;
        trayHintShown = true;
        tray?.Notify("SyncBridge is still running", "Scheduled jobs keep running from the tray. Right-click the icon to exit.");
    }

    void UpdateTrayTip()
    {
        if (svc == null || tray == null) return;
        var busy = svc.Jobs.Where(j => svc.IsBusy(j.Id)).Select(j => j.Name).ToList();
        tray.SetBusy(busy.Count == 0 ? null : busy.Count == 1 ? $"syncing {busy[0]}" : $"syncing {busy.Count} jobs");
    }

    void OnSettingsChanged(AppSettings s)
    {
        StartupRegistration.Apply(s.StartWithWindows);
        tray?.SetPaused(s.SchedulesPaused);
        window?.ApplyTheme(s.Theme);
    }

    string? BrowseFolder(string? initial)
    {
        return Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder" };
            try { if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial; } catch { }
            return dlg.ShowDialog(window) == true ? dlg.FolderName : null;
        });
    }

    void QuitApp()
    {
        if (svc != null && svc.AnyBusy)
        {
            ShowWindow();
            var r = MessageBox.Show(window!, "A job is still syncing. Stop it and exit?\n\nFiles already copied are kept; the rest will be copied next time.",
                "SyncBridge", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
            foreach (var j in svc.Jobs) svc.Cancel(j.Id);
            var until = DateTime.UtcNow.AddSeconds(8);
            while (svc.AnyBusy && DateTime.UtcNow < until) { Thread.Sleep(100); DoEvents(); }
        }
        exiting = true;
        updateTimer?.Stop();
        scheduler?.Dispose();
        tray?.Dispose();
        window?.Close();
        single?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        foreach (var j in svc?.Jobs ?? []) svc!.Cancel(j.Id);
        exiting = true;
        tray?.Dispose();
        base.OnSessionEnding(e);
    }

    static void DoEvents()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    static void LogCrash(Exception? ex) => LogLine("UNHANDLED " + ex);

    static void LogLine(string text)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "app.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
        }
        catch { }
    }
}
