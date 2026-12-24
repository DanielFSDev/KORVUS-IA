using Korvus.Casino;
using Xunit;

namespace Korvus.Tests;

public sealed class CasinoRulesTests
{
    private static RouletteSpinRow Spin(int round, int number, string session = "ses_test") =>
        RouletteCore.CreateRow(round, new DateTime(2026, 12, 20, 3, 0, 0).AddSeconds(round * 42), number, 0.99, session, 42);

    [Fact]
    public void ParoliProgression_Cycles1x2x4x1x_AndResetsOnLoss()
    {
        var settings = new CasinoSettings
        {
            AutoBetUseParoliProgression = true,
            AutoBetStopWinUnits = 0,
            AutoBetStopLossUnits = 0,
            AutoBetMaxConsecutiveLosses = 0,
            AutoBetMaxBetsPerSession = 0
        };

        var tracker = new CasinoBetSessionTracker();
        var targets = new[] { "vermelho" };

        // Start 1x
        Assert.Equal(1, tracker.GetParoliMultiplier(true, "cor"));

        // Win #1 (red 1) -> step 1 => 2x
        tracker.PlaceBet(targets, clicksPerTarget: 1, "cor");
        tracker.Settle(Spin(1, 1), settings, enforceStops: true);
        Assert.Equal(2, tracker.GetParoliMultiplier(true, "cor"));

        // Win #2 (red 3) -> step 2 => 4x
        tracker.PlaceBet(targets, clicksPerTarget: 2, "cor");
        tracker.Settle(Spin(2, 3), settings, enforceStops: true);
        Assert.Equal(4, tracker.GetParoliMultiplier(true, "cor"));

        // Win #3 (red 5) -> completes cycle, resets to 1x
        tracker.PlaceBet(targets, clicksPerTarget: 4, "cor");
        tracker.Settle(Spin(3, 5), settings, enforceStops: true);
        Assert.Equal(1, tracker.GetParoliMultiplier(true, "cor"));
        Assert.Equal(7, tracker.NetUnits);
        Assert.Equal(3, tracker.MaxWinStreak);

        // Win -> 2x, then Loss (black 2) -> resets to 1x
        tracker.PlaceBet(targets, clicksPerTarget: 1, "cor");
        tracker.Settle(Spin(4, 7), settings, enforceStops: true);
        Assert.Equal(2, tracker.GetParoliMultiplier(true, "cor"));

        tracker.PlaceBet(targets, clicksPerTarget: 2, "cor");
        tracker.Settle(Spin(5, 2), settings, enforceStops: true);
        Assert.Equal(1, tracker.GetParoliMultiplier(true, "cor"));
        Assert.Equal(1, tracker.ConsecutiveLosses);
    }

    [Fact]
    public void StopWin_TriggersWhenNetUnitsReachesLimit()
    {
        var settings = new CasinoSettings
        {
            AutoBetStopWinUnits = 4,
            AutoBetStopLossUnits = 20,
            AutoBetMaxConsecutiveLosses = 4,
            AutoBetMaxBetsPerSession = 0
        };

        var tracker = new CasinoBetSessionTracker();
        tracker.PlaceBet(new[] { "vermelho" }, clicksPerTarget: 4, "cor");

        string? stop = tracker.Settle(Spin(1, 32), settings, enforceStops: true, modeLabel: "Simulação");

        Assert.NotNull(stop);
        Assert.Contains("Stop-Win", stop);
        Assert.Equal(4, tracker.NetUnits);
    }

