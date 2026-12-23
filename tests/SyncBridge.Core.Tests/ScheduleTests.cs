using SyncBridge.Core;

namespace SyncBridge.Core.Tests;

public class ScheduleTests
{
    static readonly DateTime Wed10am = new(2026, 12, 16, 10, 0, 0); // a Wednesday

    [Fact]
    public void Interval_AddsPeriodToLastRun()
    {
        var s = new Schedule { Kind = ScheduleKind.Interval, IntervalValue = 2, IntervalUnit = IntervalUnit.Hours };
        Assert.Equal(Wed10am.AddHours(2), ScheduleCalc.NextAfter(s, Wed10am));
        Assert.False(ScheduleCalc.IsDue(s, Wed10am, Wed10am.AddMinutes(119)));
        Assert.True(ScheduleCalc.IsDue(s, Wed10am, Wed10am.AddMinutes(120)));
    }

    [Fact]
    public void Daily_LaterToday_ThenTomorrow()
    {
        var s = new Schedule { Kind = ScheduleKind.Daily, TimeOfDay = "14:30" };
        Assert.Equal(new DateTime(2026, 12, 16, 14, 30, 0), ScheduleCalc.NextAfter(s, Wed10am));
        Assert.Equal(new DateTime(2026, 12, 17, 14, 30, 0), ScheduleCalc.NextAfter(s, new DateTime(2026, 12, 16, 14, 30, 0)));
    }

    [Fact]
    public void Weekly_SkipsToNextChosenDay_AcrossWeekBoundary()
    {
        var s = new Schedule { Kind = ScheduleKind.Weekly, TimeOfDay = "09:00", Days = [DayOfWeek.Monday] };
        Assert.Equal(new DateTime(2026, 12, 21, 9, 0, 0), ScheduleCalc.NextAfter(s, Wed10am));
        s.Days = [DayOfWeek.Wednesday];
        Assert.Equal(new DateTime(2026, 12, 23, 9, 0, 0), ScheduleCalc.NextAfter(s, Wed10am)); // today's 9am already passed
    }

    [Fact]
    public void Weekly_NoDays_NeverRuns()
    {
        var s = new Schedule { Kind = ScheduleKind.Weekly, Days = [] };
        Assert.Null(ScheduleCalc.NextAfter(s, Wed10am));
    }

    [Fact]
    public void Daily_MissedWhileOff_CatchUpRunsNow_OtherwiseWaits()
    {
        var s = new Schedule { Kind = ScheduleKind.Daily, TimeOfDay = "02:00", CatchUp = true };
        var lastRun = new DateTime(2026, 12, 14, 2, 0, 5);
        Assert.True(ScheduleCalc.IsDue(s, lastRun, Wed10am));
        s.CatchUp = false;
        Assert.False(ScheduleCalc.IsDue(s, lastRun, Wed10am));
        Assert.Equal(new DateTime(2026, 12, 17, 2, 0, 0), ScheduleCalc.NextRun(s, lastRun, Wed10am));
    }

    [Fact]
    public void Manual_NeverDue()
    {
        Assert.Null(ScheduleCalc.NextAfter(new Schedule(), Wed10am));
    }

    [Fact]
    public void Describe_IsReadable()
    {
        var s = new Schedule { Kind = ScheduleKind.Weekly, TimeOfDay = "21:15", Days = [DayOfWeek.Saturday, DayOfWeek.Monday], WhenAvailable = true };
        Assert.Equal("Mon, Sat at 9:15 PM, when connected", ScheduleCalc.Describe(s));
    }

    [Fact]
    public void BadTime_FallsBackTo2am()
    {
        Assert.Equal(TimeSpan.FromHours(2), ScheduleCalc.ParseTime("nonsense"));
        Assert.Equal(new TimeSpan(7, 5, 0), ScheduleCalc.ParseTime("7:05"));
    }
}

public class GlobTests
{
    [Theory]
    [InlineData("*.tmp", "a/b/file.TMP", "file.TMP", true)]
    [InlineData("~$*", "x/~$doc.docx", "~$doc.docx", true)]
    [InlineData("Photos/*.raw", "Photos/a.raw", "a.raw", true)]
    [InlineData("Photos/*.raw", "Photos/sub/a.raw", "a.raw", false)]
    [InlineData("Photos/**/*.raw", "Photos/sub/deep/a.raw", "a.raw", true)]
    [InlineData("**/cache", "a/b/cache", "cache", true)]
    [InlineData("node_modules", "src/node_modules", "node_modules", true)]
    [InlineData("a?c.txt", "abc.txt", "abc.txt", true)]
    public void Matches(string pattern, string rel, string name, bool expected) =>
        Assert.Equal(expected, Glob.Matches(pattern, rel, name));
}
