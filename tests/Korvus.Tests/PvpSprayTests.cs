using System.Diagnostics;
using System.Drawing;
using InputLogic;
using Korvus.AILogic;
using Xunit;

namespace Korvus.Tests;

public sealed class PvpSprayTests
{
    private static Prediction MakePrediction(float cx, float cy, float w = 40f, float h = 80f) => new()
    {
        Rectangle = new RectangleF(cx - w / 2f, cy - h / 2f, w, h),
        Confidence = 0.85f,
        ClassId = 0,
        ClassName = "Enemy",
        CenterXTranslated = cx / 320f,
        CenterYTranslated = cy / 320f,
        ScreenCenterX = cx,
        ScreenCenterY = cy
    };

    [Fact]
    public void TargetLockSelector_HoldsAnchorDuringBriefGrace_AndAppliesBoundedStrafeLead()
    {
        var selector = new TargetLockSelector();
        long t0 = Stopwatch.GetTimestamp();
        long t1 = t0 + (long)(Stopwatch.Frequency * 0.020); // +20ms
        long t2 = t1 + (long)(Stopwatch.Frequency * 0.030); // +30ms (blinked frame within 60ms grace)

        // Frame 1: target at X=100
        var p0 = MakePrediction(100f, 160f);
        var r0 = selector.SelectTargetAt(p0, new[] { p0 }, t0, imageSize: 320, strafeLeadMs: 0);
        Assert.NotNull(r0);
        Assert.Equal(100f, r0!.Value.ScreenCenterX, 1);

        // Frame 2 (+20ms): target moved +10px -> velocity = 0.5 px/ms
        var p1 = MakePrediction(110f, 160f);
        var r1 = selector.SelectTargetAt(p1, new[] { p1 }, t1, imageSize: 320, strafeLeadMs: 60.0);
        Assert.NotNull(r1);
        Assert.False(selector.IsExtrapolating);
        // Bounded lead (<= 0.35 * 40 = 14px) -> 110 + 14 = 124px (stays on body, never flies into empty space)
        Assert.InRange(r1!.Value.ScreenCenterX, 120f, 125f);

        // Frame 3 (+30ms): empty detections -> stays anchored at last real X=110 (does not project ghost box away)
        var r2 = selector.SelectTargetAt(null, Array.Empty<Prediction>(), t2, imageSize: 320, strafeLeadMs: 60.0);
        Assert.NotNull(r2);
        Assert.True(selector.IsExtrapolating);
        Assert.Equal(110f, r2!.Value.ScreenCenterX, 1);
    }

    [Fact]
    public void MicroSlowdownFactor_RampsSmoothlyFromDeadzoneToRadius()
    {
        double atEdge = MouseManager.ComputeMicroSlowdownFactor(distancePx: 25.0, deadzonePx: 4.0, slowdownRadiusPx: 18.0);
        double mid = MouseManager.ComputeMicroSlowdownFactor(distancePx: 13.0, deadzonePx: 4.0, slowdownRadiusPx: 18.0);
        double nearDeadzone = MouseManager.ComputeMicroSlowdownFactor(distancePx: 4.5, deadzonePx: 4.0, slowdownRadiusPx: 18.0);
        double disabled = MouseManager.ComputeMicroSlowdownFactor(distancePx: 6.0, deadzonePx: 4.0, slowdownRadiusPx: 0.0);

        Assert.Equal(1.0, atEdge, 3);
        Assert.InRange(mid, 0.86, 0.94);
        Assert.InRange(nearDeadzone, 0.78, 0.82);
        Assert.Equal(1.0, disabled, 3);
    }

    [Fact]
    public void EffectiveAimGain_IsSmoothAtDefaultAndCappedAgainstOvershoot()
    {
        double normalGain = MouseManager.ComputeEffectiveAimGain(sensitivity: 50.0, dtSeconds: 0.0167, slowdownFactor: 1.0);
        double highGain = MouseManager.ComputeEffectiveAimGain(sensitivity: 120.0, dtSeconds: 0.025, slowdownFactor: 1.0);

        Assert.InRange(normalGain, 0.34, 0.45);
        Assert.InRange(highGain, 0.65, 0.75);
    }

