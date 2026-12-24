using Korvus.Class;
using Korvus.Theme;
using Class;
using Other;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using MessageBox = System.Windows.MessageBox;

namespace Visuality
{

    public partial class ConfigSaver : Window
    {
        private static Color DisableColor = (Color)ColorConverter.ConvertFromString("#FFFFFFFF");
        private static TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(500);

        private Color EnableColor => ThemeManager.ThemeColor;
        private Color ThemeGradientColor => ThemeManager.ThemeColorDark;

        public void SetColorAnimation(Color fromColor, Color toColor, TimeSpan duration)
        {
            ColorAnimation animation = new ColorAnimation(fromColor, toColor, duration);
            SwitchMoving.Background.BeginAnimation(SolidColorBrush.ColorProperty, animation);
        }

        private string ExtraStrings = string.Empty;

        public ConfigSaver()
        {
            InitializeComponent();

            ThemeManager.TrackWindow(this);

            UpdateThemeColors();

            ThemeManager.RegisterElement(this);
            ThemeManager.ThemeChanged += OnThemeChanged;
        }

        private void OnThemeChanged(object? sender, Color newColor)
        {
            Dispatcher.Invoke(() =>
            {
                UpdateThemeColors();
            });
        }

        private void UpdateThemeColors()
        {

            ThemeGradientStop.Color = ThemeGradientColor;

            if (ExtraStrings != string.Empty)
            {
                SetColorAnimation((Color)SwitchMoving.Background.GetValue(SolidColorBrush.ColorProperty), EnableColor, TimeSpan.Zero);
            }
        }
        private void WriteJSON(string configName)
        {
            bool saved = SaveDictionary.WriteJSON(Dictionary.sliderSettings
                                    .Concat(Dictionary.dropdownState)
                                    .Where(kvp => kvp.Key != "Screen Capture Method")
                                    .GroupBy(kvp => kvp.Key)
                                    .ToDictionary(g => g.Key, g => g
                                    .First().Value), $"bin\\configs\\{configName}.cfg", RecommendedModelNameTextBox.Text, ExtraStrings);
            if (!saved)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Não foi possível salvar a config '{configName}'.", true);
                return;
            }

            LogManager.Log(LogManager.LogLevel.Info, $"Config has been saved to bin/configs.", true);
            Close();
        }

        private void DownloadableModelChecker_Click(object sender, RoutedEventArgs e)
        {
            if (ExtraStrings == string.Empty)
            {
                ExtraStrings = " (Found in Downloadable Model menu)";
                SetColorAnimation((Color)SwitchMoving.Background.GetValue(SolidColorBrush.ColorProperty), EnableColor, AnimationDuration);
                Animator.ObjectShift(AnimationDuration, SwitchMoving, SwitchMoving.Margin, new Thickness(0, 0, -1, 0));
            }
            else
            {
                ExtraStrings = "";
                SetColorAnimation((Color)SwitchMoving.Background.GetValue(SolidColorBrush.ColorProperty), DisableColor, AnimationDuration);
                Animator.ObjectShift(AnimationDuration, SwitchMoving, SwitchMoving.Margin, new Thickness(0, 0, 16, 0));
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            string configName = ConfigNameTextbox.Text.Trim();
            if (!SaveDictionary.IsValidConfigName(configName))
            {
                MessageBox.Show("Nome inválido. Use um nome sem os caracteres \\ / : * ? \" < > |",
                    $"{Title} - Configuration Saver", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!File.Exists($"bin/configs/{configName}.cfg") ||
                MessageBox.Show("A config already exists with the same name, would you like to overwrite it?",
                    $"{Title} - Configuration Saver", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            {
                WriteJSON(configName);
            }
        }

        protected override void OnClosed(EventArgs e)
        {

            ThemeManager.ThemeChanged -= OnThemeChanged;
            ThemeManager.UnregisterElement(this);
            base.OnClosed(e);
        }

        #region Window Controls

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Border_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DragMove();
        }

        private double currentGradientAngle = 0;

        private void Main_Background_Gradient(object sender, MouseEventArgs e)
        {
            if (Dictionary.toggleState["Mouse Background Effect"])
            {
                var CurrentMousePos = WinAPICaller.GetCursorPosition();
                var translatedMousePos = PointFromScreen(new Point(CurrentMousePos.X, CurrentMousePos.Y));
                double targetAngle = Math.Atan2(translatedMousePos.Y - (MainBorder.ActualHeight * 0.5), translatedMousePos.X - (MainBorder.ActualWidth * 0.5)) * (180 / Math.PI);

                double angleDifference = (targetAngle - currentGradientAngle + 360) % 360;
                if (angleDifference > 180)
                {
                    angleDifference -= 360;
                }

                angleDifference = Math.Max(Math.Min(angleDifference, 1), -1);
                currentGradientAngle = (currentGradientAngle + angleDifference + 360) % 360;
                RotaryGradient.Angle = currentGradientAngle;
            }
        }

        #endregion Window Controls
    }
}