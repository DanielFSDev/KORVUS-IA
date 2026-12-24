using System.Drawing;
using Korvus.AILogic;
using Microsoft.ML.OnnxRuntime.Tensors;
using Xunit;

namespace Korvus.Tests;

public sealed class PredictionFilterTests
{
    private static DenseTensor<float> MakeTensor(int numClasses, params (float xc, float yc, float w, float h, float[] scores)[] boxes)
    {
        var tensor = new DenseTensor<float>(new[] { 1, 4 + numClasses, boxes.Length });
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i];
            tensor[0, 0, i] = b.xc;
            tensor[0, 1, i] = b.yc;
            tensor[0, 2, i] = b.w;
            tensor[0, 3, i] = b.h;
            for (int c = 0; c < numClasses; c++)
                tensor[0, 4 + c, i] = b.scores[c];
        }
        return tensor;
    }

    [Fact]
    public void SmartFilter_RejectsWidePropBox_LikeConcreteMixer()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        // Aspect ratio = 110 / 80 = 1.375 (> 1.05 limit for full-body)
        var tensor = MakeTensor(1, (160f, 160f, 110f, 80f, new[] { 0.85f }));

        var results = PredictionFilter.CreatePredictions(
            tensor, new Rectangle(0, 0, 320, 320), imageSize: 320, numDetections: 1, numClasses: 1,
            classes, minConfidence: 0.70f, selectedClass: "Best Confidence",
            fovMinX: 0, fovMaxX: 320, fovMinY: 0, fovMaxY: 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);

        Assert.Empty(results);
    }

    [Fact]
    public void SmartFilter_BulkySquareBox_RequiresExtraConfidenceMargin()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        // Aspect ratio = 76 / 80 = 0.95 (> 0.85 bulky threshold, <= 1.05 max)
        var lowConfTensor = MakeTensor(1, (160f, 160f, 76f, 80f, new[] { 0.75f }));
        var highConfTensor = MakeTensor(1, (160f, 160f, 76f, 80f, new[] { 0.83f }));

        var rejected = PredictionFilter.CreatePredictions(
            lowConfTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.73f, "Best Confidence", 0, 320, 0, 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);
        var accepted = PredictionFilter.CreatePredictions(
            highConfTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.73f, "Best Confidence", 0, 320, 0, 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);

        Assert.Empty(rejected);
        Assert.Single(accepted);
    }

    [Fact]
    public void SmartFilter_AcceptsNormalStandingPlayer_AndCompactCarTarget()
    {
        var classes = new Dictionary<int, string>
        {
            [0] = "player",
            [1] = "player_car",
            [2] = "animal",
            [3] = "statue"
        };

        // Standing player (AR 0.45), compact player_car (AR 1.30), animal (ignored), statue (ignored)
        var tensor = MakeTensor(4,
            (140f, 160f, 36f, 80f, new[] { 0.78f, 0.05f, 0.01f, 0.01f }),
            (190f, 160f, 26f, 20f, new[] { 0.05f, 0.76f, 0.01f, 0.01f }),
            (160f, 140f, 40f, 70f, new[] { 0.02f, 0.02f, 0.95f, 0.01f }),
            (160f, 180f, 38f, 75f, new[] { 0.02f, 0.02f, 0.01f, 0.94f }));

        var results = PredictionFilter.CreatePredictions(
            tensor, new Rectangle(0, 0, 320, 320), 320, 4, 4,
            classes, minConfidence: 0.70f, "Best Confidence", 0, 320, 0, 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, p => p.ClassName == "player");
        Assert.Contains(results, p => p.ClassName == "player_car");
    }

    [Fact]
    public void NonMaxSuppression_RemovesOverlappingLowerConfidenceDuplicate()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        var tensor = MakeTensor(1,
            (160f, 160f, 40f, 80f, new[] { 0.76f }),
            (162f, 161f, 40f, 80f, new[] { 0.91f }));

        var results = PredictionFilter.CreatePredictions(
            tensor, new Rectangle(0, 0, 320, 320), 320, 2, 1,
            classes, minConfidence: 0.70f, "Best Confidence", 0, 320, 0, 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);

        Assert.Single(results);
        Assert.Equal(0.91f, results[0].Confidence, 3);
    }

    [Fact]
    public void SmartFilter_AcceptsPartiallyOccludedWaistUpPlayer_WithModerateAspect()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        // Aspect ratio = 72 / 80 = 0.90 (waist-up / behind table) at 0.72 confidence
        var tensor = MakeTensor(1, (160f, 160f, 72f, 80f, new[] { 0.72f }));

        var results = PredictionFilter.CreatePredictions(
            tensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.70f, "Best Confidence", 0, 320, 0, 320, applySmartFilter: true, horizontalStretchFactor: 1.0f);

        Assert.Single(results);
    }

    [Fact]
    public void ThirdPersonSelfMask_IgnoresBottomLeftOwnCharacter_ButKeepsCenterEnemy()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        // Own shoulder in bottom-left (pos 51, 240, 102x160) + enemy near center (160, 150, 50x100)
        var tensor = MakeTensor(1,
            (51f, 240f, 102f, 160f, new[] { 0.82f }),
            (160f, 150f, 50f, 100f, new[] { 0.78f }));

        var results = PredictionFilter.CreatePredictions(
            tensor, new Rectangle(0, 0, 320, 320), 320, 2, 1,
            classes, minConfidence: 0.58f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, maskWeaponZone: false, circularFov: true, maskThirdPersonSelf: true,
            horizontalStretchFactor: 1.0f);

        Assert.Single(results);
        Assert.Equal(160f, results[0].ScreenCenterX, 1);
    }

    [Fact]
    public void CloseRangePointBlank_AcceptsLargeBox_FovOverlap_AndSkipsWeaponSelfMasks()
    {
        var classes = new Dictionary<int, string> { [0] = "player" };

        // 1) Point-blank enemy filling 240x305 of 320x320 crop (clipped top/bottom, wide shoulders)
        var hugeTensor = MakeTensor(1, (160f, 160f, 240f, 305f, new[] { 0.72f }));
        var hugeRes = PredictionFilter.CreatePredictions(
            hugeTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.70f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, maskWeaponZone: true, circularFov: true, maskThirdPersonSelf: true,
            horizontalStretchFactor: 1.0f);
        Assert.Single(hugeRes);

        // 2) Close enemy centered at X=235 (outside 120px FOV radius=60), but box spans [155..315] covering crosshair (160,160)
        var overlapTensor = MakeTensor(1, (235f, 180f, 160f, 240f, new[] { 0.75f }));
        var overlapRes = PredictionFilter.CreatePredictions(
            overlapTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.70f, "Best Confidence",
            fovMinX: 100f, fovMaxX: 220f, fovMinY: 100f, fovMaxY: 220f,
            applySmartFilter: true, maskWeaponZone: true, circularFov: true, maskThirdPersonSelf: true,
            horizontalStretchFactor: 1.0f);
        Assert.Single(overlapRes);

        // 3) Point-blank adaptive combat band & clipped-edge Y-ratio compensation
        var pointBlank = AimProcessingDecisions.ComputeAdaptiveCombat(true, targetBoxHeightPx: 220f, imageSize: 320, baseYRatio: 0.20f);
        Assert.Equal("Colado", pointBlank.BandLabel);
        Assert.Equal(1.38, pointBlank.SensitivityScale, 2);
        Assert.Equal(0.70, pointBlank.DeadzoneScale, 2);

        // Clipped at top (head cut off above crop) -> shifts down to safe upper chest
        float topClippedY = AimProcessingDecisions.AdjustYRatioForClippedCloseTarget(0.15f, new RectangleF(80f, 0f, 160f, 220f), 320);
        Assert.InRange(topClippedY, 0.28f, 0.48f);

        // Clipped at bottom (legs cut off below crop, head visible) -> keeps aim high on head/upper torso
        float bottomClippedY = AimProcessingDecisions.AdjustYRatioForClippedCloseTarget(0.50f, new RectangleF(80f, 40f, 160f, 280f), 320);
        Assert.InRange(bottomClippedY, 0.16f, 0.34f);
    }

    [Fact]
    public void SmartFilter_AdaptsAspectAndBulkyMargin_ForStretched1080x1080()
    {
        var classes = new Dictionary<int, string> { [0] = "Enemy" };
        float stretch1x1 = 16f / 9f; // 1080x1080 stretched to 16:9

        // 1) Narrow anamorphic/squeezed standing enemy (AR = 16 / 100 = 0.16 < 0.20 standard minAspect)
        var narrowTensor = MakeTensor(1, (160f, 160f, 16f, 100f, new[] { 0.80f }));
        var narrowNative = PredictionFilter.CreatePredictions(
            narrowTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.75f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, horizontalStretchFactor: 1.0f);
        var narrowStretched = PredictionFilter.CreatePredictions(
            narrowTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.75f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, horizontalStretchFactor: stretch1x1);
        Assert.Empty(narrowNative);
        Assert.Single(narrowStretched);

        // 2) Slightly wider crouching/peeking enemy (AR = 78 / 80 = 0.975) at 0.83 conf (min 0.83)
        // Native adds +0.05 bulky penalty above 0.92; stretched raises bulky threshold to 1.02 so it stays accepted.
        var crouchTensor = MakeTensor(1, (160f, 160f, 78f, 80f, new[] { 0.83f }));
        var crouchNative = PredictionFilter.CreatePredictions(
            crouchTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.83f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, horizontalStretchFactor: 1.0f);
        var crouchStretched = PredictionFilter.CreatePredictions(
            crouchTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.83f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, horizontalStretchFactor: stretch1x1);
        Assert.Empty(crouchNative);
        Assert.Single(crouchStretched);

        // 3) Extreme wide horizontal prop (AR = 160 / 80 = 2.0) is still rejected even when stretched
        var propTensor = MakeTensor(1, (160f, 160f, 160f, 80f, new[] { 0.92f }));
        var propStretched = PredictionFilter.CreatePredictions(
            propTensor, new Rectangle(0, 0, 320, 320), 320, 1, 1,
            classes, minConfidence: 0.75f, "Best Confidence", 0, 320, 0, 320,
            applySmartFilter: true, horizontalStretchFactor: stretch1x1);
        Assert.Empty(propStretched);
    }
}