    [Fact]
    public void SprayHoldGrace_KeepsSprayThroughShortFlicker_AndReleasesAfterExpiry()
    {
        Assert.True(AimProcessingDecisions.ShouldHoldSprayThroughMiss(
            sprayMode: true,
            isButtonDown: true,
            aimKeyHeld: true,
            secondAimKeyHeld: false,
            constantAiTracking: false,
            msSinceLastRealTarget: 80.0,
            sprayHoldGraceMs: 110.0));

        Assert.False(AimProcessingDecisions.ShouldHoldSprayThroughMiss(
            sprayMode: true,
            isButtonDown: true,
            aimKeyHeld: true,
            secondAimKeyHeld: false,
            constantAiTracking: false,
            msSinceLastRealTarget: 130.0,
            sprayHoldGraceMs: 110.0));

        Assert.False(AimProcessingDecisions.ShouldHoldSprayThroughMiss(
            sprayMode: true,
            isButtonDown: true,
            aimKeyHeld: false,
            secondAimKeyHeld: false,
            constantAiTracking: false,
            msSinceLastRealTarget: 20.0,
            sprayHoldGraceMs: 110.0));
    }

    [Fact]
    public void SprayOnTargetGate_ChecksCrosshairProximityToTargetBox()
    {
        var box = new RectangleF(940f, 500f, 40f, 80f); // center (960, 540)

        // Exact center -> inside gate
        Assert.True(AimProcessingDecisions.IsWithinSprayGate(box, 960f, 540f, toleranceBoxMultiplier: 0.75f));

        // 25px away horizontally (<= 40 * 0.75 = 30px) -> inside gate
        Assert.True(AimProcessingDecisions.IsWithinSprayGate(box, 985f, 540f, toleranceBoxMultiplier: 0.75f));

        // 50px away horizontally (> 30px) -> blocked until crosshair moves closer
        Assert.False(AimProcessingDecisions.IsWithinSprayGate(box, 1010f, 540f, toleranceBoxMultiplier: 0.75f));
    }

    [Fact]
    public void HeadToChestDrop_TransitionsSmoothlyFromHeadToChestDuringSpray()
    {
        float initial = AimProcessingDecisions.CalculateHeadToChestYRatio(0.15f, activeSprayDurationMs: 100.0, headToChestEnabled: true);
        float mid = AimProcessingDecisions.CalculateHeadToChestYRatio(0.15f, activeSprayDurationMs: 290.0, headToChestEnabled: true);
        float sustained = AimProcessingDecisions.CalculateHeadToChestYRatio(0.15f, activeSprayDurationMs: 500.0, headToChestEnabled: true);
        float disabled = AimProcessingDecisions.CalculateHeadToChestYRatio(0.15f, activeSprayDurationMs: 500.0, headToChestEnabled: false);

        Assert.Equal(0.15f, initial, 3);
        Assert.InRange(mid, 0.25f, 0.32f);
        Assert.Equal(0.42f, sustained, 3);
        Assert.Equal(0.15f, disabled, 3);
    }

    [Fact]
    public void RecoilControlManager_PullsDownForKl545_AndDisablesForSemiAutoOrArmor()
    {
        var rcs = new RecoilControlManager();

        Assert.True(RecoilControlManager.ResolveProfile("kl545_m3").PullDownPxPerSec > 100.0);
        Assert.True(RecoilControlManager.ResolveProfile("cb45_m2").PullDownPxPerSec >= 90.0);
        Assert.True(RecoilControlManager.ResolveProfile("rc556_m1").PullDownPxPerSec > 100.0);
        Assert.Equal(0.0, RecoilControlManager.ResolveProfile("dp9_m2").PullDownPxPerSec);
        Assert.Equal(0.0, RecoilControlManager.ResolveProfile("afak_1").PullDownPxPerSec);
        Assert.Equal(0.0, RecoilControlManager.ResolveProfile("lbr44_m1").PullDownPxPerSec);
        Assert.Equal(0.0, RecoilControlManager.ResolveProfile("armor_plate_1").PullDownPxPerSec);

        // Simulate 300ms of continuous firing with KL545 at 100% strength
        int totalDown = 0;
        for (int i = 0; i < 30; i++)
        {
            var (_, dy) = rcs.ComputeStep(isFiring: true, rcsEnabled: true, strengthPercent: 100.0, weaponKey: "kl545_m3", dtSeconds: 0.010);
            totalDown += dy;
        }
        Assert.True(totalDown >= 15, $"Expected meaningful downward RCS pull, got {totalDown}");

        // Semi-auto weapon should produce 0 pull
        rcs.Reset();
        int semiDown = 0;
        for (int i = 0; i < 30; i++)
        {
            var (_, dy) = rcs.ComputeStep(isFiring: true, rcsEnabled: true, strengthPercent: 100.0, weaponKey: "lbr44_m1", dtSeconds: 0.010);
            semiDown += dy;
        }
        Assert.Equal(0, semiDown);
    }
}
