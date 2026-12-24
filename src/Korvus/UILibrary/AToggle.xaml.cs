using Korvus.Theme;
using Korvus.Class;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Korvus.UILibrary
{

    public partial class AToggle : System.Windows.Controls.UserControl
    {
        private static readonly Color DisableColor = Colors.White;

        private static readonly Color AccentColor = Color.FromRgb(239, 68, 68);
        private static readonly Color TrackOffColor = Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF);
        private static readonly TimeSpan AnimationDuration = TimeSpan.FromMilliseconds(500);
        private bool _isEnabled = false;

        public AToggle(string Text, string? tooltip = null)
        {
            InitializeComponent();
            ToggleTitle.Content = Text;

            if (!string.IsNullOrEmpty(tooltip))
            {
                var tt = new System.Windows.Controls.ToolTip { Content = tooltip };
                if (TryFindResource("Tooltip") is Style style)
                    tt.Style = style;
                ToolTip = tt;
            }

            ThemeManager.ThemeChanged += OnThemeChanged;

            this.Loaded += (s, e) => RefreshThemeColors();

            this.Unloaded += (s, e) => ThemeManager.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(object? sender, Color newThemeColor)
        {
            Application.Current.Dispatcher.BeginInvoke(() => RefreshThemeColors());
        }

        private void RefreshThemeColors()
        {

            SwitchBorder.BorderBrush = new SolidColorBrush(_isEnabled ? AccentColor : TrackOffColor);

            if (_isEnabled)
            {
                SwitchMoving.Background = new SolidColorBrush(AccentColor);
            }
        }

        private Color GetCurrentColor()
        {
            return SwitchMoving.Background is SolidColorBrush brush ? brush.Color : DisableColor;
        }

        public void EnableSwitch()
        {
            _isEnabled = true;

            SwitchBorder.BorderBrush = new SolidColorBrush(AccentColor);
            SetColorAnimation(GetCurrentColor(), AccentColor, AnimationDuration);
            Animator.ObjectShift(AnimationDuration, SwitchMoving, SwitchMoving.Margin, new Thickness(0, 0, -1, 0));
        }

        public void DisableSwitch()
        {
            _isEnabled = false;

            SwitchBorder.BorderBrush = new SolidColorBrush(TrackOffColor);
            SetColorAnimation(GetCurrentColor(), DisableColor, AnimationDuration);
            Animator.ObjectShift(AnimationDuration, SwitchMoving, SwitchMoving.Margin, new Thickness(0, 0, 16, 0));
        }

        private void SetColorAnimation(Color fromColor, Color toColor, TimeSpan duration)
        {
            ColorAnimation animation = new ColorAnimation(fromColor, toColor, duration);
            SwitchMoving.Background = new SolidColorBrush(fromColor);
            SwitchMoving.Background.BeginAnimation(SolidColorBrush.ColorProperty, animation);
        }
    }
}