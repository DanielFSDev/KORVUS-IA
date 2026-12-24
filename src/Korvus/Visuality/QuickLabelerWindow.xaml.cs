using Korvus.Other;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Korvus.Visuality
{
    public sealed record YoloBox(int ClassId, double Cx, double Cy, double W, double H);

    internal static class YoloLabelIo
    {
        public static List<YoloBox> ParseLines(string content)
        {
            var result = new List<YoloBox>();
            if (string.IsNullOrWhiteSpace(content))
                return result;

            using var reader = new StringReader(content);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                string[] parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 5) continue;

                if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cid) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double cx) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double cy) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) &&
                    double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) &&
                    w > 0 && h > 0)
                {
                    result.Add(new YoloBox(cid, Math.Clamp(cx, 0, 1), Math.Clamp(cy, 0, 1), Math.Clamp(w, 0, 1), Math.Clamp(h, 0, 1)));
                }
            }
            return result;
        }

        public static string FormatLines(IReadOnlyList<YoloBox> boxes)
        {
            if (boxes == null || boxes.Count == 0)
                return string.Empty;

            var sb = new StringBuilder();
            for (int i = 0; i < boxes.Count; i++)
            {
                var b = boxes[i];
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{b.ClassId} {b.Cx:F6} {b.Cy:F6} {b.W:F6} {b.H:F6}"));
            }
            return sb.ToString();
        }

        public static string ResolveLabelPath(string imagePath, string baseDirectory)
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(imagePath);
            string dir = System.IO.Path.GetDirectoryName(imagePath) ?? baseDirectory;
            string dirName = System.IO.Path.GetFileName(dir);

            if (string.Equals(dirName, "images", StringComparison.OrdinalIgnoreCase))
            {
                return System.IO.Path.Combine(baseDirectory, "bin", "labels", stem + ".txt");
            }

            // For bin/diagnostics, store YOLO labels in bin/diagnostics/labels/ so diagnostic info .txt files are preserved.
            return System.IO.Path.Combine(dir, "labels", stem + ".txt");
        }

        public static string ClassifyExportBucket(IReadOnlyList<YoloBox> boxes)
        {
            if (boxes == null || boxes.Count == 0)
                return "negativos";
            if (boxes.Any(b => b.ClassId == 1))
                return "positivos_carro";
            return "positivos_pe";
        }
    }

    public partial class QuickLabelerWindow : Window
    {
        private static readonly Brush PlayerBrush = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly Brush CarBrush = Freeze(Color.FromRgb(0x38, 0xBD, 0xF8));
        private static readonly Brush HeadBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush InactiveBtnBg = Freeze(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        private static readonly Brush InactiveBtnBorder = Freeze(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF));

        private readonly string _baseDirectory;
        private List<string> _images = new();
        private int _index;
        private int _activeClassId;
        private readonly List<YoloBox> _boxes = new();
        private bool _isDrawing;
        private Point _dragStart;
        private Rectangle? _previewRect;

        public QuickLabelerWindow()
        {
            InitializeComponent();
            _baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            UpdateClassButtonStyles();
            LoadImageList();
        }

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static Brush GetClassBrush(int classId) => classId switch
        {
            1 => CarBrush,
            2 => HeadBrush,
            _ => PlayerBrush
        };

        private static string GetClassName(int classId) => classId switch
        {
            1 => "player_car",
            2 => "head",
            _ => "player"
        };

        private void UpdateClassButtonStyles()
        {
            StyleBtn(BtnClassPlayer, _activeClassId == 0, PlayerBrush);
            StyleBtn(BtnClassCar, _activeClassId == 1, CarBrush);
            StyleBtn(BtnClassHead, _activeClassId == 2, HeadBrush);
        }

        private static void StyleBtn(Button btn, bool active, Brush accent)
        {
            btn.BorderBrush = active ? accent : InactiveBtnBorder;
            btn.Background = active ? accent : InactiveBtnBg;
            btn.Foreground = active ? Brushes.Black : Brushes.White;
            btn.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
        }

        private void LoadImageList()
        {
            bool onlyUnlabeled = OnlyUnlabeledCheck.IsChecked == true;
            var found = new List<FileInfo>();
            string[] dirs =
            {
                System.IO.Path.Combine(_baseDirectory, "bin", "diagnostics"),
                System.IO.Path.Combine(_baseDirectory, "bin", "images")
            };

            foreach (string dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string ext in new[] { "*.png", "*.jpg", "*.jpeg" })
                {
                    try
                    {
                        foreach (string path in Directory.GetFiles(dir, ext))
                        {
                            if (onlyUnlabeled && File.Exists(YoloLabelIo.ResolveLabelPath(path, _baseDirectory)))
                                continue;
                            found.Add(new FileInfo(path));
                        }
                    }
                    catch
                    {
                    }
                }
            }

            _images = found
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Select(f => f.FullName)
                .ToList();
            _index = 0;
            ShowCurrentImage();
        }

        private void ShowCurrentImage()
        {
            _boxes.Clear();
            OverlayCanvas.Children.Clear();
            _isDrawing = false;
            _previewRect = null;

            if (_images.Count == 0)
            {
                CounterText.Text = "[0/0]";
                FileNameText.Text = "Nenhuma imagem encontrada em bin/diagnostics ou bin/images.";
                PreviewImage.Source = null;
                return;
            }

            _index = Math.Clamp(_index, 0, _images.Count - 1);
            string imgPath = _images[_index];
            string labelPath = YoloLabelIo.ResolveLabelPath(imgPath, _baseDirectory);

            CounterText.Text = $"[{_index + 1}/{_images.Count}]";
            string parentTag = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(imgPath) ?? "");
            string labelState = File.Exists(labelPath) ? "✓ rotulada" : "pendente";
            FileNameText.Text = $"{parentTag}/{System.IO.Path.GetFileName(imgPath)}  ({labelState})";

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(imgPath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                PreviewImage.Source = bmp;
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Erro ao carregar imagem: {ex.Message}";
                PreviewImage.Source = null;
            }

            if (File.Exists(labelPath))
            {
                try
                {
                    _boxes.AddRange(YoloLabelIo.ParseLines(File.ReadAllText(labelPath, Encoding.UTF8)));
                }
                catch
                {
                }
            }

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(RedrawBoxes));
        }

        private void RedrawBoxes()
        {
            OverlayCanvas.Children.Clear();
            double w = PreviewImage.ActualWidth;
            double h = PreviewImage.ActualHeight;
            if (w <= 1 || h <= 1) return;

            OverlayCanvas.Width = w;
            OverlayCanvas.Height = h;

            foreach (var b in _boxes)
            {
                Brush brush = GetClassBrush(b.ClassId);
                double x0 = (b.Cx - b.W * 0.5) * w;
                double y0 = (b.Cy - b.H * 0.5) * h;
                double bw = Math.Max(4, b.W * w);
                double bh = Math.Max(4, b.H * h);

                var rect = new Rectangle
                {
                    Width = bw,
                    Height = bh,
                    Stroke = brush,
                    StrokeThickness = 2,
                    Fill = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF))
                };
                Canvas.SetLeft(rect, x0);
                Canvas.SetTop(rect, y0);
                OverlayCanvas.Children.Add(rect);

                var lbl = new TextBlock
                {
                    Text = GetClassName(b.ClassId),
                    Foreground = brush,
                    Background = new SolidColorBrush(Color.FromArgb(0xBB, 0x08, 0x09, 0x0D)),
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Padding = new Thickness(3, 1, 3, 1)
                };
                Canvas.SetLeft(lbl, x0);
                Canvas.SetTop(lbl, Math.Max(0, y0 - 18));
                OverlayCanvas.Children.Add(lbl);
            }
        }

        private void SaveCurrentLabels()
        {
            if (_images.Count == 0 || _index < 0 || _index >= _images.Count)
                return;

            string imgPath = _images[_index];
            string labelPath = YoloLabelIo.ResolveLabelPath(imgPath, _baseDirectory);
            try
            {
                string? dir = System.IO.Path.GetDirectoryName(labelPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllText(labelPath, YoloLabelIo.FormatLines(_boxes), Encoding.UTF8);
                StatusText.Text = _boxes.Count == 0
                    ? $"Salvo como Hard Negative (.txt vazio): {System.IO.Path.GetFileName(labelPath)}"
                    : $"Salvo ({_boxes.Count} caixa(s)): {System.IO.Path.GetFileName(labelPath)}";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Erro ao salvar label: {ex.Message}";
            }
        }

        private void OverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (PreviewImage.ActualWidth <= 1 || PreviewImage.ActualHeight <= 1) return;
            _isDrawing = true;
            _dragStart = e.GetPosition(OverlayCanvas);
            _previewRect = new Rectangle
            {
                Stroke = GetClassBrush(_activeClassId),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 2 }
            };
            Canvas.SetLeft(_previewRect, _dragStart.X);
            Canvas.SetTop(_previewRect, _dragStart.Y);
            OverlayCanvas.Children.Add(_previewRect);
            OverlayCanvas.CaptureMouse();
        }

        private void OverlayCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDrawing || _previewRect == null) return;
            Point cur = e.GetPosition(OverlayCanvas);
            double x0 = Math.Clamp(Math.Min(_dragStart.X, cur.X), 0, OverlayCanvas.Width);
            double y0 = Math.Clamp(Math.Min(_dragStart.Y, cur.Y), 0, OverlayCanvas.Height);
            double x1 = Math.Clamp(Math.Max(_dragStart.X, cur.X), 0, OverlayCanvas.Width);
            double y1 = Math.Clamp(Math.Max(_dragStart.Y, cur.Y), 0, OverlayCanvas.Height);

            Canvas.SetLeft(_previewRect, x0);
            Canvas.SetTop(_previewRect, y0);
            _previewRect.Width = Math.Max(1, x1 - x0);
            _previewRect.Height = Math.Max(1, y1 - y0);
        }

        private void OverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDrawing) return;
            _isDrawing = false;
            OverlayCanvas.ReleaseMouseCapture();

            if (_previewRect != null)
            {
                double x0 = Canvas.GetLeft(_previewRect);
                double y0 = Canvas.GetTop(_previewRect);
                double bw = _previewRect.Width;
                double bh = _previewRect.Height;
                OverlayCanvas.Children.Remove(_previewRect);
                _previewRect = null;

                if (bw >= 6 && bh >= 6 && OverlayCanvas.Width > 1 && OverlayCanvas.Height > 1)
                {
                    double cx = (x0 + bw * 0.5) / OverlayCanvas.Width;
                    double cy = (y0 + bh * 0.5) / OverlayCanvas.Height;
                    _boxes.Add(new YoloBox(_activeClassId, cx, cy, bw / OverlayCanvas.Width, bh / OverlayCanvas.Height));
                    RedrawBoxes();
                }
            }
        }

        private void SelectClassPlayer_Click(object sender, RoutedEventArgs e) { _activeClassId = 0; UpdateClassButtonStyles(); }
        private void SelectClassCar_Click(object sender, RoutedEventArgs e) { _activeClassId = 1; UpdateClassButtonStyles(); }
        private void SelectClassHead_Click(object sender, RoutedEventArgs e) { _activeClassId = 2; UpdateClassButtonStyles(); }

        private void UndoBox_Click(object sender, RoutedEventArgs e)
        {
            if (_boxes.Count == 0) return;
            _boxes.RemoveAt(_boxes.Count - 1);
            RedrawBoxes();
        }

        private void ClearBoxes_Click(object sender, RoutedEventArgs e)
        {
            _boxes.Clear();
            RedrawBoxes();
        }

        private void DeleteImage_Click(object sender, RoutedEventArgs e)
        {
            if (_images.Count == 0 || _index < 0 || _index >= _images.Count) return;
            string imgPath = _images[_index];
            string lblPath = YoloLabelIo.ResolveLabelPath(imgPath, _baseDirectory);
            try { File.Delete(imgPath); } catch { }
            try { if (File.Exists(lblPath)) File.Delete(lblPath); } catch { }
            _images.RemoveAt(_index);
            ShowCurrentImage();
        }

        private void Prev_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentLabels();
            if (_index > 0) _index--;
            ShowCurrentImage();
        }

        private void SaveNext_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentLabels();
            if (_index + 1 < _images.Count) _index++;
            ShowCurrentImage();
        }

        private void FilterCheck_Changed(object sender, RoutedEventArgs e)
        {
            LoadImageList();
        }

        private void ExportToTrainer_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentLabels();
            string? rawDir = FindRobRunTrainerRawDir(_baseDirectory);
            if (rawDir == null)
            {
                MessageBox.Show(
                    "Pasta tools/robrun-trainer não encontrada acima do executável.",
                    "Exportar Dataset ROB RUN",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            int exported = 0;
            foreach (string imgPath in _images)
            {
                string lblPath = YoloLabelIo.ResolveLabelPath(imgPath, _baseDirectory);
                if (!File.Exists(lblPath)) continue;

                try
                {
                    var parsed = YoloLabelIo.ParseLines(File.ReadAllText(lblPath, Encoding.UTF8));
                    string bucket = YoloLabelIo.ClassifyExportBucket(parsed);
                    string targetDir = System.IO.Path.Combine(rawDir, bucket);
                    Directory.CreateDirectory(targetDir);

                    string fileName = System.IO.Path.GetFileName(imgPath);
                    string stem = System.IO.Path.GetFileNameWithoutExtension(imgPath);
                    File.Copy(imgPath, System.IO.Path.Combine(targetDir, fileName), overwrite: true);
                    File.Copy(lblPath, System.IO.Path.Combine(targetDir, stem + ".txt"), overwrite: true);
                    exported++;
                }
                catch
                {
                }
            }

            StatusText.Text = $"Exportadas {exported} imagem(ns) rotulada(s) para {rawDir}";
            MessageBox.Show(
                $"Exportadas {exported} imagem(ns) rotulada(s) para:\n{rawDir}\n\nAgora rode preparar_dataset.py e treinar_robrun.py!",
                "Dataset ROB RUN Atualizado",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private static string? FindRobRunTrainerRawDir(string startDir)
        {
            var cur = new DirectoryInfo(startDir);
            for (int depth = 0; depth < 7 && cur != null; depth++)
            {
                string candidate = System.IO.Path.Combine(cur.FullName, "tools", "robrun-trainer");
                if (Directory.Exists(candidate))
                    return System.IO.Path.Combine(candidate, "dataset", "raw");
                cur = cur.Parent;
            }
            return null;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.D1 or Key.NumPad1: _activeClassId = 0; UpdateClassButtonStyles(); e.Handled = true; break;
                case Key.D2 or Key.NumPad2: _activeClassId = 1; UpdateClassButtonStyles(); e.Handled = true; break;
                case Key.D3 or Key.NumPad3: _activeClassId = 2; UpdateClassButtonStyles(); e.Handled = true; break;
                case Key.Z: UndoBox_Click(sender, e); e.Handled = true; break;
                case Key.C: ClearBoxes_Click(sender, e); e.Handled = true; break;
                case Key.Delete: DeleteImage_Click(sender, e); e.Handled = true; break;
                case Key.A or Key.Left: Prev_Click(sender, e); e.Handled = true; break;
                case Key.Enter or Key.D or Key.Right or Key.Space: SaveNext_Click(sender, e); e.Handled = true; break;
                case Key.Escape: SaveCurrentLabels(); Close(); e.Handled = true; break;
            }
        }
    }
}
