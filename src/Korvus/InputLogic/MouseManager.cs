using Korvus.Class;
using Korvus.MouseMovementLibraries.GHubSupport;
using Korvus.MouseMovementLibraries.StandardMouseSupport;
using Class;
using MouseMovementLibraries.ArduinoSupport;
using MouseMovementLibraries.InterceptionSupport;
using Other;
using System.Drawing;

namespace InputLogic
{
    internal class MouseManager
    {
        private static readonly double ScreenWidth = WinAPICaller.ScreenWidth;
        private static readonly double ScreenHeight = WinAPICaller.ScreenHeight;

        private static DateTime LastClickTime = DateTime.MinValue;
        private static DateTime _sprayHoldStartedUtc = DateTime.MinValue;
        private static DateTime _manualFireStartedUtc = DateTime.MinValue;
        private static DateTime _burstPauseUntilUtc = DateTime.MinValue;
        private const double AutoBurstHoldMs = 190.0;
        private const double AutoBurstPauseMs = 95.0;
        private static readonly object ClickLock = new();
        private static readonly object MotionLock = new();
        private static readonly object RecoilLock = new();
        private static readonly RecoilControlManager _recoilManager = new();
        private static readonly System.Diagnostics.Stopwatch _recoilClock = System.Diagnostics.Stopwatch.StartNew();
        private static int _clickInProgress;
        private static bool isMouseButtonDown = false;
        private static long _pressPhysicalLeftSeq;
        private static Func<bool>? activeMouseUp;
        private static string? activeMouseMethod;
        private static volatile string? runtimeFallbackMethod;

        public static event Action<string>? MouseMovementFallback;

        private static double previousStepX = 0;
        private static double previousStepY = 0;
        public static double smoothingFactor = 0.5;
        public static bool IsEMASmoothingEnabled = false;

        private static readonly System.Diagnostics.Stopwatch _aimClock = System.Diagnostics.Stopwatch.StartNew();

        // Calibrated for crisp strafe tracking without overshoot in both 3rd-person and 1st-person ADS.
        private const double BaseResponseRate = 30.0;
        private const double ReferenceSensitivity = 50.0;
        private const double ReversalDampWindowMs = 160.0;
        private const double ReversalStreakResetMs = 260.0;
        private const double ReversalDampMinPrevStepPx = 5.0;
        private const double ReversalDampFactor = 0.60;
        private const double StrongReversalDampFactor = 0.55;

        private const double MaxAimDeltaSeconds = 0.035;

        private static int _lastTargetSignX = 0;
        private static int _lastTargetSignY = 0;
        private static int _reversalStreakX = 0;
        private static int _reversalStreakY = 0;
        private static long _lastReversalTicksX = 0;
        private static long _lastReversalTicksY = 0;
        private static long _lastMoveTicks = 0;
        private static int _prevDetectedX = int.MinValue;
        private static int _prevDetectedY = int.MinValue;
        private static double _smoothedTargetSpeedPxPerSec = 0;

        private static double _errorRef = 0;
        private const double SpikeRatio = 3.5;
        private const double SpikeMinPx = 240.0;
        private const double SpikeDampFactor = 0.55;
        private const double ErrorRefSmoothing = 0.30;

        private const double MaxStepScreenFraction = 0.45;

        private static double _residualX = 0;
        private static double _residualY = 0;

        internal static double ComputeMicroSlowdownFactor(double distancePx, double deadzonePx, double slowdownRadiusPx)
        {
            if (slowdownRadiusPx <= 0.1)
                return 1.0;

            double edge = Math.Max(0.0, deadzonePx) + slowdownRadiusPx;
            if (distancePx >= edge)
                return 1.0;

            double t = Math.Clamp((distancePx - Math.Max(0.0, deadzonePx)) / slowdownRadiusPx, 0.0, 1.0);
            double smooth = t * t * (3.0 - (2.0 * t));
            return 0.78 + (0.22 * smooth);
        }

