using Korvus.Class;

namespace Korvus.UILibrary
{

    public partial class ATitle : System.Windows.Controls.UserControl
    {
        public ATitle(string Text, bool MinimizableMenu = false, string? stateKey = null)
        {
            InitializeComponent();

            string key = stateKey ?? Text;

            LabelTitle.Content = Text;

            if (MinimizableMenu)
            {
                Minimize.Visibility = System.Windows.Visibility.Visible;
                switch (Dictionary.minimizeState[key])
                {
                    case false:
                        Minimize.Content = "\xE921";
                        break;

                    case true:
                        Minimize.Content = "\xE710";
                        break;
                }
            }

            Minimize.Click += (s, e) =>
            {
                switch (Dictionary.minimizeState[key])
                {
                    case false:
                        Minimize.Content = "\xE710";
                        break;

                    case true:
                        Minimize.Content = "\xE921";
                        break;
                }

                Dictionary.minimizeState[key] = !Dictionary.minimizeState[key];
            };
        }
    }
}