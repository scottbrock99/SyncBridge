namespace SyncBridge.Core;

/// <summary>
/// Runs jobs automatically: timed schedules, at startup, when both sides become reachable,
/// and shortly after files change (real-time).
/// </summary>
public sealed class Scheduler : IDisposable
{
    readonly SyncService svc;
    readonly Dictionary<string, List<FileSystemWatcher>> watchers = [];
    readonly Dictionary<string, DateTime> pendingChanges = [];
    /// <summary>Changes seen during a run or just after it, by job. Null path = the watcher lost track of what changed.</summary>
    readonly Dictionary<string, Dictionary<(bool left, string? path), DateTime>> unsorted = [];
    readonly Dictionary<string, bool> wasReachable = [];
    readonly object gate = new();
    Timer? timer;
    DateTime lastReachCheck = DateTime.MinValue;
    int ticking;

    public event Action<string>? Error;

    public Scheduler(SyncService svc)
    {
        this.svc = svc;
        svc.JobsChanged += RefreshWatchersIfChanged;
    }

    public void Start()
    {
        RefreshWatchers();
        timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        // Give the network and mapped drives a moment to come up after logon before "at startup" jobs run.
        _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ =>
        {
            if (svc.Settings.SchedulesPaused) return;
            foreach (var j in svc.Jobs.Where(j => j.Enabled && j.Schedule.OnStartup).ToList())
                Launch(j, "Startup");
        });
    }

    /// <summary>When the job will next run on its timed schedule (local time), or null.</summary>
    public static DateTime? NextRun(SyncJob job, DateTime nowLocal)
    {
        if (!job.Enabled || job.Schedule.Kind == ScheduleKind.Manual) return null;
        var baseline = (job.LastRunUtc ?? job.CreatedUtc).ToLocalTime();
        return ScheduleCalc.NextRun(job.Schedule, baseline, nowLocal);
    }

    void Tick()
    {
        if (Interlocked.Exchange(ref ticking, 1) == 1) return;
        try
        {
            if (svc.Settings.SchedulesPaused) return;
            var now = DateTime.Now;
            var jobs = svc.Jobs.Where(j => j.Enabled).ToList();

            foreach (var job in jobs)
            {
                if (svc.IsBusy(job.Id)) continue;

                if (NextRun(job, now) is { } next && next <= now)
                {
                    Launch(job, "Schedule");
                    continue;
                }

                if (job.Schedule.RealTime)
                {
                    SortChangesSeenDuringRun(job);
                    DateTime changed;
                    lock (gate) { if (!pendingChanges.TryGetValue(job.Id, out changed)) continue; }
                    if ((DateTime.UtcNow - changed).TotalSeconds >= Math.Max(3, job.Schedule.RealTimeDelaySeconds))
                    {
                        lock (gate) pendingChanges.Remove(job.Id);
                        Launch(job, "File change");
                    }
                }
            }

            // Reachability checks touch the network, so only once a minute.
            if ((DateTime.UtcNow - lastReachCheck).TotalSeconds >= 60)
            {
                lastReachCheck = DateTime.UtcNow;
                foreach (var job in jobs.Where(j => j.Schedule.WhenAvailable || j.Schedule.RealTime))
                    _ = CheckReachableAsync(job);
            }
        }
        catch (Exception ex) { Error?.Invoke("Scheduler: " + ex.Message); }
        finally { Interlocked.Exchange(ref ticking, 0); }
    }

    async Task CheckReachableAsync(SyncJob job)
    {
        bool reach = await SyncService.ExistsAsync(job.Left.Path) && await SyncService.ExistsAsync(job.Right.Path);
        bool was;
        lock (gate) { was = wasReachable.GetValueOrDefault(job.Id, true); wasReachable[job.Id] = reach; }
        if (reach && !was)
        {
            if (job.Schedule.RealTime) RefreshWatchers();
            if (job.Schedule.WhenAvailable && !svc.IsBusy(job.Id) && !svc.Settings.SchedulesPaused) Launch(job, "Became available");
        }
    }

    void Launch(SyncJob job, string trigger) => _ = Task.Run(async () =>
    {
        try { await svc.RunAsync(job.Id, trigger); }
        catch (Exception ex) { Error?.Invoke($"{job.Name}: {ex.Message}"); }
    });

    // ---------- real-time watchers ----------

    string watchSignature = "";

    /// <summary>Rebuilds the folder watchers, but only if the set of real-time jobs or their folders changed.</summary>
    void RefreshWatchersIfChanged()
    {
        var sig = string.Join("|", svc.Jobs.Where(j => j.Enabled && j.Schedule.RealTime)
            .Select(j => $"{j.Id}>{j.Mode}>{j.Left.Path}>{j.Right.Path}"));
        lock (gate) { if (sig == watchSignature) return; }
        RefreshWatchers();
    }

    public void RefreshWatchers()
    {
        lock (gate)
        {
            watchSignature = string.Join("|", svc.Jobs.Where(j => j.Enabled && j.Schedule.RealTime)
                .Select(j => $"{j.Id}>{j.Mode}>{j.Left.Path}>{j.Right.Path}"));
            foreach (var list in watchers.Values) foreach (var w in list) w.Dispose();
            watchers.Clear();
            foreach (var job in svc.Jobs.Where(j => j.Enabled && j.Schedule.RealTime))
            {
                var list = new List<FileSystemWatcher>();
                TryWatch(job, left: true, list);
                if (job.Mode == SyncMode.TwoWay) TryWatch(job, left: false, list);
                watchers[job.Id] = list;
            }
        }
    }

    void TryWatch(SyncJob job, bool left, List<FileSystemWatcher> list)
    {
        string path = left ? job.Left.Path : job.Right.Path;
        try
        {
            if (!Directory.Exists(path)) return;
            var w = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            string id = job.Id;
            FileSystemEventHandler onChange = (_, e) => Changed(id, left, e.Name);
            w.Created += onChange; w.Changed += onChange; w.Deleted += onChange;
            w.Renamed += (_, e) => { Changed(id, left, e.OldName); Changed(id, left, e.Name); };
            w.Error += (_, _) => Changed(id, left, null); // buffer overflow etc: just sync
            w.EnableRaisingEvents = true;
            list.Add(w);
        }
        catch (Exception ex) { Error?.Invoke($"Can't watch {path} for changes: {ex.Message}"); }
    }

    void Changed(string jobId, bool left, string? relName)
    {
        if (relName != null &&
            (relName.StartsWith(Scanner.ArchiveFolderName, StringComparison.OrdinalIgnoreCase) ||
             relName.EndsWith(Scanner.TempSuffix, StringComparison.OrdinalIgnoreCase)))
            return;
        lock (gate)
        {
            if (!JustRan(jobId)) { pendingChanges[jobId] = DateTime.UtcNow; return; }
            // Could be our own copying or someone else's change. Sort it out once the run is over.
            if (!unsorted.TryGetValue(jobId, out var seen)) unsorted[jobId] = seen = [];
            seen[(left, relName)] = DateTime.UtcNow;
        }
    }

    bool JustRan(string jobId) => svc.IsBusy(jobId) || (DateTime.UtcNow - svc.IdleSinceUtc(jobId)).TotalSeconds < 5;

    /// <summary>
    /// Of the changes seen during a run, keeps those the run didn't make itself: anything that no longer looks
    /// the way the run recorded it. Our own writes match the record, so they never start another run.
    /// </summary>
    void SortChangesSeenDuringRun(SyncJob job)
    {
        Dictionary<(bool left, string? path), DateTime>? seen;
        lock (gate) { if (JustRan(job.Id) || !unsorted.Remove(job.Id, out seen)) return; }

        var state = svc.Store.LoadState(job.Id);
        var others = seen.Where(c => c.Key.path == null || !MatchesRecord(job, state, c.Key.left, c.Key.path)).Select(c => c.Value).ToList();
        if (others.Count == 0) return;
        lock (gate)
        {
            var latest = others.Max();
            if (!pendingChanges.TryGetValue(job.Id, out var t) || t < latest) pendingChanges[job.Id] = latest;
        }
    }

    static bool MatchesRecord(SyncJob job, SyncState? state, bool left, string relName)
    {
        StateEntry? entry = null;
        state?.Entries.TryGetValue(relName.Replace('\\', '/'), out entry);
        try
        {
            string full = Scanner.ToFull(left ? job.Left.Path : job.Right.Path, relName);
            if (Directory.Exists(full)) return entry is { IsDir: true };
            var file = new FileInfo(full);
            if (!file.Exists) return entry == null;
            return entry is { IsDir: false } && entry.Size == file.Length &&
                   Planner.SameTime(file.LastWriteTimeUtc, left ? entry.LeftMtimeUtc : entry.RightMtimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        svc.JobsChanged -= RefreshWatchersIfChanged;
        timer?.Dispose();
        lock (gate) { foreach (var l in watchers.Values) foreach (var w in l) w.Dispose(); watchers.Clear(); }
    }
}
