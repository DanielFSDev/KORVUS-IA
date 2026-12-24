using System.Drawing;
using Korvus.AILogic;
using Xunit;

namespace Korvus.Tests;

public sealed class TemporalDetectionFilterTests
{
    private static Prediction MakePrediction(float cx, float cy, float conf) => new()
    {
        Rectangle = new RectangleF(cx - 20f, cy - 40f, 40f, 80f),
        Confidence = conf,
        ClassId = 0,
        ClassName = "Enemy",
        CenterXTranslated = cx / 320f,
        CenterYTranslated = cy / 320f,
        ScreenCenterX = cx,
        ScreenCenterY = cy
    };

    [Fact]
    public void RequiresThreeConsecutiveHits_ForModerateConfidence()
    {
        var filter = new TemporalDetectionFilter();
        var frame = new[] { MakePrediction(160f, 160f, 0.76f) };

        Assert.Empty(filter.Filter(frame, minHitsRequired: 3));
        Assert.Empty(filter.Filter(frame, minHitsRequired: 3));

        var confirmed = filter.Filter(frame, minHitsRequired: 3);
        Assert.Single(confirmed);
    }

    [Fact]
    public void InstantPasses_WhenConfidenceMeetsHighThreshold()
    {
        var filter = new TemporalDetectionFilter();
        var highConfFrame = new[] { MakePrediction(160f, 160f, 0.90f) };

        var confirmed = filter.Filter(highConfFrame, minHitsRequired: 3);
        Assert.Single(confirmed);
    }

    [Fact]
    public void Reset_ClearsAccumulatedTrackHits()
    {
        var filter = new TemporalDetectionFilter();
        var frame = new[] { MakePrediction(160f, 160f, 0.78f) };

        filter.Filter(frame, minHitsRequired: 3);
        filter.Filter(frame, minHitsRequired: 3);
        filter.Reset();

        // After reset, hit count starts back at 1 so it must not confirm yet
        Assert.Empty(filter.Filter(frame, minHitsRequired: 3));
    }

    [Fact]
    public void ConfirmsInTwoFrames_AndInstantPassesAt80Percent()
    {
        var filter = new TemporalDetectionFilter();
        var moderate = new[] { MakePrediction(160f, 160f, 0.72f) };

        Assert.Empty(filter.Filter(moderate, minHitsRequired: 2));
        Assert.Single(filter.Filter(moderate, minHitsRequired: 2));

        var freshFilter = new TemporalDetectionFilter();
        var strong = new[] { MakePrediction(160f, 160f, 0.81f) };
        Assert.Single(freshFilter.Filter(strong, minHitsRequired: 2));
    }
}
