using SyncBridge.Core;

namespace SyncBridge.Core.Tests;

/// <summary>Two throwaway folders and a service. Paths go through \\?\ so names ending in a dot or space work too.</summary>
public abstract class TempFolders : IDisposable
{
    protected readonly string Root = Path.Combine(Path.GetTempPath(), "sbtest-" + Guid.NewGuid().ToString("N")[..8]);
    protected string L => Path.Combine(Root, "L");
    protected string R => Path.Combine(Root, "R");
    protected string Data => Path.Combine(Root, "data");
    protected readonly SyncService Svc;

    protected TempFolders()
    {
        Directory.CreateDirectory(L); Directory.CreateDirectory(R);
        Svc = new SyncService(new DataStore(Data));
    }
    public virtual void Dispose() { try { Directory.Delete(Raw(Root, ""), true); } catch { } }

    protected SyncJob AddJob(SyncMode mode, Action<SyncJob>? setup = null)
    {
        var j = new SyncJob { Name = "t", Mode = mode, Left = new() { Path = L }, Right = new() { Path = R } };
        setup?.Invoke(j);
        Svc.SaveJob(j);
        return j;
    }

    protected static string Raw(string dir, string rel) =>
        (OperatingSystem.IsWindows() ? @"\\?\" : "") + (rel.Length == 0 ? dir : dir + Path.DirectorySeparatorChar + rel.Replace('/', Path.DirectorySeparatorChar));

    protected static void Write(string dir, string rel, string text, int minutesAgo = 10)
    {
        string p = Raw(dir, rel);
        Directory.CreateDirectory(p[..p.LastIndexOf(Path.DirectorySeparatorChar)]);
        File.WriteAllText(p, text);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-minutesAgo));
    }
    protected static string? Read(string dir, string rel) => File.Exists(Raw(dir, rel)) ? File.ReadAllText(Raw(dir, rel)) : null;
    protected static string[] Archived(string side)
    {
        string a = Raw(side, Scanner.ArchiveFolderName);
        return Directory.Exists(a) ? Directory.GetFiles(a, "*", SearchOption.AllDirectories) : [];
    }
}

public sealed class SmallFolderSafetyTests : TempFolders
{
    async Task<SyncJob> MirrorThenEmptyLeft(int files)
    {
        var j = AddJob(SyncMode.Mirror);
        for (int i = 0; i < files; i++) Write(L, $"f{i}.txt", "x");
        await Svc.RunAsync(j.Id, "Manual");
        for (int i = 0; i < files; i++) File.Delete(Path.Combine(L, $"f{i}.txt"));
        return j;
    }

    [Theory]
    [InlineData("Schedule", 9)]
    [InlineData("Startup", 3)]
    [InlineData("File change", 3)]
    [InlineData("Became available", 1)]
    public async Task AutomaticRun_StopsBeforeDeletingMostOfASmallFolder(string trigger, int files)
    {
        var j = await MirrorThenEmptyLeft(files);
        var rec = await Svc.RunAsync(j.Id, trigger);
        Assert.Equal("NeedsReview", rec.Status);
        Assert.Contains($"{files} of {files} files", rec.Message);
        Assert.NotNull(Read(R, "f0.txt"));
    }

    [Fact]
    public async Task ManualRun_StillDeletesFromASmallFolder()
    {
        var j = await MirrorThenEmptyLeft(9);
        Assert.False((await Svc.AnalyzeAsync(j.Id)).ExceedsSafety);
        var rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal("Success", rec.Status);
        Assert.Equal(9, rec.Deleted);
    }

    [Fact]
    public async Task AutomaticRun_AllowsDeletingExactlyHalf()
    {
        var j = AddJob(SyncMode.Mirror);
        Write(L, "a.txt", "a"); Write(L, "b.txt", "b");
        await Svc.RunAsync(j.Id, "Manual");
        File.Delete(Path.Combine(L, "a.txt"));
        Assert.Equal(1, (await Svc.RunAsync(j.Id, "Schedule")).Deleted);
    }
}

public sealed class SkippedItemTests : TempFolders
{
    [Fact]
    public async Task OnlyASkippedItem_IsNotReportedAsInSync()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "thing", "a file"); Write(R, "thing/x.txt", "in a folder");
        var rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal("Warnings", rec.Status);
        Assert.DoesNotContain("Already in sync", rec.Message);
        Assert.Contains("1 item skipped", rec.Message);
        Assert.Contains("thing", File.ReadAllText(rec.LogFile!).Split("SKIPPED").Last());
        Assert.Equal(rec.Message, new SyncService(new DataStore(Data)).History[0].Message);
    }

    [Fact]
    public async Task SkippedItem_IsMentionedWhenOtherFilesCopied()
    {
        var j = AddJob(SyncMode.Backup);
        Write(L, "ok.txt", "ok"); Write(L, "thing", "a file"); Write(R, "thing/x.txt", "in a folder");
        var rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal(1, rec.Copied);
        Assert.Equal("Warnings", rec.Status);
        Assert.Contains("1 item skipped", rec.Message);
    }
}

