using Korvus.Casino;
using Korvus.Class;
using Korvus.Other;
using Other;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Korvus.Visuality
{
    public partial class CasinoTableOverlay : Window
    {
        private static readonly Brush ArrowFill = CreateFrozenBrush(Color.FromRgb(0x00, 0xF5, 0xB8));
        private static readonly Brush ArrowStroke = CreateFrozenBrush(Color.FromRgb(0x0A, 0x14, 0x1A));
        private static readonly Brush OnnxBoxStroke = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush OnnxLabelBg = CreateFrozenBrush(Color.FromArgb(0xCC, 0x0D, 0x10, 0x17));
        private static readonly Brush AutoActiveDot = CreateFrozenBrush(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush NormalDot = CreateFrozenBrush(Color.FromRgb(0x00, 0xF5, 0xB8));

        private bool _clickThroughApplied;

        public CasinoTableOverlay()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => ApplyWindowFlags();
        }

        private static SolidColorBrush CreateFrozenBrush(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        private void ApplyWindowFlags()
        {
            if (_clickThroughApplied) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ClickThroughOverlay.MakeClickThrough(hwnd);
                _clickThroughApplied = true;
                if (Dictionary.toggleState.TryGetValue("StreamGuard", out var sg) && sg == true)
                {
                    StreamGuardManager.ApplyStreamGuardToAllWindows(true);
                }
            }
        }

        public void HideOverlay()
        {
            if (IsVisible)
                Hide();
        }

        public void SyncOverlay(
            int pxLeft,
            int pxTop,
            int pxWidth,
            int pxHeight,
            StrategyRecommendation recommendation,
            IReadOnlyList<CasinoOnnxDetection> onnxDetections,
            bool autoBetEnabled,
            RealAutoBetStats? realStats = null)
        {
            if (pxWidth < 200 || pxHeight < 200)
            {
                HideOverlay();
                return;
            }

            if (!IsVisible)
            {
                Show();
                ApplyWindowFlags();
            }

            double scaleX = 1.0;
            double scaleY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformFromDevice;
                scaleX = m.M11;
                scaleY = m.M22;
            }

            double dipLeft = pxLeft * scaleX;
            double dipTop = pxTop * scaleY;
            double dipW = pxWidth * scaleX;
            double dipH = pxHeight * scaleY;

            if (Math.Abs(Left - dipLeft) > 0.5) Left = dipLeft;
            if (Math.Abs(Top - dipTop) > 0.5) Top = dipTop;
            if (Math.Abs(Width - dipW) > 0.5) Width = dipW;
            if (Math.Abs(Height - dipH) > 0.5) Height = dipH;

            AutoDot.Fill = autoBetEnabled ? AutoActiveDot : NormalDot;
            if (autoBetEnabled && realStats != null)
            {
                string mult = realStats.CurrentParoliMultiplier > 1 ? $" • {realStats.CurrentParoliMultiplier}x" : "";
                string realTag = realStats.BetsSettled > 0
                    ? $" • Real {realStats.Hits}/{realStats.BetsSettled} ({(realStats.NetUnits >= 0 ? "+" : "")}{realStats.NetUnits}u)"
                    : "";
                BadgeTitle.Text = $"KORVUS CASSINO • AUTO ON{mult}{realTag}";
            }
            else
            {
                BadgeTitle.Text = autoBetEnabled
                    ? "KORVUS CASSINO • AUTO-APOSTA ATIVO"
                    : $"KORVUS CASSINO • {recommendation.Name}";
            }
            BadgeSubtitle.Text = recommendation.IsActionable
                ? $"Alvos ({recommendation.TableTargets.Count}): {recommendation.TargetDescription}"
                : recommendation.TargetDescription;

            OverlayCanvas.Children.Clear();

            double s = dipH / 1080.0;
            double aw = Math.Max(6.5, 10.0 * s);
            double sw = Math.Max(2.8, 3.8 * s);
            double ah = Math.Max(8.5, 13.0 * s);
            double sh = Math.Max(6.5, 9.0 * s);
            double offY = 16.0 * s;

            foreach (string target in recommendation.TableTargets)
            {
                if (!RouletteCore.TableCoordsNorm.TryGetValue(target, out var norm))
                    continue;

                double cx = norm.X * dipW;
                double cy = norm.Y * dipH - offY;

                var arrow = new Polygon
                {
                    Fill = ArrowFill,
                    Stroke = ArrowStroke,
                    StrokeThickness = Math.Max(1.0, 1.5 * s),
                    Opacity = 0.85,
                    Points = new PointCollection
                    {
                        new Point(cx, cy),
                        new Point(cx - aw, cy - ah),
                        new Point(cx - sw, cy - ah),
                        new Point(cx - sw, cy - ah - sh),
                        new Point(cx + sw, cy - ah - sh),
                        new Point(cx + sw, cy - ah),
                        new Point(cx + aw, cy - ah)
                    }
                };
                OverlayCanvas.Children.Add(arrow);
            }

            foreach (var det in onnxDetections)
            {
                double bw = Math.Max(12, det.NormW * dipW);
                double bh = Math.Max(12, det.NormH * dipH);
                double bx = det.NormX * dipW - bw / 2.0;
                double by = det.NormY * dipH - bh / 2.0;

                var rect = new Rectangle
                {
                    Width = bw,
                    Height = bh,
                    Stroke = OnnxBoxStroke,
                    StrokeThickness = 1.8,
                    RadiusX = 3,
                    RadiusY = 3
                };
                Canvas.SetLeft(rect, bx);
                Canvas.SetTop(rect, by);
                OverlayCanvas.Children.Add(rect);

                var tag = new Border
                {
                    Background = OnnxLabelBg,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 1, 4, 1),
                    Child = new TextBlock
                    {
                        Text = $"{det.Label} {det.Confidence:P0}",
                        Foreground = OnnxBoxStroke,
                        FontSize = 10,
                        FontWeight = FontWeights.SemiBold
                    }
                };
                Canvas.SetLeft(tag, bx);
                Canvas.SetTop(tag, Math.Max(0, by - 18));
                OverlayCanvas.Children.Add(tag);
            }
        }
    }
}
