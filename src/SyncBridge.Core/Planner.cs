using System.Text.Json.Serialization;

namespace SyncBridge.Core;

[JsonConverter(typeof(JsonStringEnumConverter<ActionKind>))]
public enum ActionKind
{
    CreateDirRight, CreateDirLeft,
    CopyToRight, CopyToLeft,
    DeleteRight, DeleteLeft,
    DeleteDirRight, DeleteDirLeft,
    Skip,
}

public sealed record SyncAction(ActionKind Kind, string Path, string Reason, long Size, bool IsConflict = false)
{
    public bool IsDelete => Kind is ActionKind.DeleteLeft or ActionKind.DeleteRight or ActionKind.DeleteDirLeft or ActionKind.DeleteDirRight;
    public bool IsCopy => Kind is ActionKind.CopyToLeft or ActionKind.CopyToRight;
}

public sealed class SyncPlan
{
    public List<SyncAction> Actions { get; } = [];
    public List<string> Warnings { get; } = [];
    [JsonIgnore] public ScanResult Left { get; init; } = new();
    [JsonIgnore] public ScanResult Right { get; init; } = new();
    public int LeftFiles { get; init; }
    public int RightFiles { get; init; }
    public bool ExceedsSafety { get; set; }
    public string? SafetyMessage { get; set; }
    /// <summary>Same limit, but also for folders with fewer than 10 files. Only automatic runs stop for it.</summary>
    public string? AutomaticSafetyMessage { get; set; }

    public int CopyCount => Actions.Count(a => a.IsCopy);
    public int DeleteCount => Actions.Count(a => a.Kind is ActionKind.DeleteLeft or ActionKind.DeleteRight);
    public int SkipCount => Actions.Count(a => a.Kind == ActionKind.Skip);
    public int ConflictCount => Actions.Count(a => a.IsConflict);
    public long CopyBytes => Actions.Where(a => a.IsCopy).Sum(a => a.Size);
    public bool HasWork => Actions.Any(a => a.Kind != ActionKind.Skip);
}

public static class Planner
{
    public static readonly TimeSpan TimeTolerance = TimeSpan.FromSeconds(2);

    public static bool SameTime(DateTime a, DateTime b) => (a - b).Duration() <= TimeTolerance;

    /// <summary>
    /// Decides what to do. Pure: no file access except through <paramref name="sameContent"/>,
    /// which is asked only when sizes match, times differ and the job compares contents.
    /// </summary>
    public static SyncPlan Plan(SyncJob job, ScanResult left, ScanResult right, SyncState? state, Func<string, bool>? sameContent = null)
    {
        if (state != null && !(PathsEqual(state.LeftPath, job.Left.Path) && PathsEqual(state.RightPath, job.Right.Path)))
            state = null; // the job now points somewhere else; old history doesn't apply

        var plan = new SyncPlan
        {
            Left = left,
            Right = right,
            LeftFiles = left.Entries.Values.Count(e => !e.IsDir),
            RightFiles = right.Entries.Values.Count(e => !e.IsDir),
        };
        plan.Warnings.AddRange(left.Errors.Select(e => "Left: " + e));
        plan.Warnings.AddRange(right.Errors.Select(e => "Right: " + e));

        bool Same(FileEntry a, FileEntry b)
        {
            if (a.Size != b.Size) return false;
            if (SameTime(a.MtimeUtc, b.MtimeUtc)) return true;
            return job.CompareContents && sameContent != null && sameContent(a.Path);
        }

        var paths = new SortedSet<string>(left.Entries.Keys, StringComparer.OrdinalIgnoreCase);
        paths.UnionWith(right.Entries.Keys);

        foreach (var p in paths)
        {
            // Never touch anything inside a folder we couldn't read on either side.
            if (UnderAny(p, left.Unreadable) || UnderAny(p, right.Unreadable)) continue;

            left.Entries.TryGetValue(p, out var l);
            right.Entries.TryGetValue(p, out var r);

            if (l != null && r != null && l.IsDir != r.IsDir)
            {
                plan.Actions.Add(new SyncAction(ActionKind.Skip, p, "A file on one side has the same name as a folder on the other", 0, true));
                continue;
            }

            if (job.Mode == SyncMode.TwoWay)
            {
                StateEntry? st = null;
                state?.Entries.TryGetValue(p, out st);
                PlanTwoWay(plan, p, l, r, st, Same);
            }
            else
            {
                PlanOneWay(plan, job.Mode, p, l, r, Same);
            }
        }

        Order(plan.Actions);
        CheckSafety(plan, job);
        return plan;
    }

    static void PlanOneWay(SyncPlan plan, SyncMode mode, string p, FileEntry? l, FileEntry? r, Func<FileEntry, FileEntry, bool> same)
    {
        if (l != null)
        {
            if (l.IsDir) { if (r == null) plan.Actions.Add(new(ActionKind.CreateDirRight, p, "New folder", 0)); return; }
            if (r == null) plan.Actions.Add(new(ActionKind.CopyToRight, p, "New file", l.Size));
            else if (!same(l, r))
                plan.Actions.Add(new(ActionKind.CopyToRight, p, r.MtimeUtc > l.MtimeUtc + TimeTolerance ? "Changed (right copy is newer, replacing it)" : "Changed", l.Size));
        }
        else if (r != null && mode == SyncMode.Mirror)
        {
            plan.Actions.Add(r.IsDir
                ? new(ActionKind.DeleteDirRight, p, "Not on the left", 0)
                : new(ActionKind.DeleteRight, p, "Not on the left", r.Size));
        }
    }