        internal static double ComputeReversalDampFactor(
            bool signReversed,
            double sinceLastMoveMs,
            double prevStepAbsPx,
            bool strongLock,
            ref int reversalStreak,
            ref long lastReversalTicks,
            long nowTicks)
        {
            double sinceLastReversalMs = lastReversalTicks > 0
                ? (nowTicks - lastReversalTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                : double.MaxValue;

            if (sinceLastReversalMs > ReversalStreakResetMs)
                reversalStreak = 0;

            if (!signReversed || sinceLastMoveMs > ReversalDampWindowMs || prevStepAbsPx < ReversalDampMinPrevStepPx)
                return 1.0;

            reversalStreak = Math.Min(reversalStreak + 1, 4);
            lastReversalTicks = nowTicks;

            return reversalStreak switch
            {
                1 => strongLock ? StrongReversalDampFactor : ReversalDampFactor,
                2 => strongLock ? 0.38 : 0.42,
                _ => 0.26
            };
        }

        internal static double ComputeEffectiveAimGain(double sensitivity, double dtSeconds, double slowdownFactor, bool strongLock = false)
        {
            double clampedDt = Math.Clamp(dtSeconds, 0.001, MaxAimDeltaSeconds);
            if (strongLock)
            {
                double strongScale = Math.Clamp((sensitivity * 1.38) / ReferenceSensitivity, 0.25, 2.4);
                double strongResponse = 1.0 - Math.Exp(-(BaseResponseRate * 1.45) * clampedDt);
                double mildSlowdown = 0.85 + (0.15 * Math.Clamp(slowdownFactor, 0.25, 1.0));
                return Math.Clamp(strongScale * strongResponse * mildSlowdown, 0.0, 0.78);
            }

            double sensScale = Math.Clamp(sensitivity / ReferenceSensitivity, 0.05, 2.2);
            double frameResponse = 1.0 - Math.Exp(-BaseResponseRate * clampedDt);
            return Math.Clamp(sensScale * frameResponse * Math.Clamp(slowdownFactor, 0.25, 1.0), 0.0, 0.75);
        }

        public static double GetActiveSprayDurationMs()
        {
            lock (ClickLock)
            {
                if (isMouseButtonDown && _sprayHoldStartedUtc != DateTime.MinValue)
                    return Math.Max(0.0, (DateTime.UtcNow - _sprayHoldStartedUtc).TotalMilliseconds);
            }

            lock (RecoilLock)
            {
                if (StandardMouse.IsLeftButtonPhysicallyDown())
                {
                    if (_manualFireStartedUtc == DateTime.MinValue)
                        _manualFireStartedUtc = DateTime.UtcNow;
                    return Math.Max(0.0, (DateTime.UtcNow - _manualFireStartedUtc).TotalMilliseconds);
                }

                _manualFireStartedUtc = DateTime.MinValue;
                return 0.0;
            }
        }

        public static void ApplyRecoilControlTick(bool allowFiring)
        {
            int moveX;
            int moveY;

            lock (RecoilLock)
            {
                double dt = _recoilClock.Elapsed.TotalSeconds;
                _recoilClock.Restart();

                bool autoSprayFiring = IsMouseButtonDown;
                bool manualFiring = !autoSprayFiring && StandardMouse.IsLeftButtonPhysicallyDown();

                if (!manualFiring)
                    _manualFireStartedUtc = DateTime.MinValue;
                else if (_manualFireStartedUtc == DateTime.MinValue)
                    _manualFireStartedUtc = DateTime.UtcNow;

                bool isFiring = allowFiring && (autoSprayFiring || manualFiring);
                string weaponKey = RecoilControlManager.CurrentWeaponKey;
                double effectiveRcsStrength = AimSettings.RecoilStrengthPercent;
                if (AimSettings.PerWeaponOverrides)
                {
                    var wp = WeaponProfileManager.ResolveForWeapon(weaponKey);
                    if (wp != null)
                        effectiveRcsStrength = Math.Clamp(effectiveRcsStrength * wp.RcsStrengthMultiplier, 0.0, 250.0);
                }
                (moveX, moveY) = _recoilManager.ComputeStep(
                    isFiring: isFiring,
                    rcsEnabled: AimSettings.RecoilControl,
                    strengthPercent: effectiveRcsStrength,
                    weaponKey: weaponKey,
                    dtSeconds: dt);
            }

            if (moveX != 0 || moveY != 0)
            {
                SendRelativeMove(moveX, moveY);
            }
        }

        public static void ResetRecoilState()
        {
            lock (RecoilLock)
            {
                _recoilManager.Reset();
                _manualFireStartedUtc = DateTime.MinValue;
            }
        }

        public static void ResetMotionState()
        {
            lock (MotionLock)
            {
                _residualX = 0;
                _residualY = 0;
                previousStepX = 0;
                previousStepY = 0;
                _lastTargetSignX = 0;
                _lastTargetSignY = 0;
                _reversalStreakX = 0;
                _reversalStreakY = 0;
                _lastReversalTicksX = 0;
                _lastReversalTicksY = 0;
                _errorRef = 0;
                _prevDetectedX = int.MinValue;
                _prevDetectedY = int.MinValue;
                _smoothedTargetSpeedPxPerSec = 0;
            }
        }

        public static string CurrentMouseMovementMethod
        {
            get
            {
                string configured = AimSettings.MouseMovementMethod;
                string? fallback = runtimeFallbackMethod;
                if (fallback == null)
                    return configured;
                if (configured == AimSettings.DefaultMouseMovementMethod)
                {
                    runtimeFallbackMethod = null;
                    return configured;
                }
                return fallback;
            }
        }

        public static bool IsMouseButtonDown
        {
            get
            {
                lock (ClickLock)
                {
                    return isMouseButtonDown;
                }
            }
        }

        internal static void ClearRuntimeFallback()
        {
            runtimeFallbackMethod = null;
        }

        private static void FallbackToDefault(string reason)
        {
            if (CurrentMouseMovementMethod == AimSettings.DefaultMouseMovementMethod)
                return;

            runtimeFallbackMethod = AimSettings.DefaultMouseMovementMethod;
            string message = $"Falha no método de movimento do mouse ({reason}). Voltando para {AimSettings.DefaultMouseMovementMethod}.";
            var app = System.Windows.Application.Current;
            if (app != null)
            {
                app.Dispatcher.BeginInvoke(new Action(() =>
                    LogManager.Log(LogManager.LogLevel.Error, message, true, 5000)));
            }
            else
            {
                LogManager.Log(LogManager.LogLevel.Error, message);
            }

            try
            {
                MouseMovementFallback?.Invoke(AimSettings.DefaultMouseMovementMethod);
            }
            catch
            {
            }
        }

        private static double EmaSmoothing(double previousValue, double currentValue, double smoothingFactor) => (currentValue * smoothingFactor) + (previousValue * (1 - smoothingFactor));

        private static (Func<bool> down, Func<bool> up) GetMouseActions(string method)
        {
            switch (method)
            {
                case "LG HUB":
                    return (
                        () => ExecuteInjectedLeftClick(isDown: true, () => LGMouse.Move(1, 0, 0, 0)),
                        () => ExecuteInjectedLeftClick(isDown: false, () => LGMouse.Move(0, 0, 0, 0)));
                case "Arduino":
                    return (
                        () => ExecuteInjectedLeftClick(isDown: true, () => ArduinoManager.SendClick(true)),
                        () => ExecuteInjectedLeftClick(isDown: false, () => ArduinoManager.SendClick(false)));
                case "Interception":
                    return (
                        () => ExecuteInjectedLeftClick(isDown: true, () => InterceptionMouseManager.SendClick(true)),
                        () => ExecuteInjectedLeftClick(isDown: false, () => InterceptionMouseManager.SendClick(false)));
                default:
                    return (
                        () => StandardMouse.Click(true),
                        () => StandardMouse.Click(false));
            }
        }

        private static bool ExecuteInjectedLeftClick(bool isDown, Func<bool> action)
        {
            long injectedId = InputBindingManager.RegisterInjectedLeftClick(isDown);
            bool ok = false;
            try
            {
                ok = action();
                return ok;
            }
            finally
            {
                if (!ok)
                {
                    InputBindingManager.CancelInjectedLeftClick(injectedId, isDown);
                }
            }
        }

        private static bool InvokeMouseAction(Func<bool> action, string operation, string method)
        {
            bool ok;
            string? error = null;
            try
            {
                ok = action();
            }
            catch (Exception ex)
            {
                ok = false;
                error = ex.Message;
            }

            if (!ok && method != AimSettings.DefaultMouseMovementMethod)
            {
                string detail = error == null
                    ? $"{method} falhou durante {operation}."
                    : $"{method} falhou durante {operation}: {error}";
                FallbackToDefault(detail);
            }

            return ok;
        }

        private static int TimeSinceLastClickMs()
        {
            lock (ClickLock)
            {
                if (LastClickTime == DateTime.MinValue)
                    return int.MaxValue;
                return (int)(DateTime.UtcNow - LastClickTime).TotalMilliseconds;
            }
        }

        private static void MarkClickTime()
        {
            lock (ClickLock)
            {
                LastClickTime = DateTime.UtcNow;
            }
        }

        internal static bool ShouldSuppressSyntheticLeftUp(bool isPhysicalLeftDown, long pressSeq, long currentSeq)
        {
            // Suppress synthetic LeftUp if the user is physically holding LMB OR physically pressed/released LMB
            // after auto-fire engaged (meaning physical input already took ownership of the button state).
            return isPhysicalLeftDown || currentSeq != pressSeq;
        }

        internal static void OnPhysicalLeftButtonChanged(bool isDown)
        {
            // Called from WH_MOUSE_LL hook callback: NEVER block on ClickLock.
            // Even if ClickLock is momentarily busy, PhysicalLeftEventSequence was already incremented atomically,
            // so TryReleaseMouseButton will still suppress synthetic LeftUp and hand off cleanly.
            if (!Monitor.TryEnter(ClickLock))
                return;

            try
            {
                if (!isMouseButtonDown)
                    return;

                StandardMouse.ReleaseLeftButtonOwnershipWithoutUp();
                isMouseButtonDown = false;
                _sprayHoldStartedUtc = DateTime.MinValue;
                activeMouseUp = null;
                activeMouseMethod = null;
                if (!isDown)
                {
                    LastClickTime = DateTime.UtcNow;
                }
            }
            finally
            {
                Monitor.Exit(ClickLock);
            }
        }

        private static bool TryPressMouseButton(string operation)
        {
            lock (ClickLock)
            {
                if (isMouseButtonDown)
                    return false;

                if (InputBindingManager.IsPhysicalLeftButtonDown || StandardMouse.IsLeftButtonPhysicallyDown())
                    return false;

                long seqBeforePress = InputBindingManager.PhysicalLeftEventSequence;
                string method = CurrentMouseMovementMethod;
                var (down, up) = GetMouseActions(method);
                if (!InvokeMouseAction(down, operation, method))
                {
                    if (method == AimSettings.DefaultMouseMovementMethod)
                        return false;

                    if (InputBindingManager.IsPhysicalLeftButtonDown || StandardMouse.IsLeftButtonPhysicallyDown())
                        return false;

                    seqBeforePress = InputBindingManager.PhysicalLeftEventSequence;
                    method = AimSettings.DefaultMouseMovementMethod;
                    (down, up) = GetMouseActions(method);
                    if (!InvokeMouseAction(down, operation, method))
                        return false;
                }

                // If the user physically pressed LMB in the exact instant we injected LeftDown,
                // immediately hand off ownership to the user so we will never send LeftUp over their hold.
                if (ShouldSuppressSyntheticLeftUp(
                        InputBindingManager.IsPhysicalLeftButtonDown,
                        seqBeforePress,
                        InputBindingManager.PhysicalLeftEventSequence))
                {
                    StandardMouse.ReleaseLeftButtonOwnershipWithoutUp();
                    return false;
                }

                isMouseButtonDown = true;
                _pressPhysicalLeftSeq = seqBeforePress;
                _sprayHoldStartedUtc = DateTime.UtcNow;
                activeMouseUp = up;
                activeMouseMethod = method;
                return true;
            }
        }

        private static bool TryReleaseMouseButton()
        {
            lock (ClickLock)
            {
                if (!isMouseButtonDown || activeMouseUp == null)
                    return true;

                // If the user physically pressed/held LMB since auto-fire engaged, NEVER send synthetic LeftUp
                // (sending LeftUp cancels the user's held mouse button in Windows and freezes their spray).
                if (ShouldSuppressSyntheticLeftUp(
                        InputBindingManager.IsPhysicalLeftButtonDown,
                        _pressPhysicalLeftSeq,
                        InputBindingManager.PhysicalLeftEventSequence))
                {
                    StandardMouse.ReleaseLeftButtonOwnershipWithoutUp();
                    isMouseButtonDown = false;
                    _sprayHoldStartedUtc = DateTime.MinValue;
                    activeMouseUp = null;
                    activeMouseMethod = null;
                    LastClickTime = DateTime.UtcNow;
                    return true;
                }

                string method = activeMouseMethod ?? CurrentMouseMovementMethod;
                bool released = InvokeMouseAction(activeMouseUp, "ReleaseMouseButton", method);
                if (released)
                {
                    isMouseButtonDown = false;
                    _sprayHoldStartedUtc = DateTime.MinValue;
                    activeMouseUp = null;
                    activeMouseMethod = null;
                    LastClickTime = DateTime.UtcNow;
                }
                return released;
            }
        }

        internal static (float X, float Y) GetActiveAimPoint()
        {
            if (AimSettings.DetectionAreaType == "Closest to Mouse")
            {
                Point mousePos = WinAPICaller.GetCursorPosition();
                return (mousePos.X, mousePos.Y);
            }

            float centerX = DisplayManager.ScreenLeft + (DisplayManager.ScreenWidth / 2f);
            float centerY = DisplayManager.ScreenTop + (DisplayManager.ScreenHeight / 2f);
            return (centerX, centerY);
        }

        internal static bool IsAimPointInsideBox(RectangleF detectionBox)
        {
            if (AimSettings.DetectionAreaType == "Closest to Mouse")
            {
                Point mousePos = WinAPICaller.GetCursorPosition();
                if (!DisplayManager.IsPointInCurrentDisplay(new System.Windows.Point(mousePos.X, mousePos.Y)))
                    return false;

                return detectionBox.Contains(mousePos.X, mousePos.Y);
            }

            float centerX = DisplayManager.ScreenLeft + (DisplayManager.ScreenWidth / 2f);
            float centerY = DisplayManager.ScreenTop + (DisplayManager.ScreenHeight / 2f);
            return detectionBox.Contains(centerX, centerY);
        }

        public static async Task DoTriggerClick(RectangleF? detectionBox = null, bool bypassSprayGate = false, bool useAutoBurst = false)
        {
            if ((!AimSettings.AutoTrigger && !AimSettings.SprayMode) ||
                (!AimSettings.ConstantAiTracking &&
                 !(InputBindingManager.IsHoldingBinding("Aim Keybind") || InputBindingManager.IsHoldingBinding("Second Aim Keybind"))))
            {
                ResetSprayState();
                return;
            }

            if (AimSettings.SprayMode)
            {
                if (!bypassSprayGate && detectionBox.HasValue)
                {
                    if (AimSettings.CursorCheck && !IsAimPointInsideBox(detectionBox.Value))
                    {
                        return;
                    }

                    if (AimSettings.SprayOnTargetGate)
                    {
                        var (aimX, aimY) = GetActiveAimPoint();
                        float baseTol = (float)AimSettings.SprayGateTolerance;
                        float effTol = IsMouseButtonDown ? baseTol * 1.35f : baseTol;
                        if (!Korvus.AILogic.AimProcessingDecisions.IsWithinSprayGate(detectionBox.Value, aimX, aimY, effTol))
                        {
                            if (IsMouseButtonDown)
                                ResetSprayState();
                            return;
                        }
                    }
                }

                if (useAutoBurst)
                {
                    if (IsMouseButtonDown)
                    {
                        if (GetActiveSprayDurationMs() >= AutoBurstHoldMs)
                        {
                            ResetSprayState();
                            _burstPauseUntilUtc = DateTime.UtcNow.AddMilliseconds(AutoBurstPauseMs);
                        }
                        return;
                    }

                    if (DateTime.UtcNow < _burstPauseUntilUtc)
                        return;
                }
                else
                {
                    _burstPauseUntilUtc = DateTime.MinValue;
                    if (IsMouseButtonDown)
                        return;
                }

                int timeSinceLastSpray = TimeSinceLastClickMs();
                int sprayDelayMs = AimSettings.SprayClickDelayMilliseconds;

                if (timeSinceLastSpray < sprayDelayMs)
                    return;

                HoldMouseButton();
                return;
            }

            int timeSinceLastClick = TimeSinceLastClickMs();
            int triggerDelayMilliseconds = AimSettings.AutoTriggerDelayMilliseconds;

            if (timeSinceLastClick < triggerDelayMilliseconds)
                return;

            if (Interlocked.CompareExchange(ref _clickInProgress, 1, 0) != 0)
                return;

            // Run click/quick-scope sequence asynchronously so the AI capture/tracking loop never stalls for 120ms.
            _ = RunClickOnceAsync(20);
            await Task.CompletedTask;
        }

        private static async Task RunClickOnceAsync(int clickDownDurationMs)
        {
            try
            {
                await ClickOnce(clickDownDurationMs);
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Auto-trigger click falhou: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _clickInProgress, 0);
            }
        }

