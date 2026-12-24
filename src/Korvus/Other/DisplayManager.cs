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
        public static double CurrentDpiScaleX => CurrentDisplay?.DpiScaleX > 0.1 ? CurrentDisplay.DpiScaleX : 1.0;
        public static double CurrentDpiScaleY => CurrentDisplay?.DpiScaleY > 0.1 ? CurrentDisplay.DpiScaleY : 1.0;
        public static bool IsCurrentDisplayUltrawide => CurrentDisplay?.IsUltrawide == true;
        public static bool IsCurrentDisplayStretched => CurrentDisplay?.IsStretched == true;
        public static double CurrentHorizontalStretchFactor => CurrentDisplay?.HorizontalStretchFactor ?? 1.0;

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

                SystemEvents.EnsureHooked();
                SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

                _initialized = true;
            }
        }

        private static void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            // Refresh shortly after WM_DISPLAYCHANGE and once more after driver settles DPI/bounds.
            Task.Delay(150).ContinueWith(_ => ForceRefresh());
            Task.Delay(850).ContinueWith(_ => ForceRefresh());
        }

        public static void ForceRefresh()
        {
            DisplayChangedEventArgs? changeArgs = null;
            lock (_lockObject)
            {
                var previousDisplay = _currentDisplay;
                var oldDisplayCount = _displays.Count;
                var oldCurrentIndex = _currentDisplayIndex;

                RefreshDisplaysCore();
                LoadSavedDisplayCore();

                if (_displays.Count != oldDisplayCount ||
                    _currentDisplayIndex != oldCurrentIndex ||
                    DisplayScaleMath.HasDisplayGeometryChanged(previousDisplay, _currentDisplay))
                {
                    changeArgs = BuildChangedEventArgs();
                }
            }

            if (changeArgs != null)
            {
                InvokeDisplayChanged(changeArgs);
            }

            ForceUpdateWindows();
        }

        public static void RefreshDisplays()
        {
            DisplayChangedEventArgs? changeArgs = null;
            lock (_lockObject)
            {
                var previousDisplay = _currentDisplay;
                var oldDisplayCount = _displays.Count;
                var oldCurrentIndex = _currentDisplayIndex;

                RefreshDisplaysCore();

                if (_displays.Count != oldDisplayCount ||
                    _currentDisplayIndex != oldCurrentIndex ||
                    DisplayScaleMath.HasDisplayGeometryChanged(previousDisplay, _currentDisplay))
                {
                    changeArgs = BuildChangedEventArgs();
                }
            }

            if (changeArgs != null)
            {
                InvokeDisplayChanged(changeArgs);
            }
        }

        private static void RefreshDisplaysCore()
        {
            _displays = MonitorHelper.GetMonitors();

            if (_currentDisplayIndex >= _displays.Count || _currentDisplayIndex < 0)
            {
                _currentDisplayIndex = _displays.FindIndex(d => d.IsPrimary);
                if (_currentDisplayIndex == -1 && _displays.Count > 0)
                    _currentDisplayIndex = 0;
            }

            _currentDisplay = _currentDisplayIndex >= 0 && _currentDisplayIndex < _displays.Count
                ? _displays[_currentDisplayIndex]
                : null;
        }

        public static bool SetDisplay(int displayIndex)
        {
            DisplayChangedEventArgs? changeArgs = null;
            lock (_lockObject)
            {
                if (displayIndex < 0 || displayIndex >= _displays.Count)
                {
                    return false;
                }

                _currentDisplayIndex = displayIndex;
                _currentDisplay = _displays[displayIndex];

                Dictionary.sliderSettings["SelectedDisplay"] = displayIndex;
                changeArgs = BuildChangedEventArgs();
            }

            if (changeArgs != null)
            {
                InvokeDisplayChanged(changeArgs);
            }

            return true;
        }

        private static DisplayChangedEventArgs? BuildChangedEventArgs()
        {
            if (_currentDisplay == null)
                return null;

            return new DisplayChangedEventArgs
            {
                DisplayIndex = _currentDisplayIndex,
                DisplayInfo = _currentDisplay,
                Bounds = _currentDisplay.Bounds,
                WorkingArea = _currentDisplay.WorkingArea
            };
        }

        private static void InvokeDisplayChanged(DisplayChangedEventArgs args)
        {
            DisplayChanged?.Invoke(null, args);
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
                    RefreshDisplaysCore();
                }

                LoadSavedDisplayCore();
            }
        }

        private static void LoadSavedDisplayCore()
        {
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

        public static void ForceUpdateWindows()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
                return;

            static void RepositionAll()
            {
                try { Dictionary.FOVWindow?.ForceReposition(); } catch { }
                try { Dictionary.DetectedPlayerOverlay?.ForceReposition(); } catch { }
            }

            try
            {
                if (dispatcher.CheckAccess())
                {
                    RepositionAll();
                }
                else
                {
                    dispatcher.BeginInvoke(RepositionAll);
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
                SystemEvents.Dispose();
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
        public double DpiScaleX { get; set; } = 1.0;
        public double DpiScaleY { get; set; } = 1.0;
        public double AspectRatio => Bounds.Height > 0 ? Bounds.Width / Bounds.Height : 16.0 / 9.0;
        public bool IsUltrawide => DisplayScaleMath.IsUltrawideAspect(Bounds.Width, Bounds.Height);
        public bool IsStretched => DisplayScaleMath.IsStretchedAspect(Bounds.Width, Bounds.Height);
        public double HorizontalStretchFactor => DisplayScaleMath.ComputeHorizontalStretchFactor(Bounds.Width, Bounds.Height);
    }

    internal static class DisplayScaleMath
    {
        public const double ReferenceWidescreenAspect = 16.0 / 9.0;

        public static bool IsUltrawideAspect(double widthPx, double heightPx) =>
            widthPx > 0 && heightPx > 0 && (widthPx / heightPx) >= 2.05;

        public static bool IsStretchedAspect(double widthPx, double heightPx) =>
            widthPx > 0 && heightPx > 0 && (widthPx / heightPx) <= 1.55;

        public static double ComputeHorizontalStretchFactor(double widthPx, double heightPx)
        {
            if (!IsStretchedAspect(widthPx, heightPx))
                return 1.0;

            double aspect = widthPx / heightPx;
            return Math.Clamp(ReferenceWidescreenAspect / aspect, 1.0, 2.0);
        }

        public static bool HasDisplayGeometryChanged(DisplayInfo? previous, DisplayInfo? current)
        {
            if (previous == null && current == null)
                return false;
            if (previous == null || current == null)
                return true;

            return !string.Equals(previous.DeviceName, current.DeviceName, StringComparison.OrdinalIgnoreCase)
                || !previous.Bounds.Equals(current.Bounds)
                || !previous.WorkingArea.Equals(current.WorkingArea)
                || Math.Abs(previous.DpiScaleX - current.DpiScaleX) > 0.001
                || Math.Abs(previous.DpiScaleY - current.DpiScaleY) > 0.001;
        }

        public static (double LeftDip, double TopDip, double WidthDip, double HeightDip) PhysicalBoundsToDip(
            double leftPx,
            double topPx,
            double widthPx,
            double heightPx,
            double dpiScaleX,
            double dpiScaleY)
        {
            double sx = dpiScaleX > 0.1 ? dpiScaleX : 1.0;
            double sy = dpiScaleY > 0.1 ? dpiScaleY : 1.0;
            return (leftPx / sx, topPx / sy, widthPx / sx, heightPx / sy);
        }
    }

    internal static class MonitorHelper
    {
        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, EnumMonitorsDelegate lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        private const int MDT_EFFECTIVE_DPI = 0;
        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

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
                        double dpiScaleX = 1.0;
                        double dpiScaleY = 1.0;
                        try
                        {
                            if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dx, out uint dy) == 0 && dx >= 48 && dy >= 48)
                            {
                                dpiScaleX = dx / 96.0;
                                dpiScaleY = dy / 96.0;
                            }
                        }
                        catch
                        {
                        }

                        Rect bounds = mi.Monitor.ToRect();
                        Rect workArea = mi.WorkArea.ToRect();
                        try
                        {
                            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                            if (!string.IsNullOrWhiteSpace(mi.DeviceName) &&
                                EnumDisplaySettings(mi.DeviceName, ENUM_CURRENT_SETTINGS, ref dm) &&
                                dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                            {
                                double physW = dm.dmPelsWidth;
                                double physH = dm.dmPelsHeight;
                                if (Math.Abs(bounds.Width - physW) > 1.0 || Math.Abs(bounds.Height - physH) > 1.0)
                                {
                                    double ratioX = bounds.Width > 0 ? physW / bounds.Width : 1.0;
                                    double ratioY = bounds.Height > 0 ? physH / bounds.Height : 1.0;
                                    double workLeft = dm.dmPositionX + ((workArea.Left - bounds.Left) * ratioX);
                                    double workTop = dm.dmPositionY + ((workArea.Top - bounds.Top) * ratioY);
                                    double workW = Math.Clamp(workArea.Width * ratioX, 1.0, physW);
                                    double workH = Math.Clamp(workArea.Height * ratioY, 1.0, physH);
                                    bounds = new Rect(dm.dmPositionX, dm.dmPositionY, physW, physH);
                                    workArea = new Rect(workLeft, workTop, workW, workH);
                                }
                            }
                        }
                        catch
                        {
                        }

                        monitors.Add(new DisplayInfo
                        {
                            Index = index++,
                            IsPrimary = (mi.Flags & MONITORINFOF_PRIMARY) != 0,
                            DeviceName = mi.DeviceName,
                            Bounds = bounds,
                            WorkingArea = workArea,
                            DpiScaleX = dpiScaleX,
                            DpiScaleY = dpiScaleY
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

        private static readonly object _hookLock = new();
        private static bool _hooked;

        static SystemEvents()
        {
            EnsureHooked();
        }

        public static void EnsureHooked()
        {
            lock (_hookLock)
            {
                if (!_hooked)
                {
                    Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnWin32DisplaySettingsChanged;
                    _hooked = true;
                }
            }
        }

        private static void OnWin32DisplaySettingsChanged(object? sender, EventArgs e)
        {
            DisplaySettingsChanged?.Invoke(null, EventArgs.Empty);
        }

        public static void Dispose()
        {
            lock (_hookLock)
            {
                if (_hooked)
                {
                    Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnWin32DisplaySettingsChanged;
                    _hooked = false;
                }
            }
        }
    }
}