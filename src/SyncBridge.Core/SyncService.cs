using System.Security.Cryptography;

namespace SyncBridge.Core;

/// <summary>Live status of a job, pushed to the UI.</summary>
public sealed class JobRuntime
{
    public string JobId { get; init; } = "";
    public string Activity { get; set; } = "Idle"; // Idle, Analyzing, Syncing
    public int Done { get; set; }
    public int Total { get; set; }
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }
    public string? Current { get; set; }
    internal CancellationTokenSource? Cts { get; set; }
    internal DateTime IdleSinceUtc { get; set; } = DateTime.MinValue;
}

public sealed class SyncService
{
    readonly object gate = new();
    readonly Dictionary<string, JobRuntime> runtimes = [];
    readonly Dictionary<string, SyncPlan> lastPlans = [];
    readonly Func<Endpoint, CancellationToken, Task>? connect;

    public DataStore Store { get; }
    public List<SyncJob> Jobs { get; }
    public AppSettings Settings { get; private set; }
    public List<RunRecord> History { get; }

    public event Action<JobRuntime>? RuntimeChanged;
    public event Action? JobsChanged;
    public event Action<RunRecord>? RunFinished;

    /// <param name="connect">Logs in to a network share before it's used (supplied by the Windows app).</param>
    public SyncService(DataStore store, Func<Endpoint, CancellationToken, Task>? connect = null)
    {
        Store = store;
        this.connect = connect;
        Jobs = store.LoadJobs();
        Settings = store.LoadSettings();
        History = store.LoadHistory();
    }

    // ---------- jobs & settings ----------

    public SyncJob? Find(string id) { lock (gate) return Jobs.FirstOrDefault(j => j.Id == id); }

    public void SaveJob(SyncJob job)
    {
        lock (gate)
        {
            int i = Jobs.FindIndex(j => j.Id == job.Id);
            if (i >= 0) Jobs[i] = job; else Jobs.Add(job);
            lastPlans.Remove(job.Id);
            Store.SaveJobs(Jobs);
        }
        JobsChanged?.Invoke();
    }

    public void DeleteJob(string id)
    {
        Cancel(id);
        lock (gate)
        {
            Jobs.RemoveAll(j => j.Id == id);
            Store.SaveJobs(Jobs);
            lastPlans.Remove(id);
        }
        Store.DeleteJobData(id);
        JobsChanged?.Invoke();
    }

    public void MoveJob(string id, int delta)
    {
        lock (gate)
        {
            int i = Jobs.FindIndex(j => j.Id == id), k = i + delta;
            if (i < 0 || k < 0 || k >= Jobs.Count) return;
            (Jobs[i], Jobs[k]) = (Jobs[k], Jobs[i]);
            Store.SaveJobs(Jobs);
        }
        JobsChanged?.Invoke();
    }

    public void SaveSettings(AppSettings s) { Settings = s; Store.SaveSettings(s); }

    public JobRuntime Runtime(string id)
    {
        lock (gate)
        {
            if (!runtimes.TryGetValue(id, out var r)) runtimes[id] = r = new JobRuntime { JobId = id };
            return r;
        }
    }

    public bool IsBusy(string id) => Runtime(id).Activity != "Idle";
    public bool AnyBusy { get { lock (gate) return runtimes.Values.Any(r => r.Activity != "Idle"); } }
    public DateTime IdleSinceUtc(string id) => Runtime(id).IdleSinceUtc;

    public void Cancel(string id) { try { Runtime(id).Cts?.Cancel(); } catch { } }

    // ---------- analyze / run ----------

    /// <summary>Scans both sides and returns what a sync would do, without changing anything.</summary>
    public async Task<SyncPlan> AnalyzeAsync(string id, CancellationToken ct = default)
    {
        var job = Find(id) ?? throw new InvalidOperationException("That job no longer exists.");
        var rt = Begin(id, "Analyzing", ct);
        try
        {
            var plan = await BuildPlanAsync(job, rt.Cts!.Token, null);
            lock (gate) lastPlans[id] = plan;
            return plan;
        }
        finally { End(rt); }
    }

    public SyncPlan? LastPlan(string id) { lock (gate) return lastPlans.GetValueOrDefault(id); }

