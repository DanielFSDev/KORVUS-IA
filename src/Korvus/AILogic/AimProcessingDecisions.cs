using System.Drawing;

namespace Korvus.AILogic
{
    internal static class AimProcessingDecisions
    {
        internal static bool ShouldProcessFrame(
            bool aimAssist,
            bool showDetectedPlayer,
            bool autoTrigger,
            bool sprayMode = false) =>
            aimAssist ||
            showDetectedPlayer ||
            autoTrigger ||
            sprayMode;

        internal static bool ShouldAttemptAutoTrigger(
            bool autoTrigger,
            bool sprayMode,
            bool aimKeyHeld,
            bool secondAimKeyHeld,
            bool constantAiTracking) =>
            (autoTrigger || sprayMode) &&
            (constantAiTracking || aimKeyHeld || secondAimKeyHeld);

        internal static bool ShouldKeepSprayActive(
            bool sprayMode,
            bool aimKeyHeld,
            bool secondAimKeyHeld,
            bool constantAiTracking) =>
            sprayMode &&
            (constantAiTracking || aimKeyHeld || secondAimKeyHeld);

        internal static bool ShouldHoldSprayThroughMiss(
            bool sprayMode,
            bool isButtonDown,
            bool aimKeyHeld,
            bool secondAimKeyHeld,
            bool constantAiTracking,
            double msSinceLastRealTarget,
            double sprayHoldGraceMs) =>
            sprayMode &&
            isButtonDown &&
            sprayHoldGraceMs > 0.0 &&
            msSinceLastRealTarget <= sprayHoldGraceMs &&
            (constantAiTracking || aimKeyHeld || secondAimKeyHeld);

        internal static bool IsWithinSprayGate(
            RectangleF detectionBox,
            float aimX,
            float aimY,
            float toleranceBoxMultiplier)
        {
            if (detectionBox.Width <= 0f || detectionBox.Height <= 0f)
                return false;

            float tol = MathF.Max(0.15f, toleranceBoxMultiplier);
            float centerX = detectionBox.Left + (detectionBox.Width * 0.5f);
            float centerY = detectionBox.Top + (detectionBox.Height * 0.5f);

            float maxDx = detectionBox.Width * tol;
            float maxDy = detectionBox.Height * tol;

            return MathF.Abs(aimX - centerX) <= maxDx &&
                   MathF.Abs(aimY - centerY) <= maxDy;
        }

        internal static float CalculateHeadToChestYRatio(
            float baseYRatio,
            double activeSprayDurationMs,
            bool headToChestEnabled,
            double startDropMs = 160.0,
            double fullDropMs = 420.0,
            float chestTargetRatio = 0.42f)
        {
            if (!headToChestEnabled || activeSprayDurationMs <= startDropMs || baseYRatio >= chestTargetRatio)
                return baseYRatio;

            double span = Math.Max(1.0, fullDropMs - startDropMs);
            float t = (float)Math.Clamp((activeSprayDurationMs - startDropMs) / span, 0.0, 1.0);
            float smooth = t * t * (3f - (2f * t));
            return baseYRatio + ((chestTargetRatio - baseYRatio) * smooth);
        }

        internal readonly record struct AdaptiveCombatAdjustments(
            float EffectiveYRatio,
            double DeadzoneScale,
            double SensitivityScale,
            string BandLabel);

        internal static AdaptiveCombatAdjustments ComputeAdaptiveCombat(
            bool adaptiveEnabled,
            float targetBoxHeightPx,
            int imageSize,
            float baseYRatio)
        {
            if (!adaptiveEnabled || targetBoxHeightPx <= 0f || imageSize <= 0)
                return new AdaptiveCombatAdjustments(baseYRatio, 1.0, 1.0, "Padrão");

            // Normalize relative to 320px reference crop so thresholds stay consistent across models.
            float heightRatio = targetBoxHeightPx / imageSize;

            // Long range (< 70px on 320 crop): aim slightly lower onto upper chest/neck, tighter deadzone, steadier sens.
            if (heightRatio < 0.22f)
            {
                float safeY = baseYRatio < 0.28f ? 0.28f : baseYRatio;
                return new AdaptiveCombatAdjustments(safeY, DeadzoneScale: 0.70, SensitivityScale: 0.88, BandLabel: "Longe");
            }

            // Point-blank / colado (>= 192px on 320 crop): aggressive tracking for fast close strafes.
            if (heightRatio >= 0.60f)
            {
                return new AdaptiveCombatAdjustments(baseYRatio, DeadzoneScale: 0.70, SensitivityScale: 1.38, BandLabel: "Colado");
            }

            // Close range (>= 135px on 320 crop): snappier tracking for fast strafers, keep head ratio.
            if (heightRatio >= 0.42f)
            {
                return new AdaptiveCombatAdjustments(baseYRatio, DeadzoneScale: 1.0, SensitivityScale: 1.18, BandLabel: "Perto");
            }

            return new AdaptiveCombatAdjustments(baseYRatio, DeadzoneScale: 1.0, SensitivityScale: 1.0, BandLabel: "Médio");
        }

