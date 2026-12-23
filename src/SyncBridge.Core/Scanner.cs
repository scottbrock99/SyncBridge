namespace SyncBridge.Core;

public sealed class ScanResult
{
    public Dictionary<string, FileEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Folders that couldn't be read (permissions etc.). Their contents are left alone by the planner.</summary>
    public List<string> Unreadable { get; } = [];
    public List<string> Errors { get; } = [];
}

public static class Scanner
{
    public const string ArchiveFolderName = "_SyncBridge_Archive";
    public const string TempSuffix = ".sbtmp";

    /// <summary>Lists every file and folder under root (relative paths with '/'), applying filters.</summary>
    public static ScanResult Scan(string root, Filters filters, CancellationToken ct = default)
    {
        var result = new ScanResult();
        var stack = new Stack<(string full, string rel)>();
        stack.Push((root, ""));
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dirFull, dirRel) = stack.Pop();
            IEnumerable<FileSystemInfo> items;
            try
            {
                items = new DirectoryInfo(dirFull).EnumerateFileSystemInfos("*", opts).ToList();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                if (dirRel.Length == 0) throw; // the root itself must be readable
                result.Unreadable.Add(dirRel);
                result.Errors.Add($"Couldn't read folder '{dirRel}': {ex.Message}");
                continue;
            }

            foreach (var item in items)
            {
                string name = item.Name;
                string rel = dirRel.Length == 0 ? name : dirRel + "/" + name;
                bool isDir = (item.Attributes & FileAttributes.Directory) != 0;

                if (dirRel.Length == 0 && name.Equals(ArchiveFolderName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!isDir && name.EndsWith(TempSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsExcluded(filters, rel, name)) continue;

                if (isDir)
                {
                    // Don't follow junctions/symlinked folders: they can loop or point outside the job.
                    if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    result.Entries[rel] = new FileEntry(rel, true, 0, Trunc(item.LastWriteTimeUtc));
                    stack.Push((ToFull(root, rel), rel));
                }
                else
                {
                    if (filters.Include.Count > 0 && !filters.Include.Any(p => Glob.Matches(p, rel, name))) continue;
                    long size = item is FileInfo fi ? fi.Length : 0;
                    result.Entries[rel] = new FileEntry(rel, false, size, Trunc(item.LastWriteTimeUtc));
                }
            }
        }
        return result;
    }

    static bool IsExcluded(Filters f, string rel, string name) => f.Exclude.Any(p => Glob.Matches(p, rel, name));

    static DateTime Trunc(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    /// <summary>
    /// Full path of an item in a job folder. Windows drops a dot or space at the end of a name unless the path
    /// has the \\?\ prefix, so paths containing such a name get it. Use this for every file operation on an item.
    /// </summary>
    public static string ToFull(string root, string rel)
    {
        rel = rel.Replace('/', System.IO.Path.DirectorySeparatorChar);
        if (!OperatingSystem.IsWindows() || !rel.Split('\\').Any(n => n.EndsWith('.') || n.EndsWith(' ')))
            return System.IO.Path.Combine(root, rel);

        if (!root.StartsWith(@"\\?\"))
        {
            root = System.IO.Path.GetFullPath(root);
            root = root.StartsWith(@"\\") ? @"\\?\UNC\" + root[2..] : @"\\?\" + root;
        }
        return root.TrimEnd('\\') + "\\" + rel;
    }
}