public sealed class TrailingDotOrSpaceTests : TempFolders
{
    static readonly string[] Names = ["dot.", "space ", "dir./in.txt", "dir /sub./deep "];

    [Fact]
    public async Task CopiesAndUpdates_WithOldVersionArchived()
    {
        if (!OperatingSystem.IsWindows()) return;
        var j = AddJob(SyncMode.Backup);
        foreach (var n in Names) Write(L, n, "one");
        var rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal("Success", rec.Status);
        foreach (var n in Names) Assert.Equal("one", Read(R, n));

        foreach (var n in Names) Write(L, n, "two!", 1);
        rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal("Success", rec.Status);
        foreach (var n in Names) Assert.Equal("two!", Read(R, n));
        Assert.Equal(Names.Length, Archived(R).Length);
        Assert.All(Archived(R), f => Assert.Equal("one", File.ReadAllText(f)));
        Assert.Equal("NothingToDo", (await Svc.RunAsync(j.Id, "Manual")).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mirror_DeletesFilesAndFolders(bool archive)
    {
        if (!OperatingSystem.IsWindows()) return;
        var j = AddJob(SyncMode.Mirror, x => x.UseArchive = archive);
        Write(L, "keep.txt", "k"); Write(R, "keep.txt", "k");
        foreach (var n in Names) Write(R, n, "old");
        Write(R, "dot", "the neighbour without the dot"); Write(L, "dot", "the neighbour without the dot");
        var rec = await Svc.RunAsync(j.Id, "Manual");
        Assert.Equal("Success", rec.Status);
        foreach (var n in Names) Assert.Null(Read(R, n));
        Assert.False(Directory.Exists(Raw(R, "dir.")));
        Assert.False(Directory.Exists(Raw(R, "dir ")));
        Assert.NotNull(Read(R, "dot"));
        Assert.Equal(archive ? Names.Length : 0, Archived(R).Length);
    }

    [Fact]
    public async Task TwoWay_CarriesDeleteAndReverseCopy()
    {
        if (!OperatingSystem.IsWindows()) return;
        var j = AddJob(SyncMode.TwoWay);
        foreach (var n in Names) Write(R, n, "one");
        await Svc.RunAsync(j.Id, "Manual");
        foreach (var n in Names) Assert.Equal("one", Read(L, n));
        File.Delete(Raw(R, "dot."));
        Assert.Equal(1, (await Svc.RunAsync(j.Id, "Manual")).Deleted);
        Assert.Null(Read(L, "dot."));
    }

    [Fact]
    public async Task CompareContents_ReadsTheRightFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var j = AddJob(SyncMode.Backup, x => x.CompareContents = true);
        Write(L, "dot.", "same", 60); Write(R, "dot.", "same", 5);
        Assert.False((await Svc.AnalyzeAsync(j.Id)).HasWork);
    }

    [Fact]
    public void ArchivePurge_RemovesOldSnapshots()
    {
        if (!OperatingSystem.IsWindows()) return;
        string old = $"{Scanner.ArchiveFolderName}/2020-01-01_000000";
        Write(R, old + "/dir./file ", "x");
        File.SetAttributes(Raw(R, old + "/dir./file "), FileAttributes.ReadOnly);
        Assert.Equal(1, ArchiveCleaner.Purge(R, 30));
        Assert.False(Directory.Exists(Raw(R, old)));
    }

    [Theory]
    [InlineData(@"\\NAS\Photos", "a/dot.", @"\\?\UNC\NAS\Photos\a\dot.")]
    [InlineData("//NAS/Photos/", "dir /b.txt", @"\\?\UNC\NAS\Photos\dir \b.txt")]
    [InlineData(@"D:\", "dot.", @"\\?\D:\dot.")]
    [InlineData(@"\\?\D:\x", "dot.", @"\\?\D:\x\dot.")]
    public void FullPath_KeepsTheEndOfTheName(string root, string rel, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, Scanner.ToFull(root, rel));
    }

    [Theory]
    [InlineData(@"C:\x", "a/b.txt", @"C:\x\a\b.txt")]
    [InlineData(@"\\NAS\Photos", ".hidden", @"\\NAS\Photos\.hidden")]
    public void FullPath_OrdinaryNamesAreUnchanged(string root, string rel, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, Scanner.ToFull(root, rel));
    }
}

/// <summary>Drive the real scheduler and file watchers, so each takes several seconds. Separate classes run side by side.</summary>
public abstract class RealTimeBase : TempFolders
{
    protected Scheduler? Sched;
    protected SyncJob StartJob(SyncMode mode)
    {
        var j = AddJob(mode, x => x.Schedule = new Schedule { RealTime = true, RealTimeDelaySeconds = 3 });
        Sched = new Scheduler(Svc);
        Sched.Start();
        return j;
    }
    public override void Dispose() { Sched?.Dispose(); base.Dispose(); }

