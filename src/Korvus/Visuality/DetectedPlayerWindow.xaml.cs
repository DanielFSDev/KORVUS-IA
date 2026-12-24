using Korvus.Class;
using Korvus.Theme;
using Class;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Color = System.Windows.Media.Color;

namespace Visuality
{
    public readonly record struct OverlayDetection(
        RectangleF ScreenRect,
        string ClassName,
        float Confidence,
        bool IsPrimary);

    public partial class DetectedPlayerWindow : Window
    {
        private sealed class DetectionVisual
        {
            public required Border Box { get; init; }
            public required Border LabelContainer { get; init; }
            public required TextBlock Label { get; init; }
            public required Line Tracer { get; init; }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private long _lastTopmostTicks;

        private bool _isInitialized = false;
        private readonly List<DetectionVisual> _visualPool = new();

        private Color _primaryColor = Color.FromRgb(0x00, 0xFF, 0xFF);
        private SolidColorBrush _primaryBorderBrush;
        private SolidColorBrush _primaryFillBrush;
        private SolidColorBrush _secondaryBorderBrush;
        private SolidColorBrush _secondaryFillBrush;
        private SolidColorBrush _labelBackgroundBrush;
        private static readonly SolidColorBrush ConfHighBorderBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush ConfHighFillBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush ConfMedBorderBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush ConfMedFillBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush ConfLowBorderBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush ConfLowFillBrush = CreateFrozenBrush(Color.FromArgb(0x22, 0xEF, 0x44, 0x44));
        private double _fontSize = 12;
        private double _cornerRadius = 2;
        private double _borderThickness = 1.5;

        public DetectedPlayerWindow()
        {
            InitializeComponent();

            _primaryBorderBrush = CreateFrozenBrush(Color.FromArgb(0xEE, 0x00, 0xFF, 0xFF));
            _primaryFillBrush = CreateFrozenBrush(Color.FromArgb(0x20, 0x00, 0xFF, 0xFF));
            _secondaryBorderBrush = CreateFrozenBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            _secondaryFillBrush = CreateFrozenBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));
            _labelBackgroundBrush = CreateFrozenBrush(Color.FromArgb(0xA8, 0x0A, 0x0E, 0x16));

            ThemeManager.ExcludeWindowFromBackground(this);

            Title = "";

            DisplayManager.DisplayChanged += OnDisplayChanged;

            PropertyChanger.ReceiveDPColor = UpdateDPColor;
            PropertyChanger.ReceiveDPFontSize = UpdateDPFontSize;
            PropertyChanger.ReceiveDPWCornerRadius = ChangeCornerRadius;
            PropertyChanger.ReceiveDPWBorderThickness = ChangeBorderThickness;
            PropertyChanger.ReceiveDPWOpacity = ChangeOpacity;
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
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