        private static async Task ClickOnce(int clickDownDurationMs)
        {
            bool didQuickScope = false;
            if (AimSettings.AutoQuickScope && !StandardMouse.IsRightButtonPhysicallyDown())
            {
                didQuickScope = StandardMouse.RightClick(true);
                if (didQuickScope)
                {
                    await Task.Delay(65);
                }
            }

            try
            {
                if (didQuickScope)
                {
                    // Re-verify safety gates after the 65ms scope-in delay (Emergency Stop, Alt+Tab, Vehicle, Ally Green).
                    if (!AimSettings.AutoTrigger ||
                        Korvus.AILogic.AIManager.ExternalAutoPause ||
                        Korvus.AILogic.AIManager.ExternalUnfocusedPause ||
                        Korvus.AILogic.AIManager.ExternalAbBenchmarkPause ||
                        Korvus.AILogic.AIManager.ExternalCasinoPause ||
                        Korvus.AILogic.AIManager.ExternalTriggerPause ||
                        (AimSettings.IgnoreGreenAllyReticle && Korvus.AILogic.AIManager.LastReticleState == Korvus.AILogic.ReticleState.AllyGreen))
                    {
                        return;
                    }
                }

                if (!TryPressMouseButton("AutoTrigger"))
                    return;

                try
                {
                    await Task.Delay(clickDownDurationMs);
                }
                finally
                {
                    TryReleaseMouseButton();
                    MarkClickTime();
                }

                if (didQuickScope)
                {
                    await Task.Delay(35);
                }
            }
            finally
            {
                if (didQuickScope)
                {
                    StandardMouse.RightClick(false);
                }
            }
        }

