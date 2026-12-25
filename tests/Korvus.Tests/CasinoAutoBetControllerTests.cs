using Korvus.Casino;
using System.Globalization;
using Xunit;

namespace Korvus.Tests;

/// <summary>Runs the auto-bet against a simulated table clock. No real capture, cursor move or click ever happens.</summary>
public sealed class CasinoAutoBetControllerTests
{
    private const int W = 1920, H = 1080;

    // Timeline measured on real captures, counted from the first reading of the result.
    private const int TableBackMs = 4_500, BetsOpenMs = 11_300, BetsCloseMs = 31_300;

    private static readonly CapturedWindowFrame WheelFrame = Paint(table: false, countdown: false, total: 0);
    private static readonly CapturedWindowFrame ClosedTableFrame = Paint(table: true, countdown: false, total: 0);
    private static readonly CapturedWindowFrame OpenTableFrame = Paint(table: true, countdown: true, total: 0);
    private static readonly CapturedWindowFrame OpenTableWithBetFrame = Paint(table: true, countdown: true, total: 1);

    private static CapturedWindowFrame Paint(bool table, bool countdown, int total)
    {
        var px = new byte[W * H * 4];
        void Fill(int x0, int y0, int x1, int y1, byte r, byte g, byte b)
        {
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * W + x) * 4;
                    px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255;
                }
        }

        Fill(0, 0, W, H, 30, 120, 60);
        if (table)
        {
            for (int n = 1; n <= 36; n++)
            {
                var (nx, ny) = RouletteCore.TableCoordsNorm[n.ToString(CultureInfo.InvariantCulture)];
                int cx = (int)(nx * W), cy = (int)(ny * H);
                if (RouletteCore.RedNumbers.Contains(n)) Fill(cx - 40, cy - 40, cx + 40, cy + 40, 210, 40, 30);
                else Fill(cx - 40, cy - 40, cx + 40, cy + 40, 30, 28, 25);
            }
        }
        if (countdown) Fill(935, 55, 985, 105, 255, 255, 255);
        Fill(1800, 152, 1860, 182, 250, 190, 40);
        if (total > 0) Fill(1760, 152, 1790, 182, 250, 190, 40);
        return new CapturedWindowFrame(new IntPtr(42), 0, 0, W, H, px, "ROB RUN");
    }

    private sealed class FakeTable : ICasinoBetEnvironment
    {
        public int NowMs;
        public int CloseMs = BetsCloseMs;
        public bool OpensForBets = true;
        public bool AcceptsChips = true;
        public int Captures;
        public (int X, int Y) Cursor;
        public Action<FakeTable>? OnClick;
        public List<(int Ms, int X, int Y)> Clicks { get; } = new();

        public CapturedWindowFrame? Capture(string windowTitle, string? windowClass)
        {
            Captures++;
            if (NowMs < TableBackMs || NowMs >= CloseMs) return WheelFrame;
            if (NowMs < BetsOpenMs || !OpensForBets) return ClosedTableFrame;
            return Clicks.Count > 0 && AcceptsChips ? OpenTableWithBetFrame : OpenTableFrame;
        }

        public bool IsForeground(IntPtr hwnd) => true;
        public bool MoveCursor(int x, int y) { Cursor = (x, y); return true; }
        public (int X, int Y)? GetCursorPosition() => Cursor;
        public Task<bool> ClickAsync()
        {
            Clicks.Add((NowMs, Cursor.X, Cursor.Y));
            NowMs += 24;
            OnClick?.Invoke(this);
            return Task.FromResult(true);
        }
        public Task DelayAsync(int ms, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            NowMs += ms;
            return Task.CompletedTask;
        }
    }

    private static (int X, int Y) CellOf(string target)
    {
        var (x, y) = RouletteCore.TableCoordsNorm[target];
        return ((int)Math.Round(x * W), (int)Math.Round(y * H));
    }

    [Fact]
    public async Task DefaultSettings_ClickOnlyWhileTheGameAcceptsBets()
    {
        var table = new FakeTable();
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            new[] { "vermelho", "17" }, new CasinoSettings(), 1, CancellationToken.None);

        Assert.True(bet.Placed, bet.Status);
        Assert.Equal(2, table.Clicks.Count);
        Assert.All(table.Clicks, c => Assert.InRange(c.Ms, BetsOpenMs, BetsCloseMs));
        Assert.Equal(CellOf("vermelho"), (table.Clicks[0].X, table.Clicks[0].Y));
        Assert.Equal(CellOf("17"), (table.Clicks[1].X, table.Clicks[1].Y));
    }

    [Fact]
    public void BettingOpen_ToleratesCoveredRow_ButRejectsDarkSceneWithWhiteText()
    {
        static CapturedWindowFrame Darken(int y0, int y1)
        {
            var px = (byte[])OpenTableFrame.BgraPixels.Clone();
            for (int i = y0 * W * 4; i < y1 * W * 4; i++)
                if (i % 4 != 3) px[i] = 35;
            return OpenTableFrame with { BgraPixels = px };
        }

        Assert.True(RouletteTableDetector.IsBettingOpen(OpenTableFrame));
        Assert.False(RouletteTableDetector.IsBettingOpen(ClosedTableFrame));
        Assert.False(RouletteTableDetector.IsBettingOpen(WheelFrame));
        Assert.True(RouletteTableDetector.IsBettingOpen(Darken(200, 300)));   // winners banner over the top row
        Assert.False(RouletteTableDetector.IsBettingOpen(Darken(120, 1080))); // dark screen, countdown-like text only
    }

    [Fact]
    public async Task TableNeverOpens_SendsNoClick()
    {
        var table = new FakeTable { OpensForBets = false };
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            new[] { "preto" }, new CasinoSettings(), 1, CancellationToken.None);

        Assert.False(bet.Placed);
        Assert.False(bet.ShouldDisarm);
        Assert.Empty(table.Clicks);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 4)]
    public async Task JamesBond_KeepsTenToOneProportion_AndFitsTheBettingWindow(int clicks, int paroli)
    {
        var table = new FakeTable();
        var targets = RouletteCore.GetTableTargets("james_bond", new RoulettePrediction());
        var weights = RouletteCore.GetTableTargetWeights("james_bond");
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            targets, new CasinoSettings { AutoBetClicksPerTarget = clicks, AutoBetMaxChipsPerSpin = 0 }, paroli, CancellationToken.None, weights);

        Assert.StartsWith("Aposta enviada", bet.Status);
        Assert.Equal(8, bet.UnitsByTarget.Count);
        Assert.Equal(bet.UnitsByTarget["0"] * 10, bet.UnitsByTarget["alto"]);
        var (hit, net, _) = RouletteCore.EvaluateRealTargetsBet(
            bet.UnitsByTarget.Keys.ToList(), 1, RouletteCore.CreateRow(1, DateTime.Now, 25, 1, "s", 43), bet.UnitsByTarget);
        Assert.True(hit);
        Assert.Equal(3 * bet.UnitsByTarget["0"], net);
    }

    [Fact]
    public async Task TableClosesMidBet_ReportsOnlyChipsReallyClicked()
    {
        var table = new FakeTable { CloseMs = BetsOpenMs + 2_000 };
        var targets = RouletteCore.GetTableTargets("rand12", new RoulettePrediction { Rand12 = Enumerable.Range(1, 12).ToList() });
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            targets, new CasinoSettings { AutoBetClicksPerTarget = 5, AutoBetMaxChipsPerSpin = 0 }, 1, CancellationToken.None);

        Assert.True(bet.Placed);
        Assert.Contains("mesa fechou", bet.Status);
        Assert.Equal(table.Clicks.Count, bet.UnitsByTarget.Values.Sum());
        Assert.True(bet.UnitsByTarget.Count < 12);
    }

    [Fact]
    public async Task EmergencyCancelMidBet_StopsAtOnce_AndKeepsPlacedChipsInTheScore()
    {
        using var cts = new CancellationTokenSource();
        var table = new FakeTable { OnClick = t => { if (t.Clicks.Count == 3) cts.Cancel(); } };
        var targets = new[] { "1", "2", "3", "4", "5", "6" };
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            targets, new CasinoSettings { AutoBetMaxChipsPerSpin = 0 }, 1, cts.Token);

        Assert.Equal(3, table.Clicks.Count);
        Assert.True(bet.Placed);
        Assert.Equal(new[] { "1", "2", "3" }, bet.UnitsByTarget.Keys);
    }

    [Fact]
    public async Task GameRefusesChip_DisarmsAndRecordsNothing()
    {
        var table = new FakeTable { AcceptsChips = false };
        var controller = new CasinoAutoBetController(table);
        var bet = await controller.ExecuteBetAsync(new[] { "par" }, new CasinoSettings(), 1, CancellationToken.None);

        Assert.False(bet.Placed);
        Assert.True(bet.ShouldDisarm);
        Assert.Empty(bet.UnitsByTarget);
        Assert.Equal(0, controller.AutoBetsExecutedThisSession);
    }

    [Fact]
    public async Task ManualMouseMove_PausesTheBet_WhenEnabled()
    {
        var table = new FakeTable { OnClick = t => t.Cursor = (t.Cursor.X + 300, t.Cursor.Y) };
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            new[] { "1", "2", "3" }, new CasinoSettings { AutoBetPauseOnMouseMove = true }, 1, CancellationToken.None);

        Assert.Single(table.Clicks);
        Assert.True(bet.ShouldDisarm);
        Assert.True(bet.Placed);
    }

    [Fact]
    public async Task DefaultSettings_DoNotPauseOnMouseMove()
    {
        var table = new FakeTable { OnClick = t => t.Cursor = (t.Cursor.X + 300, t.Cursor.Y) };
        var bet = await new CasinoAutoBetController(table).ExecuteBetAsync(
            new[] { "1", "2", "3" }, new CasinoSettings(), 1, CancellationToken.None);

        Assert.Equal(3, table.Clicks.Count);
        Assert.False(bet.ShouldDisarm);
        Assert.True(bet.Placed);
    }

    [Fact]
    public async Task LaunchAutoBet_AfterDisarm_NeverTouchesTheTable()
    {
        var table = new FakeTable();
        using var manager = new CasinoManager(new CasinoAutoBetController(table));
        manager.LaunchAutoBet(new StrategyRecommendation("cor", "Cor", "", new[] { "vermelho" }, true));
        await Task.Delay(150);

        Assert.Equal(0, table.Captures);
        Assert.Empty(table.Clicks);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(129)]
    public void MissedSpin_VoidsPendingBet_InsteadOfScoringAnotherSpin(int? interval)
    {
        var tracker = new CasinoBetSessionTracker();
        tracker.PlaceBet(new[] { "vermelho" }, 1, "cor");
        string? stop = tracker.Settle(RouletteCore.CreateRow(9, DateTime.Now, 1, 1, "s", interval), new CasinoSettings(), enforceStops: true);

        Assert.Null(stop);
        Assert.True(tracker.LastBetWasVoided);
        Assert.False(tracker.HasPendingBet);
        Assert.Equal(0, tracker.BetsSettled);
        Assert.Equal(0, tracker.NetUnits);
    }

    [Fact]
    public void StopReason_StaysActiveAfterStop_ButLossStreakCanBeAcknowledged()
    {
        var settings = new CasinoSettings { AutoBetStopLossUnits = 10, AutoBetMaxConsecutiveLosses = 2, AutoBetMaxBetsPerSession = 0 };
        var tracker = new CasinoBetSessionTracker();
        for (int i = 0; i < 2; i++)
        {
            tracker.PlaceBet(new[] { "vermelho" }, 3, "cor");
            tracker.Settle(RouletteCore.CreateRow(i + 1, DateTime.Now, 2, 1, "s", 43), settings, enforceStops: true);
        }
        Assert.Contains("erros seguidos", tracker.GetStopReason(settings, "Auto-Aposta"));
        tracker.AcknowledgeLossStreak();
        Assert.Null(tracker.GetStopReason(settings, "Auto-Aposta"));

        tracker.PlaceBet(new[] { "vermelho" }, 4, "cor");
        tracker.Settle(RouletteCore.CreateRow(3, DateTime.Now, 2, 1, "s", 43), settings, enforceStops: true);
        tracker.AcknowledgeLossStreak();
        Assert.Contains("Stop-Loss", tracker.GetStopReason(settings, "Auto-Aposta"));
    }

    [Fact]
    public void Non16By9Resolution_ProjectsTableAndHudRegionsAccurately()
    {
        // 16:9 stays exact identity
        var ref1 = RouletteCore.TableCoordsNorm["1"];
        Assert.True(RouletteCore.TryGetTableCoordNorm("1", 1920, 1080, out double x169, out double y169));
        Assert.Equal(ref1.X, x169, 6);
        Assert.Equal(ref1.Y, y169, 6);
        Assert.Equal(1.0, RouletteCore.GetUiScale(1920, 1080), 6);

        // 1080x1080 (1:1 stretched) matches real ROB RUN captures within a few pixels
        Assert.True(RouletteCore.TryGetTableCoordNorm("3", 1080, 1080, out double x3, out double y3));
        Assert.InRange(y3 * 1080, 355, 366); // measured ~360px
        Assert.InRange(x3 * 1080, 170, 185); // measured ~177px

        Assert.True(RouletteCore.TryGetTableCoordNorm("preto", 1080, 1080, out double xPreto, out double yPreto));
        Assert.InRange(xPreto * 1080, 455, 468); // measured ~461.5px
        Assert.InRange(yPreto * 1080, 668, 682); // measured ~675.5px

        // Diamond ROI at 1080x1080 frames the result digits (~cy=117, digits y=[104..130])
        var (dx0, dy0, dx1, dy1) = RouletteVisionEngine.GetDiamondRoi(1080, 1080);
        Assert.InRange((dy0 + dy1) / 2.0, 113, 121);
        Assert.True(dy0 <= 104 && dy1 >= 130);
        Assert.True(dx0 <= 525 && dx1 >= 555);
    }

    [Fact]
    public async Task Square1080x1080_DetectsOpenTableAndClicksProjectedCells()
    {
        const int sw = 1080, sh = 1080;
        CapturedWindowFrame PaintSquare(bool table, bool countdown, int total)
        {
            var px = new byte[sw * sh * 4];
            void Fill(int x0, int y0, int x1, int y1, byte r, byte g, byte b)
            {
                x0 = Math.Clamp(x0, 0, sw); x1 = Math.Clamp(x1, 0, sw);
                y0 = Math.Clamp(y0, 0, sh); y1 = Math.Clamp(y1, 0, sh);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int i = (y * sw + x) * 4;
                        px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255;
                    }
            }

            Fill(0, 0, sw, sh, 30, 120, 60);
            if (table)
            {
                for (int n = 1; n <= 36; n++)
                {
                    RouletteCore.TryGetTableCoordNorm(n.ToString(CultureInfo.InvariantCulture), sw, sh, out double nx, out double ny);
                    int cx = (int)Math.Round(nx * sw), cy = (int)Math.Round(ny * sh);
                    if (RouletteCore.RedNumbers.Contains(n)) Fill(cx - 24, cy - 24, cx + 24, cy + 24, 210, 40, 30);
                    else Fill(cx - 24, cy - 24, cx + 24, cy + 24, 30, 28, 25);
                }
            }
            if (countdown) Fill(520, 37, 560, 69, 255, 255, 255);
            Fill(998, 103, 1046, 118, 250, 190, 40);
            if (total > 0) Fill(970, 103, 995, 118, 250, 190, 40);
            return new CapturedWindowFrame(new IntPtr(77), 0, 0, sw, sh, px, "ROB RUN");
        }

        var open = PaintSquare(table: true, countdown: true, total: 0);
        var openBet = PaintSquare(table: true, countdown: true, total: 1);
        var closed = PaintSquare(table: true, countdown: false, total: 0);

        Assert.True(RouletteTableDetector.IsBettingOpen(open));
        Assert.False(RouletteTableDetector.IsBettingOpen(closed));
        Assert.True(RouletteTableDetector.HasTotalBetChanged(
            RouletteTableDetector.ReadTotalBetMask(open),
            RouletteTableDetector.ReadTotalBetMask(openBet)));

        var env = new SquareFakeTable(open, openBet);
        var bet = await new CasinoAutoBetController(env).ExecuteBetAsync(
            new[] { "vermelho", "17" }, new CasinoSettings(), 1, CancellationToken.None);

        Assert.True(bet.Placed, bet.Status);
        Assert.Equal(2, env.Clicks.Count);
        RouletteCore.TryGetTableCoordNorm("vermelho", sw, sh, out double vx, out double vy);
        RouletteCore.TryGetTableCoordNorm("17", sw, sh, out double n17x, out double n17y);
        Assert.Equal(((int)Math.Round(vx * sw), (int)Math.Round(vy * sh)), env.Clicks[0]);
        Assert.Equal(((int)Math.Round(n17x * sw), (int)Math.Round(n17y * sh)), env.Clicks[1]);
    }

    private sealed class SquareFakeTable : ICasinoBetEnvironment
    {
        private readonly CapturedWindowFrame _before;
        private readonly CapturedWindowFrame _after;
        public (int X, int Y) Cursor;
        public List<(int X, int Y)> Clicks { get; } = new();

        public SquareFakeTable(CapturedWindowFrame before, CapturedWindowFrame after)
        {
            _before = before;
            _after = after;
        }

        public CapturedWindowFrame? Capture(string windowTitle, string? windowClass) =>
            Clicks.Count > 0 ? _after : _before;
        public bool IsForeground(IntPtr hwnd) => true;
        public bool MoveCursor(int x, int y) { Cursor = (x, y); return true; }
        public (int X, int Y)? GetCursorPosition() => Cursor;
        public Task<bool> ClickAsync() { Clicks.Add(Cursor); return Task.FromResult(true); }
        public Task DelayAsync(int ms, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    }
}
