namespace SyncBridge.Core;

public sealed record SyncProgress(int Done, int Total, string? Current, long BytesDone, long BytesTotal);

public sealed class RunResult
{
    public int Copied { get; set; }
    public int Deleted { get; set; }
    public int FoldersCreated { get; set; }
    public long Bytes { get; set; }
    public bool Cancelled { get; set; }
    public List<string> Errors { get; } = [];
    public SyncState NewState { get; set; } = new();
}

public static class Executor
{
    const int BufferSize = 1 << 20;

    public static async Task<RunResult> RunAsync(SyncJob job, SyncPlan plan, SyncState? oldState,
        IProgress<SyncProgress>? progress = null, Action<string>? log = null, CancellationToken ct = default)
    {
        var result = new RunResult();
        string leftRoot = job.Left.Path, rightRoot = job.Right.Path;
        var started = DateTime.Now;
        var leftArchive = job.UseArchive ? new RunArchive(leftRoot, started) : null;
        var rightArchive = job.UseArchive ? new RunArchive(rightRoot, started) : null;

        var leftMap = new Dictionary<string, FileEntry>(plan.Left.Entries, StringComparer.OrdinalIgnoreCase);
        var rightMap = new Dictionary<string, FileEntry>(plan.Right.Entries, StringComparer.OrdinalIgnoreCase);

        var work = plan.Actions.Where(a => a.Kind != ActionKind.Skip).ToList();
        long bytesTotal = work.Where(a => a.IsCopy).Sum(a => a.Size), bytesDone = 0;
        int done = 0;

        foreach (var a in work)
        {
            if (ct.IsCancellationRequested) { result.Cancelled = true; break; }
            progress?.Report(new SyncProgress(done, work.Count, a.Path, bytesDone, bytesTotal));
            try
            {
                switch (a.Kind)
                {
                    case ActionKind.CreateDirRight:
                        Directory.CreateDirectory(Scanner.ToFull(rightRoot, a.Path));
                        rightMap[a.Path] = leftMap.TryGetValue(a.Path, out var ld) ? ld : new FileEntry(a.Path, true, 0, DateTime.UtcNow);
                        result.FoldersCreated++; log?.Invoke($"Created folder  → {a.Path}");
                        break;
                    case ActionKind.CreateDirLeft:
                        Directory.CreateDirectory(Scanner.ToFull(leftRoot, a.Path));
                        leftMap[a.Path] = rightMap.TryGetValue(a.Path, out var rd) ? rd : new FileEntry(a.Path, true, 0, DateTime.UtcNow);
                        result.FoldersCreated++; log?.Invoke($"Created folder  ← {a.Path}");
                        break;
                    case ActionKind.CopyToRight:
                    case ActionKind.CopyToLeft:
                    {
                        bool toRight = a.Kind == ActionKind.CopyToRight;
                        string srcRoot = toRight ? leftRoot : rightRoot, dstRoot = toRight ? rightRoot : leftRoot;
                        long before = bytesDone;
                        var copied = await CopyFileAsync(srcRoot, dstRoot, a.Path, toRight ? rightArchive : leftArchive,
                            n => { bytesDone = before + n; progress?.Report(new SyncProgress(done, work.Count, a.Path, bytesDone, bytesTotal)); }, ct);
                        bytesDone = before + copied.Size;
                        (toRight ? rightMap : leftMap)[a.Path] = copied;
                        result.Copied++; result.Bytes += copied.Size;
                        log?.Invoke($"Copied {(toRight ? "→" : "←")} {a.Path} ({a.Reason})");
                        break;
                    }
                    case ActionKind.DeleteRight:
                    case ActionKind.DeleteLeft:
                    {
                        bool right = a.Kind == ActionKind.DeleteRight;
                        RemoveFile(right ? rightRoot : leftRoot, a.Path, right ? rightArchive : leftArchive);
                        (right ? rightMap : leftMap).Remove(a.Path);
                        result.Deleted++;
                        log?.Invoke($"{(job.UseArchive ? "Archived" : "Deleted")} {(right ? "right" : "left")}: {a.Path} ({a.Reason})");
                        break;
                    }
                    case ActionKind.DeleteDirRight:
                    case ActionKind.DeleteDirLeft:
                    {
                        bool right = a.Kind == ActionKind.DeleteDirRight;
                        string full = Scanner.ToFull(right ? rightRoot : leftRoot, a.Path);
                        if (Directory.Exists(full))
                        {
                            if (Directory.EnumerateFileSystemEntries(full).Any())
                            {
                                log?.Invoke($"Kept folder {(right ? "right" : "left")}: {a.Path} (it still has files)");
                                break;
                            }
                            Directory.Delete(full);
                        }
                        (right ? rightMap : leftMap).Remove(a.Path);
                        log?.Invoke($"Removed empty folder {(right ? "right" : "left")}: {a.Path}");
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; break; }
            catch (Exception ex)
            {
                string msg = $"{Describe(a.Kind)} '{a.Path}' failed: {ex.Message}";
                result.Errors.Add(msg); log?.Invoke("ERROR " + msg);
            }
            done++;
        }
        progress?.Report(new SyncProgress(done, work.Count, null, bytesDone, bytesTotal));
        result.NewState = BuildState(job, leftMap, rightMap, oldState);
        return result;
    }

    static async Task<FileEntry> CopyFileAsync(string srcRoot, string dstRoot, string rel, RunArchive? archive, Action<long> onBytes, CancellationToken ct)
    {
        string src = Scanner.ToFull(srcRoot, rel), dst = Scanner.ToFull(dstRoot, rel);
        string tmp = dst + Scanner.TempSuffix;
        var srcInfo = new FileInfo(src);
        if (!srcInfo.Exists) throw new FileNotFoundException("The source file is gone (it may have been moved or deleted since the scan).");
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);

        try
        {
            await using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                output.SetLength(input.Length);
                var buf = new byte[BufferSize];
                long total = 0; int n;
                while ((n = await input.ReadAsync(buf, ct)) > 0)
                {
                    await output.WriteAsync(buf.AsMemory(0, n), ct);
                    total += n; onBytes(total);
                }
                output.SetLength(total);
            }
            File.SetLastWriteTimeUtc(tmp, srcInfo.LastWriteTimeUtc);
            try { File.SetCreationTimeUtc(tmp, srcInfo.CreationTimeUtc); } catch { }

            if (File.Exists(dst))
            {
                ClearReadOnly(dst);
                archive?.MoveIn(rel);
            }
            File.Move(tmp, dst, overwrite: true);
            var keep = srcInfo.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden);
            if (keep != 0 && OperatingSystem.IsWindows()) File.SetAttributes(dst, File.GetAttributes(dst) | keep);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }

        var d = new FileInfo(dst);
        return new FileEntry(rel, false, d.Length, d.LastWriteTimeUtc);
    }

    static void RemoveFile(string root, string rel, RunArchive? archive)
    {
        string full = Scanner.ToFull(root, rel);
        if (!File.Exists(full)) return;
        ClearReadOnly(full);
        if (archive != null) archive.MoveIn(rel);
        else File.Delete(full);
    }

    static void ClearReadOnly(string path)
    {
        var attr = File.GetAttributes(path);
        if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
    }

    static string Describe(ActionKind k) => k switch
    {
        ActionKind.CopyToLeft or ActionKind.CopyToRight => "Copy",
        ActionKind.DeleteLeft or ActionKind.DeleteRight => "Delete",
        ActionKind.CreateDirLeft or ActionKind.CreateDirRight => "Create folder",
        ActionKind.DeleteDirLeft or ActionKind.DeleteDirRight => "Remove folder",
        _ => k.ToString(),
    };

    /// <summary>Records every path that now matches on both sides. Paths that failed keep their old entry so the next run can retry.</summary>
    static SyncState BuildState(SyncJob job, Dictionary<string, FileEntry> left, Dictionary<string, FileEntry> right, SyncState? old)
    {
        if (old != null && !(Planner.PathsEqual(old.LeftPath, job.Left.Path) && Planner.PathsEqual(old.RightPath, job.Right.Path))) old = null;
        var st = new SyncState { LeftPath = job.Left.Path, RightPath = job.Right.Path, SavedUtc = DateTime.UtcNow };
        var all = new HashSet<string>(left.Keys, StringComparer.OrdinalIgnoreCase);
        all.UnionWith(right.Keys);
        foreach (var p in all)
        {
            left.TryGetValue(p, out var l); right.TryGetValue(p, out var r);
            if (l != null && r != null && l.IsDir == r.IsDir &&
                (l.IsDir || (l.Size == r.Size && (Planner.SameTime(l.MtimeUtc, r.MtimeUtc) || job.CompareContents))))
            {
                st.Entries[p] = new StateEntry { IsDir = l.IsDir, Size = l.Size, LeftMtimeUtc = l.MtimeUtc, RightMtimeUtc = r.MtimeUtc };
            }
            else if (old != null && old.Entries.TryGetValue(p, out var prev))
            {
                st.Entries[p] = prev;
            }
        }
        return st;
    }
}

/// <summary>One run's own folder in a side's archive, made when the first file goes in.</summary>
sealed class RunArchive(string root, DateTime startedLocal)
{
    static readonly object Reserving = new();
    string? folder;

    public void MoveIn(string rel)
    {
        folder ??= Reserve();
        string dest = Scanner.ToFull(folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Move(Scanner.ToFull(root, rel), dest); // never replaces a file that's already archived
    }

    /// <summary>Makes a folder no other run is using, even one that started in the same second.</summary>
    string Reserve()
    {
        var archiveRoot = Directory.CreateDirectory(Path.Combine(root, Scanner.ArchiveFolderName));
        if (OperatingSystem.IsWindows() && (archiveRoot.Attributes & FileAttributes.Hidden) == 0) archiveRoot.Attributes |= FileAttributes.Hidden;
        lock (Reserving)
        {
            for (int n = 1; ; n++)
            {
                string path = Path.Combine(archiveRoot.FullName, RunName.Format(startedLocal, n));
                if (Path.Exists(path)) continue;
                Directory.CreateDirectory(path);
                return path;
            }
        }
    }
}

public static class ArchiveCleaner
{
    /// <summary>Deletes archive snapshots older than <paramref name="days"/>. Returns how many were removed.</summary>
    public static int Purge(string root, int days)
    {
        if (days <= 0) return 0;
        var dir = new DirectoryInfo(Path.Combine(root, Scanner.ArchiveFolderName));
        if (!dir.Exists) return 0;
        int removed = 0;
        var cutoff = DateTime.Now.AddDays(-days);
        foreach (var sub in dir.EnumerateDirectories())
        {
            if (RunName.TryParse(sub.Name, out var when, out _) && when < cutoff)
            {
                try { ForceDelete(sub); removed++; } catch { }
            }
        }
        try { if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(); } catch { }
        return removed;
    }

    static void ForceDelete(DirectoryInfo d)
    {
        foreach (var f in d.EnumerateFiles("*", SearchOption.AllDirectories))
            if (f.IsReadOnly) f.IsReadOnly = false;
        d.Delete(true);
    }
}
