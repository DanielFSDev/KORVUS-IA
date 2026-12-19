using Gma.System.MouseKeyHook;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace InputLogic
{
    internal class InputBindingManager : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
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
                if (_mouseHookHandle == IntPtr.Zero)
                {
                    _mEvents.MouseDown += GlobalHookMouseDown!;
                    _mEvents.MouseUp += GlobalHookMouseUp!;
                }
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && lParam != IntPtr.Zero)
            {
                var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

                // Ignore all synthetic/injected mouse events (e.g. SendInput) so auto-trigger cannot toggle bindings.
                if ((hookStruct.flags & (LLMHF_INJECTED | LLMHF_LOWER_IL_INJECTED)) == 0)
                {
                    int msg = wParam.ToInt32();
                    switch (msg)
                    {
                        case WM_LBUTTONDOWN:
                            if (!ConsumeInjectedLeftClick(isDown: true))
                                HandleMouseButtonDown("Left");
                            break;
                        case WM_LBUTTONUP:
                            if (!ConsumeInjectedLeftClick(isDown: false))
                                HandleMouseButtonUp("Left");
                            break;
                        case WM_RBUTTONDOWN:
                            HandleMouseButtonDown("Right");
                            break;
                        case WM_RBUTTONUP:
                            HandleMouseButtonUp("Right");
                            break;
                        case WM_MBUTTONDOWN:
                            HandleMouseButtonDown("Middle");
                            break;
                        case WM_MBUTTONUP:
                            HandleMouseButtonUp("Middle");
                            break;
                        case WM_XBUTTONDOWN:
                        {
                            int xButton = (int)((hookStruct.mouseData >> 16) & 0xFFFF);
                            if (xButton == 1) HandleMouseButtonDown("XButton1");
                            else if (xButton == 2) HandleMouseButtonDown("XButton2");
                            break;
                        }
                        case WM_XBUTTONUP:
                        {
                            int xButton = (int)((hookStruct.mouseData >> 16) & 0xFFFF);
                            if (xButton == 1) HandleMouseButtonUp("XButton1");
                            else if (xButton == 2) HandleMouseButtonUp("XButton2");
                            break;
                        }
                    }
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
            if (e.Button == MouseButtons.Left && ConsumeInjectedLeftClick(isDown: true))
                return;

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
            if (e.Button == MouseButtons.Left && ConsumeInjectedLeftClick(isDown: false))
                return;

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
