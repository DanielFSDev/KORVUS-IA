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
        private static readonly Brush PinFill = CreateFrozenBrush(Color.FromRgb(0x2E, 0xE6, 0xB6));
        private static readonly Brush PinStroke = CreateFrozenBrush(Color.FromRgb(0x0A, 0x14, 0x1A));
        private static readonly Brush OnnxBoxStroke = CreateFrozenBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush OnnxLabelBg = CreateFrozenBrush(Color.FromArgb(0xCC, 0x0D, 0x10, 0x17));

        private bool _clickThroughApplied;
        private string _lastRenderKey = string.Empty;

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

            BadgeTitle.Text = CasinoDisplayText.Pretty(recommendation.Name);
            BadgeCount.Text = recommendation.IsActionable
                ? (recommendation.TableTargets.Count == 1 ? "1 casa" : $"{recommendation.TableTargets.Count} casas")
                : string.Empty;
            BadgeSubtitle.Text = CasinoDisplayText.Pretty(recommendation.TargetDescription);

            AutoRow.Visibility = autoBetEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (autoBetEnabled)
            {
                string mult = realStats is { CurrentParoliMultiplier: > 1 } ? $" {realStats.CurrentParoliMultiplier}x" : string.Empty;
                string score = realStats is { BetsSettled: > 0 }
                    ? $", {realStats.Hits} de {realStats.BetsSettled} acertos ({(realStats.NetUnits > 0 ? "+" : "")}{realStats.NetUnits} un.)"
                    : string.Empty;
                AutoText.Text = $"Auto-Aposta ligada{mult}{score}";
            }

            string renderKey = BuildRenderKey(dipW, dipH, recommendation.TableTargets, onnxDetections);
            if (string.Equals(renderKey, _lastRenderKey, StringComparison.Ordinal))
                return;
            _lastRenderKey = renderKey;

            OverlayCanvas.Children.Clear();

            double dipPerPx = pxHeight > 0 ? dipH / pxHeight : 1.0;
            double s = RouletteCore.GetUiScale(pxWidth, pxHeight) * dipPerPx;
            double tableYScale = RouletteCore.GetTableVerticalScale(pxWidth, pxHeight) * (dipH / RouletteCore.ReferenceHeight);
            double radius = Math.Max(6.5, 11.0 * s);
            double tail = Math.Max(6.5, 11.0 * s);

            foreach (string target in recommendation.TableTargets)
            {
                if (!RouletteCore.TryGetTableCoordNorm(target, pxWidth, pxHeight, out double normX, out double normY))
                    continue;

                // A ponta para logo acima do número, sem cobri-lo; as casas 1 a 36 são mais altas que as demais.
                bool isInnerNumber = target != "0" && int.TryParse(target, out _);
                double offY = (isInnerNumber ? 46.0 : 26.0) * tableYScale;
                AddTargetPin(normX * dipW, normY * dipH - offY, radius, tail, Math.Max(1.0, 1.6 * s));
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

        // Marcador em gota: ponta em (tipX, tipY) e cabeça redonda com miolo escuro.
        private void AddTargetPin(double tipX, double tipY, double radius, double tail, double stroke)
        {
            double centerY = tipY - tail - radius;
            double side = radius * 0.86;
            double shoulderY = centerY + radius * 0.5;

            var figure = new PathFigure { StartPoint = new Point(tipX, tipY), IsClosed = true };
            figure.Segments.Add(new LineSegment(new Point(tipX - side, shoulderY), true));
            figure.Segments.Add(new ArcSegment(new Point(tipX + side, shoulderY), new Size(radius, radius), 0, true, SweepDirection.Clockwise, true));
            var geometry = new PathGeometry(new[] { figure });
            geometry.Freeze();

            OverlayCanvas.Children.Add(new Path
            {
                Data = geometry,
                Fill = PinFill,
                Stroke = PinStroke,
                StrokeThickness = stroke,
                StrokeLineJoin = PenLineJoin.Round
            });

            double core = radius * 0.72;
            var dot = new Ellipse { Width = core, Height = core, Fill = PinStroke };
            Canvas.SetLeft(dot, tipX - core / 2.0);
            Canvas.SetTop(dot, centerY - core / 2.0);
            OverlayCanvas.Children.Add(dot);
        }

        private static string BuildRenderKey(
            double dipW,
            double dipH,
            IReadOnlyList<string> targets,
            IReadOnlyList<CasinoOnnxDetection> onnxDetections)
        {
            var sb = new System.Text.StringBuilder(128);
            sb.Append((int)Math.Round(dipW)).Append('x').Append((int)Math.Round(dipH)).Append('|');
            for (int i = 0; i < targets.Count; i++)
                sb.Append(targets[i]).Append(',');
            sb.Append('|');
            for (int i = 0; i < onnxDetections.Count; i++)
            {
                var d = onnxDetections[i];
                sb.Append(d.Label).Append(':')
                  .Append((int)Math.Round(d.Confidence * 100)).Append('@')
                  .Append((int)Math.Round(d.NormX * 1000)).Append(',')
                  .Append((int)Math.Round(d.NormY * 1000)).Append(',')
                  .Append((int)Math.Round(d.NormW * 1000)).Append(',')
                  .Append((int)Math.Round(d.NormH * 1000)).Append(';');
            }
            return sb.ToString();
        }
    }
}
