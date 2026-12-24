using Korvus.Class;

namespace AILogic
{
    internal class KalmanPrediction
    {
        public struct Detection
        {
            public int X;
            public int Y;
            public DateTime Timestamp;
        }

        private double _x, _y, _vx, _vy;

        private double _p00 = 1.0, _p11 = 1.0;

        private const double ProcessNoise = 0.1;
        private const double MeasurementNoise = 0.5;
        private const double MaxVelocity = 5000.0;

        private DateTime _lastUpdateTime = DateTime.UtcNow;
        private bool _initialized = false;

        public void UpdateKalmanFilter(Detection detection)
        {
            var now = DateTime.UtcNow;

            if (!_initialized)
            {
                _x = detection.X;
                _y = detection.Y;
                _vx = 0;
                _vy = 0;
                _lastUpdateTime = now;
                _initialized = true;
                return;
            }

            double dt = (now - _lastUpdateTime).TotalSeconds;
            dt = Math.Clamp(dt, 0.001, 0.1);

            double predictedX = _x + _vx * dt;
            double predictedY = _y + _vy * dt;

            _p00 += ProcessNoise;
            _p11 += ProcessNoise;

            double innovationX = detection.X - predictedX;
            double innovationY = detection.Y - predictedY;

            double K = _p00 / (_p00 + MeasurementNoise);

            _x = predictedX + K * innovationX;
            _y = predictedY + K * innovationY;

            _vx += K * innovationX / dt;
            _vy += K * innovationY / dt;

            _vx = Math.Clamp(_vx, -MaxVelocity, MaxVelocity);
            _vy = Math.Clamp(_vy, -MaxVelocity, MaxVelocity);

            _p00 *= (1 - K);
            _p11 *= (1 - K);

            _lastUpdateTime = now;
        }

        public Detection GetKalmanPosition(double mouseSpeed = 0)
        {
            var now = DateTime.UtcNow;
            double dt = (now - _lastUpdateTime).TotalSeconds;

            double currentX = _x + _vx * dt;
            double currentY = _y + _vy * dt;

            double leadTime = AimSettings.KalmanLeadTime;

            if (mouseSpeed > 0.0)
            {
                double estimatedCompletionTime = 100.0 / mouseSpeed;
                double dynamicLead = estimatedCompletionTime * 0.4;
                leadTime = dynamicLead * (leadTime / 0.10);
                leadTime = Math.Clamp(leadTime, 0.02, 0.3);
            }

            double predictedX = currentX + _vx * leadTime;
            double predictedY = currentY + _vy * leadTime;

            return new Detection
            {
                X = (int)predictedX,
                Y = (int)predictedY,
                Timestamp = now
            };
        }

        public void Reset()
        {
            _x = _y = _vx = _vy = 0;
            _p00 = _p11 = 1.0;
            _initialized = false;
        }
    }

    internal class WiseTheFoxPrediction
    {

        public struct WTFDetection
        {
            public int X;
            public int Y;
            public DateTime Timestamp;
        }

        private DateTime _lastUpdateTime;
        private const double Alpha = 0.5;
        private const double MaxVelocity = 5000.0;

        private double _emaX, _emaY;
        private double _velocityX, _velocityY;
        private double _prevX, _prevY;
        private bool _initialized = false;

        public WiseTheFoxPrediction()
        {
            _lastUpdateTime = DateTime.UtcNow;
        }

