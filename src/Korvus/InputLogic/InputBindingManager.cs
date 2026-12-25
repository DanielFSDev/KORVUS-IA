using Gma.System.MouseKeyHook;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace InputLogic
{
    internal class InputBindingManager : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const uint LLMHF_INJECTED = 0x00000001;
        private const uint LLMHF_LOWER_IL_INJECTED = 0x00000002;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        private IKeyboardMouseEvents? _mEvents;
        private IntPtr _mouseHookHandle = IntPtr.Zero;
        private LowLevelMouseProc? _mouseHookProc;
        private bool _disposed;

        private readonly ConcurrentDictionary<string, string> bindings = new();
        private static readonly ConcurrentDictionary<string, bool> isHolding = new();
        private string? settingBindingId = null;

        private static readonly object InjectedMouseGate = new();
        private static readonly List<(long Id, DateTime CreatedUtc)> PendingInjectedLeftDowns = new();
        private static readonly List<(long Id, DateTime CreatedUtc)> PendingInjectedLeftUps = new();
        private static long _nextInjectedClickId;
        private static readonly TimeSpan InjectedClickTimeout = TimeSpan.FromMilliseconds(300);

        private static volatile bool _lowLevelMouseHookActive;
        private static volatile bool _physicalLeftButtonDown;
        private static volatile bool _physicalRightButtonDown;
        private static long _physicalLeftEventSequence;
        private static long _physicalRightEventSequence;
        private static long _physicalLeftDownSinceTicks;
        private static long _physicalRightDownSinceTicks;
        private const double SelfHealMinAgeMs = 40.0;

        internal static bool IsLowLevelMouseHookActive => _lowLevelMouseHookActive;
        internal static bool IsPhysicalLeftButtonDown => _physicalLeftButtonDown;
        internal static bool IsPhysicalRightButtonDown => _physicalRightButtonDown;
        internal static long PhysicalLeftEventSequence => Volatile.Read(ref _physicalLeftEventSequence);
        internal static long PhysicalRightEventSequence => Volatile.Read(ref _physicalRightEventSequence);

        public event Action<string, string>? OnBindingSet;

        public event Action<string>? OnBindingPressed;

        public event Action<string>? OnBindingReleased;

        public static bool IsHoldingBinding(string bindingId) => isHolding.TryGetValue(bindingId, out bool holding) && holding;

        internal static long RegisterInjectedLeftClick(bool isDown)
        {
            lock (InjectedMouseGate)
            {
                DateTime now = DateTime.UtcNow;
                var list = isDown ? PendingInjectedLeftDowns : PendingInjectedLeftUps;
                PrunePendingInjectedClicks(list, now);
                long id = ++_nextInjectedClickId;
                list.Add((id, now));
                return id;
            }
        }

        internal static void CancelInjectedLeftClick(long id, bool isDown)
        {
            lock (InjectedMouseGate)
            {
                var list = isDown ? PendingInjectedLeftDowns : PendingInjectedLeftUps;
                list.RemoveAll(entry => entry.Id == id);
            }
        }

        private static void PrunePendingInjectedClicks(List<(long Id, DateTime CreatedUtc)> list, DateTime now)
        {
            list.RemoveAll(entry => now - entry.CreatedUtc > InjectedClickTimeout);
        }

        private static bool ConsumeInjectedLeftClick(bool isDown)
        {
            lock (InjectedMouseGate)
            {
                var list = isDown ? PendingInjectedLeftDowns : PendingInjectedLeftUps;
                PrunePendingInjectedClicks(list, DateTime.UtcNow);
                if (list.Count == 0)
                    return false;

                list.RemoveAt(0);
                return true;
            }
        }

        public void SetupDefault(string bindingId, string keyCode)
        {
            bindings[bindingId] = keyCode;
            isHolding[bindingId] = false;
            OnBindingSet?.Invoke(bindingId, keyCode);
            EnsureHookEvents();
        }

        public void StartListeningForBinding(string bindingId)
        {
            settingBindingId = bindingId;
            EnsureHookEvents();
        }

        private void EnsureHookEvents()
        {
            if (_disposed)
                return;

            if (_mEvents == null)
            {
                _mEvents = Hook.GlobalEvents();
                _mEvents.KeyDown += GlobalHookKeyDown!;
                _mEvents.KeyUp += GlobalHookKeyUp!;
            }

            if (_mouseHookHandle == IntPtr.Zero)
            {
                _mouseHookProc = MouseHookCallback;
                _mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseHookProc, IntPtr.Zero, 0);
                _lowLevelMouseHookActive = _mouseHookHandle != IntPtr.Zero;
                if (_mouseHookHandle == IntPtr.Zero)
                {
                    _mEvents.MouseDown += GlobalHookMouseDown!;
                    _mEvents.MouseUp += GlobalHookMouseUp!;
                }
            }
        }

        private static void UpdatePhysicalLeftButtonState(bool isDown)
        {
            _physicalLeftButtonDown = isDown;
            Volatile.Write(ref _physicalLeftDownSinceTicks, isDown ? Stopwatch.GetTimestamp() : 0L);
            Interlocked.Increment(ref _physicalLeftEventSequence);
            MouseManager.OnPhysicalLeftButtonChanged(isDown);
        }

        private static void UpdatePhysicalRightButtonState(bool isDown)
        {
            _physicalRightButtonDown = isDown;
            Volatile.Write(ref _physicalRightDownSinceTicks, isDown ? Stopwatch.GetTimestamp() : 0L);
            Interlocked.Increment(ref _physicalRightEventSequence);
        }

        /// <summary>
        /// Self-heals physical mouse button tracking if a WM_LBUTTONUP / WM_RBUTTONUP was missed
        /// (e.g. user released the mouse button over an elevated Admin/UAC window).
        /// Because synthetic LeftUp/RightUp is never sent while physical hold is active, the OS button state
        /// stays down for the entire real hold; if the OS reports it UP for >= 40ms, it was truly released.
        /// </summary>
        internal static bool ReconcilePhysicalLeftButton(bool osLeftCurrentlyDown, double minAgeMs = SelfHealMinAgeMs)
        {
            if (!_physicalLeftButtonDown)
                return false;

            if (osLeftCurrentlyDown)
                return true;

            long since = Volatile.Read(ref _physicalLeftDownSinceTicks);
            double heldMs = since > 0
                ? (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            if (heldMs >= minAgeMs)
            {
                UpdatePhysicalLeftButtonState(isDown: false);
                return false;
            }

            return true;
        }

        internal static bool ReconcilePhysicalRightButton(bool osRightCurrentlyDown, double minAgeMs = SelfHealMinAgeMs)
        {
            if (!_physicalRightButtonDown)
                return false;

            if (osRightCurrentlyDown)
                return true;

            long since = Volatile.Read(ref _physicalRightDownSinceTicks);
            double heldMs = since > 0
                ? (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            if (heldMs >= minAgeMs)
            {
                UpdatePhysicalRightButtonState(isDown: false);
                return false;
            }

            return true;
        }

        internal static void SimulatePhysicalLeftButtonForTest(bool isDown)
        {
            UpdatePhysicalLeftButtonState(isDown);
        }

        internal static void ResetPhysicalMouseStateForTest()
        {
            _lowLevelMouseHookActive = false;
            _physicalLeftButtonDown = false;
            _physicalRightButtonDown = false;
            Volatile.Write(ref _physicalLeftDownSinceTicks, 0L);
            Volatile.Write(ref _physicalRightDownSinceTicks, 0L);
            Interlocked.Exchange(ref _physicalLeftEventSequence, 0);
            Interlocked.Exchange(ref _physicalRightEventSequence, 0);
            lock (InjectedMouseGate)
            {
                PendingInjectedLeftDowns.Clear();
                PendingInjectedLeftUps.Clear();
            }
        }

        internal static bool ProcessMouseHookMessageForTest(int msg, uint flags)
        {
            return HandleLowLevelMouseMessage(msg, flags, mouseData: 0, manager: null);
        }

        private static bool HandleLowLevelMouseMessage(int msg, uint flags, uint mouseData, InputBindingManager? manager)
        {
            bool isInjected = (flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) != 0;
            if (isInjected)
            {
                // Drain any pending injected click token so SendInput events never linger for 300ms
                // and accidentally swallow a subsequent physical user click/release.
                if (msg == WM_LBUTTONDOWN)
                    ConsumeInjectedLeftClick(isDown: true);
                else if (msg == WM_LBUTTONUP)
                    ConsumeInjectedLeftClick(isDown: false);
                return false;
            }

            switch (msg)
            {
                case WM_LBUTTONDOWN:
                    if (!ConsumeInjectedLeftClick(isDown: true))
                    {
                        UpdatePhysicalLeftButtonState(isDown: true);
                        manager?.HandleMouseButtonDown("Left");
                        return true;
                    }
                    return false;
                case WM_LBUTTONUP:
                    if (!ConsumeInjectedLeftClick(isDown: false))
                    {
                        UpdatePhysicalLeftButtonState(isDown: false);
                        manager?.HandleMouseButtonUp("Left");
                        return true;
                    }
                    return false;
                case WM_RBUTTONDOWN:
                    UpdatePhysicalRightButtonState(isDown: true);
                    manager?.HandleMouseButtonDown("Right");
                    return true;
                case WM_RBUTTONUP:
                    UpdatePhysicalRightButtonState(isDown: false);
                    manager?.HandleMouseButtonUp("Right");
                    return true;
                case WM_MBUTTONDOWN:
                    manager?.HandleMouseButtonDown("Middle");
                    return true;
                case WM_MBUTTONUP:
                    manager?.HandleMouseButtonUp("Middle");
                    return true;
                case WM_XBUTTONDOWN:
                {
                    int xButton = (int)((mouseData >> 16) & 0xFFFF);
                    if (xButton == 1) manager?.HandleMouseButtonDown("XButton1");
                    else if (xButton == 2) manager?.HandleMouseButtonDown("XButton2");
                    return true;
                }
                case WM_XBUTTONUP:
                {
                    int xButton = (int)((mouseData >> 16) & 0xFFFF);
                    if (xButton == 1) manager?.HandleMouseButtonUp("XButton1");
                    else if (xButton == 2) manager?.HandleMouseButtonUp("XButton2");
                    return true;
                }
                default:
                    return false;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                int msg = wParam.ToInt32();
                if (msg != WM_MOUSEMOVE)
                {
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    HandleLowLevelMouseMessage(msg, hookStruct.flags, hookStruct.mouseData, this);
                }
            }

            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        private void HandleMouseButtonDown(string button)
        {
            if (settingBindingId != null)
            {
                string targetBinding = settingBindingId;
                settingBindingId = null;
                bindings[targetBinding] = button;
                OnBindingSet?.Invoke(targetBinding, button);
            }
            else
            {
                foreach (var binding in bindings)
                {
                    if (binding.Value == button)
                    {
                        isHolding[binding.Key] = true;
                        OnBindingPressed?.Invoke(binding.Key);
                    }
                }
            }
        }

        private void HandleMouseButtonUp(string button)
        {
            foreach (var binding in bindings)
            {
                if (binding.Value == button)
                {
                    isHolding[binding.Key] = false;
                    OnBindingReleased?.Invoke(binding.Key);
                }
            }
        }

        private void GlobalHookKeyDown(object sender, KeyEventArgs e)
        {
            string keyCode = e.KeyCode.ToString();

            if (settingBindingId != null)
            {
                string targetBinding = settingBindingId;
                settingBindingId = null;
                bindings[targetBinding] = keyCode;
                OnBindingSet?.Invoke(targetBinding, keyCode);
            }
            else
            {
                foreach (var binding in bindings)
                {
                    if (binding.Value == keyCode)
                    {
                        isHolding[binding.Key] = true;
                        OnBindingPressed?.Invoke(binding.Key);
                    }
                }
            }
        }

        private void GlobalHookMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (ConsumeInjectedLeftClick(isDown: true))
                    return;
                UpdatePhysicalLeftButtonState(isDown: true);
            }
            else if (e.Button == MouseButtons.Right)
            {
                UpdatePhysicalRightButtonState(isDown: true);
            }

            HandleMouseButtonDown(e.Button.ToString());
        }

        private void GlobalHookKeyUp(object sender, KeyEventArgs e)
        {
            string keyCode = e.KeyCode.ToString();

            foreach (var binding in bindings)
            {
                if (binding.Value == keyCode)
                {
                    isHolding[binding.Key] = false;
                    OnBindingReleased?.Invoke(binding.Key);
                }
            }
        }

        private void GlobalHookMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                if (ConsumeInjectedLeftClick(isDown: false))
                    return;
                UpdatePhysicalLeftButtonState(isDown: false);
            }
            else if (e.Button == MouseButtons.Right)
            {
                UpdatePhysicalRightButtonState(isDown: false);
            }

            HandleMouseButtonUp(e.Button.ToString());
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            if (_mouseHookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }
            _lowLevelMouseHookActive = false;
            _physicalLeftButtonDown = false;
            _physicalRightButtonDown = false;
            _mouseHookProc = null;

            if (_mEvents != null)
            {
                _mEvents.KeyDown -= GlobalHookKeyDown!;
                _mEvents.KeyUp -= GlobalHookKeyUp!;
                _mEvents.MouseDown -= GlobalHookMouseDown!;
                _mEvents.MouseUp -= GlobalHookMouseUp!;
                _mEvents.Dispose();
                _mEvents = null;
            }
        }
    }
}
