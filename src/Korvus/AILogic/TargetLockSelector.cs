using System.Diagnostics;
using System.Drawing;

namespace Korvus.AILogic
{
    internal sealed class TargetLockSelector
    {
        private const double GraceMs = 85.0;

        private const float MoveRadiusSizeFactor = 3.0f;
        private const float MinMoveRadius = 70f;

        private const double VelEmaAlpha = 0.35;
        private const double MaxExtrapolationMs = 80.0;

        private const double MaxVelPxMs = 2.0;
        private const double MinStrafeVelPxMs = 0.08;
        private const float MaxStrafeLeadBoxFactor = 0.35f;

        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private Prediction? _locked;
        private float _lockX, _lockY;
        private double _velX, _velY;
        private long _lastSeenTicks;
        private bool _hasVelocity;

        internal bool HasLock => _locked.HasValue;
        internal double VelocityX => _hasVelocity ? _velX : 0.0;
        internal double VelocityY => _hasVelocity ? _velY : 0.0;
        internal bool IsExtrapolating { get; private set; }

        internal Prediction? SelectTarget(
            Prediction? bestCandidate,
            IReadOnlyList<Prediction> predictions,
            int imageSize = 320,
            double strafeLeadMs = 0.0,
            bool forcePreferBestCandidate = false)
        {
            return SelectTargetAt(bestCandidate, predictions, Stopwatch.GetTimestamp(), imageSize, strafeLeadMs, forcePreferBestCandidate);
        }

        internal Prediction? SelectTargetAt(
            Prediction? bestCandidate,
            IReadOnlyList<Prediction> predictions,
            long nowTicks,
            int imageSize = 320,
            double strafeLeadMs = 0.0,
            bool forcePreferBestCandidate = false)
        {
            if (predictions == null || predictions.Count == 0)
            {
                if (_locked.HasValue && ElapsedMs(nowTicks) <= GraceMs)
                {
                    IsExtrapolating = true;
                    return BuildExtrapolatedTarget(_locked.Value);
                }

                Reset();
                return null;
            }

            if (!_locked.HasValue)
            {
                Acquire(bestCandidate.HasValue ? bestCandidate.Value : predictions[0], nowTicks);
                IsExtrapolating = false;
                return _locked;
            }

            double dtMs = ElapsedMs(nowTicks);
            double leadMs = Math.Min(dtMs, MaxExtrapolationMs);

            float lockedSize = MathF.Sqrt(MathF.Max(1f, _locked.Value.Rectangle.Width * _locked.Value.Rectangle.Height));
            float moveRadius = MathF.Max(lockedSize * MoveRadiusSizeFactor, MinMoveRadius);

            // When the confirmed red reticle dot is directly over a different enemy (bestCandidate),
            // switch immediately instead of pulling back to an older/distant locked target.
            if (forcePreferBestCandidate && bestCandidate.HasValue)
            {
                float bdx = bestCandidate.Value.ScreenCenterX - _lockX;
                float bdy = bestCandidate.Value.ScreenCenterY - _lockY;
                float switchThreshold = MathF.Max(MinMoveRadius * 0.6f, lockedSize * 0.75f);
                if ((bdx * bdx + bdy * bdy) > switchThreshold * switchThreshold)
                {
                    Acquire(bestCandidate.Value, nowTicks);
                    IsExtrapolating = false;
                    return _locked;
                }
            }

            double dispX = _velX * leadMs;
            double dispY = _velY * leadMs;
            double disp = Math.Sqrt(dispX * dispX + dispY * dispY);
            if (disp > moveRadius && disp > 0.0)
            {
                double k = moveRadius / disp;
                dispX *= k;
                dispY *= k;
            }
            float expectedX = _lockX + (float)dispX;
            float expectedY = _lockY + (float)dispY;

            Prediction? match = FindNearest(predictions, expectedX, expectedY, out float matchDistSq);

            float acceptRadius = moveRadius * 2f;
            bool nearExpected = match.HasValue && matchDistSq <= moveRadius * moveRadius;
            bool nearLastSeen = false;
            if (match.HasValue)
            {
                float ldx = match.Value.ScreenCenterX - _lockX;
                float ldy = match.Value.ScreenCenterY - _lockY;
                nearLastSeen = (ldx * ldx + ldy * ldy) <= acceptRadius * acceptRadius;
            }

            if (match.HasValue && nearExpected && nearLastSeen)
            {
                UpdateTracking(match.Value, nowTicks, dtMs);
                IsExtrapolating = false;
                return ApplyStrafeLead(_locked.Value, imageSize, strafeLeadMs);
            }

            if (ElapsedMs(nowTicks) <= GraceMs)
            {
                IsExtrapolating = true;
                return BuildExtrapolatedTarget(_locked.Value);
            }

            Acquire(bestCandidate.HasValue ? bestCandidate.Value : predictions[0], nowTicks);
            IsExtrapolating = false;
            return _locked;
        }