    static void PlanTwoWay(SyncPlan plan, string p, FileEntry? l, FileEntry? r, StateEntry? st, Func<FileEntry, FileEntry, bool> same)
    {
        bool LeftUnchanged() => st != null && l != null && (l.IsDir || (l.Size == st.Size && SameTime(l.MtimeUtc, st.LeftMtimeUtc)));
        bool RightUnchanged() => st != null && r != null && (r.IsDir || (r.Size == st.Size && SameTime(r.MtimeUtc, st.RightMtimeUtc)));

        if (l != null && r != null)
        {
            if (l.IsDir || same(l, r)) return;
            if (st != null && !st.IsDir)
            {
                bool lc = !LeftUnchanged(), rc = !RightUnchanged();
                if (lc && !rc) { plan.Actions.Add(new(ActionKind.CopyToRight, p, "Changed on the left", l.Size)); return; }
                if (rc && !lc) { plan.Actions.Add(new(ActionKind.CopyToLeft, p, "Changed on the right", r.Size)); return; }
            }
            // Changed on both sides, or no history yet: the newer file wins (the other is archived).
            string why = st == null ? "Different on each side, no sync history" : "Changed on both sides";
            if (l.MtimeUtc >= r.MtimeUtc) plan.Actions.Add(new(ActionKind.CopyToRight, p, why + " — left is newer", l.Size, true));
            else plan.Actions.Add(new(ActionKind.CopyToLeft, p, why + " — right is newer", r.Size, true));
            return;
        }

        if (l != null) // only on the left
        {
            if (st == null)
                plan.Actions.Add(l.IsDir ? new(ActionKind.CreateDirRight, p, "New folder", 0) : new(ActionKind.CopyToRight, p, "New file", l.Size));
            else if (l.IsDir)
                plan.Actions.Add(new(ActionKind.DeleteDirLeft, p, "Deleted on the right", 0));
            else if (LeftUnchanged())
                plan.Actions.Add(new(ActionKind.DeleteLeft, p, "Deleted on the right", l.Size));
            else
                plan.Actions.Add(new(ActionKind.CopyToRight, p, "Deleted on the right but changed on the left — keeping it", l.Size, true));
            return;
        }

        if (r != null) // only on the right
        {
            if (st == null)
                plan.Actions.Add(r.IsDir ? new(ActionKind.CreateDirLeft, p, "New folder", 0) : new(ActionKind.CopyToLeft, p, "New file", r.Size));
            else if (r.IsDir)
                plan.Actions.Add(new(ActionKind.DeleteDirRight, p, "Deleted on the left", 0));
            else if (RightUnchanged())
                plan.Actions.Add(new(ActionKind.DeleteRight, p, "Deleted on the left", r.Size));
            else
                plan.Actions.Add(new(ActionKind.CopyToLeft, p, "Deleted on the left but changed on the right — keeping it", r.Size, true));
        }
    }

    /// <summary>Folders first (shallow to deep), then copies, then file deletes, then folder deletes (deep to shallow).</summary>
    static void Order(List<SyncAction> actions)
    {
        static int Rank(ActionKind k) => k switch
        {
            ActionKind.CreateDirLeft or ActionKind.CreateDirRight => 0,
            ActionKind.CopyToLeft or ActionKind.CopyToRight => 1,
            ActionKind.DeleteLeft or ActionKind.DeleteRight => 2,
            ActionKind.DeleteDirLeft or ActionKind.DeleteDirRight => 3,
            _ => 4,
        };
        static int Depth(string p) => p.Count(c => c == '/');
        var sorted = actions
            .OrderBy(a => Rank(a.Kind))
            .ThenBy(a => Rank(a.Kind) == 3 ? -Depth(a.Path) : Depth(a.Path))
            .ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        actions.Clear();
        actions.AddRange(sorted);
    }

    static void CheckSafety(SyncPlan plan, SyncJob job)
    {
        int delL = plan.Actions.Count(a => a.Kind == ActionKind.DeleteLeft);
        int delR = plan.Actions.Count(a => a.Kind == ActionKind.DeleteRight);
        string? Check(int del, int total, string side, int minFiles)
        {
            if (total < minFiles || del == 0) return null;
            int pct = (int)Math.Round(del * 100.0 / total);
            return pct > job.SafetyDeletePercent ? $"This would delete {del:N0} of {total:N0} files ({pct}%) on the {side}." : null;
        }
        string? Message(int minFiles)
        {
            var msg = Check(delL, plan.LeftFiles, "left", minFiles) ?? Check(delR, plan.RightFiles, "right", minFiles);
            return msg == null ? null : msg + " Scheduled runs will wait until you review and run it yourself.";
        }
        plan.SafetyMessage = Message(minFiles: 10);
        plan.ExceedsSafety = plan.SafetyMessage != null;
        plan.AutomaticSafetyMessage = Message(minFiles: 1);
    }

    static bool UnderAny(string path, List<string> folders) =>
        folders.Count > 0 && folders.Any(f => path.Equals(f, StringComparison.OrdinalIgnoreCase) || path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase));

    public static bool PathsEqual(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    static string Normalize(string p) => p.Replace('/', '\\').TrimEnd('\\');
}