    [Fact]
    public void StopLoss_AndConsecutiveLossStop_TriggerProperlyAndTrackEquityCurve()
    {
        var settings = new CasinoSettings
        {
            AutoBetStopWinUnits = 20,
            AutoBetStopLossUnits = 10,
            AutoBetMaxConsecutiveLosses = 3,
            AutoBetMaxBetsPerSession = 0
        };

        var tracker = new CasinoBetSessionTracker();
        var targets = new[] { "vermelho" };

        // 3 consecutive losses of 2 units each -> triggers consecutive loss stop (-6 units)
        string? stop1 = null;
        for (int i = 1; i <= 3; i++)
        {
            tracker.PlaceBet(targets, clicksPerTarget: 2, "cor");
            stop1 = tracker.Settle(Spin(i, 2), settings, enforceStops: true);
        }

        Assert.NotNull(stop1);
        Assert.Contains("3 erros seguidos", stop1);
        Assert.Equal(-6, tracker.NetUnits);
        Assert.Equal(3, tracker.MaxLossStreak);
        Assert.Equal(6, tracker.MaxDrawdownUnits);
        Assert.Equal(new[] { 0, -2, -4, -6 }, tracker.EquityCurve);

        // Now test Stop-Loss trigger directly
        var lossSettings = new CasinoSettings
        {
            AutoBetStopLossUnits = 5,
            AutoBetMaxConsecutiveLosses = 0,
            AutoBetMaxBetsPerSession = 0
        };
        var lossTracker = new CasinoBetSessionTracker();
        lossTracker.PlaceBet(targets, clicksPerTarget: 5, "cor");
        string? stopLoss = lossTracker.Settle(Spin(1, 0), lossSettings, enforceStops: true);

        Assert.NotNull(stopLoss);
        Assert.Contains("Stop-Loss", stopLoss);
        Assert.Equal(-5, lossTracker.NetUnits);
    }

    [Fact]
    public void CsvAnalytics_ReplaysLastSessionOrFullHistory()
    {
        var rows = new List<RouletteSpinRow>
        {
            Spin(1, 1, "ses_old"),
            Spin(2, 3, "ses_old"),
            Spin(3, 5, "ses_old"),
            Spin(4, 2, "ses_new"),
            Spin(5, 4, "ses_new"),
            Spin(6, 6, "ses_new"),
            Spin(7, 8, "ses_new"),
            Spin(8, 10, "ses_new")
        };

        var settings = new CasinoSettings
        {
            PinnedStrategyKey = "cor",
            WarmupSpins = 0,
            RequireProfit = false,
            AutoBetClicksPerTarget = 1,
            AutoBetUseParoliProgression = true
        };

        var lastSession = CasinoCsvAnalytics.ReplayHistory(rows, settings, onlyLastSession: true);
        var fullHistory = CasinoCsvAnalytics.ReplayHistory(rows, settings, onlyLastSession: false);

        Assert.Equal(5, lastSession.SpinsAnalyzed);
        Assert.Equal(8, fullHistory.SpinsAnalyzed);
        Assert.True(lastSession.BetsSettled > 0);
        Assert.True(fullHistory.BetsSettled > lastSession.BetsSettled);
        Assert.Equal(lastSession.BetsSettled + 1, lastSession.EquityCurve.Count);
    }

    [Fact]
    public void ResizeBgraRegionToChwFloat_ConvertsRoiBgraToNormalizedRgbPlanes()
    {
        // 4x4 BGRA image where bottom-right 2x2 ROI is pure (B=51, G=153, R=255, A=255).
        int w = 4, h = 4;
        byte[] bgra = new byte[w * h * 4];
        for (int y = 2; y < 4; y++)
        {
            for (int x = 2; x < 4; x++)
            {
                int idx = (y * w + x) * 4;
                bgra[idx] = 51;      // B -> 0.2
                bgra[idx + 1] = 153; // G -> 0.6
                bgra[idx + 2] = 255; // R -> 1.0
                bgra[idx + 3] = 255; // A
            }
        }

        float[] dst = new float[3 * 2 * 2];
        Assert.True(CasinoOnnxModelEngine.ResizeBgraRegionToChwFloat(bgra, w, h, 2, 2, 2, 2, dst, 2, 2));

        int plane = 4;
        for (int i = 0; i < plane; i++)
        {
            Assert.InRange(dst[i], 0.99f, 1.01f);                 // R
            Assert.InRange(dst[plane + i], 0.59f, 0.61f);         // G
            Assert.InRange(dst[(plane * 2) + i], 0.19f, 0.21f);   // B
        }

        Assert.False(CasinoOnnxModelEngine.ResizeBgraRegionToChwFloat(bgra, w, h, 0, 0, 2, 2, new float[2], 2, 2));
    }

