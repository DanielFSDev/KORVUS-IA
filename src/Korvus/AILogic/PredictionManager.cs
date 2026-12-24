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

        private readonly AxisKalman _axisX = new();
        private readonly AxisKalman _axisY = new();

        // Per-axis constant-velocity Kalman (2-state: position + velocity).
        // q = velocity process noise (px/s^2), r = measurement noise (px^2).
        private const double VelocityProcessNoise = 2000.0;
        private const double MeasurementNoise = 100.0;
        private const double MaxVelocity = 5000.0;

        private DateTime _lastUpdateTime = DateTime.UtcNow;
        private bool _initialized = false;

        public void UpdateKalmanFilter(Detection detection)
        {
            var now = DateTime.UtcNow;

            if (!_initialized)
            {
                _axisX.Position = detection.X;
                _axisY.Position = detection.Y;
                _axisX.Velocity = 0;
                _axisY.Velocity = 0;
                _lastUpdateTime = now;
                _initialized = true;
                return;
            }

            double dt = (now - _lastUpdateTime).TotalSeconds;
            dt = Math.Clamp(dt, 0.001, 0.1);

            _axisX.Predict(dt, VelocityProcessNoise);
            _axisY.Predict(dt, VelocityProcessNoise);

            _axisX.Update(detection.X, MeasurementNoise);
            _axisY.Update(detection.Y, MeasurementNoise);

            _axisX.Velocity = Math.Clamp(_axisX.Velocity, -MaxVelocity, MaxVelocity);
            _axisY.Velocity = Math.Clamp(_axisY.Velocity, -MaxVelocity, MaxVelocity);

            _lastUpdateTime = now;
        }

        public Detection GetKalmanPosition(double mouseSpeed = 0)
        {
            var now = DateTime.UtcNow;
            double dt = (now - _lastUpdateTime).TotalSeconds;

            double currentX = _axisX.Position + (_axisX.Velocity * dt);
            double currentY = _axisY.Position + (_axisY.Velocity * dt);

            double leadTime = AimSettings.KalmanLeadTime;

            if (mouseSpeed > 0.0)
            {
                double estimatedCompletionTime = 100.0 / mouseSpeed;
                double dynamicLead = estimatedCompletionTime * 0.4;
                leadTime = dynamicLead * (leadTime / 0.10);
                leadTime = Math.Clamp(leadTime, 0.02, 0.3);
            }

            double predictedX = currentX + (_axisX.Velocity * leadTime);
            double predictedY = currentY + (_axisY.Velocity * leadTime);

            return new Detection
            {
                X = (int)predictedX,
                Y = (int)predictedY,
                Timestamp = now
            };
        }

        public void Reset()
        {
            _axisX.Reset();
            _axisY.Reset();
            _initialized = false;
        }

        private sealed class AxisKalman
        {
            public double Position;
            public double Velocity;

            private double _pp = 1000.0;
            private double _pv = 0.0;
            private double _vv = 1000.0;

            // Constant-velocity predict with discretized process noise q (px/s^2):
            // P = F P F^T + q * [[dt^4/4, dt^3/2], [dt^3/2, dt^2]]
            public void Predict(double dt, double q)
            {
                double dt2 = dt * dt;
                Position += Velocity * dt;
                _pp += (2.0 * _pv * dt) + (_vv * dt2) + (q * dt2 * dt2 / 4.0);
                _pv += (_vv * dt) + (q * dt2 * dt / 2.0);
                _vv += q * dt2;
            }

            // Position measurement update with H = [1, 0].
            public void Update(double measurement, double r)
            {
                double innovation = measurement - Position;
                double s = _pp + r;
                double k0 = _pp / s;
                double k1 = _pv / s;

                Position += k0 * innovation;
                Velocity += k1 * innovation;

                _pp *= (1.0 - k0);
                _pv *= (1.0 - k0);
                _vv -= k1 * _pv;
            }

            public void Reset()
            {
                Position = 0.0;
                Velocity = 0.0;
                _pp = 1000.0;
                _pv = 0.0;
                _vv = 1000.0;
            }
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
        private const double TargetSwitchJumpPx = 400.0;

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

            // Target switch: re-seed the EMA/velocity so the previous target's
            // state never drags the estimate across a jump.
            double jumpX = detection.X - _emaX;
            double jumpY = detection.Y - _emaY;
            if (jumpX > TargetSwitchJumpPx || jumpX < -TargetSwitchJumpPx ||
                jumpY > TargetSwitchJumpPx || jumpY < -TargetSwitchJumpPx)
            {
                _emaX = detection.X;
                _emaY = detection.Y;
                _prevX = detection.X;
                _prevY = detection.Y;
                _velocityX = 0;
                _velocityY = 0;
                _lastUpdateTime = now;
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
