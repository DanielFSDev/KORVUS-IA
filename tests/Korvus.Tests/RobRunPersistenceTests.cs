using System.IO;
using System.Text;
using Korvus.Other;
using Xunit;

namespace Korvus.Tests;

public sealed class RobRunPersistenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logPath;
    private readonly string _timersPath;
    private readonly string _profitPath;
    private readonly string _historyPath;
    private DateTime _now = new(2026, 12, 20, 12, 0, 0);

    public RobRunPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "korvus_robrun_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logPath = Path.Combine(_tempDir, "Player.log");
        _timersPath = Path.Combine(_tempDir, "timers.json");
        _profitPath = Path.Combine(_tempDir, "profit.json");
        _historyPath = Path.Combine(_tempDir, "sessions.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private RobRunFarmTracker NewTracker() => new(_logPath, _timersPath, _profitPath, () => _now);

    private static string Loot(string time) => $"[2026-12-20 {time}.000] [1]\n[Info] Use target: hint_targetname_loot\n";

    private static string Join(string time, string room) => $"[2026-12-20 {time}.000] [1]\n[EOS] {room} - Successfully joined room.\n";

    [Fact]
    public void Farm_CountsTheWholeLog_EvenWhenItIsLarge()
    {
        string filler = string.Concat(Enumerable.Repeat(new string('x', 99) + "\n", 1000));
        var log = new StringBuilder(Join("10:00:00", "battle-aaaa1111"));
        for (int i = 0; i < 40; i++)
            log.Append(Loot("10:05:00")).Append(filler);
        File.WriteAllText(_logPath, log.ToString());
        Assert.True(new FileInfo(_logPath).Length > 3 * 1024 * 1024);

        var tracker = NewTracker();
        Assert.Equal(40, tracker.Poll().TotalLoots);

        File.AppendAllText(_logPath, filler + Loot("10:06:00"));
        var snap = tracker.Poll();
        Assert.Equal(41, snap.TotalLoots);
        Assert.Equal(41, snap.CurrentRoomLoots);
    }

    [Fact]
    public void Farm_CountsUnfinishedLastLineOnlyOnce()
    {
        File.WriteAllText(_logPath, Loot("10:00:00").TrimEnd('\n'));
        var tracker = NewTracker();
        Assert.Equal(1, tracker.Poll().TotalLoots);

        File.AppendAllText(_logPath, "\n");
        Assert.Equal(1, tracker.Poll().TotalLoots);

        File.AppendAllText(_logPath, Loot("10:01:00"));
        Assert.Equal(2, tracker.Poll().TotalLoots);
    }

    [Fact]
    public void Farm_RestartsWhenTheGameCreatesANewLog_EvenIfItIsAlreadyLonger()
    {
        File.WriteAllText(_logPath, Loot("10:00:00") + Loot("10:01:00"));
        var tracker = NewTracker();
        Assert.Equal(2, tracker.Poll().TotalLoots);

        File.WriteAllText(_logPath, Loot("11:00:00") + Loot("11:01:00") + Loot("11:02:00"));
        Assert.Equal(3, tracker.Poll().TotalLoots);
    }

    [Fact]
    public void Farm_ResetCounters_KeepsCountingNewEvents()
    {
        File.WriteAllText(_logPath, Loot("10:00:00"));
        var tracker = NewTracker();
        Assert.Equal(1, tracker.Poll().TotalLoots);

        tracker.ResetCounters();
        Assert.Equal(0, tracker.Poll().TotalLoots);

        File.AppendAllText(_logPath, Loot("12:01:00"));
        Assert.Equal(1, tracker.Poll().TotalLoots);
    }

    [Fact]
    public void Profit_WithTruncatedFile_KeepsABackupOfTheOriginal()
    {
        var tracker = NewTracker();
        for (int i = 0; i < 20; i++)
            tracker.AddProfit(100_000);
        string full = File.ReadAllText(_profitPath);
        string truncated = full[..(full.Length / 2)];
        File.WriteAllText(_profitPath, truncated);

        NewTracker().AddProfit(1);

        Assert.Equal(truncated, File.ReadAllText(_profitPath + ".bak"));
    }

    [Fact]
    public void Profit_WithFileInUse_IsMergedInsteadOfOverwritten()
    {
        NewTracker().AddProfit(100_000);
        var tracker = NewTracker();

        using (new FileStream(_profitPath, FileMode.Open, FileAccess.Read, FileShare.None))
            tracker.AddProfit(50_000);

        Assert.Equal(150_000, tracker.Poll().SessionProfit);
        Assert.Equal(150_000, NewTracker().Poll().SessionProfit);
    }

    [Fact]
    public void UndoLastProfit_DoesNotTouchPreviousSessions()
    {
        var tracker = NewTracker();
        tracker.AddProfit(500_000);
        _now = _now.AddHours(1);
        tracker.ResetProfitSession();

        Assert.False(tracker.UndoLastProfit());
        Assert.Equal(500_000, tracker.Poll().TodayProfit);

        tracker.AddProfit(10_000);
        Assert.True(tracker.UndoLastProfit());
        Assert.Equal(500_000, tracker.Poll().TodayProfit);
    }

    [Theory]
    [InlineData("1,500", 1_500)]
    [InlineData("1.500", 1_500)]
    [InlineData("R$ 500", 500)]
    [InlineData("R$500k", 500_000)]
    [InlineData("1,250,000", 1_250_000)]
    [InlineData("1.250.000", 1_250_000)]
    [InlineData("1.500,40", 1_500)]
    [InlineData("1,500.40", 1_500)]
    [InlineData("1,5m", 1_500_000)]
    [InlineData("1.250m", 1_250_000)]
    [InlineData("1.250,5k", 1_250_500)]
    public void TryParseProfitAmount_AcceptsCommonFormats(string text, long expected)
    {
        Assert.True(RobRunFarmTracker.TryParseProfitAmount(text, out long amount));
        Assert.Equal(expected, amount);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-500")]
    [InlineData("0")]
    [InlineData("1.2.3")]
    [InlineData("1.250,000.5")]
    [InlineData("99999999999999999999m")]
    public void TryParseProfitAmount_RejectsAmbiguousOrInvalidText(string text)
    {
        Assert.False(RobRunFarmTracker.TryParseProfitAmount(text, out _));
    }

    [Fact]
    public void Session_GameCrash_ClosesRoomAtTheLastLogLine()
    {
        bool running = true;
        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => running);
        File.WriteAllText(_logPath, Join("10:00:00", "battle-aaaa1111") + Loot("10:40:00"));
        monitor.Poll();

        running = false; // caiu sem escrever nada no log
        var closed = monitor.Poll();
        Assert.False(closed.InRoom);
        Assert.Equal(new DateTime(2026, 12, 20, 10, 40, 0), closed.History[0].LeftAt);

        running = true;
        File.WriteAllText(_logPath, Join("11:00:00", "battle-bbbb2222"));
        var reopened = monitor.Poll();
        var crashed = reopened.History.Single(h => h.RoomId == "battle-aaaa1111");
        Assert.Equal(TimeSpan.FromMinutes(40), crashed.GetDuration(DateTime.Now));
    }

    [Fact]
    public void Session_AppClosedMidRoom_UsesTheLastTimeTheRoomWasSeen()
    {
        File.WriteAllText(_logPath, Join("10:00:00", "battle-aaaa1111") + Loot("10:30:00"));
        new RobRunSessionMonitor(_logPath, _historyPath, () => true).Poll();

        File.WriteAllText(_logPath, Join("12:00:00", "battle-bbbb2222"));
        var info = new RobRunSessionMonitor(_logPath, _historyPath, () => true).Poll();

        var old = info.History.Single(h => h.RoomId == "battle-aaaa1111");
        Assert.Equal(TimeSpan.FromMinutes(30), old.GetDuration(DateTime.Now));
    }

    [Fact]
    public void Session_BriefProcessCheckFailure_KeepsTheCurrentRoomOpen()
    {
        bool running = true;
        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => running);
        File.WriteAllText(_logPath, Join("10:00:00", "battle-aaaa1111"));
        monitor.Poll();
        running = false;
        monitor.Poll();
        running = true;
        File.AppendAllText(_logPath, Loot("10:05:00"));

        var info = monitor.Poll();
        Assert.True(info.InRoom);
        Assert.Null(info.History[0].LeftAt);
    }

    [Fact]
    public void Session_DoesNotRewriteHistoryWhenNothingChanged()
    {
        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        File.WriteAllText(_logPath, Join("10:00:00", "battle-aaaa1111"));
        monitor.Poll();
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(_historyPath, stamp);

        File.AppendAllText(_logPath, Loot("10:00:20"));
        monitor.Poll();
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_historyPath));

        File.AppendAllText(_logPath, Join("10:10:00", "battle-bbbb2222"));
        monitor.Poll();
        Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(_historyPath));
    }

    [Fact]
    public void Profit_FailedSaveAfterLoad_IsRetriedOnNextPoll()
    {
        var tracker = NewTracker();
        tracker.AddProfit(100_000);

        using (new FileStream(_profitPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Initial load already succeeded, now file is temporarily locked during AddProfit.
            tracker.AddProfit(75_000);
        }

        // Next Poll must flush the pending dirty profit store to disk.
        tracker.Poll();
        Assert.Equal(175_000, NewTracker().Poll().SessionProfit);
    }

    [Fact]
    public void Session_WithInvalidHistory_KeepsABackup()
    {
        File.WriteAllText(_historyPath, "[{ \"RoomId\": \"battle-aa");
        File.WriteAllText(_logPath, Join("10:00:00", "battle-bbbb2222"));

        new RobRunSessionMonitor(_logPath, _historyPath, () => true).Poll();

        Assert.Equal("[{ \"RoomId\": \"battle-aa", File.ReadAllText(_historyPath + ".bak"));
    }
}