        public void UpdateDetection(WTFDetection detection)
        {
            var now = DateTime.UtcNow;

            if (!_initialized)
            {
                _emaX = detection.X;
                _emaY = detection.Y;
                _prevX = detection.X;
                _prevY = detection.Y;
                _velocityX = 0;
                _velocityY = 0;
                _lastUpdateTime = now;
                _initialized = true;
                return;
            }

            double dt = (now - _lastUpdateTime).TotalSeconds;
            dt = Math.Clamp(dt, 0.001, 0.1);

            _emaX = Alpha * detection.X + (1.0 - Alpha) * _emaX;
            _emaY = Alpha * detection.Y + (1.0 - Alpha) * _emaY;

            double newVelocityX = (_emaX - _prevX) / dt;
            double newVelocityY = (_emaY - _prevY) / dt;

            _velocityX = Alpha * newVelocityX + (1.0 - Alpha) * _velocityX;
            _velocityY = Alpha * newVelocityY + (1.0 - Alpha) * _velocityY;

            // Target-switch jumps must never project the estimate thousands of px away.
            _velocityX = Math.Clamp(_velocityX, -MaxVelocity, MaxVelocity);
            _velocityY = Math.Clamp(_velocityY, -MaxVelocity, MaxVelocity);

            _prevX = _emaX;
            _prevY = _emaY;
            _lastUpdateTime = now;
        }

        public WTFDetection GetEstimatedPosition()
        {
            double leadTime = AimSettings.WiseTheFoxLeadTime;

            double predictedX = _emaX + _velocityX * leadTime;
            double predictedY = _emaY + _velocityY * leadTime;

            return new WTFDetection
            {
                X = (int)predictedX,
                Y = (int)predictedY,
                Timestamp = DateTime.UtcNow
            };
        }

        public void Reset()
        {
            _emaX = _emaY = 0;
            _velocityX = _velocityY = 0;
            _prevX = _prevY = 0;
            _initialized = false;
        }
    }

    internal class ShalloePredictionV2
    {

        private readonly List<int> _velocityXHistory = new(5);
        private readonly List<int> _velocityYHistory = new(5);

        private int _prevX = 0;
        private int _prevY = 0;
        private bool _initialized = false;

        private const int MaxHistorySize = 5;

        // Screen-space jump larger than this is treated as a target switch, so the
        // previous target's velocity history never contaminates the new target's lead.
        private const int TargetSwitchJumpPx = 400;

        public void UpdatePosition(int targetX, int targetY)
        {
            if (!_initialized)
            {
                _prevX = targetX;
                _prevY = targetY;
                _initialized = true;
                return;
            }

            int dx = targetX - _prevX;
            int dy = targetY - _prevY;
            if (dx > TargetSwitchJumpPx || dx < -TargetSwitchJumpPx ||
                dy > TargetSwitchJumpPx || dy < -TargetSwitchJumpPx)
            {
                Reset();
                _prevX = targetX;
                _prevY = targetY;
                _initialized = true;
                return;
            }

            if (_velocityXHistory.Count >= MaxHistorySize)
            {
                _velocityXHistory.RemoveAt(0);
                _velocityYHistory.RemoveAt(0);
            }

            _velocityXHistory.Add(dx);
            _velocityYHistory.Add(dy);

            _prevX = targetX;
            _prevY = targetY;
        }

        public int GetSPX()
        {
            if (!_initialized || _velocityXHistory.Count == 0)
            {
                return _prevX;
            }

            double leadMultiplier = AimSettings.ShalloeLeadMultiplier;

            double avgVelocity = Average(_velocityXHistory);
            return (int)(_prevX + avgVelocity * leadMultiplier);
        }

        public int GetSPY()
        {
            if (!_initialized || _velocityYHistory.Count == 0)
            {
                return _prevY;
            }

            double leadMultiplier = AimSettings.ShalloeLeadMultiplier;

            double avgVelocity = Average(_velocityYHistory);
            return (int)(_prevY + avgVelocity * leadMultiplier);
        }

        private static double Average(List<int> history)
        {
            double sum = 0.0;
            for (int i = 0; i < history.Count; i++)
                sum += history[i];
            return sum / history.Count;
        }

        public void Reset()
        {
            _velocityXHistory.Clear();
            _velocityYHistory.Clear();
            _prevX = _prevY = 0;
            _initialized = false;
        }
    }
}
