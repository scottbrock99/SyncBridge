using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncBridge.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    public static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) : null; }
        catch { TryBackup(path); return null; }
    }

    /// <summary>Writes to a temp file, then swaps it in, so a crash never leaves a half-written file.</summary>
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, overwrite: true);
    }

    static void TryBackup(string path)
    {
        try { File.Copy(path, path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { }
    }
}

/// <summary>Everything the app keeps on disk, under %APPDATA%\SyncBridge.</summary>
public sealed class DataStore(string root)
{
    public string Root { get; } = root;
    string JobsFile => Path.Combine(Root, "jobs.json");
    string SettingsFile => Path.Combine(Root, "settings.json");
    string HistoryFile => Path.Combine(Root, "history.json");
    string StateFile(string jobId) => Path.Combine(Root, "state", jobId + ".json");
    public string LogDir(string jobId) => Path.Combine(Root, "logs", jobId);

    public List<SyncJob> LoadJobs() => Json.Load<List<SyncJob>>(JobsFile) ?? [];
    public void SaveJobs(IEnumerable<SyncJob> jobs) => Json.Save(JobsFile, jobs.ToList());
    public AppSettings LoadSettings() => Json.Load<AppSettings>(SettingsFile) ?? new AppSettings();
    public void SaveSettings(AppSettings s) => Json.Save(SettingsFile, s);
    public List<RunRecord> LoadHistory() => Json.Load<List<RunRecord>>(HistoryFile) ?? [];
    public void SaveHistory(IEnumerable<RunRecord> h) => Json.Save(HistoryFile, h.ToList());

    public SyncState? LoadState(string jobId)
    {
        var s = Json.Load<SyncState>(StateFile(jobId));
        if (s != null) s.Entries = new Dictionary<string, StateEntry>(s.Entries, StringComparer.OrdinalIgnoreCase);
        return s;
    }
    public void SaveState(string jobId, SyncState s) => Json.Save(StateFile(jobId), s);
    public void DeleteJobData(string jobId)
    {
        try { File.Delete(StateFile(jobId)); } catch { }
        try { if (Directory.Exists(LogDir(jobId))) Directory.Delete(LogDir(jobId), true); } catch { }
    }

    public string WriteLog(string jobId, DateTime startedLocal, IEnumerable<string> lines)
    {
        var dir = LogDir(jobId);
        Directory.CreateDirectory(dir);
        int number = 1;
        string file;
        while (File.Exists(file = Path.Combine(dir, RunName.Format(startedLocal, number) + ".log"))) number++;
        File.WriteAllLines(file, lines);
        foreach (var old in new DirectoryInfo(dir).GetFiles("*.log").OrderByDescending(f => LogOrder(f.Name)).Skip(50))
            try { old.Delete(); } catch { }
        return file;
    }

    static (DateTime, int) LogOrder(string fileName) =>
        RunName.TryParse(Path.GetFileNameWithoutExtension(fileName), out var when, out int number) ? (when, number) : default;
}
