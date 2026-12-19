using Korvus.Theme;
using System.Windows.Controls;
using System.Windows.Input;

namespace Korvus.UILibrary
{

    public partial class ASlider : UserControl
    {
        private readonly string _notifierText;
        private Func<double, string>? _valueFormatter;

        public ASlider(string Text, string NotifierText, double ButtonSteps, string? tooltip = null)
        {
            InitializeComponent();

            _notifierText = NotifierText;
            SliderTitle.Content = Text;

            if (!string.IsNullOrEmpty(tooltip))
            {
                var tt = new System.Windows.Controls.ToolTip { Content = tooltip };
                if (TryFindResource("Tooltip") is System.Windows.Style style)
                    tt.Style = style;
                ToolTip = tt;
            }

            Slider.ValueChanged += (s, e) =>
            {
                UpdateNotifier();
            };

            SubtractOne.Click += (s, e) => UpdateSliderValue(-ButtonSteps);
            AddOne.Click += (s, e) => UpdateSliderValue(ButtonSteps);

            Loaded += (s, e) =>
            {
                ThemeManager.RegisterElement(SubtractOne);
                ThemeManager.RegisterElement(AddOne);
            };
        }

        private void UpdateSliderValue(double change)
        {
            Slider.Value = Math.Round(Slider.Value + change, 2);
        }

        public void SetValueFormatter(Func<double, string> valueFormatter)
        {
            _valueFormatter = valueFormatter;
            UpdateNotifier();
        }

        private void UpdateNotifier()
        {
            AdjustNotifier.Content = _valueFormatter?.Invoke(Slider.Value) ?? $"{Slider.Value:F2} {_notifierText}";
        }

    }
}
