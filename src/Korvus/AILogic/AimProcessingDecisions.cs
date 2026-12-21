using System.Drawing;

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

        internal static Prediction UnscaleWideCropPrediction(
            Prediction widePred,
            int modelImageSize,
            Rectangle wideCropBox,
            Rectangle baseCropBox)
        {
            if (modelImageSize <= 0 || wideCropBox.Width <= 0 || wideCropBox.Height <= 0)
                return widePred;

            float scaleX = (float)wideCropBox.Width / modelImageSize;
            float scaleY = (float)wideCropBox.Height / modelImageSize;

            float screenX = wideCropBox.Left + (widePred.Rectangle.X * scaleX);
            float screenY = wideCropBox.Top + (widePred.Rectangle.Y * scaleY);
            float screenW = widePred.Rectangle.Width * scaleX;
            float screenH = widePred.Rectangle.Height * scaleY;

            float localX = screenX - baseCropBox.Left;
            float localY = screenY - baseCropBox.Top;
            float localCenterX = localX + (screenW * 0.5f);
            float localCenterY = localY + (screenH * 0.5f);

            return new Prediction
            {
                Rectangle = new RectangleF(localX, localY, screenW, screenH),
                Confidence = widePred.Confidence,
                ClassId = widePred.ClassId,
                ClassName = widePred.ClassName,
                CenterXTranslated = localCenterX / modelImageSize,
                CenterYTranslated = localCenterY / modelImageSize,
                ScreenCenterX = screenX + (screenW * 0.5f),
                ScreenCenterY = screenY + (screenH * 0.5f)
            };
        }

        /// <summary>
        /// Lower score = higher priority. When threatPriorityEnabled is true, close-range enemies
        /// (larger box height) get a strong bonus over tiny distant targets near the crosshair.
        /// </summary>
        internal static double ComputeTargetPriorityScore(
            Prediction candidate,
            int imageSize,
            bool threatPriorityEnabled)
        {
            double center = imageSize * 0.5;
            double dx = (candidate.CenterXTranslated * imageSize) - center;
            double dy = (candidate.CenterYTranslated * imageSize) - center;
            double distPx = Math.Sqrt((dx * dx) + (dy * dy));

            if (!threatPriorityEnabled || imageSize <= 0)
                return distPx;

            double heightRatio = Math.Clamp(candidate.Rectangle.Height / imageSize, 0.0, 1.2);
            // Up to ~120px distance equivalent bonus for a close/point-blank enemy.
            double threatBonus = heightRatio * imageSize * 0.38;
            return distPx - threatBonus;
        }

        internal static bool ShouldAllowRedReticleOnlyAim(
            bool redReticleOnlyEnabled,
            bool reticleOnEnemy,
            double msSinceRedReticle,
            double graceMs = 180.0)
        {
            if (!redReticleOnlyEnabled)
                return true;

            return reticleOnEnemy || msSinceRedReticle <= graceMs;
        }
    }
}
