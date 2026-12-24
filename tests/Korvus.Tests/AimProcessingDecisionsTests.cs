using Korvus.AILogic;
using Xunit;

namespace Korvus.Tests;

public sealed class AimProcessingDecisionsTests
{
    [Fact]
    public void ShouldProcessFrame_ReturnsTrue_WhenOnlySprayModeIsEnabled()
    {
        bool result = AimProcessingDecisions.ShouldProcessFrame(
            aimAssist: false,
            showDetectedPlayer: false,
            autoTrigger: false,
            sprayMode: true);

        Assert.True(result);
    }

    [Fact]
    public void ShouldProcessFrame_ReturnsFalse_WhenAllModesDisabled()
    {
        bool result = AimProcessingDecisions.ShouldProcessFrame(
            aimAssist: false,
            showDetectedPlayer: false,
            autoTrigger: false,
            sprayMode: false);

        Assert.False(result);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ShouldAttemptAutoTrigger_AllowsSprayModeWithoutAutoTrigger_WhenInputIsActive(
        bool aimKeyHeld,
        bool secondAimKeyHeld,
        bool constantAiTracking)
    {
        bool result = AimProcessingDecisions.ShouldAttemptAutoTrigger(
            autoTrigger: false,
            sprayMode: true,
            aimKeyHeld: aimKeyHeld,
            secondAimKeyHeld: secondAimKeyHeld,
            constantAiTracking: constantAiTracking);

        Assert.True(result);
    }

    [Fact]
    public void ShouldAttemptAutoTrigger_ReturnsFalse_WhenSprayModeOnButNoInputActive()
    {
        bool result = AimProcessingDecisions.ShouldAttemptAutoTrigger(
            autoTrigger: false,
            sprayMode: true,
            aimKeyHeld: false,
            secondAimKeyHeld: false,
            constantAiTracking: false);

        Assert.False(result);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ShouldKeepSprayActive_KeepsSprayActiveWithoutAutoTrigger_WhenInputIsActive(
        bool aimKeyHeld,
        bool secondAimKeyHeld,
        bool constantAiTracking)
    {
        bool result = AimProcessingDecisions.ShouldKeepSprayActive(
            sprayMode: true,
            aimKeyHeld: aimKeyHeld,
            secondAimKeyHeld: secondAimKeyHeld,
            constantAiTracking: constantAiTracking);

        Assert.True(result);
    }

    [Fact]
    public void ShouldKeepSprayActive_ReturnsFalse_WhenSprayModeDisabledOrInputReleased()
    {
        Assert.False(AimProcessingDecisions.ShouldKeepSprayActive(
            sprayMode: false,
            aimKeyHeld: true,
            secondAimKeyHeld: false,
            constantAiTracking: true));

        Assert.False(AimProcessingDecisions.ShouldKeepSprayActive(
            sprayMode: true,
            aimKeyHeld: false,
            secondAimKeyHeld: false,
            constantAiTracking: false));
    }
}
