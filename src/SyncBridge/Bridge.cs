using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SyncBridge.Core;
using SyncBridge.Platform;

namespace SyncBridge;

/// <summary>Answers requests from the daisyUI page and turns service events into messages for it.</summary>
public sealed class Bridge
{
    const int MaxPlanRows = 5000;
    readonly SyncService svc;
    readonly UpdateChecker updates;
    readonly Func<string?, string?> browseFolder;
    readonly Action<AppSettings> onSettingsChanged;

    /// <summary>Sends a JSON message to the page (set by the window once WebView2 is ready).</summary>
    public Action<string>? Post { get; set; }

    bool pageReady;
    bool? aboutWaiting;
    UpdateResult? lastUpdate;

    public Bridge(SyncService svc, UpdateChecker updates, Func<string?, string?> browseFolder, Action<AppSettings> onSettingsChanged)
    {
        this.svc = svc;
        this.updates = updates;
        this.browseFolder = browseFolder;
        this.onSettingsChanged = onSettingsChanged;
        svc.RuntimeChanged += rt => Emit("runtime", rt);
        svc.JobsChanged += () => Emit("jobs", JobsDto());
        svc.RunFinished += rec => { Emit("runFinished", rec); Emit("history", svc.History.Take(300).ToList()); };
    }

    public void Emit(string evt, object? data)
    {
        var post = Post;
        if (post == null) return;
        try { post(JsonSerializer.Serialize(new { @event = evt, data }, Json.Options)); } catch { }
    }

    /// <summary>Opens the About box on the page, or as soon as the page has loaded.</summary>
    public void ShowAbout(bool checkForUpdates)
    {
        if (pageReady) Emit("about", new { check = checkForUpdates });
        else aboutWaiting = checkForUpdates;
    }

    public async Task<UpdateResult> CheckForUpdatesAsync()
    {
        lastUpdate = await Task.Run(updates.CheckAsync);
        Emit("update", lastUpdate);
        return lastUpdate;
    }

    public async Task<string> HandleAsync(string raw)
    {
        int id = 0;
        try
        {
            var msg = JsonNode.Parse(raw)!.AsObject();
            id = msg["id"]?.GetValue<int>() ?? 0;
            string cmd = msg["cmd"]?.GetValue<string>() ?? "";
            var args = msg["args"] as JsonObject ?? [];
            object? result = await DispatchAsync(cmd, args);
            return JsonSerializer.Serialize(new { id, ok = true, result }, Json.Options);
        }
        catch (Exception ex)
        {
            var inner = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : ex;
            return JsonSerializer.Serialize(new { id, ok = false, error = inner.Message }, Json.Options);
        }
    }