    [Fact]
    public void EvaluateRealTargetsBet_AppliesJamesBondAndCorColCruzWeightsCorrectly()
    {
        var jbTargets = RouletteCore.GetTableTargets("james_bond", new RoulettePrediction());
        var jbWeights = RouletteCore.GetTableTargetWeights("james_bond");
        Assert.NotNull(jbWeights);

        // High (19-36): 10*2 - 17 = +3 net units (profitable, not -6!)
        var (hitHigh, netHigh, riskHigh) = RouletteCore.EvaluateRealTargetsBet(jbTargets, 1, Spin(1, 25), jbWeights);
        Assert.True(hitHigh);
        Assert.Equal(17, riskHigh);
        Assert.Equal(3, netHigh);

        // Zero or 13..18: 36 - 17 = +19 net units
        var (hitZero, netZero, _) = RouletteCore.EvaluateRealTargetsBet(jbTargets, 1, Spin(2, 0), jbWeights);
        Assert.True(hitZero);
        Assert.Equal(19, netZero);

        // 1..12: -17 net units
        var (hitLow, netLow, _) = RouletteCore.EvaluateRealTargetsBet(jbTargets, 1, Spin(3, 5), jbWeights);
        Assert.False(hitLow);
        Assert.Equal(-17, netLow);

        // cor_col_cruz: preto=2, col_3a=1 (risk=3)
        var ccTargets = RouletteCore.GetTableTargets("cor_col_cruz", new RoulettePrediction());
        var ccWeights = RouletteCore.GetTableTargetWeights("cor_col_cruz");
        var (hitBoth, netBoth, riskCc) = RouletteCore.EvaluateRealTargetsBet(ccTargets, 1, Spin(4, 6), ccWeights); // 6 = Preto + 3a col
        Assert.True(hitBoth);
        Assert.Equal(3, riskCc);
        Assert.Equal(4, netBoth);
    }

    [Fact]
    public void ResolveMultiModelConsensus_HandlesAgreementDisagreementAndFallback()
    {
        var onnx19 = new RouletteDetectionResult(19, 0.98, "Vermelho", "ONNX (A)");
        var native19 = new RouletteDetectionResult(19, 0.91, "Vermelho", "Nativo (NCC)");
        var native18 = new RouletteDetectionResult(18, 0.92, "Vermelho", "Nativo (NCC)");
        var onnx19Low = new RouletteDetectionResult(19, 0.72, "Vermelho", "ONNX (A)");

        // 2/2 agreement -> confirmed
        var agreed = CasinoManager.ResolveMultiModelConsensus(new[] { onnx19, native19 }, activeEngineCount: 2);
        Assert.NotNull(agreed);
        Assert.Equal(19, agreed!.Number);
        Assert.Equal(0.98, agreed.Confidence);

        // 1 vs 1 disagreement -> rejected (wait next tick)
        var conflict = CasinoManager.ResolveMultiModelConsensus(new[] { onnx19, native18 }, activeEngineCount: 2);
        Assert.Null(conflict);

        // 2 vs 1 majority (3 engines) -> confirmed
        var onnxB19 = new RouletteDetectionResult(19, 0.95, "Vermelho", "ONNX (B)");
        var majority = CasinoManager.ResolveMultiModelConsensus(new[] { onnx19, onnxB19, native18 }, activeEngineCount: 3);
        Assert.NotNull(majority);
        Assert.Equal(19, majority!.Number);

        // Single-engine fallback requires high confidence (>= 0.85 for ONNX)
        Assert.NotNull(CasinoManager.ResolveMultiModelConsensus(new[] { onnx19 }, activeEngineCount: 2));
        Assert.Null(CasinoManager.ResolveMultiModelConsensus(new[] { onnx19Low }, activeEngineCount: 2));
    }

