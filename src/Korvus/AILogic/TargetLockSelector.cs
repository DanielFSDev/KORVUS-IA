using System.Diagnostics;

namespace Korvus.AILogic
{

    internal sealed class TargetLockSelector
    {

        private const double GraceMs = 160.0;

        private const float MoveRadiusSizeFactor = 3.0f;
        private const float MinMoveRadius = 70f;

        private const double VelEmaAlpha = 0.5;
        private const double MaxExtrapolationMs = 120.0;

        private const double MaxVelPxMs = 5.0;

        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private Prediction? _locked;
        private float _lockX, _lockY;
        private double _velX, _velY;
        private long _lastSeenTicks;
        private bool _hasVelocity;

        internal bool HasLock => _locked.HasValue;

        internal Prediction? SelectTarget(Prediction? bestCandidate, IReadOnlyList<Prediction> predictions)
        {
            long now = Stopwatch.GetTimestamp();

            if (predictions == null || predictions.Count == 0)
            {

                if (_locked.HasValue && ElapsedMs(now) <= GraceMs)
                    return _locked;

                Reset();
                return null;
            }

            if (!_locked.HasValue)
            {
                Acquire(bestCandidate.HasValue ? bestCandidate.Value : predictions[0], now);
                return _locked;
            }

            double dtMs = ElapsedMs(now);
            double leadMs = Math.Min(dtMs, MaxExtrapolationMs);

            float lockedSize = MathF.Sqrt(MathF.Max(1f, _locked.Value.Rectangle.Width * _locked.Value.Rectangle.Height));
            float moveRadius = MathF.Max(lockedSize * MoveRadiusSizeFactor, MinMoveRadius);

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

                UpdateTracking(match.Value, now, dtMs);
                return _locked;
            }

            if (ElapsedMs(now) <= GraceMs)
            {

                return _locked;
            }

            Acquire(bestCandidate.HasValue ? bestCandidate.Value : predictions[0], now);
            return _locked;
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
                float distSq = dx * dx + dy * dy;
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
            _velX = 0;
            _velY = 0;
            _hasVelocity = false;
            _lastSeenTicks = 0;
        }
    }
}