    async Task<object?> DispatchAsync(string cmd, JsonObject a)
    {
        string Str(string k) => a[k]?.GetValue<string>() ?? "";
        string? OptStr(string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s) ? s : null;

        switch (cmd)
        {
            case "init":
            {
                pageReady = true;
                bool? about = aboutWaiting;
                aboutWaiting = null;
                return new
                {
                    jobs = JobsDto(),
                    settings = svc.Settings,
                    history = svc.History.Take(300).ToList(),
                    runtimes = svc.Jobs.Select(j => svc.Runtime(j.Id)).Where(r => r.Activity != "Idle").ToList(),
                    version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "",
                    description = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? "",
                    dataFolder = svc.Store.Root,
                    update = lastUpdate,
                    about = about == null ? null : new { check = about.Value },
                };
            }
            case "checkUpdates":
                return await CheckForUpdatesAsync();
            case "openProject":
            {
                string url = OptStr("url") ?? UpdateChecker.ProjectUrl;
                if (!UpdateChecker.IsProjectUrl(url)) throw new InvalidOperationException("That isn't a SyncBridge page, so it wasn't opened.");
                Process.Start(new ProcessStartInfo(new Uri(url).AbsoluteUri) { UseShellExecute = true });
                return true;
            }

            case "saveJob":
            {
                var incoming = a["job"].Deserialize<SyncJob>(Json.Options) ?? throw new InvalidOperationException("No job was sent.");
                var job = Merge(incoming, OptStr("leftPassword"), OptStr("rightPassword"));
                svc.SaveJob(job);
                return JobsDto();
            }
            case "deleteJob":
                svc.DeleteJob(Str("id"));
                return JobsDto();
            case "duplicateJob":
            {
                var src = svc.Find(Str("id")) ?? throw new InvalidOperationException("That job no longer exists.");
                var copy = JsonSerializer.Deserialize<SyncJob>(JsonSerializer.Serialize(src, Json.Options), Json.Options)!;
                copy.Id = Guid.NewGuid().ToString("N")[..12];
                copy.Name = src.Name + " (copy)";
                copy.Enabled = false; // two jobs on the same folders shouldn't both start running on their own
                copy.CreatedUtc = DateTime.UtcNow; copy.LastRunUtc = null; copy.LastStatus = null; copy.LastMessage = null;
                svc.SaveJob(copy);
                return JobsDto();
            }
            case "moveJob":
                svc.MoveJob(Str("id"), a["delta"]?.GetValue<int>() ?? 0);
                return JobsDto();

            case "analyze":
            {
                var plan = await svc.AnalyzeAsync(Str("id"));
                return new
                {
                    actions = plan.Actions.Take(MaxPlanRows),
                    truncated = plan.Actions.Count > MaxPlanRows,
                    copyCount = plan.CopyCount, deleteCount = plan.DeleteCount, conflictCount = plan.ConflictCount,
                    copyBytes = plan.CopyBytes, leftFiles = plan.LeftFiles, rightFiles = plan.RightFiles,
                    warnings = plan.Warnings, exceedsSafety = plan.ExceedsSafety, safetyMessage = plan.SafetyMessage,
                };
            }
            case "sync":
            {
                string id = Str("id");
                bool force = a["force"]?.GetValue<bool>() ?? false;
                if (svc.IsBusy(id)) throw new InvalidOperationException("This job is already running.");
                _ = Task.Run(() => svc.RunAsync(id, "Manual", force));
                return true;
            }
            case "syncAll":
                foreach (var j in svc.Jobs.Where(j => j.Enabled && !svc.IsBusy(j.Id)).ToList())
                    _ = Task.Run(() => svc.RunAsync(j.Id, "Manual"));
                return true;
            case "cancel":
                svc.Cancel(Str("id"));
                return true;

            case "browse":
                return browseFolder(OptStr("initial"));
            case "testPath":
                return await TestPathAsync(Str("path"), OptStr("userName"), OptStr("password"), OptStr("jobId"), Str("side"));
            case "readLog":
            {
                var rec = svc.History.FirstOrDefault(h => h.Id == Str("runId"));
                if (rec?.LogFile == null || !File.Exists(rec.LogFile)) return "This log has been cleaned up (SyncBridge keeps the last 50 per job).";
                return await File.ReadAllTextAsync(rec.LogFile!);
            }
            case "openPath":
            {
                string p = Str("path");
                if (!await SyncService.ExistsAsync(p, timeoutSeconds: 5)) throw new InvalidOperationException($"Can't open {p}. It isn't reachable right now.");
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{p}\"") { UseShellExecute = true });
                return true;
            }
            case "saveSettings":
            {
                var s = a["settings"].Deserialize<AppSettings>(Json.Options) ?? new AppSettings();
                s.LastUpdateCheckUtc = svc.Settings.LastUpdateCheckUtc; // the page doesn't own this
                svc.SaveSettings(s);
                onSettingsChanged(s);
                return s;
            }
            default:
                throw new InvalidOperationException($"Unknown command '{cmd}'.");
        }
    }

    /// <summary>Takes the edited job from the page and keeps what the page doesn't own (saved passwords, run history).</summary>
    SyncJob Merge(SyncJob incoming, string? leftPw, string? rightPw)
    {
        incoming.Name = (incoming.Name ?? "").Trim();
        incoming.Left.Path = (incoming.Left.Path ?? "").Trim();
        incoming.Right.Path = (incoming.Right.Path ?? "").Trim();
        if (incoming.Name.Length == 0) throw new InvalidOperationException("Give the job a name.");
        if (incoming.Left.Path.Length == 0 || incoming.Right.Path.Length == 0) throw new InvalidOperationException("Choose both folders.");
        if (SyncService.Overlaps(incoming.Left.Path, incoming.Right.Path))
            throw new InvalidOperationException("The two folders overlap (one is inside the other). Pick two separate folders.");

        var existing = string.IsNullOrEmpty(incoming.Id) ? null : svc.Find(incoming.Id);
        if (existing == null)
        {
            if (string.IsNullOrEmpty(incoming.Id)) incoming.Id = Guid.NewGuid().ToString("N")[..12];
            incoming.CreatedUtc = DateTime.UtcNow;
            incoming.LastRunUtc = null; incoming.LastStatus = null; incoming.LastMessage = null;
        }
        else
        {
            incoming.CreatedUtc = existing.CreatedUtc;
            incoming.LastRunUtc = existing.LastRunUtc; incoming.LastStatus = existing.LastStatus; incoming.LastMessage = existing.LastMessage;
        }
        incoming.Left.ProtectedPassword = KeepPassword(incoming.Left, existing?.Left, leftPw);
        incoming.Right.ProtectedPassword = KeepPassword(incoming.Right, existing?.Right, rightPw);
        incoming.Filters.Exclude ??= []; incoming.Filters.Include ??= []; incoming.Schedule.Days ??= [];
        return incoming;
    }

    static string? KeepPassword(Endpoint now, Endpoint? before, string? typed)
    {
        if (string.IsNullOrWhiteSpace(now.UserName) || !now.IsNetworkPath) { now.UserName = null; return null; }
        if (!string.IsNullOrEmpty(typed)) return NetworkConnector.Protect(typed);
        return before?.ProtectedPassword;
    }

    async Task<object> TestPathAsync(string path, string? user, string? typedPw, string? jobId, string side)
    {
        path = path.Trim();
        if (path.Length == 0) return new { ok = false, message = "Enter a folder first." };
        try
        {
            var ep = new Endpoint { Path = path, UserName = user };
            if (ep.IsNetworkPath && !string.IsNullOrWhiteSpace(user))
            {
                var saved = jobId == null ? null : svc.Find(jobId);
                ep.ProtectedPassword = side == "left" ? saved?.Left.ProtectedPassword : saved?.Right.ProtectedPassword;
                await NetworkConnector.ConnectAsync(ep, CancellationToken.None, typedPw);
            }
            if (await SyncService.ExistsAsync(path))
            {
                int n = await Task.Run(() => { try { return Directory.EnumerateFileSystemEntries(path).Take(100_000).Count(); } catch { return -1; } });
                return n < 0
                    ? new { ok = false, message = "Found it, but Windows won't let SyncBridge read it. Check the folder's permissions." }
                    : new { ok = true, message = n == 0 ? "Reachable. The folder is empty." : $"Reachable. {n:N0} item{(n == 1 ? "" : "s")} at the top level." };
            }
            var parent = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(parent) && await SyncService.ExistsAsync(parent))
                return new { ok = true, message = "This folder doesn't exist yet. SyncBridge will create it on the first sync." };
            return new { ok = false, message = ep.IsNetworkPath
                ? "Can't reach this location. Check that the computer or NAS is on, and the share name is right."
                : "Can't find this folder. If it's on a removable drive, plug it in." };
        }
        catch (Exception ex) { return new { ok = false, message = ex.Message }; }
    }

    public List<JsonObject> JobsDto()
    {
        var now = DateTime.Now;
        return svc.Jobs.ToList().Select(j =>
        {
            var o = JsonSerializer.SerializeToNode(j, Json.Options)!.AsObject();
            foreach (var side in new[] { "left", "right" })
                (o[side] as JsonObject)?.Remove("protectedPassword");
            o["hasLeftPassword"] = !string.IsNullOrEmpty(j.Left.ProtectedPassword);
            o["hasRightPassword"] = !string.IsNullOrEmpty(j.Right.ProtectedPassword);
            o["scheduleText"] = ScheduleCalc.Describe(j.Schedule);
            o["nextRunLocal"] = Scheduler.NextRun(j, now) is { } n ? new DateTimeOffset(n).ToString("o") : null;
            o["lastRunLocal"] = j.LastRunUtc is { } l ? new DateTimeOffset(DateTime.SpecifyKind(l, DateTimeKind.Utc)).ToString("o") : null;
            return o;
        }).ToList();
    }
}