    [Fact]
    public void AppendCsvRow_WritesAndReadsBackWithoutDataLoss()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "korvus_csv_test_" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            string csvPath = System.IO.Path.Combine(tempDir, "historico_cassino.csv");
            Assert.True(RoulettePaperSimulator.AppendCsvRow(csvPath, Spin(1, 17, "ses_1")));
            Assert.True(RoulettePaperSimulator.AppendCsvRow(csvPath, Spin(2, 0, "ses_1")));

            var loaded = RoulettePaperSimulator.LoadCsvHistory(csvPath);
            Assert.Equal(2, loaded.Count);
            Assert.Equal(17, loaded[0].Number);
            Assert.Equal(0, loaded[1].Number);
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ParoliProgression_DoesNotAdvanceWhenDisabled_AndResetsOnStrategySwitch()
    {
        var tracker = new CasinoBetSessionTracker();
        var disabledSettings = new CasinoSettings { AutoBetUseParoliProgression = false };
        var enabledSettings = new CasinoSettings { AutoBetUseParoliProgression = true };

        // Win while Paroli is OFF -> ParoliStep must remain 0 so enabling Paroli later starts at 1x
        tracker.PlaceBet(new[] { "vermelho" }, clicksPerTarget: 1, "cor");
        tracker.Settle(Spin(1, 1), disabledSettings, enforceStops: false);
        Assert.Equal(0, tracker.ParoliStep);
        Assert.Equal(1, tracker.GetParoliMultiplier(true, "cor"));

        // Win with Paroli ON on "cor" -> 2x for "cor", but 1x if switching to "paridade"
        tracker.PlaceBet(new[] { "vermelho" }, clicksPerTarget: 1, "cor");
        tracker.Settle(Spin(2, 3), enabledSettings, enforceStops: false);
        Assert.Equal(2, tracker.GetParoliMultiplier(true, "cor"));
        Assert.Equal(1, tracker.GetParoliMultiplier(true, "paridade"));
    }