                this.UpdateLayout();
            }
            catch (Exception)
            {
            }
        }

        private void EnsureTopmostPeriodically()
        {
            if (!_isInitialized || !IsVisible)
                return;

            long now = Environment.TickCount64;
            if (now - _lastTopmostTicks < 1000)
                return;

            _lastTopmostTicks = now;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
        }

        private DetectionVisual GetOrCreateVisual(int index)
        {
            while (_visualPool.Count <= index)
            {
                var box = new Border
                {
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed
                };

                var label = new TextBlock
                {
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontWeight = FontWeights.SemiBold,
                    IsHitTestVisible = false
                };

                var labelContainer = new Border
                {
                    Background = _labelBackgroundBrush,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 1, 4, 1),
                    Child = label,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed
                };

                var tracer = new Line
                {
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed
                };

                DetectionsCanvas.Children.Add(tracer);
                DetectionsCanvas.Children.Add(box);
                DetectionsCanvas.Children.Add(labelContainer);

                _visualPool.Add(new DetectionVisual
                {
                    Box = box,
                    LabelContainer = labelContainer,
                    Label = label,
                    Tracer = tracer
                });
            }

            return _visualPool[index];
        }

        public void RenderDetections(
            IReadOnlyList<OverlayDetection> detections,
            bool showConfidence,
            bool showTracers,
            string tracerPosition,
            double overlayOpacity,
            bool dynamicConfidenceColors = false)
        {
            if (!IsVisible)
            {
                Show();
                ForceReposition();
            }
            else
            {
                EnsureTopmostPeriodically();
            }

            Opacity = Math.Clamp(overlayOpacity, 0.05, 1.0);

            var (scaleX, scaleY) = GetDpiScale();
            double screenWidthDip = DisplayManager.ScreenWidth / scaleX;
            double screenHeightDip = DisplayManager.ScreenHeight / scaleY;
            double screenCenterXDip = screenWidthDip / 2.0;

            double tracerStartY = tracerPosition switch
            {
                "Top" => 0,
                "Middle" => screenHeightDip / 2.0,
                _ => screenHeightDip
            };

            int count = detections.Count;
            for (int i = 0; i < count; i++)
            {
                var det = detections[i];
                var visual = GetOrCreateVisual(i);

                double left = (det.ScreenRect.X - DisplayManager.ScreenLeft) / scaleX;
                double top = (det.ScreenRect.Y - DisplayManager.ScreenTop) / scaleY;
                double width = Math.Max(4.0, det.ScreenRect.Width / scaleX);
                double height = Math.Max(4.0, det.ScreenRect.Height / scaleY);

                SolidColorBrush borderBrush;
                SolidColorBrush fillBrush;
                if (dynamicConfidenceColors)
                {
                    if (det.Confidence >= 0.75f)
                    {
                        borderBrush = ConfHighBorderBrush;
                        fillBrush = ConfHighFillBrush;
                    }
                    else if (det.Confidence >= 0.55f)
                    {
                        borderBrush = ConfMedBorderBrush;
                        fillBrush = ConfMedFillBrush;
                    }
                    else
                    {
                        borderBrush = ConfLowBorderBrush;
                        fillBrush = ConfLowFillBrush;
                    }
                }
                else
                {
                    borderBrush = det.IsPrimary ? _primaryBorderBrush : _secondaryBorderBrush;
                    fillBrush = det.IsPrimary ? _primaryFillBrush : _secondaryFillBrush;
                }

                visual.Box.Width = width;
                visual.Box.Height = height;
                visual.Box.BorderBrush = borderBrush;
                visual.Box.Background = fillBrush;
                visual.Box.BorderThickness = new Thickness(det.IsPrimary ? Math.Max(1.5, _borderThickness + 0.5) : _borderThickness);
                visual.Box.CornerRadius = new CornerRadius(_cornerRadius);
                Canvas.SetLeft(visual.Box, left);
                Canvas.SetTop(visual.Box, top);
                visual.Box.Visibility = Visibility.Visible;

                if (showConfidence)
                {
                    string prefix = string.IsNullOrWhiteSpace(det.ClassName) ? "Alvo" : det.ClassName;
                    visual.Label.Text = $"{prefix} {Math.Round(det.Confidence * 100)}%";
                    visual.Label.FontSize = _fontSize;
                    visual.Label.Foreground = borderBrush;
                    Canvas.SetLeft(visual.LabelContainer, left);
                    Canvas.SetTop(visual.LabelContainer, Math.Max(0, top - _fontSize - 8));
                    visual.LabelContainer.Visibility = Visibility.Visible;
                }
                else
                {
                    visual.LabelContainer.Visibility = Visibility.Collapsed;
                }

                if (showTracers && det.IsPrimary)
                {
                    double boxCenterX = left + (width / 2.0);
                    double targetY = tracerPosition switch
                    {
                        "Top" => top,
                        "Middle" => top + (height / 2.0),
                        _ => top + height
                    };
                    double targetX = tracerPosition == "Middle"
                        ? (boxCenterX < screenCenterXDip ? left + width : left)
                        : boxCenterX;

                    visual.Tracer.X1 = screenCenterXDip;
                    visual.Tracer.Y1 = tracerStartY;
                    visual.Tracer.X2 = targetX;
                    visual.Tracer.Y2 = targetY;
                    visual.Tracer.Stroke = borderBrush;
                    visual.Tracer.StrokeThickness = Math.Max(1.0, _borderThickness);
                    visual.Tracer.Visibility = Visibility.Visible;
                }
                else
                {
                    visual.Tracer.Visibility = Visibility.Collapsed;
                }
            }

            for (int i = count; i < _visualPool.Count; i++)
            {
                var visual = _visualPool[i];
                visual.Box.Visibility = Visibility.Collapsed;
                visual.LabelContainer.Visibility = Visibility.Collapsed;
                visual.Tracer.Visibility = Visibility.Collapsed;
            }
        }

        public void ClearDetections()
        {
            for (int i = 0; i < _visualPool.Count; i++)
            {
                var visual = _visualPool[i];
                visual.Box.Visibility = Visibility.Collapsed;
                visual.LabelContainer.Visibility = Visibility.Collapsed;
                visual.Tracer.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateDPColor(Color newColor)
        {
            _primaryColor = newColor;
            _primaryBorderBrush = CreateFrozenBrush(Color.FromArgb(0xEE, newColor.R, newColor.G, newColor.B));
            _primaryFillBrush = CreateFrozenBrush(Color.FromArgb(0x20, newColor.R, newColor.G, newColor.B));

            byte secR = (byte)Math.Min(255, (newColor.R + 255) / 2);
            byte secG = (byte)Math.Min(255, (newColor.G + 255) / 2);
            byte secB = (byte)Math.Min(255, (newColor.B + 255) / 2);
            _secondaryBorderBrush = CreateFrozenBrush(Color.FromArgb(0xB8, secR, secG, secB));
            _secondaryFillBrush = CreateFrozenBrush(Color.FromArgb(0x10, secR, secG, secB));

            DetectedPlayerFocus.BorderBrush = _primaryBorderBrush;
            DetectedPlayerConfidence.Foreground = _primaryBorderBrush;
            DetectedTracers.Stroke = _primaryBorderBrush;
        }

        private void UpdateDPFontSize(int newint)
        {
            _fontSize = Math.Clamp(newint, 9, 28);
            DetectedPlayerConfidence.FontSize = _fontSize;
        }

        private void ChangeCornerRadius(int newint)
        {
            _cornerRadius = Math.Max(0, newint);
            DetectedPlayerFocus.CornerRadius = new CornerRadius(_cornerRadius);
        }

        private void ChangeBorderThickness(double newdouble)
        {
            _borderThickness = Math.Clamp(newdouble, 0.5, 6.0);
            DetectedPlayerFocus.BorderThickness = new Thickness(_borderThickness);
            DetectedTracers.StrokeThickness = _borderThickness;
        }

        private void ChangeOpacity(double newdouble)
        {
            Opacity = Math.Clamp(newdouble, 0.05, 1.0);
            DetectedPlayerFocus.Opacity = Opacity;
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