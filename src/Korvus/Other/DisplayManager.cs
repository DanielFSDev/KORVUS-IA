using System.Runtime.InteropServices;
using System.Windows;

namespace Korvus.Class
{

    public static class DisplayManager
    {
        private static DisplayInfo? _currentDisplay;
        private static int _currentDisplayIndex = 0;
        private static List<DisplayInfo> _displays = new List<DisplayInfo>();
        private static readonly object _lockObject = new object();
        private static bool _initialized = false;

        public static event EventHandler<DisplayChangedEventArgs>? DisplayChanged;

        public static int CurrentDisplayIndex
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentDisplayIndex;
                }
            }
        }

        public static DisplayInfo? CurrentDisplay
        {
            get
            {
                lock (_lockObject)
                {
                    return _currentDisplay;
                }
            }
        }

        public static int ScreenWidth => (int)(CurrentDisplay?.Bounds.Width ?? SystemParameters.PrimaryScreenWidth);
        public static int ScreenHeight => (int)(CurrentDisplay?.Bounds.Height ?? SystemParameters.PrimaryScreenHeight);
        public static int ScreenLeft => (int)(CurrentDisplay?.Bounds.Left ?? 0);
        public static int ScreenTop => (int)(CurrentDisplay?.Bounds.Top ?? 0);

        public static Rect WorkingArea => CurrentDisplay?.WorkingArea ?? SystemParameters.WorkArea;

        static DisplayManager()
        {

        }

        public static void Initialize()
        {
            lock (_lockObject)
            {
                if (_initialized) return;

                RefreshDisplays();
                LoadSavedDisplay();

                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

                _initialized = true;
            }
        }

        private static void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {

            Task.Delay(1000).ContinueWith(t =>
            {
                ForceRefresh();
            });
        }

        public static void ForceRefresh()
        {
            lock (_lockObject)
            {
                RefreshDisplays();
                LoadSavedDisplay();
                ForceUpdateWindows();
            }
        }

        public static void RefreshDisplays()
        {
            lock (_lockObject)
            {
                var oldDisplayCount = _displays.Count;
                var oldCurrentIndex = _currentDisplayIndex;

                _displays = MonitorHelper.GetMonitors();

                if (_currentDisplayIndex >= _displays.Count)
                {
                    _currentDisplayIndex = _displays.FindIndex(d => d.IsPrimary);
                    if (_currentDisplayIndex == -1 && _displays.Count > 0)
                        _currentDisplayIndex = 0;
                }

                _currentDisplay = _currentDisplayIndex >= 0 && _currentDisplayIndex < _displays.Count
                    ? _displays[_currentDisplayIndex]
                    : null;

                if (_displays.Count != oldDisplayCount || _currentDisplayIndex != oldCurrentIndex)
                {
                    NotifyDisplayChanged();
                }
            }
        }

        public static bool SetDisplay(int displayIndex)
        {
            lock (_lockObject)
            {
                if (displayIndex < 0 || displayIndex >= _displays.Count)
                {
                    return false;
                }

                var oldIndex = _currentDisplayIndex;
                _currentDisplayIndex = displayIndex;
                _currentDisplay = _displays[displayIndex];

                Dictionary.sliderSettings["SelectedDisplay"] = displayIndex;

                NotifyDisplayChanged();

                return true;
            }
        }

        private static void NotifyDisplayChanged()
        {
            if (_currentDisplay != null)
            {
                DisplayChanged?.Invoke(null, new DisplayChangedEventArgs
                {
                    DisplayIndex = _currentDisplayIndex,
                    DisplayInfo = _currentDisplay,
                    Bounds = _currentDisplay.Bounds,
                    WorkingArea = _currentDisplay.WorkingArea
                });
            }
        }

        public static DisplayInfo? GetDisplay(int index)
        {
            lock (_lockObject)
            {
                return index >= 0 && index < _displays.Count ? _displays[index] : null;
            }
        }

        public static List<DisplayInfo> GetAllDisplays()
        {
            lock (_lockObject)
            {
                return new List<DisplayInfo>(_displays);
            }
        }

        public static int DisplayCount
        {
            get
            {
                lock (_lockObject)
                {
                    return _displays.Count;
                }
            }
        }

        public static bool IsPointInCurrentDisplay(Point screenPoint)
        {
            var current = CurrentDisplay;
            return current != null && current.Bounds.Contains(screenPoint);
        }

        public static void LoadSavedDisplay()
        {
            lock (_lockObject)
            {

                if (_displays.Count == 0)
                {
                    RefreshDisplays();
                }

                if (Dictionary.sliderSettings.TryGetValue("SelectedDisplay", out var saved))
                {
                    var savedIndex = (int)saved;
                    if (savedIndex >= 0 && savedIndex < _displays.Count)
                    {
                        _currentDisplayIndex = savedIndex;
                        _currentDisplay = _displays[savedIndex];
                        return;
                    }
                }

                var primaryIndex = _displays.FindIndex(d => d.IsPrimary);
                if (primaryIndex >= 0)
                {
                    _currentDisplayIndex = primaryIndex;
                    _currentDisplay = _displays[primaryIndex];
                }
                else if (_displays.Count > 0)
                {
                    _currentDisplayIndex = 0;
                    _currentDisplay = _displays[0];
                }
            }
        }

        public static void ForceUpdateWindows()
        {
            try
            {
                if (Dictionary.FOVWindow != null)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Dictionary.FOVWindow.ForceReposition();
                    });
                }
            }
            catch
            {
            }

            try
            {
                if (Dictionary.DetectedPlayerOverlay != null)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Dictionary.DetectedPlayerOverlay.ForceReposition();
                    });
                }
            }
            catch
            {
            }
        }

        public static void Dispose()
        {
            lock (_lockObject)
            {
                if (!_initialized) return;

                SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
                _initialized = false;
            }
        }
    }

    public class DisplayChangedEventArgs : EventArgs
    {
        public int DisplayIndex { get; set; }
        public DisplayInfo DisplayInfo { get; set; } = null!;
        public Rect Bounds { get; set; }
        public Rect WorkingArea { get; set; }
    }

    public class DisplayInfo
    {
        public int Index { get; set; }
        public bool IsPrimary { get; set; }
        public string DeviceName { get; set; } = "";
        public Rect Bounds { get; set; }
        public Rect WorkingArea { get; set; }
    }

    internal static class MonitorHelper
    {
        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, EnumMonitorsDelegate lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        private delegate bool EnumMonitorsDelegate(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public Rect ToRect()
            {
                return new Rect(Left, Top, Right - Left, Bottom - Top);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfoEx
        {
            public int Size;
            public RECT Monitor;
            public RECT WorkArea;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
        }

        private const uint MONITORINFOF_PRIMARY = 1;

        public static List<DisplayInfo> GetMonitors()
        {
            var monitors = new List<DisplayInfo>();
            int index = 0;

            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                delegate (IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData)
                {
                    var mi = new MonitorInfoEx();
                    mi.Size = Marshal.SizeOf(mi);

                    if (GetMonitorInfo(hMonitor, ref mi))
                    {
                        monitors.Add(new DisplayInfo
                        {
                            Index = index++,
                            IsPrimary = (mi.Flags & MONITORINFOF_PRIMARY) != 0,
                            DeviceName = mi.DeviceName,
                            Bounds = mi.Monitor.ToRect(),
                            WorkingArea = mi.WorkArea.ToRect()
                        });
                    }
                    return true;
                },
                IntPtr.Zero);

            return monitors;
        }
    }

    internal static class SystemEvents
    {
        public static event EventHandler? DisplaySettingsChanged;

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        private const uint EVENT_SYSTEM_DISPLAYCHANGE = 0x001E;
        private const uint WINEVENT_OUTOFCONTEXT = 0;

        private static IntPtr _hook;
        private static WinEventDelegate _procDelegate = new WinEventDelegate(WinEventProc);

        static SystemEvents()
        {
            _hook = SetWinEventHook(EVENT_SYSTEM_DISPLAYCHANGE, EVENT_SYSTEM_DISPLAYCHANGE, IntPtr.Zero, _procDelegate, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        private static void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (eventType == EVENT_SYSTEM_DISPLAYCHANGE)
            {
                DisplaySettingsChanged?.Invoke(null, EventArgs.Empty);
            }
        }

        public static void Dispose()
        {
            if (_hook != IntPtr.Zero)
            {
                UnhookWinEvent(_hook);
                _hook = IntPtr.Zero;
            }
        }
    }
}