    [Fact]
    public void ClearCsvWithBackup_PreservesBackup_AndAppendCsvRowHandlesMissingTrailingNewline()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "korvus_csv_bak_" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempDir);
        try
        {
            string csvPath = System.IO.Path.Combine(tempDir, "historico_cassino.csv");
            // Write semicolon-delimited header + 1 row WITHOUT trailing newline
            System.IO.File.WriteAllText(
                csvPath,
                "rodada;timestamp;numero;cor;confianca;sessao;intervalo_s\n1;2026-12-20 03:00:42;17;Preto;0.990;ses_1;42");

            Assert.True(RoulettePaperSimulator.AppendCsvRow(csvPath, Spin(2, 32, "ses_1")));
            var rows = RoulettePaperSimulator.LoadCsvHistory(csvPath);
            Assert.Equal(2, rows.Count);
            Assert.Equal(17, rows[0].Number);
            Assert.Equal(32, rows[1].Number);

            Assert.True(RoulettePaperSimulator.ClearCsvWithBackup(csvPath, out string? backupPath));
            Assert.False(System.IO.File.Exists(csvPath));
            Assert.False(string.IsNullOrWhiteSpace(backupPath));
            Assert.True(System.IO.File.Exists(backupPath!));
            Assert.Equal(2, RoulettePaperSimulator.LoadCsvHistory(backupPath!).Count);
        }
        finally
        {
            try { System.IO.Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CasinoSettings_CloneAndNormalize_SanitizeInvalidEngineMode()
    {
        var s = new CasinoSettings
        {
            EngineMode = (CasinoEngineMode)999,
            MovingWindow = 77,
            WarmupSpins = -5
        };
        s.Normalize();

        Assert.Equal(CasinoEngineMode.CasinoOnnxModel, s.EngineMode);
        Assert.Equal(50, s.MovingWindow);
        Assert.Equal(0, s.WarmupSpins);

        var copy = s.Clone();
        copy.TargetWindowTitle = "OUTRA";
        Assert.NotEqual(copy.TargetWindowTitle, s.TargetWindowTitle);
    }

    [Fact]
    public void ComputeSpinOutcomes_RecordsHitsMissesAndWarmupPerRound()
    {
        var rows = new List<RouletteSpinRow>
        {
            Spin(1, 1, "ses_1"), // Red
            Spin(2, 3, "ses_1"), // Red
            Spin(3, 2, "ses_1"), // Black
            Spin(4, 5, "ses_1")  // Red
        };

        var settings = new CasinoSettings
        {
            PinnedStrategyKey = "cor",
            WarmupSpins = 0,
            RequireProfit = false
        };

        var outcomes = CasinoCsvAnalytics.ComputeSpinOutcomes(rows, settings);
        Assert.Equal(4, outcomes.Count);
        Assert.All(outcomes.Values, o => Assert.NotNull(o.Hit));
        Assert.Contains(outcomes.Values, o => o.Hit == true && o.NetUnits > 0);
        Assert.Contains(outcomes.Values, o => o.Hit == false && o.NetUnits < 0);

        // With warmup = 10 and no pinned strategy, spins have Hit == null (no active recommendation)
        var warmupOutcomes = CasinoCsvAnalytics.ComputeSpinOutcomes(rows, new CasinoSettings
        {
            PinnedStrategyKey = string.Empty,
            WarmupSpins = 10,
            RequireProfit = false
        });
        Assert.All(warmupOutcomes.Values, o => Assert.Null(o.Hit));
    }

    [Fact]
    public void MaxChipsPerSpin_CapsParoliAndFiltersHeavyStrategiesInAutoRanking()
    {
        // 2 Dúzias (2 chips base) with Paroli 4x would risk 8 chips; cap of 4 keeps it at 2 clicks/target (4 chips total).
        int duziasClicks = RouletteCore.ComputeClicksPerTarget(
            new[] { "duzia_1a", "duzia_2a" }, null, baseClicks: 1, multiplier: 4, clickIntervalMs: 120, maxChipsPerSpin: 4);
        Assert.Equal(2, duziasClicks);

        // Cor (1 chip base) with Paroli 4x fits in 4 chips total.
        int corClicks = RouletteCore.ComputeClicksPerTarget(
            new[] { "vermelho" }, null, baseClicks: 1, multiplier: 4, clickIntervalMs: 120, maxChipsPerSpin: 4);
        Assert.Equal(4, corClicks);

        // Auto #1 ranking with maxChipsPerSpin=4 must skip James Bond (17 chips) even if it has higher balance.
        var sim = new RoulettePaperSimulator();
        sim.Strategies["james_bond"].Balance = 200_000;
        sim.Strategies["james_bond"].Bets = 20;
        sim.Strategies["james_bond"].Hits = 16;
        sim.Strategies["cor"].Balance = 120_000;
        sim.Strategies["cor"].Bets = 20;
        sim.Strategies["cor"].Hits = 12;

        var pred = new RoulettePrediction { Color = "Vermelho" };
        var rec = RouletteCore.ResolveRecommendation(
            sim.Strategies, pred, pinnedKey: string.Empty, sessionSpins: 20, warmupSpins: 10,
            requireProfit: true, rankingMode: "estavel", stickyLeaderKey: null, maxChipsPerSpin: 4);

        Assert.True(rec.IsActionable);
        Assert.Equal("cor", rec.Key);
    }
}
