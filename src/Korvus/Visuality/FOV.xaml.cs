using Korvus.Class;
using Korvus.Theme;
using Class;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace Visuality
{
    public partial class FOV : Window
    {

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private bool _isInitialized = false;
        private double _currentPhysicalSize = 640;

        public FOV()
        {
            InitializeComponent();

            DisplayManager.DisplayChanged += OnDisplayChanged;

            ThemeManager.ExcludeWindowFromBackground(this);

            PropertyChanger.ReceiveColor = UpdateFOVColor;
            PropertyChanger.ReceiveFOVSize = UpdateFOVSize;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            ClickThroughOverlay.MakeClickThrough(new WindowInteropHelper(this).Handle);

            if (!_isInitialized)
            {
                _isInitialized = true;
                ForceReposition();
            }
        }

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(ForceReposition);
        }

        private (double scaleX, double scaleY) GetDpiScale()
        {
            if (DisplayManager.CurrentDpiScaleX > 0.1 && DisplayManager.CurrentDpiScaleY > 0.1)
                return (DisplayManager.CurrentDpiScaleX, DisplayManager.CurrentDpiScaleY);

            try
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
                    return (dpi.DpiScaleX, dpi.DpiScaleY);
            }
            catch
            {
            }

            double sx = WinAPICaller.scalingFactorX > 0 ? WinAPICaller.scalingFactorX : 1.0;
            double sy = WinAPICaller.scalingFactorY > 0 ? WinAPICaller.scalingFactorY : 1.0;
            return (sx, sy);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (_isInitialized)
            {
                ForceReposition();
            }
        }

        public void ForceReposition()
        {
            try
            {
                var (scaleX, scaleY) = GetDpiScale();

                var hwnd = _isInitialized ? new WindowInteropHelper(this).Handle : IntPtr.Zero;

                this.WindowState = WindowState.Normal;
                this.Topmost = true;
                this.Left = DisplayManager.ScreenLeft / scaleX;
                this.Top = DisplayManager.ScreenTop / scaleY;
                this.Width = DisplayManager.ScreenWidth / scaleX;
                this.Height = DisplayManager.ScreenHeight / scaleY;

                if (hwnd != IntPtr.Zero)
                {
                    uint flags = SWP_NOACTIVATE | (this.IsVisible ? SWP_SHOWWINDOW : 0u);
                    SetWindowPos(hwnd, HWND_TOPMOST,
                        DisplayManager.ScreenLeft,
                        DisplayManager.ScreenTop,
                        DisplayManager.ScreenWidth,
                        DisplayManager.ScreenHeight,
                        flags);
                }

                UpdateFOVSize(_currentPhysicalSize);
                CenterAtDisplayPoint(DisplayManager.ScreenWidth / 2.0, DisplayManager.ScreenHeight / 2.0);

                this.UpdateLayout();
            }
            catch (Exception)
            {
            }
        }

        public void CenterAtDisplayPoint(double displayRelativePhysicalX, double displayRelativePhysicalY)
        {
            var (scaleX, scaleY) = GetDpiScale();

            double centerX = displayRelativePhysicalX / scaleX;
            double centerY = displayRelativePhysicalY / scaleY;

            FOVStrictEnclosure.Margin = new Thickness(
                centerX - (FOVStrictEnclosure.Width / 2.0),
                centerY - (FOVStrictEnclosure.Height / 2.0),
                0, 0);
        }

        private void UpdateFOVColor(Color newColor)
        {
            var strokeBrush = new SolidColorBrush(Color.FromArgb(0xCC, newColor.R, newColor.G, newColor.B));
            strokeBrush.Freeze();

            var fillBrush = new SolidColorBrush(Color.FromArgb(0x16, newColor.R, newColor.G, newColor.B));
            fillBrush.Freeze();

            Circle.Stroke = strokeBrush;
            Circle.Fill = fillBrush;
            RectangleShape.Stroke = strokeBrush;
            RectangleShape.Fill = fillBrush;
        }

        public void UpdateFOVSize(double physicalSize)
        {
            _currentPhysicalSize = Math.Max(10, physicalSize);

            var (scaleX, scaleY) = GetDpiScale();

            double dipWidth = _currentPhysicalSize / scaleX;
            double dipHeight = _currentPhysicalSize / scaleY;

            Circle.Width = dipWidth;
            Circle.Height = dipHeight;
            RectangleShape.Width = dipWidth;
            RectangleShape.Height = dipHeight;

            FOVStrictEnclosure.Width = Math.Max(dipWidth, 640.0 / scaleX);
            FOVStrictEnclosure.Height = Math.Max(dipHeight, 640.0 / scaleY);

            if (AimSettings.DetectionAreaType != "Closest to Mouse")
            {
                CenterAtDisplayPoint(DisplayManager.ScreenWidth / 2.0, DisplayManager.ScreenHeight / 2.0);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = true;
            Hide();
        }

        protected override void OnClosed(EventArgs e)
        {
            DisplayManager.DisplayChanged -= OnDisplayChanged;
            base.OnClosed(e);
        }
    }
}