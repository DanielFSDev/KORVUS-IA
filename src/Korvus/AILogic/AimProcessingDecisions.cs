namespace Korvus.AILogic
{
    internal static class AimProcessingDecisions
    {

        internal static bool ShouldProcessFrame(
            bool aimAssist,
            bool showDetectedPlayer,
            bool autoTrigger) =>
            aimAssist ||
            showDetectedPlayer ||
            autoTrigger;

        internal static bool ShouldAttemptAutoTrigger(
            bool autoTrigger,
            bool aimKeyHeld,
            bool secondAimKeyHeld,
            bool constantAiTracking) =>
            autoTrigger &&
            (constantAiTracking || aimKeyHeld || secondAimKeyHeld);

        internal static bool ShouldKeepSprayActive(
            bool autoTrigger,
            bool aimKeyHeld,
            bool secondAimKeyHeld,
            bool constantAiTracking) =>
            autoTrigger &&
            (constantAiTracking || aimKeyHeld || secondAimKeyHeld);
    }
}