    /// <summary>Runs a full sync. <paramref name="force"/> lets a manual run go ahead past the mass-delete safety check.</summary>
    public async Task<RunRecord> RunAsync(string id, string trigger, bool force = false)
    {
        var job = Find(id) ?? throw new InvalidOperationException("That job no longer exists.");
        var rec = new RunRecord { JobId = id, JobName = job.Name, Trigger = trigger, StartedUtc = DateTime.UtcNow };
        var lines = new List<string>();
        void Log(string s) { lock (lines) lines.Add($"{DateTime.Now:HH:mm:ss}  {s}"); }

        JobRuntime rt;
        try { rt = Begin(id, "Syncing", default); }
        catch (InvalidOperationException) { rec.Status = "Skipped"; rec.Message = "Already running"; return rec; }

        Log($"Job '{job.Name}' ({job.Mode}) started by {trigger}");
        Log($"Left:  {job.Left.Path}");
        Log($"Right: {job.Right.Path}");
        try
        {
            var ct = rt.Cts!.Token;
            var plan = await BuildPlanAsync(job, ct, Log);
            foreach (var w in plan.Warnings) Log("WARNING " + w);
            rec.Conflicts = plan.ConflictCount;
            Log($"Plan: {plan.CopyCount} to copy ({FormatBytes(plan.CopyBytes)}), {plan.DeleteCount} to delete, {plan.ConflictCount} conflicts");

            foreach (var a in plan.Actions.Where(a => a.Kind == ActionKind.Skip)) Log($"SKIPPED {a.Path} ({a.Reason})");
            string skipped = plan.SkipCount == 0 ? "" : $"{plan.SkipCount} item{(plan.SkipCount == 1 ? "" : "s")} skipped (a file on one side has the same name as a folder on the other)";

            // Anything that isn't a click by the user counts as automatic.
            var stop = trigger == "Manual" ? plan.SafetyMessage : plan.AutomaticSafetyMessage;
            if (stop != null && !force)
            {
                rec.Status = "NeedsReview";
                rec.Message = stop;
                Log("STOPPED " + rec.Message);
                lock (gate) lastPlans[id] = plan;
            }
            else if (!plan.HasWork)
            {
                rec.Status = plan.Warnings.Count > 0 || skipped != "" ? "Warnings" : "NothingToDo";
                rec.Message = skipped != "" ? "Nothing copied, " + skipped + (plan.Warnings.Count > 0 ? $", {plan.Warnings.Count} warning(s)" : "")
                    : plan.Warnings.Count > 0 ? $"Already in sync, with {plan.Warnings.Count} warning(s)" : "Already in sync";
                Store.SaveState(id, (await Executor.RunAsync(job, plan, Store.LoadState(id), ct: ct)).NewState);
                Log(rec.Message);
            }
            else
            {
                rt.Activity = "Syncing";
                var progress = new Progress<SyncProgress>(p =>
                {
                    rt.Done = p.Done; rt.Total = p.Total; rt.Current = p.Current; rt.BytesDone = p.BytesDone; rt.BytesTotal = p.BytesTotal;
                    RuntimeChanged?.Invoke(rt);
                });
                var oldState = Store.LoadState(id);
                var res = await Executor.RunAsync(job, plan, oldState, new ThrottledProgress(progress), Log, ct);
                Store.SaveState(id, res.NewState);
                rec.Copied = res.Copied; rec.Deleted = res.Deleted; rec.Bytes = res.Bytes; rec.Errors = res.Errors.Count;

                if (res.Cancelled) { rec.Status = "Cancelled"; rec.Message = $"Stopped — {res.Copied} copied, {res.Deleted} removed before stopping"; }
                else if (res.Errors.Count > 0) { rec.Status = "Warnings"; rec.Message = $"{res.Copied} copied, {res.Deleted} removed, {res.Errors.Count} error(s)"; }
                else { rec.Status = plan.Warnings.Count > 0 || skipped != "" ? "Warnings" : "Success"; rec.Message = $"{res.Copied} copied ({FormatBytes(res.Bytes)}), {res.Deleted} removed"; }
                if (skipped != "") rec.Message += ", " + skipped;
                Log(rec.Message);
            }

            if (job.UseArchive)
            {
                int purged = 0;
                try { purged += ArchiveCleaner.Purge(job.Left.Path, job.ArchiveDays); } catch { }
                try { purged += ArchiveCleaner.Purge(job.Right.Path, job.ArchiveDays); } catch { }
                if (purged > 0) Log($"Removed {purged} archive snapshot(s) older than {job.ArchiveDays} days");
            }
        }
        catch (OperationCanceledException) { rec.Status = "Cancelled"; rec.Message = "Stopped"; Log("Stopped by user"); }
        catch (Exception ex) { rec.Status = "Failed"; rec.Message = ex.Message; rec.Errors++; Log("FAILED " + ex.Message); }
        finally
        {
            rec.EndedUtc = DateTime.UtcNow;
            Log($"Finished: {rec.Status} in {(rec.EndedUtc - rec.StartedUtc).TotalSeconds:0.0}s");
            try { rec.LogFile = Store.WriteLog(id, rec.StartedUtc.ToLocalTime(), lines); } catch { }
            Finish(job.Id, rec);
            End(rt);
        }
        return rec;
    }

