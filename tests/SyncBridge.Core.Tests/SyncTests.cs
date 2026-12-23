using SyncBridge.Core;

namespace SyncBridge.Core.Tests;

/// <summary>End-to-end tests against real temp folders.</summary>
public sealed class SyncTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), "sbtest-" + Guid.NewGuid().ToString("N")[..8]);
    string L => Path.Combine(root, "L");
    string R => Path.Combine(root, "R");
    readonly SyncService svc;

    public SyncTests()
    {
        Directory.CreateDirectory(L); Directory.CreateDirectory(R);
        svc = new SyncService(new DataStore(Path.Combine(root, "data")));
    }
    public void Dispose() { try { Directory.Delete(root, true); } catch { } }

    SyncJob AddJob(SyncMode mode)
    {
        var j = new SyncJob { Name = "t", Mode = mode, Left = new() { Path = L }, Right = new() { Path = R } };
        svc.SaveJob(j);
        return j;
    }

    static void Write(string dir, string rel, string text, DateTime? mtime = null)
    {
        var p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, mtime ?? DateTime.UtcNow.AddMinutes(-10));
    }
    static string Read(string dir, string rel) => File.ReadAllText(Path.Combine(dir, rel));
    static bool Has(string dir, string rel) => File.Exists(Path.Combine(dir, rel));
    string[] ArchivedFiles(string side) =>
        Directory.Exists(Path.Combine(side, Scanner.ArchiveFolderName))
            ? Directory.GetFiles(Path.Combine(side, Scanner.ArchiveFolderName), "*", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task Backup_CopiesNewAndChanged_NeverDeletes()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "a.txt", "A"); Write(L, "sub/b.txt", "B"); Write(R, "extra.txt", "X");
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("Success", rec.Status);
        Assert.Equal("A", Read(R, "a.txt")); Assert.Equal("B", Read(R, "sub/b.txt"));
        Assert.True(Has(R, "extra.txt"));

        Write(L, "a.txt", "A2", DateTime.UtcNow.AddMinutes(-1));
        rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal(1, rec.Copied);
        Assert.Equal("A2", Read(R, "a.txt"));
        Assert.Single(ArchivedFiles(R)); // the old a.txt was kept
    }

    [Fact]
    public async Task Backup_PreservesModifiedTime_SoSecondRunDoesNothing()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("NothingToDo", rec.Status);
    }

    [Fact]
    public async Task Mirror_RemovesExtras_IntoArchive()
    {
        var j = AddJob(SyncMode.Mirror);
        Write(L, "keep.txt", "K"); Write(R, "old/gone.txt", "G");
        var rec = await svc.RunAsync(j.Id, "Manual"); // an automatic run would stop: this removes the only file on the right
        Assert.Equal("Success", rec.Status);
        Assert.False(Has(R, "old/gone.txt"));
        Assert.False(Directory.Exists(Path.Combine(R, "old")));
        Assert.Contains(ArchivedFiles(R), f => f.EndsWith("gone.txt"));
    }

    [Fact]
    public async Task Mirror_MissingDestinationRoot_Creates_But_MissingSource_Fails()
    {
        var j = AddJob(SyncMode.Mirror);
        Directory.Delete(R);
        Write(L, "a.txt", "A");
        Assert.Equal("Success", (await svc.RunAsync(j.Id, "test")).Status);
        Assert.True(Has(R, "a.txt"));

        Directory.Delete(L, true);
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("Failed", rec.Status);
        Assert.Contains("isn't reachable", rec.Message);
        Assert.True(Has(R, "a.txt")); // nothing deleted
    }

    [Fact]
    public async Task TwoWay_FirstRun_CopiesBothWays_NoDeletes()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "left.txt", "L"); Write(R, "right.txt", "R");
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("Success", rec.Status);
        Assert.Equal(0, rec.Deleted);
        Assert.True(Has(L, "right.txt")); Assert.True(Has(R, "left.txt"));
    }

    [Fact]
    public async Task TwoWay_DeleteOnOneSide_PropagatesAfterHistory()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A"); Write(L, "b.txt", "B");
        await svc.RunAsync(j.Id, "test");
        File.Delete(Path.Combine(R, "a.txt"));
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal(1, rec.Deleted);
        Assert.False(Has(L, "a.txt"));
        Assert.Contains(ArchivedFiles(L), f => f.EndsWith("a.txt"));
    }

    [Fact]
    public async Task TwoWay_ChangeOnRight_CopiesLeftward()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        Write(R, "a.txt", "A-right", DateTime.UtcNow.AddMinutes(-1));
        await svc.RunAsync(j.Id, "test");
        Assert.Equal("A-right", Read(L, "a.txt"));
    }

    [Fact]
    public async Task TwoWay_Conflict_NewerWins_LoserArchived()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        Write(L, "a.txt", "left edit", DateTime.UtcNow.AddMinutes(-5));
        Write(R, "a.txt", "right edit (newer)", DateTime.UtcNow.AddMinutes(-1));
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal(1, rec.Conflicts);
        Assert.Equal("right edit (newer)", Read(L, "a.txt"));
        var archived = ArchivedFiles(L).Single();
        Assert.Equal("left edit", File.ReadAllText(archived));
    }

    [Fact]
    public async Task TwoWay_DeletedOneSide_ChangedOther_KeepsChange()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        File.Delete(Path.Combine(R, "a.txt"));
        Write(L, "a.txt", "edited", DateTime.UtcNow.AddMinutes(-1));
        await svc.RunAsync(j.Id, "test");
        Assert.Equal("edited", Read(R, "a.txt"));
        Assert.Equal("edited", Read(L, "a.txt"));
    }

    [Fact]
    public async Task TwoWay_WithHistory_MissingSide_FailsInsteadOfDeletingEverything()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        Directory.Delete(R, true); // e.g. the NAS share is offline
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("Failed", rec.Status);
        Assert.True(Has(L, "a.txt"));
    }

    [Fact]
    public async Task SafetyCheck_StopsScheduledMassDelete_ButManualForceRuns()
    {
        var j = AddJob(SyncMode.Mirror);
        for (int i = 0; i < 20; i++) Write(L, $"f{i}.txt", "x");
        await svc.RunAsync(j.Id, "test");
        for (int i = 0; i < 15; i++) File.Delete(Path.Combine(L, $"f{i}.txt"));

        var rec = await svc.RunAsync(j.Id, "Schedule");
        Assert.Equal("NeedsReview", rec.Status);
        Assert.True(Has(R, "f0.txt"));

        rec = await svc.RunAsync(j.Id, "Manual", force: true);
        Assert.Equal(15, rec.Deleted);
    }

    [Fact]
    public async Task Filters_ExcludeByNameAndFolder()
    {
        var j = AddJob(SyncMode.Backup);
        j.Filters.Exclude.Add("node_modules");
        j.Filters.Exclude.Add("*.bak");
        svc.SaveJob(j);
        Write(L, "a.txt", "A"); Write(L, "a.bak", "B"); Write(L, "node_modules/x/y.js", "Y"); Write(L, "Thumbs.db", "T");
        await svc.RunAsync(j.Id, "test");
        Assert.True(Has(R, "a.txt"));
        Assert.False(Has(R, "a.bak"));
        Assert.False(Directory.Exists(Path.Combine(R, "node_modules")));
        Assert.False(Has(R, "Thumbs.db"));
    }

    [Fact]
    public async Task Filters_IncludeOnly()
    {
        var j = AddJob(SyncMode.Backup);
        j.Filters.Include.Add("*.jpg");
        svc.SaveJob(j);
        Write(L, "p/a.jpg", "J"); Write(L, "p/b.txt", "T");
        await svc.RunAsync(j.Id, "test");
        Assert.True(Has(R, "p/a.jpg"));
        Assert.False(Has(R, "p/b.txt"));
    }

    [Fact]
    public async Task CompareContents_SameBytesDifferentTime_NotCopied()
    {
        var j = AddJob(SyncMode.Backup);
        j.CompareContents = true; svc.SaveJob(j);
        Write(L, "a.txt", "same", DateTime.UtcNow.AddHours(-1));
        Write(R, "a.txt", "same", DateTime.UtcNow.AddHours(-3));
        var plan = await svc.AnalyzeAsync(j.Id);
        Assert.False(plan.HasWork);
    }

    [Fact]
    public async Task Overlapping_Folders_Rejected()
    {
        var j = new SyncJob { Mode = SyncMode.Mirror, Left = new() { Path = L }, Right = new() { Path = Path.Combine(L, "inner") } };
        svc.SaveJob(j);
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("Failed", rec.Status);
        Assert.Contains("overlap", rec.Message);
    }

    [Fact]
    public async Task Executor_ErrorOnOneFile_ContinuesOthers()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "a.txt", "A"); Write(L, "b.txt", "B");
        var plan = await svc.AnalyzeAsync(j.Id);
        File.Delete(Path.Combine(L, "a.txt")); // vanishes between scan and copy
        var res = await Executor.RunAsync(j, plan, null);
        Assert.Single(res.Errors);
        Assert.Equal(1, res.Copied);
        Assert.True(Has(R, "b.txt"));
        Assert.Empty(Directory.GetFiles(R, "*" + Scanner.TempSuffix, SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Archive_IsNeverSynced()
    {
        var j = AddJob(SyncMode.TwoWay);
        Write(L, "a.txt", "A");
        await svc.RunAsync(j.Id, "test");
        Write(L, "a.txt", "A2", DateTime.UtcNow.AddMinutes(-1));
        await svc.RunAsync(j.Id, "test"); // archives old copy on R
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.Equal("NothingToDo", rec.Status);
        Assert.False(Directory.Exists(Path.Combine(L, Scanner.ArchiveFolderName)));
    }

    [Fact]
    public void ArchiveCleaner_PurgesOldSnapshots()
    {
        var old = Path.Combine(R, Scanner.ArchiveFolderName, DateTime.Now.AddDays(-40).ToString("yyyy-MM-dd_HHmmss"));
        var recent = Path.Combine(R, Scanner.ArchiveFolderName, DateTime.Now.AddDays(-2).ToString("yyyy-MM-dd_HHmmss"));
        Write(old, "x.txt", "x"); Write(recent, "y.txt", "y");
        Assert.Equal(1, ArchiveCleaner.Purge(R, 30));
        Assert.False(Directory.Exists(old)); Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public async Task History_And_Log_Are_Recorded()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "a.txt", "A");
        var rec = await svc.RunAsync(j.Id, "test");
        Assert.NotNull(rec.LogFile);
        Assert.Contains("Copied", File.ReadAllText(rec.LogFile!));
        var reloaded = new SyncService(new DataStore(Path.Combine(root, "data")));
        Assert.Single(reloaded.History);
        Assert.Equal("Success", reloaded.Jobs.Single().LastStatus);
    }
}