        #region Spray Mode Methods
        public static void HoldMouseButton()
        {
            TryPressMouseButton("HoldMouseButton");
        }

        public static void ReleaseMouseButton()
        {
            TryReleaseMouseButton();
        }

        public static void ResetSprayState()
        {
            if (IsMouseButtonDown)
            {
                TryReleaseMouseButton();
            }
        }

        public static void EmergencyReleaseMouseButton()
        {
            StandardMouse.ForceRightUp();

            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (TryReleaseMouseButton())
                    return;

                if (attempt < maxAttempts - 1)
                    System.Threading.Thread.Sleep(10);
            }

            lock (ClickLock)
            {
                if (!isMouseButtonDown)
                    return;

                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    if (StandardMouse.ForceLeftUp())
                    {
                        isMouseButtonDown = false;
                        activeMouseUp = null;
                        activeMouseMethod = null;
                        return;
                    }

                    if (attempt < maxAttempts - 1)
                        System.Threading.Thread.Sleep(10);
                }
            }

            LogManager.Log(LogManager.LogLevel.Error, "Falha ao soltar o botão esquerdo do mouse durante Emergency Stop.", true, 5000);
        }
        #endregion

        public static void MoveCrosshair(
            int detectedX,
            int detectedY,
            double deadzoneScale = 1.0,
            double sensitivityScale = 1.0,
            bool strongEnemyLock = false)
        {
            lock (MotionLock)
            {
                int activeScreenWidth = DisplayManager.ScreenWidth > 0 ? DisplayManager.ScreenWidth : (int)ScreenWidth;
                int activeScreenHeight = DisplayManager.ScreenHeight > 0 ? DisplayManager.ScreenHeight : (int)ScreenHeight;
                int screenLeft = DisplayManager.ScreenLeft;
                int screenTop = DisplayManager.ScreenTop;
                int halfScreenWidth = activeScreenWidth / 2;
                int halfScreenHeight = activeScreenHeight / 2;

                int targetX = detectedX - (screenLeft + halfScreenWidth);
                int targetY = detectedY - (screenTop + halfScreenHeight);

                if (AimSettings.XAxisOnly)
                    targetY = 0;

                double deadzonePx = strongEnemyLock
                    ? Math.Min(2.0, AimSettings.AimDeadzonePx)
                    : AimSettings.AimDeadzonePx * Math.Clamp(deadzoneScale, 0.4, 2.0);
                double centerDistance = Math.Sqrt((double)targetX * targetX + (double)targetY * targetY);
                if (centerDistance <= deadzonePx)
                {
                    _residualX = 0;
                    _residualY = 0;
                    previousStepX = 0;
                    previousStepY = 0;
                    _reversalStreakX = 0;
                    _reversalStreakY = 0;
                    _lastReversalTicksX = 0;
                    _lastReversalTicksY = 0;
                    _errorRef = 0;
                    if (!AimSettings.AutoTrigger && !AimSettings.SprayMode)
                        ResetSprayState();
                    return;
                }

                double dt = _aimClock.Elapsed.TotalSeconds;
                _aimClock.Restart();
                if (dt <= 0) dt = 0.001;
                if (dt > MaxAimDeltaSeconds) dt = MaxAimDeltaSeconds;

                long nowTicksForSpeed = System.Diagnostics.Stopwatch.GetTimestamp();
                double sinceLastMoveMsForSpeed = _lastMoveTicks > 0
                    ? (nowTicksForSpeed - _lastMoveTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                    : double.MaxValue;

                if (_prevDetectedX != int.MinValue && sinceLastMoveMsForSpeed <= 120.0 && dt > 0.0005)
                {
                    double dvx = detectedX - _prevDetectedX;
                    double dvy = detectedY - _prevDetectedY;
                    double instSpeed = Math.Sqrt((dvx * dvx) + (dvy * dvy)) / dt;
                    // Ignore huge sudden target-switch jumps.
                    if (instSpeed <= 2500.0)
                    {
                        _smoothedTargetSpeedPxPerSec = (_smoothedTargetSpeedPxPerSec * 0.65) + (instSpeed * 0.35);
                    }
                }
                else
                {
                    _smoothedTargetSpeedPxPerSec = 0.0;
                }
                _prevDetectedX = detectedX;
                _prevDetectedY = detectedY;

                double velocityScale = Korvus.AILogic.AimProcessingDecisions.ComputeVelocitySmoothingScale(
                    AimSettings.VelocityAdaptiveSmoothing,
                    _smoothedTargetSpeedPxPerSec,
                    centerDistance);

                double slowdownFactor = ComputeMicroSlowdownFactor(centerDistance, deadzonePx, AimSettings.MicroSlowdownRadiusPx);
                double effectiveSensitivity = AimSettings.MouseSensitivity * Math.Clamp(sensitivityScale * velocityScale, 0.5, strongEnemyLock ? 1.50 : 1.75);
                double sensGain = ComputeEffectiveAimGain(effectiveSensitivity, dt, slowdownFactor, strongLock: strongEnemyLock);

                double stepXd = targetX * sensGain;
                double stepYd = targetY * sensGain;

                long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                double sinceLastMoveMs = _lastMoveTicks > 0
                    ? (nowTicks - _lastMoveTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency
                    : double.MaxValue;
                int curSignX = Math.Sign(targetX);
                int curSignY = Math.Sign(targetY);

                // Progressive anti-oscillation damping: catches 60-100 FPS 1st-person ADS ping-pong
                // without slowing down initial single-direction target snap.
                bool reversedX = _lastTargetSignX != 0 && curSignX != 0 && curSignX != _lastTargetSignX;
                bool reversedY = _lastTargetSignY != 0 && curSignY != 0 && curSignY != _lastTargetSignY;
                stepXd *= ComputeReversalDampFactor(reversedX, sinceLastMoveMs, Math.Abs(previousStepX), strongEnemyLock, ref _reversalStreakX, ref _lastReversalTicksX, nowTicks);
                stepYd *= ComputeReversalDampFactor(reversedY, sinceLastMoveMs, Math.Abs(previousStepY), strongEnemyLock, ref _reversalStreakY, ref _lastReversalTicksY, nowTicks);
                _lastTargetSignX = curSignX;
                _lastTargetSignY = curSignY;
                _lastMoveTicks = nowTicks;

                if (IsEMASmoothingEnabled && !strongEnemyLock)
                {
                    stepXd = EmaSmoothing(previousStepX, stepXd, smoothingFactor);
                    stepYd = EmaSmoothing(previousStepY, stepYd, smoothingFactor);
                }
                previousStepX = stepXd;
                previousStepY = stepYd;

                // NaN/infinity from a misconfigured sensitivity would otherwise throw in Math.Sign below.
                if (double.IsNaN(stepXd) || double.IsInfinity(stepXd)) stepXd = 0;
                if (double.IsNaN(stepYd) || double.IsInfinity(stepYd)) stepYd = 0;

                if (Math.Sign(stepXd) != Math.Sign((double)targetX)) stepXd = 0;
                if (Math.Sign(stepYd) != Math.Sign((double)targetY)) stepYd = 0;

                double maxTargetFraction = strongEnemyLock ? 0.78 : 0.75;
                if (Math.Abs(stepXd) > Math.Abs(targetX) * maxTargetFraction)
                    stepXd = Math.Sign(targetX) * Math.Abs(targetX) * maxTargetFraction;
                if (Math.Abs(stepYd) > Math.Abs(targetY) * maxTargetFraction)
                    stepYd = Math.Sign(targetY) * Math.Abs(targetY) * maxTargetFraction;

                bool suspectSpike = _errorRef > 1.0
                                    && centerDistance > SpikeMinPx
                                    && centerDistance > _errorRef * SpikeRatio;
                if (suspectSpike)
                {
                    stepXd *= SpikeDampFactor;
                    stepYd *= SpikeDampFactor;
                }
                _errorRef = _errorRef <= 0
                    ? centerDistance
                    : _errorRef + (centerDistance - _errorRef) * ErrorRefSmoothing;

                double stepMag = Math.Sqrt(stepXd * stepXd + stepYd * stepYd);
                double maxStep = activeScreenHeight * (strongEnemyLock ? MaxStepScreenFraction * 2.0 : MaxStepScreenFraction);
                if (stepMag > maxStep && stepMag > 0)
                {
                    double scale = maxStep / stepMag;
                    stepXd *= scale;
                    stepYd *= scale;
                }

                stepXd += _residualX;
                stepYd += _residualY;
                int totalX = (int)stepXd;
                int totalY = (int)stepYd;
                _residualX = stepXd - totalX;
                _residualY = stepYd - totalY;

                SendRelativeMoveUnlocked(totalX, totalY);

                if (!AimSettings.AutoTrigger && !AimSettings.SprayMode)
                {
                    ResetSprayState();
                }
            }
        }

        public static void SendRelativeMove(int totalX, int totalY)
        {
            if (totalX == 0 && totalY == 0)
                return;

            lock (MotionLock)
            {
                SendRelativeMoveUnlocked(totalX, totalY);
            }
        }

        private static void SendRelativeMoveUnlocked(int totalX, int totalY)
        {
            while (totalX != 0 || totalY != 0)
            {
                string method = CurrentMouseMovementMethod;
                int moveX = totalX;
                int moveY = totalY;
                bool needsChunking = false;

                if (method == "LG HUB" || method == "Arduino")
                {
                    moveX = Math.Clamp(totalX, -127, 127);
                    moveY = Math.Clamp(totalY, -127, 127);
                    needsChunking = true;
                }

                switch (method)
                {
                    case "LG HUB":
                    {
                        bool moved;
                        string? error = null;
                        try
                        {
                            moved = LGMouse.Move(0, moveX, moveY, 0);
                        }
                        catch (Exception ex)
                        {
                            moved = false;
                            error = ex.Message;
                        }

                        if (!moved)
                        {
                            string detail = error == null
                                ? "LG HUB falhou durante movimento."
                                : $"LG HUB falhou durante movimento: {error}";
                            FallbackToDefault(detail);
                            StandardMouse.Move(moveX, moveY);
                        }
                        break;
                    }

                    case "Arduino":
                    {
                        bool moved;
                        string? error = null;
                        try
                        {
                            moved = ArduinoManager.SendMove(moveX, moveY);
                        }
                        catch (Exception ex)
                        {
                            moved = false;
                            error = ex.Message;
                        }

                        if (!moved)
                        {
                            string detail = error == null
                                ? "Arduino falhou durante movimento."
                                : $"Arduino falhou durante movimento: {error}";
                            FallbackToDefault(detail);
                            StandardMouse.Move(moveX, moveY);
                        }
                        break;
                    }

                    case "Interception":
                    {
                        bool queued;
                        string? error = null;
                        try
                        {
                            queued = InterceptionMouseManager.SendMove(moveX, moveY);
                        }
                        catch (Exception ex)
                        {
                            queued = false;
                            error = ex.Message;
                        }

                        if (!queued)
                        {
                            string detail = error == null
                                ? "Interception falhou durante movimento."
                                : $"Interception falhou durante movimento: {error}";
                            FallbackToDefault(detail);
                            StandardMouse.Move(moveX, moveY);
                        }
                        break;
                    }

                    default:
                        StandardMouse.Move(moveX, moveY);
                        break;
                }

                totalX -= moveX;
                totalY -= moveY;

                if (needsChunking && (totalX != 0 || totalY != 0))
                {
                    System.Threading.Thread.Sleep(1);
                }
            }
        }
    }
}
