using System.Runtime.InteropServices;

namespace Korvus.Casino
{
    /// <summary>OS input/idle access used by CasinoAntiAfkController; replaced in unit tests.</summary>
    internal interface ICasinoAntiAfkEnvironment
    {
        bool IsForeground(IntPtr hwnd);
        double GetSystemIdleSeconds();
        bool IsAutoBettingActive();
        long GetTickMs();
        Task<bool> SendKeepAlivePulseAsync(CancellationToken ct);
    }

    /// <summary>
    /// Prevents AFK disconnects while watching the ROB RUN roulette table.
    /// Sends a harmless mouse micro-nudge (+6px / -6px back to exact origin) and a brief Right Shift tap,
    /// only when the game window is focused, Auto-Bet is not clicking, and the user has been idle.
    /// </summary>
    internal sealed class CasinoAntiAfkController
    {
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;
        private const ushort VK_RSHIFT = 0xA1;
        private const ushort SC_RSHIFT = 0x36;

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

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

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)]
            public MOUSEINPUT mi;

            [FieldOffset(0)]
            public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        private static readonly int InputSize = Marshal.SizeOf<INPUT>();

        private readonly ICasinoAntiAfkEnvironment _env;
        private long _lastPulseTickMs = long.MinValue;
        private int _pulsesSent;
        private long _lastPulseAtTicks;

        public int PulsesSent => Volatile.Read(ref _pulsesSent);

        public DateTime? LastPulseAt
        {
            get
            {
                long t = Volatile.Read(ref _lastPulseAtTicks);
                return t > 0 ? new DateTime(t) : null;
            }
        }

        public CasinoAntiAfkController(ICasinoAntiAfkEnvironment? environment = null)
        {
            _env = environment ?? new Win32AntiAfkEnvironment();
        }

        public void Reset()
        {
            Volatile.Write(ref _lastPulseTickMs, long.MinValue);
            Interlocked.Exchange(ref _pulsesSent, 0);
            Interlocked.Exchange(ref _lastPulseAtTicks, 0);
        }

        public async Task<bool> TryPulseIfIdleAsync(IntPtr gameHwnd, CasinoSettings settings, CancellationToken ct)
        {
            if (settings == null || !settings.AntiAfkEnabled || gameHwnd == IntPtr.Zero)
                return false;

            if (_env.IsAutoBettingActive())
                return false;

            if (!_env.IsForeground(gameHwnd))
                return false;

            int intervalSec = Math.Clamp(settings.AntiAfkIntervalSeconds, 30, 240);
            if (_env.GetSystemIdleSeconds() < intervalSec)
                return false;

            long nowMs = _env.GetTickMs();
            long prevMs = Volatile.Read(ref _lastPulseTickMs);
            if (prevMs != long.MinValue && (nowMs - prevMs) < intervalSec * 1000L)
                return false;

            bool sent = await _env.SendKeepAlivePulseAsync(ct);
            if (!sent)
                return false;

            Volatile.Write(ref _lastPulseTickMs, _env.GetTickMs());
            Interlocked.Increment(ref _pulsesSent);
            Interlocked.Exchange(ref _lastPulseAtTicks, DateTime.Now.Ticks);
            return true;
        }

        private sealed class Win32AntiAfkEnvironment : ICasinoAntiAfkEnvironment
        {
            public bool IsForeground(IntPtr hwnd) => WindowCaptureHelper.IsWindowInForeground(hwnd);

            public double GetSystemIdleSeconds()
            {
                var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
                if (!GetLastInputInfo(ref info))
                    return 0.0;

                // Use unchecked uint subtraction so 32-bit TickCount wraparound (49.7 days) stays exact.
                uint now = unchecked((uint)Environment.TickCount);
                uint elapsedMs = unchecked(now - info.dwTime);
                return elapsedMs / 1000.0;
            }

            public bool IsAutoBettingActive() => CasinoAutoBetController.IsAutoBettingActive;

            public long GetTickMs() => Environment.TickCount64;

            public async Task<bool> SendKeepAlivePulseAsync(CancellationToken ct)
            {
                var nudgeRightAndShiftDown = new[]
                {
                    new INPUT
                    {
                        type = INPUT_MOUSE,
                        U = new INPUTUNION
                        {
                            mi = new MOUSEINPUT { dx = 6, dy = 0, dwFlags = MOUSEEVENTF_MOVE }
                        }
                    },
                    new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new INPUTUNION
                        {
                            ki = new KEYBDINPUT
                            {
                                wVk = VK_RSHIFT,
                                wScan = SC_RSHIFT,
                                dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_SCANCODE
                            }
                        }
                    }
                };

                uint sentDown = SendInput((uint)nudgeRightAndShiftDown.Length, nudgeRightAndShiftDown, InputSize);
                if (sentDown == 0)
                    return false;

                try
                {
                    await Task.Delay(45, ct);
                }
                finally
                {
                    // Always return the cursor and release Right Shift even if cancelled mid-pulse.
                    var nudgeBackAndShiftUp = new[]
                    {
                        new INPUT
                        {
                            type = INPUT_MOUSE,
                            U = new INPUTUNION
                            {
                                mi = new MOUSEINPUT { dx = -6, dy = 0, dwFlags = MOUSEEVENTF_MOVE }
                            }
                        },
                        new INPUT
                        {
                            type = INPUT_KEYBOARD,
                            U = new INPUTUNION
                            {
                                ki = new KEYBDINPUT
                                {
                                    wVk = VK_RSHIFT,
                                    wScan = SC_RSHIFT,
                                    dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP
                                }
                            }
                        }
                    };
                    SendInput((uint)nudgeBackAndShiftUp.Length, nudgeBackAndShiftUp, InputSize);
                }

                return true;
            }
        }
    }
}