    protected static async Task<bool> Until(Func<bool> ok, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (ok()) return true; await Task.Delay(25); }
        return ok();
    }
}

public sealed class ChangeJustAfterRunTests : RealTimeBase
{
    [Fact]
    public async Task IsSyncedByAFollowUpRun()
    {
        var j = StartJob(SyncMode.Backup);
        Write(L, "one.txt", "1");
        Assert.True(await Until(() => Svc.History.Count == 1 && !Svc.IsBusy(j.Id), 20));
        Write(L, "two.txt", "2");
        Assert.True(await Until(() => Read(R, "two.txt") == "2", 25), "two.txt was saved right after a run and never synced");
    }
}

public sealed class ChangeDuringRunTests : RealTimeBase
{
    [Theory]
    [InlineData(SyncMode.Backup)]
    [InlineData(SyncMode.TwoWay)]
    public async Task IsSyncedByAFollowUpRun(SyncMode mode)
    {
        for (int i = 0; i < 1500; i++) Write(L, $"f{i:0000}.txt", "x");
        var j = StartJob(mode);
        bool busy = false;
        var run = Svc.RunAsync(j.Id, "Manual");
        Assert.True(await Until(() => File.Exists(Path.Combine(R, "f0100.txt")), 20));
        // A new file, and an edit to one the run has already copied.
        Write(L, "late.txt", "late"); Write(L, "f0000.txt", "edited", 1);
        busy = Svc.IsBusy(j.Id);
        await run;
        Assert.True(busy, "the run ended too soon for this test to mean anything");
        Assert.Null(Read(R, "late.txt"));
        Assert.True(await Until(() => Read(R, "late.txt") == "late" && Read(R, "f0000.txt") == "edited", 30), "changes made during the run never synced");
    }
}

public sealed class OwnWritesTests : RealTimeBase
{
    [Fact]
    public async Task DoNotStartAnotherRun()
    {
        Write(L, "keep.txt", "k"); Write(L, "gone.txt", "g"); Write(L, "edit.txt", "e"); Write(L, "d/x.txt", "x"); Write(L, "k2.txt", "k");
        var j = StartJob(SyncMode.TwoWay);
        await Svc.RunAsync(j.Id, "Manual");
        File.Delete(Path.Combine(R, "gone.txt")); Write(R, "edit.txt", "edited right", 1); Write(R, "new/deep.txt", "n"); Write(L, "left.txt", "l");
        await Svc.RunAsync(j.Id, "Manual"); // copies both ways, archives, deletes, makes folders
        Assert.True(await Until(() => Svc.History.Count >= 2 && !Svc.IsBusy(j.Id), 5));
        // The edits above are themselves seen by the watchers; allow that one run, then it must go quiet.
        await Task.Delay(16000);
        int settled = Svc.History.Count;
        Assert.InRange(settled, 2, 3);
        await Task.Delay(16000);
        Assert.Equal(settled, Svc.History.Count);
    }

    [Fact]
    public async Task AFileThatKeepsFailing_DoesNotLoop()
    {
        if (!OperatingSystem.IsWindows()) return;
        Write(L, "a.txt", "a"); Write(L, "sub/b.txt", "b");
        var j = StartJob(SyncMode.TwoWay);
        await Svc.RunAsync(j.Id, "Manual");
        await Task.Delay(6000);
        using var hold = new FileStream(Path.Combine(R, "sub", "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        Write(L, "sub/b.txt", "changed", 1);
        int before = Svc.History.Count;
        Assert.True(await Until(() => Svc.History.Any(h => h.Errors > 0), 25), "the change was never tried");
        await Task.Delay(26000);
        Assert.InRange(Svc.History.Count - before, 1, 2);
    }
}
