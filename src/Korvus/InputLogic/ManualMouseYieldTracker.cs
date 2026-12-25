using Korvus.Class;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace InputLogic
{
    /// <summary>
    /// Tracks deliberate physical mouse movement (from Raw Input with hDevice != 0, never SendInput)
    /// and yields Aim Assist briefly so the user can freely flick, adjust, or switch targets by hand.
    /// </summary>
    internal sealed class ManualMouseYieldTracker
    {
        internal const double BurstWindowMs = 45.0;
        internal const double TriggerDistancePx = 12.0;
        internal const double SingleStepTriggerPx = 8.0;
        internal const double ContinueDistancePx = 4.0;

        private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        public static ManualMouseYieldTracker Shared { get; } = new();

        private readonly object _lock = new();
        private long _windowStartTicks;
        private double _windowAccumPx;
        private long _yieldUntilTicks;

        public void Reset()
        {
            lock (_lock)
            {
                _windowStartTicks = 0;
                _windowAccumPx = 0.0;
                _yieldUntilTicks = 0;
            }
        }

        public void RecordPhysicalMove(int dx, int dy, double yieldDurationMs)
        {
            RecordPhysicalMoveAt(dx, dy, yieldDurationMs, Stopwatch.GetTimestamp());
        }

        internal void RecordPhysicalMoveAt(int dx, int dy, double yieldDurationMs, long nowTicks)
        {
            if (dx == 0 && dy == 0)
                return;

            double stepMag = Math.Sqrt((double)dx * dx + (double)dy * dy);
            double clampedDurationMs = Math.Clamp(yieldDurationMs, 50.0, 400.0);

            lock (_lock)
            {
                bool windowExpired = _windowStartTicks == 0 ||
                                     ((nowTicks - _windowStartTicks) / TicksPerMs) > BurstWindowMs;
                if (windowExpired)
                {
                    _windowStartTicks = nowTicks;
                    _windowAccumPx = 0.0;
                }

                _windowAccumPx += stepMag;
                bool currentlyYielding = _yieldUntilTicks > nowTicks;
                bool shouldYield = stepMag >= SingleStepTriggerPx ||
                                   _windowAccumPx >= TriggerDistancePx ||
                                   (currentlyYielding && _windowAccumPx >= ContinueDistancePx);

                if (shouldYield)
                {
                    long candidateUntil = nowTicks + (long)Math.Round(clampedDurationMs * TicksPerMs);
                    if (candidateUntil > _yieldUntilTicks)
                        _yieldUntilTicks = candidateUntil;
                }
            }
        }

        public bool IsYielding(out double remainingMs)
        {
            return IsYieldingAt(Stopwatch.GetTimestamp(), out remainingMs);
        }

        internal bool IsYieldingAt(long nowTicks, out double remainingMs)
        {
            long until;
            lock (_lock)
            {
                until = _yieldUntilTicks;
            }

            if (until > nowTicks)
            {
                remainingMs = (until - nowTicks) / TicksPerMs;
                return true;
            }

            remainingMs = 0.0;
            return false;
        }
    }

    /// <summary>
    /// Listens to Win32 WM_INPUT (RIDEV_INPUTSINK) on the main window so physical mouse deltas
    /// are detected even while the game locks the cursor in the center of the screen (CursorLockMode.Locked).
    /// Synthetic SendInput events always arrive with hDevice == IntPtr.Zero and are strictly ignored.
    /// </summary>
    internal sealed class RawMouseInputListener : IDisposable
    {
        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEMOUSE = 0;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
        private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
        private const ushort MOUSE_MOVE_ABSOLUTE = 0x0001;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAWMOUSE
        {
            public ushort usFlags;
            public ushort usPadding;
            public uint ulButtons;
            public uint ulRawButtons;
            public int lLastX;
            public int lLastY;
            public uint ulExtraInformation;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RAWINPUT_MOUSE
        {
            public RAWINPUTHEADER header;
            public RAWMOUSE mouse;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            [In] RAWINPUTDEVICE[] pRawInputDevices,
            uint uiNumDevices,
            uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput,
            uint uiCommand,
            out RAWINPUT_MOUSE pData,
            ref uint pcbSize,
            uint cbSizeHeader);

        private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        private static readonly uint MouseInputStructSize = (uint)Marshal.SizeOf<RAWINPUT_MOUSE>();

        private HwndSource? _hwndSource;
        private bool _disposed;

        public bool Attach(Window window)
        {
            if (_disposed || _hwndSource != null)
                return _hwndSource != null;

            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return false;

            var source = HwndSource.FromHwnd(hwnd);
            if (source == null)
                return false;

            var devices = new[]
            {
                new RAWINPUTDEVICE
                {
                    usUsagePage = HID_USAGE_PAGE_GENERIC,
                    usUsage = HID_USAGE_GENERIC_MOUSE,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = hwnd
                }
            };

            if (!RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
                return false;

            _hwndSource = source;
            _hwndSource.AddHook(WndProc);
            return true;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_INPUT && AimSettings.YieldToManualMouse)
            {
                uint size = MouseInputStructSize;
                uint read = GetRawInputData(lParam, RID_INPUT, out RAWINPUT_MOUSE raw, ref size, HeaderSize);
                if (read != uint.MaxValue &&
                    raw.header.dwType == RIM_TYPEMOUSE &&
                    raw.header.hDevice != IntPtr.Zero &&
                    (raw.mouse.usFlags & MOUSE_MOVE_ABSOLUTE) == 0 &&
                    (raw.mouse.lLastX != 0 || raw.mouse.lLastY != 0))
                {
                    ManualMouseYieldTracker.Shared.RecordPhysicalMove(
                        raw.mouse.lLastX,
                        raw.mouse.lLastY,
                        AimSettings.ManualYieldDurationMs);
                }
            }

            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            ManualMouseYieldTracker.Shared.Reset();
        }
    }
}