        /// <summary>
        /// Compensates vertical aim ratio when a point-blank enemy's bounding box is clipped
        /// at the top or bottom edge of the capture crop.
        /// </summary>
        internal static float AdjustYRatioForClippedCloseTarget(
            float yRatio,
            RectangleF rect,
            int imageSize,
            bool isWideCrop = false)
        {
            // Wide-crop detections were seen unclipped inside the 1.85x crop and unscaled back into 320px coords;
            // negative Y or Bottom > imageSize means the full head/legs were visible, not cut off.
            if (isWideCrop || imageSize <= 0 || rect.Height < imageSize * 0.45f)
                return yRatio;

            bool clippedTop = rect.Y <= 4f;
            bool clippedBottom = rect.Bottom >= imageSize - 4f;

            // Head partially above crop: keep aim safely on upper chest instead of top edge.
            if (clippedTop && !clippedBottom)
                return Math.Clamp(yRatio, 0.28f, 0.48f);

            // Legs cut off below crop (box only shows head + upper torso): prevent aiming too low at waist/stomach.
            if (clippedBottom && !clippedTop && rect.Y > 8f)
                return Math.Clamp(yRatio, 0.16f, 0.34f);

            // Fills full height top-to-bottom: stay in upper-mid chest/neck zone.
            if (clippedTop && clippedBottom)
                return Math.Clamp(yRatio, 0.25f, 0.42f);

            return yRatio;
        }

        internal static bool ShouldUseAutoBurst(
            bool autoBurstEnabled,
            float targetBoxHeightPx,
            int imageSize)
        {
            if (!autoBurstEnabled || targetBoxHeightPx <= 0f || imageSize <= 0)
                return false;

            // < ~75px height on 320 crop -> distant target -> controlled bursts instead of continuous spray.
            return (targetBoxHeightPx / imageSize) < 0.235f;
        }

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
        /// Filters unscaled wide-crop predictions so wide-crop only rescues close-range enemies or
        /// targets directly under the center sight (e.g. partially occluded by 1st-person iron sights),
        /// never hijacking the crosshair toward distant/off-center players outside the user's FOV.
        /// </summary>
        internal static bool ShouldAcceptWideCropPrediction(
            Prediction unscaled,
            int imageSize,
            float fovSize,
            bool reticleRed,
            float minConfidence)
        {
            if (imageSize <= 0)
                return false;

            float halfImg = imageSize * 0.5f;
            var r = unscaled.Rectangle;
            float cx = r.X + (r.Width * 0.5f);
            float cy = r.Y + (r.Height * 0.5f);
            float dx = cx - halfImg;
            float dy = cy - halfImg;
            float distSq = (dx * dx) + (dy * dy);

            bool coversCenter = halfImg >= (r.Left - 24f) && halfImg <= (r.Right + 24f) &&
                                halfImg >= (r.Top - 24f) && halfImg <= (r.Bottom + 24f);

            float effectiveFov = MathF.Max(20f, fovSize);
            float fovRadius = effectiveFov * 0.5f;
            if (!coversCenter && distSq > (fovRadius * fovRadius))
                return false;

            bool isCloseRangeBox = r.Height >= (imageSize * 0.42f);
            if (!coversCenter && !isCloseRangeBox)
                return false;

            if (unscaled.Confidence < minConfidence && !coversCenter)
                return false;

            return true;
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

        /// <summary>
        /// Velocity-adaptive smoothing multiplier for aim response:
        /// - Stationary/slow targets (< 60 px/s) -> 0.78x steadier lock (no jitter).
        /// - Fast sprinting/strafing targets (> 260 px/s) -> up to 1.18x snappier tracking.
        /// </summary>
        internal static double ComputeVelocitySmoothingScale(
            bool adaptiveEnabled,
            double targetVelocityPxPerSec,
            double distancePx)
        {
            if (!adaptiveEnabled)
                return 1.0;

            double speed = Math.Max(0.0, targetVelocityPxPerSec);
            if (speed <= 60.0)
                return distancePx <= 24.0 ? 0.78 : 0.88;

            if (speed >= 280.0)
                return 1.18;

            double t = (speed - 60.0) / 220.0;
            return 0.88 + (0.30 * t);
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
