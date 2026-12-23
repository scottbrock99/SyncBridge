using System.Text.Json.Serialization;

namespace SyncBridge.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SyncMode>))]
public enum SyncMode
{
    /// <summary>Left → Right. New and changed files only; nothing on the right is ever deleted.</summary>
    Backup,
    /// <summary>Left → Right. The right side is made identical to the left, including deletions.</summary>
    Mirror,
    /// <summary>Changes on either side are carried to the other.</summary>
    TwoWay,
}

[JsonConverter(typeof(JsonStringEnumConverter<ScheduleKind>))]
public enum ScheduleKind { Manual, Interval, Daily, Weekly }

[JsonConverter(typeof(JsonStringEnumConverter<IntervalUnit>))]
public enum IntervalUnit { Minutes, Hours }

/// <summary>One side of a job: a local folder, mapped drive, or \\server\share path.</summary>
public sealed class Endpoint
{
    public string Path { get; set; } = "";
    /// <summary>Optional login for a network share (DOMAIN\user or user).</summary>
    public string? UserName { get; set; }
    /// <summary>Password encrypted for the current Windows user (DPAPI, base64). Never sent to the UI.</summary>
    public string? ProtectedPassword { get; set; }

    [JsonIgnore] public bool IsNetworkPath => Path.StartsWith(@"\\") || Path.StartsWith("//");
}

public sealed class Filters
{
    public static readonly string[] DefaultExcludes =
    [
        "Thumbs.db", "desktop.ini", ".DS_Store", "~$*", "*.tmp",
        "$RECYCLE.BIN", "System Volume Information", "#recycle", "@eaDir",
    ];

    /// <summary>Glob patterns. No slash = matches a file or folder name anywhere. With a slash = matches the path from the job root.</summary>
    public List<string> Exclude { get; set; } = [.. DefaultExcludes];
    /// <summary>If any are given, only files matching one of them are synced (folders are still walked).</summary>
    public List<string> Include { get; set; } = [];
}

public sealed class Schedule
{
    public ScheduleKind Kind { get; set; } = ScheduleKind.Manual;
    public int IntervalValue { get; set; } = 60;
    public IntervalUnit IntervalUnit { get; set; } = IntervalUnit.Minutes;
    /// <summary>"HH:mm", local time, for Daily and Weekly.</summary>
    public string TimeOfDay { get; set; } = "02:00";
    public List<DayOfWeek> Days { get; set; } = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
    /// <summary>If a scheduled time passed while the computer was off or the app closed, run as soon as possible.</summary>
    public bool CatchUp { get; set; } = true;

    public bool OnStartup { get; set; }
    /// <summary>Run when both sides become reachable (drive plugged in, NAS comes online).</summary>
    public bool WhenAvailable { get; set; }
    /// <summary>Watch for file changes and sync shortly after they happen.</summary>
    public bool RealTime { get; set; }
    public int RealTimeDelaySeconds { get; set; } = 15;
}

public sealed class SyncJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "New job";
    public bool Enabled { get; set; } = true;
    public Endpoint Left { get; set; } = new();
    public Endpoint Right { get; set; } = new();
    public SyncMode Mode { get; set; } = SyncMode.Backup;
    public Filters Filters { get; set; } = new();
    public Schedule Schedule { get; set; } = new();

    /// <summary>When size matches but times differ, compare file contents before copying.</summary>
    public bool CompareContents { get; set; }
    /// <summary>Move replaced/deleted files to _SyncBridge_Archive instead of deleting them.</summary>
    public bool UseArchive { get; set; } = true;
    public int ArchiveDays { get; set; } = 30;
    /// <summary>Scheduled runs stop and wait for review if they would delete more than this percent of a side's files.</summary>
    public int SafetyDeletePercent { get; set; } = 50;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastRunUtc { get; set; }
    public string? LastStatus { get; set; }
    public string? LastMessage { get; set; }
}

public sealed class AppSettings
{
    public bool StartWithWindows { get; set; } = true;
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool NotifyOnErrors { get; set; } = true;
    public bool SchedulesPaused { get; set; }
    public string Theme { get; set; } = "light";
    /// <summary>Look for a new version once a day. It only tells you; nothing is downloaded.</summary>
    public bool CheckForUpdates { get; set; }
    public DateTime? LastUpdateCheckUtc { get; set; }
}

public sealed record FileEntry(string Path, bool IsDir, long Size, DateTime MtimeUtc);

public sealed class StateEntry
{
    public bool IsDir { get; set; }
    public long Size { get; set; }
    public DateTime LeftMtimeUtc { get; set; }
    public DateTime RightMtimeUtc { get; set; }
}

/// <summary>What both sides looked like after the last successful sync. Lets two-way tell "new" from "deleted".</summary>
public sealed class SyncState
{
    public string LeftPath { get; set; } = "";
    public string RightPath { get; set; } = "";
    public DateTime SavedUtc { get; set; }
    public Dictionary<string, StateEntry> Entries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class RunRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string JobId { get; set; } = "";
    public string JobName { get; set; } = "";
    public string Trigger { get; set; } = "Manual";
    public DateTime StartedUtc { get; set; }
    public DateTime EndedUtc { get; set; }
    public string Status { get; set; } = "";   // Success, Warnings, Failed, Cancelled, NeedsReview, NothingToDo
    public string Message { get; set; } = "";
    public int Copied { get; set; }
    public int Deleted { get; set; }
    public int Conflicts { get; set; }
    public int Errors { get; set; }
    public long Bytes { get; set; }
    public string? LogFile { get; set; }
}
