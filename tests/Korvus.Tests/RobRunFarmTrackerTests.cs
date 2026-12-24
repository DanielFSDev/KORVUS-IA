using System.IO;
using Korvus.Other;
using Xunit;

namespace Korvus.Tests;

public sealed class RobRunFarmTrackerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logPath;
    private readonly string _timersPath;

    public RobRunFarmTrackerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "korvus_farm_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logPath = Path.Combine(_tempDir, "Player.log");
        _timersPath = Path.Combine(_tempDir, "robrun_timers.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ClassifiesRealRobRunTargets_AndCountsRoomVsTotalFarmActions()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 03:00:00.000] [1]
            [EOS] battle-aaaa1111 - Successfully joined room.
            [2026-12-20 03:01:00.000] [2]
            [Info] Use target: hint_targetname_loot
            [2026-12-20 03:02:00.000] [3]
            [Info] Use target: safe_bank_deposit_box_name
            [2026-12-20 03:03:00.000] [4]
            [EOS] battle-aaaa1111 - Successfully left room.
            [2026-12-20 03:04:00.000] [5]
            [EOS] battle-bbbb2222 - Successfully joined room.
            [2026-12-20 03:05:00.000] [6]
            [Info] Use target: vehicle_loot_name
            [2026-12-20 03:06:00.000] [7]
            [Info] Use target: cargo_alcohol_grade_2_name
            [2026-12-20 03:07:00.000] [8]
            [Info] Use target: plot_container_small
            [2026-12-20 03:08:00.000] [9]
            [Info] Use target: car_fukurou_tensa
            """);

        DateTime fakeNow = new(2026, 12, 20, 3, 11, 0);
        var tracker = new RobRunFarmTracker(_logPath, _timersPath, () => fakeNow);
        var snap = tracker.Poll("battle-bbbb2222");

        Assert.Equal(2, snap.CurrentRoomLoots);   // vehicle_loot + cargo_alcohol in battle-bbbb2222
        Assert.Equal(2, snap.TotalLoots);         // hint_targetname_loot + vehicle_loot_name
        Assert.Equal(1, snap.TotalSafes);         // safe_bank_deposit_box_name
        Assert.Equal(1, snap.TotalCargos);        // cargo_alcohol_grade_2_name
        Assert.Equal(4, snap.TotalFarmActions);
        Assert.Equal(1, snap.TotalStorageUses);
        Assert.Equal(1, snap.TotalVehicleUses);
        Assert.True(snap.LootsPerHour > 20.0);    // 4 loots in 10 min = 24/h
        Assert.Equal("car_fukurou_tensa", snap.LastTargetRaw);
    }

    [Fact]
    public void Timers_CountDownPersistAndNotifyOnceOnCompletion()
    {
        DateTime fakeNow = new(2026, 12, 20, 3, 0, 0);
        var tracker = new RobRunFarmTracker(_logPath, _timersPath, () => fakeNow);

        var timer = tracker.AddTimer("Estufa UV (30m)", TimeSpan.FromMinutes(30));
        Assert.True(File.Exists(_timersPath));

        // 10 min later -> still running, not notified
        fakeNow = fakeNow.AddMinutes(10);
        var midSnap = tracker.Poll();
        Assert.Single(midSnap.ActiveTimers);
        Assert.Empty(midSnap.NewlyCompletedTimers);
        Assert.Equal(TimeSpan.FromMinutes(20), midSnap.ActiveTimers[0].GetRemaining(fakeNow));

        // 30 min mark -> newly completed notification fires once
        fakeNow = fakeNow.AddMinutes(20);
        var doneSnap1 = tracker.Poll();
        Assert.Single(doneSnap1.NewlyCompletedTimers);
        Assert.Equal(timer.Id, doneSnap1.NewlyCompletedTimers[0].Id);

        // Next poll -> does not notify again
        var doneSnap2 = tracker.Poll();
        Assert.Empty(doneSnap2.NewlyCompletedTimers);

        // ClearFinishedTimers removes it
        tracker.ClearFinishedTimers();
        var afterClear = tracker.Poll();
        Assert.Empty(afterClear.ActiveTimers);
    }
}
