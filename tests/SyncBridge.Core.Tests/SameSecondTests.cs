using SyncBridge.Core;

namespace SyncBridge.Core.Tests;

/// <summary>Runs close together must not share an archive folder or a log file.</summary>
public sealed class SameSecondTests : TempFolders
{
    [Fact]
    public async Task TwoRunsInOneSecond_KeepBothArchivedCopies()
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            string side = Path.Combine(Root, "R" + attempt);
            var j = AddJob(SyncMode.Backup, x => x.Right.Path = side);
            Write(L, "a.txt", "one", 30);
            await Svc.RunAsync(j.Id, "Manual");
            await Task.Delay(1000 - DateTime.Now.Millisecond + 5); // start of a fresh second

            int second = DateTime.Now.Second;
            Write(L, "a.txt", "two", 20);
            var first = await Svc.RunAsync(j.Id, "Manual");
            Write(L, "a.txt", "three", 10);
            var last = await Svc.RunAsync(j.Id, "Manual");
            if (DateTime.Now.Second != second) continue; // too slow to prove anything, try again

            Assert.Equal(["one", "two"], Archived(side).Select(File.ReadAllText).Order());
            Assert.NotEqual(first.LogFile, last.LogFile);
            Assert.True(File.Exists(first.LogFile) && File.Exists(last.LogFile));
            return;
        }
        Assert.Fail("never managed two runs within one second");
    }

    [Fact]
    public void Logs_FromTheSameSecond_GetTheirOwnFiles()
    {
        var store = new DataStore(Data);
        var when = new DateTime(2026, 12, 23, 12, 0, 0);
        var files = Enumerable.Range(1, 3).Select(i => store.WriteLog("job", when, [$"run {i}"])).ToList();
        for (int i = 0; i < 3; i++) Assert.Equal($"run {i + 1}", File.ReadAllText(files[i]).Trim());
        Assert.Equal("2026-12-23_120000.log", Path.GetFileName(files[0])); // the usual name hasn't changed
    }

    [Fact]
    public void LogCleanup_KeepsTheNewest50_WhateverTheNameStyle()
    {
        var store = new DataStore(Data);
        var day = new DateTime(2026, 12, 23, 12, 0, 0);
        string old = store.WriteLog("job", day.AddDays(-1), ["old"]);
        var files = Enumerable.Range(1, 12).Select(i => store.WriteLog("job", day, [$"{i}"])).ToList();
        for (int i = 1; i <= 40; i++) files.Add(store.WriteLog("job", day.AddMinutes(i), ["later"]));
        Assert.False(File.Exists(old));
        Assert.Equal(files.Skip(2), files.Where(File.Exists)); // the 2 oldest of that second went, not the 2 newest
    }

    [Fact]
    public void ArchiveCleanup_KnowsOldAndNewFolderNames()
    {
        string A(string name) => Path.Combine(R, Scanner.ArchiveFolderName, name);
        string recent = DateTime.Now.AddDays(-2).ToString("yyyy-MM-dd_HHmmss");
        string[] expired = ["2020-01-01_000000", "2020-01-01_000000-2", "2020-01-01_000000-13"];
        string[] kept = [recent, recent + "-2", "2020-01-01_000000-notes", "2020-01-01_000000-", "my folder"];
        foreach (var n in expired.Concat(kept)) Write(A(n), "f.txt", "x");
        Assert.Equal(3, ArchiveCleaner.Purge(R, 30));
        Assert.All(expired, n => Assert.False(Directory.Exists(A(n)), n));
        Assert.All(kept, n => Assert.True(Directory.Exists(A(n)), n));
    }
}
