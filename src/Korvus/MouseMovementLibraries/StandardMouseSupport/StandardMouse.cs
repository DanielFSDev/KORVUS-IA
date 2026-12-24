using InputLogic;
using Other;
using System.Runtime.InteropServices;

namespace Korvus.MouseMovementLibraries.StandardMouseSupport
{
    internal static class StandardMouse
    {
        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const uint SPI_GETMOUSE = 0x0003;
        private const uint SPI_GETMOUSESPEED = 0x0070;
        private const long FailureLogCooldownMs = 10_000;

        private static readonly int InputSize = Marshal.SizeOf<INPUT>();
        private static readonly object ClickStateLock = new();
        private static bool _leftButtonDownByUs;
        private static bool _rightButtonDownByUs;
        private static long _lastFailureLogTicks = -FailureLogCooldownMs;
        private static int _pointerWarningChecked;

        [ThreadStatic]
        private static INPUT[]? _inputBuffer;

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

        public static bool IsLeftButtonPhysicallyDown()
        {
            bool osDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
            if (InputBindingManager.IsLowLevelMouseHookActive)
                return InputBindingManager.ReconcilePhysicalLeftButton(osDown);

            return InputBindingManager.IsPhysicalLeftButtonDown || osDown;
        }

        public static bool IsRightButtonPhysicallyDown()
        {
            bool osDown = (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
            if (InputBindingManager.IsLowLevelMouseHookActive)
                return InputBindingManager.ReconcilePhysicalRightButton(osDown);

            return InputBindingManager.IsPhysicalRightButtonDown || osDown;
        }

        public static void ReleaseLeftButtonOwnershipWithoutUp()
        {
            lock (ClickStateLock)
            {
                _leftButtonDownByUs = false;
            }
        }

        public static bool RightClick(bool pressed)
        {
            lock (ClickStateLock)
            {
                if (pressed)
                {
                    if (_rightButtonDownByUs)
                        return true;
                    if (IsRightButtonPhysicallyDown())
                        return false;
                    if (!Send(MOUSEEVENTF_RIGHTDOWN))
                        return false;
                    _rightButtonDownByUs = true;
                    return true;
                }

                if (!_rightButtonDownByUs)
                    return true;

                if (InputBindingManager.IsPhysicalRightButtonDown)
                {
                    _rightButtonDownByUs = false;
                    return true;
                }

                if (!Send(MOUSEEVENTF_RIGHTUP))
                    return false;
                _rightButtonDownByUs = false;
                return true;
            }
        }

        public static bool ForceRightUp()
        {
            lock (ClickStateLock)
            {
                if (!_rightButtonDownByUs)
                    return true;
                bool ok = Send(MOUSEEVENTF_RIGHTUP);
                if (ok)
                    _rightButtonDownByUs = false;
                return ok;
            }
        }

        public static void LogPointerSettingsWarningIfNeeded()
        {
            if (Interlocked.Exchange(ref _pointerWarningChecked, 1) != 0)
                return;

            try
            {
                int[] mouseParams = new int[3];
                bool eppEnabled = SystemParametersInfo(SPI_GETMOUSE, 0, mouseParams, 0) && mouseParams[2] != 0;
                bool hasSpeed = SystemParametersInfo(SPI_GETMOUSESPEED, 0, out int pointerSpeed, 0);
                bool nonDefaultSpeed = hasSpeed && pointerSpeed != 10;

                if (eppEnabled || nonDefaultSpeed)
                {
                    string message =
                        $"SendInput relativo detectou configuração do ponteiro do Windows alterada " +
                        $"(velocidade={pointerSpeed}/20, Aprimorar precisão do ponteiro={(eppEnabled ? "Ativado" : "Desativado")}). " +
                        "Em jogos sem Raw Input, recomenda-se velocidade 6/11 (10) e aceleração desativada para ganho consistente.";
                    LogManager.Log(LogManager.LogLevel.Warning, message, false);
                }
            }
            catch
            {
            }
        }

        private static bool Send(uint flags, int dx = 0, int dy = 0)
        {
            var inputs = _inputBuffer ??= new INPUT[1];
            inputs[0] = new INPUT
            {
                type = INPUT_MOUSE,
                U = new INPUTUNION
                {
                    mi = new MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        dwFlags = flags
                    }
                }
            };

            if (SendInput(1, inputs, InputSize) == 1)
                return true;

            int error = Marshal.GetLastWin32Error();
            long now = Environment.TickCount64;
            long previous = Volatile.Read(ref _lastFailureLogTicks);
            if (now - previous >= FailureLogCooldownMs &&
                Interlocked.CompareExchange(ref _lastFailureLogTicks, now, previous) == previous)
            {
                string detail = error == 0
                    ? "bloqueado ou rejeitado pelo Windows"
                    : $"código Win32 {error}";
                string message = $"SendInput falhou ({detail}). Verifique UIPI/nível de integridade e políticas de entrada.";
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
            }
            return false;
        }

        public static bool Move(int dx, int dy)
        {
            if (dx == 0 && dy == 0)
                return true;

            LogPointerSettingsWarningIfNeeded();
            return Send(MOUSEEVENTF_MOVE, dx, dy);
        }

        public static bool Click(bool pressed)
        {
            lock (ClickStateLock)
            {
                if (pressed)
                {
                    if (_leftButtonDownByUs)
                        return true;

                    if (IsLeftButtonPhysicallyDown())
                        return false;

                    // When WH_MOUSE_LL is active, SendInput already carries LLMHF_INJECTED so we do not
                    // queue a fallback token (avoiding any chance of swallowing a physical click).
                    bool registerFallback = !InputBindingManager.IsLowLevelMouseHookActive;
                    long injectedEventId = registerFallback
                        ? InputBindingManager.RegisterInjectedLeftClick(isDown: true)
                        : 0;
                    if (!Send(MOUSEEVENTF_LEFTDOWN))
                    {
                        if (registerFallback)
                            InputBindingManager.CancelInjectedLeftClick(injectedEventId, isDown: true);
                        return false;
                    }

                    _leftButtonDownByUs = true;
                    return true;
                }

                if (!_leftButtonDownByUs)
                    return true;

                // Never emit MOUSEEVENTF_LEFTUP while the user is physically holding the left mouse button;
                // hand off seamlessly so their continuous spray is never interrupted.
                if (InputBindingManager.IsPhysicalLeftButtonDown)
                {
                    _leftButtonDownByUs = false;
                    return true;
                }

                bool registerUpFallback = !InputBindingManager.IsLowLevelMouseHookActive;
                long upInjectedEventId = registerUpFallback
                    ? InputBindingManager.RegisterInjectedLeftClick(isDown: false)
                    : 0;
                if (!Send(MOUSEEVENTF_LEFTUP))
                {
                    if (registerUpFallback)
                        InputBindingManager.CancelInjectedLeftClick(upInjectedEventId, isDown: false);
                    return false;
                }

                _leftButtonDownByUs = false;
                return true;
            }
        }

        public static bool ForceLeftUp()
        {
            lock (ClickStateLock)
            {
                bool registerUpFallback = !InputBindingManager.IsLowLevelMouseHookActive;
                long upInjectedEventId = registerUpFallback
                    ? InputBindingManager.RegisterInjectedLeftClick(isDown: false)
                    : 0;
                if (!Send(MOUSEEVENTF_LEFTUP))
                {
                    if (registerUpFallback)
                        InputBindingManager.CancelInjectedLeftClick(upInjectedEventId, isDown: false);
                    return false;
                }

                _leftButtonDownByUs = false;
                return true;
            }
        }
    }
}
