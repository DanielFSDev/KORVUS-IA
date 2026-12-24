using System.IO;
using Korvus.Other;
using Xunit;

namespace Korvus.Tests;

public sealed class RobRunSessionMonitorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _logPath;
    private readonly string _historyPath;

    public RobRunSessionMonitorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "korvus_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _logPath = Path.Combine(_tempDir, "Player.log");
        _historyPath = Path.Combine(_tempDir, "robrun_sessions.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ParsesShooterAndBattleHosts_CorrectlyExtractsRegionAndNode()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 03:00:01.100] [100]
            [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-us-0-shooter-g2-gcore-7.rob-run.kefir.games. dnsAddresses=1
            [2026-12-20 03:00:01.200] [101]
            [Network] ConnectUpdater.GetPing completed id=battle address=178.107.13.179 ping=162
            [2026-12-20 03:00:01.300] [102]
            [Network] ConnectUpdater.PeerConnect complete id=battle address=178.107.13.179:36601
            [2026-12-20 03:00:01.400] [103]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=2e9b3f9b... peer=a6e48c3d...
            [2026-12-20 03:00:04.500] [104]
            [EOS] battle-2e9b3f9b - Successfully joined room.
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var info = monitor.Poll();

        Assert.True(info.InRoom);
        Assert.Equal("battle-2e9b3f9b", info.RoomId);
        Assert.Equal("US (us-0)", info.Region);
        Assert.Equal("g2-gcore-7", info.NodeName);
        Assert.Equal(162, info.PingMs);
        Assert.True(info.IsHighPing);
        Assert.Equal("PING ALTO", info.AlertBadgeText);
        Assert.False(info.IsRepeatedRoom);
        Assert.Single(info.History);
    }

    [Fact]
    public void DetectsRepeatedRoom_WhenHoppingBackIntoPreviousSession()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 02:54:40.000] [10]
            [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-us-0-battle-gcore-28.rob-run.kefir.games. dnsAddresses=1
            [2026-12-20 02:54:41.000] [11]
            [Network] ConnectUpdater.GetPing completed id=battle address=178.107.14.201 ping=105
            [2026-12-20 02:54:42.000] [12]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=e6ba7af2... peer=a6e48c3d...
            [2026-12-20 02:54:46.000] [13]
            [EOS] battle-e6ba7af2 - Successfully joined room.
            [2026-12-20 02:58:02.000] [14]
            [Network] RoomConnection.DisconnectedNetworkPeerPacket battle
            Reason = 400
            [2026-12-20 02:58:03.000] [15]
            [EOS] battle-e6ba7af2 - Successfully left room.
            [2026-12-20 02:59:55.000] [16]
            [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-us-0-battle-gcore-73.rob-run.kefir.games. dnsAddresses=1
            [2026-12-20 02:59:56.000] [17]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=e6ba7af2... peer=a6e48c3d...
            [2026-12-20 03:00:02.000] [18]
            [EOS] battle-e6ba7af2 - Successfully joined room.
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var info = monitor.Poll();

        Assert.True(info.InRoom);
        Assert.Equal("battle-e6ba7af2", info.RoomId);
        Assert.True(info.IsRepeatedRoom);
        Assert.Equal(1, info.PreviousVisitCount);
        Assert.StartsWith("REPETIDA", info.AlertBadgeText);
        Assert.Equal(2, info.History.Count);
    }

    // Entrada numa sala, comum aos testes de saída abaixo.
    private const string EnterRoomLog = """
        [2026-12-20 03:00:00.000] [10]
        [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-sa-0-battle-gcore-12.rob-run.kefir.games. dnsAddresses=1
        [2026-12-20 03:00:01.000] [11]
        [Network] ConnectUpdater.PeerAuthorize started id=battle destination=cc787647... peer=a6e48c3d...
        [2026-12-20 03:00:03.000] [12]
        [EOS] battle-cc787647 - Successfully joined room.

        """;

    // As três ordens de linhas vistas no log real em saídas normais.
    [Theory]
    [InlineData("""
        [2026-12-20 03:01:30.000] [13]
        [Network] RoomConnection.DisconnectedNetworkPeerPacket battle
        Reason = 400
        disconnectDeferred != null = False
        [2026-12-20 03:01:30.050] [14]
        [Network] NetworkStep - Changed on "14".
        [2026-12-20 03:01:30.050] [14]
        [Loading] LoadingScreenUpdater StartLoading. Current = 2.
        [2026-12-20 03:01:31.000] [15]
        [EOS] battle-cc787647 - Successfully left room.
        [2026-12-20 03:01:32.500] [16]
        [Loading] LoadingScreenUpdater Done. Current = 2.
        """, "MENU • IA PAUSADA")]
    [InlineData("""
        [2026-12-20 03:01:28.000] [13]
        [Network] NetworkStep - Changed on "14".
        [2026-12-20 03:01:28.000] [13]
        [Loading] LoadingScreenUpdater StartLoading. Current = 2.
        [2026-12-20 03:01:30.000] [14]
        [Network] RoomConnection.DisconnectedNetworkPeerPacket battle
        Reason = 400
        disconnectDeferred != null = False
        [2026-12-20 03:01:32.500] [15]
        [Loading] LoadingScreenUpdater Done. Current = 2.
        """, "MENU • IA PAUSADA")]
    [InlineData("""
        [2026-12-20 03:01:27.000] [13]
        [Info] Change state: 5 -> 1
        [2026-12-20 03:01:27.100] [13]
        [EOS] battle-cc787647 - Successfully left room.
        [2026-12-20 03:01:30.000] [14]
        [Network] RoomConnection.DisconnectedNetworkPeerPacket battle
        Reason = 400
        disconnectDeferred != null = False
        [2026-12-20 03:01:30.000] [14]
        [Network] NetworkStep - Changed on "14".
        """, "")]
    public void NormalRoomExit_IsNotReportedAsDrop(string exitLog, string expectedBadge)
    {
        File.WriteAllText(_logPath, EnterRoomLog + exitLog);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var info = monitor.Poll();

        Assert.False(info.InRoom);
        Assert.False(info.HasDisconnectAlert);
        Assert.Null(info.DisconnectedAt);
        Assert.Equal("", info.DisconnectReason);
        Assert.Equal(expectedBadge, info.AlertBadgeText);

        var visit = Assert.Single(info.History);
        Assert.False(visit.EndedByDisconnect);
        Assert.Equal("", visit.DisconnectReason);
        Assert.NotNull(visit.LeftAt);
        Assert.DoesNotContain("queda", visit.FormatSummary(DateTime.Now));
    }

    // Nenhuma queda real apareceu nos logs analisados; o 999 é só um exemplo de "código diferente de 400".
    [Theory]
    [InlineData("Reason = 999", "999", "QUEDA (999)")]
    [InlineData("[2026-12-20 03:01:31.000] [14]", "", "QUEDA")]
    public void UnexpectedDisconnect_IsReportedAsDrop(string lineAfterPacket, string expectedReason, string expectedBadge)
    {
        File.WriteAllText(_logPath, EnterRoomLog + $"""
            [2026-12-20 03:01:30.000] [13]
            [Network] RoomConnection.DisconnectedNetworkPeerPacket battle
            {lineAfterPacket}
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var info = monitor.Poll();

        Assert.False(info.InRoom);
        Assert.True(info.HasDisconnectAlert);
        Assert.Equal(new DateTime(2026, 12, 20, 3, 1, 30), info.DisconnectedAt);
        Assert.Equal(expectedReason, info.DisconnectReason);
        Assert.Equal(expectedBadge, info.AlertBadgeText);

        var visit = Assert.Single(info.History);
        Assert.True(visit.EndedByDisconnect);
        Assert.Equal(expectedReason, visit.DisconnectReason);
        Assert.Equal(info.DisconnectedAt, visit.LeftAt);

        monitor.ClearHistory();
        Assert.True(File.Exists(_historyPath));
    }

    // O histórico nunca desmarca uma queda, então uma leitura no meio da escrita não pode acusar queda cedo demais.
    [Theory]
    [InlineData("400", false)]
    [InlineData("999", true)]
    public void DisconnectWithoutReasonYet_WaitsForNextRead(string reason, bool isDrop)
    {
        File.WriteAllText(_logPath, EnterRoomLog + """
            [2026-12-20 03:01:30.000] [13]
            [Network] RoomConnection.DisconnectedNetworkPeerPacket battle

            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var pending = monitor.Poll();
        Assert.False(pending.InRoom);
        Assert.False(pending.HasDisconnectAlert);
        Assert.False(Assert.Single(pending.History).EndedByDisconnect);

        File.AppendAllText(_logPath, $"Reason = {reason}\n");

        var decided = monitor.Poll();
        Assert.Equal(isDrop, decided.HasDisconnectAlert);
        Assert.Equal(isDrop, Assert.Single(decided.History).EndedByDisconnect);
    }

    [Fact]
    public void DetectsMenuLoadingAndInMapTransitions_WithExactLoadDuration()
    {
        // Step 1: In menu (Screen = 2) -> auto-pause ON
        File.WriteAllText(_logPath, """
            [2026-12-20 03:01:37.100] [100]
            [Loading] LoadingScreenUpdater Start LoadContent. Screen = 2.
            [2026-12-20 03:01:37.850] [101]
            [Loading] LoadingScreenUpdater Finish LoadContent. Count = 24.
            [2026-12-20 03:01:38.100] [102]
            [Loading] LoadingScreenUpdater Done. Current = 2.
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var menuInfo = monitor.Poll();
        Assert.Equal(RobRunGameState.InMenu, menuInfo.GameState);
        Assert.True(menuInfo.ShouldAutoPauseAim);
        Assert.Equal("MENU • IA PAUSADA", menuInfo.AlertBadgeText);

        // Step 2: Loading map (Screen = 3) -> still auto-paused
        File.AppendAllText(_logPath, """

            [2026-12-20 03:02:08.141] [103]
            [Loading] LoadingScreenUpdater StartLoading. Current = 3(113209132).
            [2026-12-20 03:02:08.360] [104]
            [Loading] LoadingScreenUpdater Start LoadContent. Screen = 3(113209132).
            """);

        var loadingInfo = monitor.Poll();
        Assert.Equal(RobRunGameState.Loading, loadingInfo.GameState);
        Assert.True(loadingInfo.ShouldAutoPauseAim);
        Assert.StartsWith("CARREGANDO", loadingInfo.AlertBadgeText);

        // Step 3: Map finished loading (First update applied + Done) -> auto-pause OFF + ~4.87s load time
        File.AppendAllText(_logPath, """

            [2026-12-20 03:02:10.949] [105]
            [Loading] LoadingScreenUpdater Finish LoadContent. Count = 283.
            [2026-12-20 03:02:13.014] [106]
            [Loading] BattleReadyForUpdatesUpdater First update applied.
            [2026-12-20 03:02:13.036] [107]
            [Loading] LoadingScreenUpdater Done. Current = 3(113209132).
            [2026-12-20 03:02:14.259] [108]
            [EOS] battle-cc787647 - Successfully joined room.
            """);

        var mapInfo = monitor.Poll();
        Assert.Equal(RobRunGameState.InMap, mapInfo.GameState);
        Assert.False(mapInfo.ShouldAutoPauseAim);
        Assert.True(mapInfo.LastMapLoadSeconds.HasValue);
        Assert.InRange(mapInfo.LastMapLoadSeconds!.Value, 4.8, 5.0);
        Assert.Equal(1, mapInfo.MapLoadCount);
        Assert.Contains("Load 4.9s", mapInfo.DisplayText);
    }

    [Fact]
    public void TracksRoleAndPoliceLimit_AndFlagsRepeatedFullRoom()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 14:28:00.000] [10]
            [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-sa-0-battle-gcore-5.rob-run.kefir.games. dnsAddresses=1
            [2026-12-20 14:28:01.000] [11]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=b2304f12... peer=a6e48c3d...
            [2026-12-20 14:28:03.000] [12]
            [EOS] battle-b2304f12 - Successfully joined room.
            [2026-12-20 14:28:05.000] [13]
            [Info] Init role: citizen
            [2026-12-20 14:29:11.377] [14]
            [Info] Use target: city_npc_sheriff_name
            [2026-12-20 14:29:11.532] [15]
            [Network] check_limit_to_become_cop has "limit" response.
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var info = monitor.Poll();

        Assert.True(info.InRoom);
        Assert.Equal("citizen", info.CurrentRole);
        Assert.Equal("Civil", info.CurrentRoleDisplay);
        Assert.True(info.PoliceSlotsFull);
        Assert.Equal(1, info.PoliceLimitHits);
        Assert.Equal("POLÍCIA LOTADA", info.AlertBadgeText);
        Assert.Contains("Civil", info.DisplayText);

        // Leave room and hop back into the same room -> should immediately flag REPETIDA • POLÍCIA LOTADA
        File.AppendAllText(_logPath, """

            [2026-12-20 14:30:00.000] [16]
            [EOS] battle-b2304f12 - Successfully left room.
            [2026-12-20 14:32:00.000] [17]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=b2304f12... peer=a6e48c3d...
            [2026-12-20 14:32:02.000] [18]
            [EOS] battle-b2304f12 - Successfully joined room.
            [2026-12-20 14:32:04.000] [19]
            [Info] Role changed: citizen -> robber
            """);

        var reentered = monitor.Poll();
        Assert.True(reentered.IsRepeatedRoom);
        Assert.True(reentered.PoliceSlotsFull);
        Assert.Equal("Criminoso", reentered.CurrentRoleDisplay);
        Assert.Contains("REPETIDA", reentered.AlertBadgeText);
        Assert.Contains("POLÍCIA LOTADA", reentered.AlertBadgeText);
    }

    [Fact]
    public void TracksHeldWeaponAndConsumables_FromPlayerLog()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 14:40:00.000] [10]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=b2304f12... peer=a6e48c3d...
            [2026-12-20 14:40:02.000] [11]
            [EOS] battle-b2304f12 - Successfully joined room.
            [2026-12-20 14:40:05.000] [12]
            [Info] Item taken in hands: kl545_m3
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var autoInfo = monitor.Poll();
        Assert.Equal("kl545_m3", autoInfo.CurrentItemInHands);
        Assert.Equal(RobRunHeldItemKind.AutomaticWeapon, autoInfo.CurrentItemKind);
        Assert.Equal("KL545 M3", autoInfo.CurrentItemDisplay);

        File.AppendAllText(_logPath, """

            [2026-12-20 14:40:10.000] [13]
            [Info] Item switched: kl545_m3 -> armor_plate_1
            """);

        var armorInfo = monitor.Poll();
        Assert.Equal("armor_plate_1", armorInfo.CurrentItemInHands);
        Assert.Equal(RobRunHeldItemKind.Consumable, armorInfo.CurrentItemKind);
        Assert.Equal("Placa Colete 1", armorInfo.CurrentItemDisplay);

        File.AppendAllText(_logPath, """

            [2026-12-20 14:40:15.000] [14]
            [Info] Item switched: armor_plate_1 -> lbr44_m1
            """);

        var semiInfo = monitor.Poll();
        Assert.Equal("lbr44_m1", semiInfo.CurrentItemInHands);
        Assert.Equal(RobRunHeldItemKind.SemiAutoWeapon, semiInfo.CurrentItemKind);

        File.AppendAllText(_logPath, """

            [2026-12-20 14:40:20.000] [15]
            [Info] Item removed from hands: lbr44_m1
            """);

        var emptyInfo = monitor.Poll();
        Assert.Equal("", emptyInfo.CurrentItemInHands);
        Assert.Equal(RobRunHeldItemKind.None, emptyInfo.CurrentItemKind);
    }

    [Fact]
    public void MergeIntoSessionInfo_PrefersFastCombatState_WhenGameRunningAndActive()
    {
        File.WriteAllText(_logPath, """
            [2026-12-20 14:40:00.000] [10]
            [Network] ConnectUpdater.GetAddress completed id=battle host=prod-game-sa-0-battle-gcore-5.rob-run.kefir.games. dnsAddresses=1
            [2026-12-20 14:40:01.000] [11]
            [Network] ConnectUpdater.GetPing completed id=battle address=178.107.14.201 ping=42
            [2026-12-20 14:40:02.000] [12]
            [Network] ConnectUpdater.PeerAuthorize started id=battle destination=b2304f12... peer=a6e48c3d...
            [2026-12-20 14:40:03.000] [13]
            [EOS] battle-b2304f12 - Successfully joined room.
            [2026-12-20 14:40:04.000] [14]
            [Info] Init state: 2
            [2026-12-20 14:40:05.000] [15]
            [Info] Item taken in hands: armor_plate_1
            """);

        var monitor = new RobRunSessionMonitor(_logPath, _historyPath, () => true);
        var slowSnapshot = monitor.Poll();
        Assert.Equal(RobRunCharacterState.InVehicle, slowSnapshot.CharacterState);
        Assert.Equal("armor_plate_1", slowSnapshot.CurrentItemInHands);

        var fastSnapshot = new FastCombatStateSnapshot(
            InRoom: true,
            GameState: RobRunGameState.InMap,
            CharacterState: RobRunCharacterState.OnFoot,
            CurrentItemInHands: "kl545_m3",
            CurrentItemKind: RobRunHeldItemKind.AutomaticWeapon,
            LastNonCombatInteractionAt: null);

        var merged = RobRunFastCombatTracker.MergeIntoSessionInfo(slowSnapshot, fastSnapshot, hasFastState: true);
        Assert.Equal("battle-b2304f12", merged.RoomId);
        Assert.Equal(42, merged.PingMs);
        Assert.Equal(RobRunCharacterState.OnFoot, merged.CharacterState);
        Assert.False(merged.IsNonCombatState);
        Assert.Equal("kl545_m3", merged.CurrentItemInHands);
        Assert.Equal(RobRunHeldItemKind.AutomaticWeapon, merged.CurrentItemKind);

        // When the game is closed or fast state is not ready yet, the slow snapshot is returned unchanged.
        var closedSnapshot = slowSnapshot with { GameRunning = false };
        Assert.Equal(closedSnapshot, RobRunFastCombatTracker.MergeIntoSessionInfo(closedSnapshot, fastSnapshot, hasFastState: true));
        Assert.Equal(slowSnapshot, RobRunFastCombatTracker.MergeIntoSessionInfo(slowSnapshot, fastSnapshot, hasFastState: false));
    }
}
