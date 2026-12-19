using Korvus.Class;
using Korvus.MouseMovementLibraries.GHubSupport;
using Korvus.MouseMovementLibraries.StandardMouseSupport;
using Class;
using MouseMovementLibraries.ArduinoSupport;
using Other;
using System.Drawing;

namespace InputLogic
{
    internal class MouseManager
    {
        private static readonly double ScreenWidth = WinAPICaller.ScreenWidth;
        private static readonly double ScreenHeight = WinAPICaller.ScreenHeight;

        private static DateTime LastClickTime = DateTime.MinValue;
        private static readonly object ClickLock = new();
        private static readonly object MotionLock = new();
        private static bool isMouseButtonDown = false;
        private static Func<bool>? activeMouseUp;
        private static string? activeMouseMethod;
        private static volatile string? runtimeFallbackMethod;

        public static event Action<string>? MouseMovementFallback;

        private static double previousStepX = 0;
        private static double previousStepY = 0;
        public static double smoothingFactor = 0.5;
        public static bool IsEMASmoothingEnabled = false;

        private static readonly System.Diagnostics.Stopwatch _aimClock = System.Diagnostics.Stopwatch.StartNew();

        // Calibrated for true 1:1 physical screen pixel error (independent of model IMAGE_SIZE).
        private const double SensitivityRatePerUnit = 0.45;

        private const double MaxAimDeltaSeconds = 0.035;

        private static double _errorRef = 0;
        private const double SpikeRatio = 3.5;
        private const double SpikeMinPx = 240.0;
        private const double SpikeDampFactor = 0.55;
        private const double ErrorRefSmoothing = 0.30;

        private const double MaxStepScreenFraction = 0.45;

        private static double _residualX = 0;
        private static double _residualY = 0;

        private const double OnTargetDeadzonePx = 4.0;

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

        private static bool TryPressMouseButton(string operation)
        {
            lock (ClickLock)
            {
                if (isMouseButtonDown)
                    return false;

                if (StandardMouse.IsLeftButtonPhysicallyDown())
                    return false;

                string method = CurrentMouseMovementMethod;
                var (down, up) = GetMouseActions(method);
                if (!InvokeMouseAction(down, operation, method))
                {
                    if (method == AimSettings.DefaultMouseMovementMethod)
                        return false;

                    if (StandardMouse.IsLeftButtonPhysicallyDown())
                        return false;

                    method = AimSettings.DefaultMouseMovementMethod;
                    (down, up) = GetMouseActions(method);
                    if (!InvokeMouseAction(down, operation, method))
                        return false;
                }

                isMouseButtonDown = true;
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

                string method = activeMouseMethod ?? CurrentMouseMovementMethod;
                bool released = InvokeMouseAction(activeMouseUp, "ReleaseMouseButton", method);
                if (released)
                {
                    isMouseButtonDown = false;
                    activeMouseUp = null;
                    activeMouseMethod = null;
                    LastClickTime = DateTime.UtcNow;
                }
                return released;
            }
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

        public static async Task DoTriggerClick(RectangleF? detectionBox = null)
        {
            if (!AimSettings.AutoTrigger ||
                (!AimSettings.ConstantAiTracking &&
                 !(InputBindingManager.IsHoldingBinding("Aim Keybind") || InputBindingManager.IsHoldingBinding("Second Aim Keybind"))))
            {
                ResetSprayState();
                return;
            }

            if (AimSettings.SprayMode)
            {
                if (AimSettings.CursorCheck && detectionBox.HasValue && !IsAimPointInsideBox(detectionBox.Value))
                {
                    ResetSprayState();
                    return;
                }

                if (IsMouseButtonDown)
                    return;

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

            await ClickOnce(20);
        }

        private static async Task ClickOnce(int clickDownDurationMs)
        {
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

        public static void MoveCrosshair(int detectedX, int detectedY)
        {
            lock (MotionLock)
            {
                int activeScreenWidth = DisplayManager.ScreenWidth > 0 ? DisplayManager.ScreenWidth : (int)ScreenWidth;
                int activeScreenHeight = DisplayManager.ScreenHeight > 0 ? DisplayManager.ScreenHeight : (int)ScreenHeight;
                int halfScreenWidth = activeScreenWidth / 2;
                int halfScreenHeight = activeScreenHeight / 2;

                int targetX = detectedX - halfScreenWidth;
                int targetY = detectedY - halfScreenHeight;

                if (AimSettings.XAxisOnly)
                    targetY = 0;

                double centerDistance = Math.Sqrt((double)targetX * targetX + (double)targetY * targetY);
                if (centerDistance <= OnTargetDeadzonePx)
                {
                    _residualX = 0;
                    _residualY = 0;
                    previousStepX = 0;
                    previousStepY = 0;
                    _errorRef = 0;
                    if (!AimSettings.AutoTrigger)
                        ResetSprayState();
                    return;
                }

                double dt = _aimClock.Elapsed.TotalSeconds;
                _aimClock.Restart();
                if (dt <= 0) dt = 0.001;
                if (dt > MaxAimDeltaSeconds) dt = MaxAimDeltaSeconds;

                double rate = AimSettings.MouseSensitivity * SensitivityRatePerUnit;
                double sensGain = Math.Clamp(1.0 - Math.Exp(-rate * dt), 0.0, 1.0);

                double stepXd = targetX * sensGain;
                double stepYd = targetY * sensGain;

                if (IsEMASmoothingEnabled)
                {
                    stepXd = EmaSmoothing(previousStepX, stepXd, smoothingFactor);
                    stepYd = EmaSmoothing(previousStepY, stepYd, smoothingFactor);
                }
                previousStepX = stepXd;
                previousStepY = stepYd;

                if (Math.Sign(stepXd) != Math.Sign((double)targetX)) stepXd = 0;
                if (Math.Sign(stepYd) != Math.Sign((double)targetY)) stepYd = 0;

                if (Math.Abs(stepXd) > Math.Abs(targetX)) stepXd = targetX;
                if (Math.Abs(stepYd) > Math.Abs(targetY)) stepYd = targetY;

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
                double maxStep = activeScreenHeight * MaxStepScreenFraction;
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

                if (!AimSettings.AutoTrigger)
                {
                    ResetSprayState();
                }
            }
        }
    }
}
