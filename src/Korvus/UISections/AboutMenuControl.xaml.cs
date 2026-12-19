using Korvus.Theme;
using Other;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Korvus.Controls
{
    public partial class AboutMenuControl : UserControl
    {
        private MainWindow? _mainWindow;
        private bool _isInitialized;

        private Brush? _themeColor;
        private FontFamily? _fontFamily;

        public ScrollViewer AboutMenuScrollViewer => AboutMenu;

        public AboutMenuControl()
        {
            InitializeComponent();
        }

        public void Initialize(MainWindow mainWindow)
        {
            if (_isInitialized) return;

            _mainWindow = mainWindow;
            _isInitialized = true;

            _themeColor = new SolidColorBrush(ThemeManager.ThemeColor);
            _fontFamily = Application.Current.TryFindResource("Atkinson Hyperlegible") as FontFamily
                ?? new FontFamily("Segoe UI");
        }

        private void VersionBorder_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try
            {
                var version = AboutDesc.Content?.ToString()?.TrimStart('v') ?? "1.0.0";
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/DanielFSDev/KORVUS-IA",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        private void DiscordBorder_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://github.com/DanielFSDev/KORVUS-IA/issues",
                    UseShellExecute = true
                });
            }
            catch { }
        }
    }
}