        private static Prediction BuildExtrapolatedTarget(Prediction baseTarget)
        {
            // Keep locked box anchored during brief single-frame flicker without projecting into empty space
            // (screen-space velocity includes camera rotation and would otherwise throw the box away).
            return baseTarget;
        }

        private Prediction ApplyStrafeLead(Prediction target, int imageSize, double strafeLeadMs)
        {
            if (!_hasVelocity || strafeLeadMs <= 0.0 || Math.Abs(_velX) < MinStrafeVelPxMs)
                return target;

            // Ignore violent screen-space jumps caused by camera rotation rather than actual target strafing.
            if (Math.Abs(_velX) > 1.2)
                return target;

            double clampedLeadMs = Math.Clamp(strafeLeadMs, 0.0, 120.0);
            float maxLeadPx = MathF.Max(6f, target.Rectangle.Width * MaxStrafeLeadBoxFactor);
            float leadX = (float)Math.Clamp(_velX * clampedLeadMs, -maxLeadPx, maxLeadPx);
            return ShiftPrediction(target, leadX, 0f, imageSize);
        }

        private static Prediction ShiftPrediction(Prediction src, float dx, float dy, int imageSize)
        {
            if (MathF.Abs(dx) < 0.01f && MathF.Abs(dy) < 0.01f)
                return src;

            float invImg = imageSize > 0 ? 1f / imageSize : 0f;
            var r = src.Rectangle;
            return new Prediction
            {
                Rectangle = new RectangleF(r.X + dx, r.Y + dy, r.Width, r.Height),
                Confidence = src.Confidence,
                ClassId = src.ClassId,
                ClassName = src.ClassName,
                CenterXTranslated = src.CenterXTranslated + (dx * invImg),
                CenterYTranslated = src.CenterYTranslated + (dy * invImg),
                ScreenCenterX = src.ScreenCenterX + dx,
                ScreenCenterY = src.ScreenCenterY + dy
            };
        }

        private void Acquire(Prediction target, long now)
        {
            _locked = target;
            _lockX = target.ScreenCenterX;
            _lockY = target.ScreenCenterY;
            _velX = 0;
            _velY = 0;
            _hasVelocity = false;
            _lastSeenTicks = now;
        }

        private void UpdateTracking(Prediction target, long now, double dtMs)
        {
            if (dtMs > 0.0001 && dtMs <= MaxExtrapolationMs)
            {
                double instVX = (target.ScreenCenterX - _lockX) / dtMs;
                double instVY = (target.ScreenCenterY - _lockY) / dtMs;

                instVX = Math.Clamp(instVX, -MaxVelPxMs, MaxVelPxMs);
                instVY = Math.Clamp(instVY, -MaxVelPxMs, MaxVelPxMs);

                if (_hasVelocity)
                {
                    _velX = (instVX * VelEmaAlpha) + (_velX * (1 - VelEmaAlpha));
                    _velY = (instVY * VelEmaAlpha) + (_velY * (1 - VelEmaAlpha));
                }
                else
                {
                    _velX = instVX;
                    _velY = instVY;
                    _hasVelocity = true;
                }
            }

            _locked = target;
            _lockX = target.ScreenCenterX;
            _lockY = target.ScreenCenterY;
            _lastSeenTicks = now;
        }

        private double ElapsedMs(long now) => (now - _lastSeenTicks) / TicksPerMs;

        private static Prediction? FindNearest(IReadOnlyList<Prediction> predictions, float x, float y, out float bestDistSq)
        {
            Prediction? best = null;
            bestDistSq = float.MaxValue;

            for (int i = 0; i < predictions.Count; i++)
            {
                Prediction p = predictions[i];
                float dx = p.ScreenCenterX - x;
                float dy = p.ScreenCenterY - y;
                float distSq = (dx * dx) + (dy * dy);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    best = p;
                }
            }

            return best;
        }

        internal void Reset()
        {
            _locked = null;
            _lockX = 0;
            _lockY = 0;
            _velX = 0;
            _velY = 0;
            _hasVelocity = false;
            IsExtrapolating = false;
            _lastSeenTicks = 0;
        }
    }
}
