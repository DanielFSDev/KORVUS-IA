using System;
using System.Drawing;
using System.IO;
using Korvus.AILogic;
using Korvus.Other;
using Xunit;

namespace Korvus.Tests;

public sealed class PvpAutomationTests
{
    [Theory]
    [InlineData(true, 45f, 320, true)]
    [InlineData(true, 74f, 320, true)]
    [InlineData(true, 76f, 320, false)]
    [InlineData(true, 160f, 320, false)]
    [InlineData(false, 45f, 320, false)]
    [InlineData(true, 0f, 320, false)]
    public void ShouldUseAutoBurst_TriggersOnlyForDistantTargetsWhenEnabled(
        bool enabled,
        float boxHeightPx,
        int imageSize,
        bool expected)
    {
        bool result = AimProcessingDecisions.ShouldUseAutoBurst(enabled, boxHeightPx, imageSize);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ComputeAdaptiveCombat_AppliesLongMediumCloseProfiles()
    {
        var far = AimProcessingDecisions.ComputeAdaptiveCombat(true, targetBoxHeightPx: 50f, imageSize: 320, baseYRatio: 0.18f);
        Assert.Equal("Longe", far.BandLabel);
        Assert.Equal(0.28f, far.EffectiveYRatio, 3);
        Assert.Equal(0.70, far.DeadzoneScale, 3);
        Assert.Equal(0.88, far.SensitivityScale, 3);

        var mid = AimProcessingDecisions.ComputeAdaptiveCombat(true, targetBoxHeightPx: 100f, imageSize: 320, baseYRatio: 0.25f);
        Assert.Equal("Médio", mid.BandLabel);
        Assert.Equal(0.25f, mid.EffectiveYRatio, 3);
        Assert.Equal(1.0, mid.DeadzoneScale, 3);
        Assert.Equal(1.0, mid.SensitivityScale, 3);

        var close = AimProcessingDecisions.ComputeAdaptiveCombat(true, targetBoxHeightPx: 160f, imageSize: 320, baseYRatio: 0.18f);
        Assert.Equal("Perto", close.BandLabel);
        Assert.Equal(0.18f, close.EffectiveYRatio, 3);
        Assert.Equal(1.0, close.DeadzoneScale, 3);
        Assert.Equal(1.18, close.SensitivityScale, 3);

        var disabled = AimProcessingDecisions.ComputeAdaptiveCombat(false, targetBoxHeightPx: 50f, imageSize: 320, baseYRatio: 0.18f);
        Assert.Equal("Padrão", disabled.BandLabel);
        Assert.Equal(0.18f, disabled.EffectiveYRatio, 3);
        Assert.Equal(1.0, disabled.DeadzoneScale, 3);
        Assert.Equal(1.0, disabled.SensitivityScale, 3);
    }

    [Fact]
    public void UnscaleWideCropPrediction_Maps480To320BackToExactPhysicalScreenPixels()
    {
        // 1920x1080 screen center = (960, 540)
        var baseCrop = new Rectangle(800, 380, 320, 320);
        var wideCrop = new Rectangle(720, 300, 480, 480);

        // Detection at the exact center of the 320x320 scaled wide tensor: center=(160,160), size=(80,140)
        var widePred = new Prediction
        {
            Rectangle = new RectangleF(120f, 90f, 80f, 140f),
            Confidence = 0.85f,
            ClassId = 0,
            ClassName = "Enemy",
            CenterXTranslated = 0.5f,
            CenterYTranslated = 0.5f,
            ScreenCenterX = 0f,
            ScreenCenterY = 0f
        };

        Prediction mapped = AimProcessingDecisions.UnscaleWideCropPrediction(widePred, 320, wideCrop, baseCrop);

        // 1.5x scale -> physical width 120, height 210, centered at screen (960, 540) -> local center (160, 160)
        Assert.Equal(120f, mapped.Rectangle.Width, 2);
        Assert.Equal(210f, mapped.Rectangle.Height, 2);
        Assert.Equal(100f, mapped.Rectangle.X, 2);
        Assert.Equal(55f, mapped.Rectangle.Y, 2);
        Assert.Equal(960f, mapped.ScreenCenterX, 2);
        Assert.Equal(540f, mapped.ScreenCenterY, 2);
        Assert.Equal(0.5f, mapped.CenterXTranslated, 3);
        Assert.Equal(0.5f, mapped.CenterYTranslated, 3);
    }

    [Fact]
    public void RobRunSessionMonitor_TracksVehicleKnockedOutAndBaseInteractions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "korvus-pvp-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string logPath = Path.Combine(tempDir, "Player.log");
        string histPath = Path.Combine(tempDir, "history.json");

        try
        {
            var monitor = new RobRunSessionMonitor(logPath, histPath, () => true);

            // 1. Spawn in vehicle (state 2)
            File.WriteAllText(logPath, string.Join(Environment.NewLine, new[]
            {
                "[EOS] battle-1a2b3c4d - Successfully joined room.",
                "[Info] Init state: 2"
            }));
            var info1 = monitor.Poll();
            Assert.True(info1.InRoom);
            Assert.Equal(RobRunCharacterState.InVehicle, info1.CharacterState);
            Assert.True(info1.IsInVehicle);
            Assert.True(info1.IsNonCombatState);
            Assert.Equal("No carro", info1.CharacterStateDisplay);

            // 2. Exit vehicle -> OnFoot (state 0)
            File.AppendAllText(logPath, Environment.NewLine + "[Info] Change state: 2 -> 0" + Environment.NewLine);
            var info2 = monitor.Poll();
            Assert.Equal(RobRunCharacterState.OnFoot, info2.CharacterState);
            Assert.False(info2.IsInVehicle);
            Assert.False(info2.IsNonCombatState);

            // 3. Interact with base storage container
            File.AppendAllText(logPath, "[Info] Use target: plot_container_small" + Environment.NewLine);
            var info3 = monitor.Poll();
            Assert.NotNull(info3.LastNonCombatInteractionAt);

            // 4. Knocked out (state 5)
            File.AppendAllText(logPath, "[Info] Change state: 0 -> 5" + Environment.NewLine);
            var info4 = monitor.Poll();
            Assert.Equal(RobRunCharacterState.KnockedOut, info4.CharacterState);
            Assert.True(info4.IsNonCombatState);
            Assert.Equal("Derrubado", info4.CharacterStateDisplay);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static float[] MakeUniformChw(int size, float r, float g, float b)
    {
        int plane = size * size;
        var buf = new float[3 * plane];
        for (int i = 0; i < plane; i++)
        {
            buf[i] = r;
            buf[plane + i] = g;
            buf[plane * 2 + i] = b;
        }
        return buf;
    }

    private static void PaintDot(float[] chw, int size, int cx, int cy, int halfW, float r, float g, float b)
    {
        int plane = size * size;
        for (int y = cy - halfW; y <= cy + halfW; y++)
        {
            for (int x = cx - halfW; x <= cx + halfW; x++)
            {
                int idx = y * size + x;
                chw[idx] = r;
                chw[plane + idx] = g;
                chw[plane * 2 + idx] = b;
            }
        }
    }

    [Fact]
    public void EnemyReticleDetector_DistinguishesEnemyRed_AllyGreen_1PHalo_AndRejectsSolidObjects()
    {
        const int sz = 64;
        int cx = sz / 2;
        int cy = sz / 2;

        // 3rd-person red enemy dot at (cx, cy + 2)
        var redDot = MakeUniformChw(sz, 0.2f, 0.2f, 0.2f);
        PaintDot(redDot, sz, cx, cy + 2, 1, 0.92f, 0.28f, 0.36f);
        var redRes = EnemyReticleDetector.DetectReticle(redDot, sz);
        Assert.Equal(ReticleState.EnemyRed, redRes.State);

        // 3rd-person green ally dot at (cx, cy + 2)
        var greenDot = MakeUniformChw(sz, 0.2f, 0.2f, 0.2f);
        PaintDot(greenDot, sz, cx, cy + 2, 1, 0.20f, 0.88f, 0.30f);
        var greenRes = EnemyReticleDetector.DetectReticle(greenDot, sz);
        Assert.Equal(ReticleState.AllyGreen, greenRes.State);

        // 1st-person holosight glowing green halo at (cx, cy)
        var haloGreen = MakeUniformChw(sz, 0.15f, 0.15f, 0.15f);
        PaintDot(haloGreen, sz, cx, cy, 2, 0.26f, 0.62f, 0.28f); // outer glow
        PaintDot(haloGreen, sz, cx, cy, 1, 0.18f, 0.86f, 0.26f); // bright core
        var haloRes = EnemyReticleDetector.DetectReticle(haloGreen, sz);
        Assert.Equal(ReticleState.AllyGreen, haloRes.State);
        Assert.True(haloRes.IsFirstPersonHalo);

        // Solid green bush/foliage filling center + outer ring -> must be Neutral (NOT AllyGreen)
        var solidBush = MakeUniformChw(sz, 0.20f, 0.78f, 0.24f);
        Assert.Equal(ReticleState.Neutral, EnemyReticleDetector.DetectReticle(solidBush, sz).State);

        // Solid red car/wall -> must be Neutral (NOT EnemyRed)
        var solidCar = MakeUniformChw(sz, 0.90f, 0.20f, 0.25f);
        Assert.Equal(ReticleState.Neutral, EnemyReticleDetector.DetectReticle(solidCar, sz).State);
    }

    [Fact]
    public void ThreatTargetPriority_FavorsCloseLargeEnemyOverTinyDistantEnemy()
    {
        // Tiny distant enemy 20px off-center (height 30px on 320 crop)
        var distant = new Prediction
        {
            Rectangle = new RectangleF(170f, 145f, 16f, 30f),
            CenterXTranslated = 180f / 320f,
            CenterYTranslated = 160f / 320f,
            Confidence = 0.75f
        };

        // Close large enemy 45px off-center (height 160px on 320 crop)
        var close = new Prediction
        {
            Rectangle = new RectangleF(170f, 80f, 70f, 160f),
            CenterXTranslated = 205f / 320f,
            CenterYTranslated = 160f / 320f,
            Confidence = 0.85f
        };

        // Classic mode (disabled): distant wins because 20px < 45px
        Assert.True(
            AimProcessingDecisions.ComputeTargetPriorityScore(distant, 320, false) <
            AimProcessingDecisions.ComputeTargetPriorityScore(close, 320, false));

        // Threat mode (enabled): close enemy wins due to threat bonus
        Assert.True(
            AimProcessingDecisions.ComputeTargetPriorityScore(close, 320, true) <
            AimProcessingDecisions.ComputeTargetPriorityScore(distant, 320, true));
    }

    [Fact]
    public void VelocityAdaptiveSmoothing_AndRedReticleOnlyAim_WorkAsExpected()
    {
        Assert.Equal(0.78, AimProcessingDecisions.ComputeVelocitySmoothingScale(true, 10.0, 12.0), 3);
        Assert.Equal(1.18, AimProcessingDecisions.ComputeVelocitySmoothingScale(true, 350.0, 40.0), 3);
        Assert.Equal(1.0, AimProcessingDecisions.ComputeVelocitySmoothingScale(false, 350.0, 40.0), 3);

        Assert.True(AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(false, false, 9999));
        Assert.True(AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(true, true, 9999));
        Assert.True(AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(true, false, 120));
        Assert.False(AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(true, false, 260));
    }

    [Fact]
    public void GameFocusMonitor_PausesOnlyWhenRobRunRunningAndAnotherAppFocused()
    {
        Assert.True(GameFocusMonitor.ShouldPauseForUnfocusedGame(true, true, "chrome"));
        Assert.False(GameFocusMonitor.ShouldPauseForUnfocusedGame(true, true, "ROB RUN"));
        Assert.False(GameFocusMonitor.ShouldPauseForUnfocusedGame(true, true, "Korvus"));
        Assert.False(GameFocusMonitor.ShouldPauseForUnfocusedGame(true, false, "chrome"));
        Assert.False(GameFocusMonitor.ShouldPauseForUnfocusedGame(false, true, "chrome"));

        Assert.True(GameFocusMonitor.IsRobRunFocused(true, "ROB RUN"));
        Assert.True(GameFocusMonitor.IsRobRunFocused(true, "rob run"));
        Assert.False(GameFocusMonitor.IsRobRunFocused(true, "Korvus"));
        Assert.False(GameFocusMonitor.IsRobRunFocused(false, "ROB RUN"));
    }

    [Fact]
    public void RobRunFarmTracker_ParsesFormatsAndCalculatesSessionProfitPerHour()
    {
        Assert.True(RobRunFarmTracker.TryParseProfitAmount("180k", out long a1));
        Assert.Equal(180_000, a1);
        Assert.True(RobRunFarmTracker.TryParseProfitAmount("1.25M", out long a2));
        Assert.Equal(1_250_000, a2);
        Assert.True(RobRunFarmTracker.TryParseProfitAmount("$75000", out long a3));
        Assert.Equal(75_000, a3);
        Assert.True(RobRunFarmTracker.TryParseProfitAmount("250.000", out long a4));
        Assert.Equal(250_000, a4);
        Assert.True(RobRunFarmTracker.TryParseProfitAmount("1.250.000", out long a5));
        Assert.Equal(1_250_000, a5);
        Assert.Equal("$1.25M", RobRunFarmTracker.FormatMoney(1_250_000));
        Assert.Equal("$250k", RobRunFarmTracker.FormatMoney(250_000));

        string tempDir = Path.Combine(Path.GetTempPath(), "korvus-profit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            DateTime now = new(2026, 12, 21, 10, 0, 0);
            var tracker = new RobRunFarmTracker(
                logFilePath: Path.Combine(tempDir, "missing.log"),
                timersFilePath: Path.Combine(tempDir, "timers.json"),
                profitFilePath: Path.Combine(tempDir, "profit.json"),
                clock: () => now);

            tracker.Poll(); // initializes session at 10:00
            now = now.AddMinutes(30); // 0.5h elapsed
            tracker.AddProfit(200_000, "Venda");
            var snap = tracker.Poll();

            Assert.Equal(200_000, snap.SessionProfit);
            Assert.Equal(200_000, snap.TodayProfit);
            Assert.Equal(400_000, snap.ProfitPerHour, 0);

            Assert.True(tracker.UndoLastProfit());
            var snapAfterUndo = tracker.Poll();
            Assert.Equal(0, snapAfterUndo.SessionProfit);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ModelAbComparator_FormatReport_HighlightsRecommendedModel()
    {
        var list = new List<ModelAbResult>
        {
            new("KORVUS-V3.onnx", 320, 20, 18, 24, 72.5, 4.2, "DirectML"),
            new("KORVUS-V4.onnx", 160, 20, 11, 13, 61.0, 2.1, "DirectML")
        };

        string report = ModelAbComparator.FormatReport(list, 0.45f);
        Assert.Contains("KORVUS-V3.onnx", report);
        Assert.Contains("RECOMENDADO", report);
        Assert.Contains("90.0%", report);
    }
}
