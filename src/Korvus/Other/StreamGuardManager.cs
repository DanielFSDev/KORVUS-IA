using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Media;
namespace Korvus.Other
{

    public static class StreamGuardManager
    {
        #region Constants

        const uint WDA_NONE = 0;
        const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        const int GWL_EXSTYLE = -20;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_APPWINDOW = 0x00040000;
        const uint GA_ROOT = 2;
        #endregion

        #region Private Fields
        private static bool _isEnabled = false;
        private static HashSet<nint> _protectedWindows = new();
        private static bool _eventsAttached = false;
        private static System.Windows.Threading.DispatcherTimer? _popupMonitorTimer;
        private static bool _trayIconCreated = false;
        private static System.Drawing.Icon? _trayIconResource;
        private static nint _mainApplicationHandle = nint.Zero;
        #endregion

        #region P/Invoke Declarations
        private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(nint hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern nint GetParent(nint hWnd);

        [DllImport("user32.dll")]
        private static extern nint GetAncestor(nint hWnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumProc, nint lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern int GetClassName(nint hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(nint hWnd);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(nint hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

        private const uint NIM_ADD = 0x00000000;
        private const uint NIM_MODIFY = 0x00000001;
        private const uint NIM_DELETE = 0x00000002;
        private const uint NIF_MESSAGE = 0x00000001;
        private const uint NIF_ICON = 0x00000002;
        private const uint NIF_TIP = 0x00000004;
        private const uint NIF_INFO = 0x00000010;
        private const uint WM_USER = 0x0400;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_RBUTTONDOWN = 0x0204;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]

        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public nint hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public nint hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public nint hBalloonIcon;
        }
        #endregion

        #region Window Protection

        private static void ApplyToWindow(Window window, bool enable)
        {
            if (window == null) return;

            var hWnd = new WindowInteropHelper(window).Handle;
            if (hWnd == nint.Zero)
            {
                if (enable && _isEnabled)
                {
                    window.SourceInitialized += (s, e) => ApplyToWindow(window, true);
                }
                return;
            }

            if (enable)
            {
                if (_protectedWindows.Contains(hWnd)) return;
                _protectedWindows.Add(hWnd);
            }
            else
            {
                _protectedWindows.Remove(hWnd);
            }

            bool keepOverlayExcluded = Korvus.Class.ClickThroughOverlay.IsAlwaysExcludedOverlay(hWnd);

            SetWindowDisplayAffinity(hWnd, (enable || keepOverlayExcluded) ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE);
            if (!keepOverlayExcluded)
            {
                window.ShowInTaskbar = !enable;

                var extendedStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                if (enable)
                    SetWindowLong(hWnd, GWL_EXSTYLE, (extendedStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
                else
                    SetWindowLong(hWnd, GWL_EXSTYLE, (extendedStyle | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW);
            }

            if (enable)
            {
                AddTrayIcon(window, hWnd);
            }
            else
            {
                RemoveTrayIcon(hWnd);
            }
        }

        private static Window? FindParentWindow(UserControl userControl)
        {
            Window? parentWindow = Window.GetWindow(userControl);
            if (parentWindow != null)
            {
                return parentWindow;
            }

            DependencyObject? parent = userControl;
            while (parent != null && !(parent is Window))
            {
                parent = VisualTreeHelper.GetParent(parent) ?? LogicalTreeHelper.GetParent(parent);
            }

            if (parent is Window window)
            {
                return window;
            }

            DependencyObject? current = userControl;
            while (current != null)
            {
                if (current is System.Windows.Controls.Primitives.Popup popup && popup.Child != null)
                {
                    var popupRoot = popup.PlacementTarget;
                    if (popupRoot != null)
                    {
                        return Window.GetWindow(popupRoot);
                    }
                }
                current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        private static void ApplyToUserControl(UserControl userControl, bool enable)
        {
            if (userControl == null) return;

            Window? parentWindow = FindParentWindow(userControl);

            if (parentWindow != null)
            {
                ApplyToWindow(parentWindow, enable);
            }
            else if (enable)
            {
                userControl.Loaded += (s, e) => {
                    Window? delayedWindow = FindParentWindow(userControl);
                    if (delayedWindow != null)
                    {
                        ApplyToWindow(delayedWindow, enable);
                    }
                };
            }
        }
        #endregion

        #region Popup Window Protection

        private static void ProtectAllProcessWindows()
        {
            uint currentProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

            EnumWindows((hWnd, lParam) =>
            {
                try
                {
                    if (IsWindowVisible(hWnd))
                    {
                        GetWindowThreadProcessId(hWnd, out uint windowProcessId);

                        if (windowProcessId == currentProcessId)
                        {
                            var className = new System.Text.StringBuilder(256);
                            GetClassName(hWnd, className, className.Capacity);
                            string classNameStr = className.ToString();

                            if (classNameStr.Contains("ComboBox") ||
                                classNameStr.Contains("Popup") ||
                                classNameStr.Equals("HwndWrapper[DefaultDomain") ||
                                classNameStr.Contains("HwndWrapper") ||
                                classNameStr.Contains("DropDown") ||
                                classNameStr.Contains("MenuDropAlignment"))
                            {
                                if (_isEnabled && !_protectedWindows.Contains(hWnd))
                                {
                                    SetWindowDisplayAffinity(hWnd, WDA_EXCLUDEFROMCAPTURE);
                                    _protectedWindows.Add(hWnd);

                                    var extendedStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                                    SetWindowLong(hWnd, GWL_EXSTYLE, (extendedStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
                                }
                                else if (!_isEnabled && _protectedWindows.Contains(hWnd))
                                {
                                    SetWindowDisplayAffinity(hWnd, WDA_NONE);
                                    _protectedWindows.Remove(hWnd);

                                    var extendedStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                                    SetWindowLong(hWnd, GWL_EXSTYLE, (extendedStyle | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW);
                                }
                            }
                        }
                    }
                }
                catch
                {

                }
                return true;
            }, nint.Zero);
        }
        #endregion

        #region Event Monitoring

        private static void AttachEvents()
        {
            if (_eventsAttached) return;

            Application.Current.Activated -= OnAppActivated;
            Application.Current.Activated += OnAppActivated;

            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowLoaded));
            EventManager.RegisterClassHandler(typeof(UserControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnUserControlLoaded));

            StartPopupMonitoring();
            _eventsAttached = true;
        }

        private static void DetachEvents()
        {
            if (!_eventsAttached) return;

            Application.Current.Activated -= OnAppActivated;
            StopPopupMonitoring();
            _eventsAttached = false;
        }

        private static void StartPopupMonitoring()
        {
            if (_popupMonitorTimer != null) return;

            _popupMonitorTimer = new System.Windows.Threading.DispatcherTimer();
            _popupMonitorTimer.Interval = TimeSpan.FromMilliseconds(100);
            _popupMonitorTimer.Tick += (s, e) => ProtectAllProcessWindows();
            _popupMonitorTimer.Start();
        }

        private static void StopPopupMonitoring()
        {
            if (_popupMonitorTimer != null)
            {
                _popupMonitorTimer.Stop();
                _popupMonitorTimer = null;
            }
        }
        private static void OnAppActivated(object? sender, EventArgs e)
        {
            if (!_isEnabled) return;
            CheckAndProtectNewWindows();
        }
        private static void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (!_isEnabled) return;
            if (sender is Window window)
            {
                ApplyToWindow(window, true);
            }
        }
        private static void OnUserControlLoaded(object sender, RoutedEventArgs e)
        {
            if (!_isEnabled) return;
            if (sender is UserControl userControl)
            {
                ApplyToUserControl(userControl, true);
            }
        }
        #endregion

        #region Helper Methods

        private static void CheckAllUserControls()
        {
            foreach (Window window in Application.Current.Windows)
            {
                CheckUserControlsInWindow(window);
            }
        }

        private static void CheckUserControlsInWindow(DependencyObject parent)
        {
            if (parent == null) return;

            if (parent is UserControl userControl)
            {
                ApplyToUserControl(userControl, true);
            }

            int childCount = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < childCount; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                CheckUserControlsInWindow(child);
            }
        }

        private static void CheckAndProtectNewWindows()
        {
            foreach (Window window in Application.Current.Windows)
            {
                var hWnd = new WindowInteropHelper(window).Handle;
                if (hWnd != nint.Zero && !_protectedWindows.Contains(hWnd))
                {
                    ApplyToWindow(window, true);
                }
            }

            CheckAllUserControls();
            ProtectAllProcessWindows();
        }
        #endregion

        #region Public API

        public static void ApplyStreamGuardToAllWindows(bool enable)
        {
            _isEnabled = enable;

            foreach (Window window in Application.Current.Windows)
                ApplyToWindow(window, enable);

            if (enable)
            {
                CheckAllUserControls();
                ProtectAllProcessWindows();
                AttachEvents();
            }
            else
            {

                ProtectAllProcessWindows();
                DetachEvents();
                foreach (var hWnd in _protectedWindows.ToArray())
                {
                    RemoveTrayIcon(hWnd);
                }
                _protectedWindows.Clear();
            }
        }

        #endregion

        #region System Tray Management

        private static nint ResolveTrayIconHandle()
        {
            if (_trayIconResource != null)
                return _trayIconResource.Handle;

            try
            {
                var uri = new Uri("pack://application:,,,/Graphics/Korvus.ico", UriKind.Absolute);
                var resourceInfo = Application.GetResourceStream(uri);
                if (resourceInfo?.Stream != null)
                {
                    using (resourceInfo.Stream)
                    {
                        _trayIconResource = new System.Drawing.Icon(resourceInfo.Stream);
                        return _trayIconResource.Handle;
                    }
                }
            }
            catch
            {
            }

            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) && System.IO.File.Exists(exePath))
                {
                    _trayIconResource = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                    if (_trayIconResource != null)
                        return _trayIconResource.Handle;
                }
            }
            catch
            {
            }

            return LoadIcon(IntPtr.Zero, (IntPtr)32512);
        }

        private static void AddTrayIcon(Window window, nint hWnd)
        {
            try
            {
                if (_trayIconCreated && _mainApplicationHandle != nint.Zero)
                {

                    if (hWnd != _mainApplicationHandle)
                        return;
                }
                else
                {
                    _mainApplicationHandle = hWnd;
                }
                NOTIFYICONDATA iconData = new NOTIFYICONDATA();
                iconData.cbSize = (uint)Marshal.SizeOf(iconData);
                iconData.hWnd = _mainApplicationHandle;
                iconData.uID = 1;
                iconData.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
                iconData.uCallbackMessage = WM_USER + 1;

                iconData.hIcon = ResolveTrayIconHandle();
                iconData.szTip = "KORVUS IA";
                Shell_NotifyIcon(_trayIconCreated ? NIM_MODIFY : NIM_ADD, ref iconData);
                _trayIconCreated = true;
                if (!_eventsAttached)
                {
                    HwndSource? source = HwndSource.FromHwnd(_mainApplicationHandle);
                    if (source != null)
                    {
                        source.AddHook(WndProc);
                        _eventsAttached = true;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to add tray icon: {ex.Message}");
            }
        }

        private static void RemoveTrayIcon(nint hWnd)
        {
            try
            {
                if (_trayIconCreated && _mainApplicationHandle == hWnd)
                {
                    NOTIFYICONDATA iconData = new NOTIFYICONDATA();
                    iconData.cbSize = (uint)Marshal.SizeOf(iconData);
                    iconData.hWnd = _mainApplicationHandle;
                    iconData.uID = 1;
                    iconData.uFlags = 0;

                    Shell_NotifyIcon(NIM_DELETE, ref iconData);

                    _trayIconResource?.Dispose();
                    _trayIconResource = null;
                    _trayIconCreated = false;
                    _mainApplicationHandle = nint.Zero;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to remove tray icon: {ex.Message}");
            }
        }

        private static nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
        {
            if (hwnd != _mainApplicationHandle)
                return nint.Zero;

            if (msg == (WM_USER + 1))
            {
                switch ((uint)lParam)
                {
                    case WM_LBUTTONDOWN:
                        RestoreAllWindowsFromTray();
                        handled = true;
                        break;
                    case WM_RBUTTONDOWN:
                        ShowTrayContextMenu(hwnd);
                        handled = true;
                        break;
                }
            }
            return nint.Zero;
        }

        private static void RestoreAllWindowsFromTray()
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                foreach (Window window in Application.Current.Windows)
                {
                    if (window.GetType().Name == "FOV" ||
                        window.GetType().Name.Contains("DetectedPlayerWindow") ||
                        window.Title.Contains("FOV") ||
                        window.Title.Contains("DetectedPlayerWindow") ||

                        window.Title.Contains("Overlay"))
                    {
                        continue;
                    }

                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }
                    window.Show();
                    window.Activate();
                    window.Topmost = true;
                    window.Topmost = false;
                }
            });
        }

        private static void ShowTrayContextMenu(nint hWnd)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var menu = new ContextMenu
                {
                    Background = System.Windows.Media.Brushes.Black,
                    BorderBrush = System.Windows.Media.Brushes.Gray,
                    BorderThickness = new System.Windows.Thickness(1),
                    Padding = new System.Windows.Thickness(0),
                    MinWidth = 100,
                    StaysOpen = false
                };

                var titleItem = new System.Windows.Controls.MenuItem
                {
                    Header = "StreamGuard",
                    Foreground = System.Windows.Media.Brushes.LightGray,
                    Background = System.Windows.Media.Brushes.Transparent,
                    FontSize = 10,
                    FontWeight = System.Windows.FontWeights.SemiBold,
                    Height = 24,
                    Padding = new System.Windows.Thickness(8, 4, 8, 4),
                    BorderThickness = new System.Windows.Thickness(0),
                    IsEnabled = false
                };
                menu.Items.Add(titleItem);

                var titleSeparator = new System.Windows.Controls.Separator
                {
                    Height = 1,
                    Background = System.Windows.Media.Brushes.Gray,
                    Margin = new System.Windows.Thickness(0)
                };
                menu.Items.Add(titleSeparator);

                var reopenItem = new System.Windows.Controls.MenuItem
                {
                    Header = "↻ Reopen",
                    Foreground = System.Windows.Media.Brushes.White,
                    Background = System.Windows.Media.Brushes.Transparent,
                    FontSize = 11,
                    Height = 28,
                    Padding = new System.Windows.Thickness(8, 0, 8, 0),
                    BorderThickness = new System.Windows.Thickness(0)
                };

                var exitItem = new System.Windows.Controls.MenuItem
                {
                    Header = "✕ Exit",
                    Foreground = System.Windows.Media.Brushes.White,
                    Background = System.Windows.Media.Brushes.Transparent,
                    FontSize = 11,
                    Height = 28,
                    Padding = new System.Windows.Thickness(8, 0, 8, 0),
                    BorderThickness = new System.Windows.Thickness(0)
                };

                reopenItem.MouseEnter += (s, e) =>
                {
                    reopenItem.Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(64, 64, 64));
                };
                reopenItem.MouseLeave += (s, e) =>
                {
                    reopenItem.Background = System.Windows.Media.Brushes.Transparent;
                };

                exitItem.MouseEnter += (s, e) =>
                {
                    exitItem.Background = new System.Windows.Media.SolidColorBrush(
                        System.Windows.Media.Color.FromRgb(64, 64, 64));
                };
                exitItem.MouseLeave += (s, e) =>
                {
                    exitItem.Background = System.Windows.Media.Brushes.Transparent;
                };

                reopenItem.Click += (s, e) =>
                {
                    menu.IsOpen = false;
                    RestoreAllWindowsFromTray();
                };

                exitItem.Click += (s, e) =>
                {
                    menu.IsOpen = false;
                    Application.Current.Dispatcher.BeginInvoke((Action)(() =>
                    {
                        Application.Current.Shutdown();
                    }), System.Windows.Threading.DispatcherPriority.Background);
                };

                menu.Items.Add(reopenItem);

                var separator = new System.Windows.Controls.Separator
                {
                    Height = 1,
                    Background = System.Windows.Media.Brushes.Gray,
                    Margin = new System.Windows.Thickness(0, 1, 0, 1)
                };
                menu.Items.Add(separator);

                menu.Items.Add(exitItem);

                menu.PreviewMouseDown += (s, e) =>
                {
                    if (!menu.IsMouseOver)
                    {
                        menu.IsOpen = false;
                    }
                };

                menu.MouseDown += (s, e) =>
                {
                    if (e.ChangedButton == System.Windows.Input.MouseButton.Left)
                    {
                        var pos = e.GetPosition(menu);
                        var hit = System.Windows.Media.VisualTreeHelper.HitTest(menu, pos);

                        if (hit == null || hit.VisualHit == menu)
                        {
                            menu.IsOpen = false;
                        }
                    }
                };

                menu.Closed += (s, e) =>
                {
                    menu.IsOpen = false;
                };

                System.Windows.Threading.DispatcherTimer? clickTimer = null;

                menu.Opened += (s, e) =>
                {
                    clickTimer = new System.Windows.Threading.DispatcherTimer();
                    clickTimer.Interval = TimeSpan.FromMilliseconds(10);
                    clickTimer.Tick += (timerSender, timerE) =>
                    {
                        if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
                        {
                            var mousePos = System.Windows.Input.Mouse.GetPosition(menu);
                            var hitResult = System.Windows.Media.VisualTreeHelper.HitTest(menu, mousePos);

                            if (hitResult == null)
                            {
                                menu.IsOpen = false;
                                clickTimer.Stop();
                            }
                        }
                    };
                    clickTimer.Start();
                };

                menu.Closed += (s, e) =>
                {
                    if (clickTimer != null)
                    {
                        clickTimer.Stop();
                        clickTimer = null;
                    }
                };
                Window? mainWindow = null;
                foreach (Window window in Application.Current.Windows)
                {
                    var windowHandle = new WindowInteropHelper(window).Handle;
                    if (windowHandle == _mainApplicationHandle)
                    {
                        mainWindow = window;
                        break;
                    }
                }

                if (mainWindow != null)
                {
                    menu.PlacementTarget = mainWindow;
                    menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                    menu.IsOpen = true;
                }
            });
        }
        #endregion
    }
}