    async Task<SyncPlan> BuildPlanAsync(SyncJob job, CancellationToken ct, Action<string>? log)
    {
        if (string.IsNullOrWhiteSpace(job.Left.Path) || string.IsNullOrWhiteSpace(job.Right.Path))
            throw new InvalidOperationException("Both the left and right folders need to be set.");
        if (Overlaps(job.Left.Path, job.Right.Path))
            throw new InvalidOperationException("The left and right folders overlap (one is inside the other). Pick two separate folders.");

        if (connect != null)
        {
            if (job.Left.IsNetworkPath) await connect(job.Left, ct);
            if (job.Right.IsNetworkPath) await connect(job.Right, ct);
        }

        var state = Store.LoadState(job.Id);
        bool hasHistory = state != null && state.Entries.Count > 0;
        await EnsureRootAsync(job.Left, "left", mustExist: job.Mode != SyncMode.TwoWay || hasHistory, ct);
        await EnsureRootAsync(job.Right, "right", mustExist: job.Mode == SyncMode.TwoWay && hasHistory, ct);

        log?.Invoke("Scanning both sides…");
        var scans = await Task.WhenAll(
            Task.Run(() => Scanner.Scan(job.Left.Path, job.Filters, ct), ct),
            Task.Run(() => Scanner.Scan(job.Right.Path, job.Filters, ct), ct));
        log?.Invoke($"Left: {scans[0].Entries.Count:N0} items, right: {scans[1].Entries.Count:N0} items");

        Func<string, bool>? same = job.CompareContents
            ? rel => FilesEqual(Scanner.ToFull(job.Left.Path, rel), Scanner.ToFull(job.Right.Path, rel), ct)
            : null;
        return Planner.Plan(job, scans[0], scans[1], state, same);
    }

    static async Task EnsureRootAsync(Endpoint ep, string side, bool mustExist, CancellationToken ct)
    {
        if (await ExistsAsync(ep.Path, ct)) return;
        if (mustExist)
            throw new DirectoryNotFoundException($"The {side} folder isn't reachable: {ep.Path}. If it's a drive or NAS, make sure it's connected and turned on.");
        try { Directory.CreateDirectory(ep.Path); }
        catch (Exception ex) { throw new DirectoryNotFoundException($"The {side} folder doesn't exist and couldn't be created: {ep.Path} ({ex.Message})"); }
    }

    /// <summary>Directory.Exists with a time limit, because an offline network path can hang for a long time.</summary>
    public static async Task<bool> ExistsAsync(string path, CancellationToken ct = default, int timeoutSeconds = 10)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try { return await Task.Run(() => Directory.Exists(path), ct).WaitAsync(TimeSpan.FromSeconds(timeoutSeconds), ct); }
        catch (TimeoutException) { return false; }
    }

    public static bool Overlaps(string a, string b)
    {
        string na = Norm(a), nb = Norm(b);
        return na.Equals(nb, StringComparison.OrdinalIgnoreCase)
            || na.StartsWith(nb + "\\", StringComparison.OrdinalIgnoreCase)
            || nb.StartsWith(na + "\\", StringComparison.OrdinalIgnoreCase);
        static string Norm(string p)
        {
            try { if (!p.StartsWith(@"\\") && !p.StartsWith("//")) p = Path.GetFullPath(p); } catch { }
            return p.Replace('/', '\\').TrimEnd('\\');
        }
    }

    static bool FilesEqual(string a, string b, CancellationToken ct)
    {
        try
        {
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            if (fa.Length != fb.Length) return false;
            var ha = SHA256.HashData(fa); ct.ThrowIfCancellationRequested();
            var hb = SHA256.HashData(fb);
            return ha.AsSpan().SequenceEqual(hb);
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    JobRuntime Begin(string id, string activity, CancellationToken outer)
    {
        var rt = Runtime(id);
        lock (gate)
        {
            if (rt.Activity != "Idle") throw new InvalidOperationException("This job is already running.");
            rt.Activity = activity; rt.Done = rt.Total = 0; rt.BytesDone = rt.BytesTotal = 0; rt.Current = null;
            rt.Cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
        }
        RuntimeChanged?.Invoke(rt);
        return rt;
    }

    void End(JobRuntime rt)
    {
        lock (gate) { rt.Activity = "Idle"; rt.Current = null; rt.Cts?.Dispose(); rt.Cts = null; rt.IdleSinceUtc = DateTime.UtcNow; }
        RuntimeChanged?.Invoke(rt);
    }

    void Finish(string jobId, RunRecord rec)
    {
        lock (gate)
        {
            var job = Jobs.FirstOrDefault(j => j.Id == jobId);
            if (job != null && rec.Status != "Skipped")
            {
                job.LastRunUtc = rec.StartedUtc; job.LastStatus = rec.Status; job.LastMessage = rec.Message;
                try { Store.SaveJobs(Jobs); } catch { }
            }
            History.Insert(0, rec);
            if (History.Count > 300) History.RemoveRange(300, History.Count - 300);
            try { Store.SaveHistory(History); } catch { }
        }
        RunFinished?.Invoke(rec);
        JobsChanged?.Invoke();
    }

    public static string FormatBytes(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.#} {u[i]}";
    }

    /// <summary>Passes on at most ~5 progress updates a second, plus the last one.</summary>
    sealed class ThrottledProgress(IProgress<SyncProgress> inner) : IProgress<SyncProgress>
    {
        long lastTicks;
        public void Report(SyncProgress value)
        {
            long now = Environment.TickCount64;
            if (value.Current == null || now - Interlocked.Read(ref lastTicks) >= 200)
            {
                Interlocked.Exchange(ref lastTicks, now);
                inner.Report(value);
            }
        }
    }
}
