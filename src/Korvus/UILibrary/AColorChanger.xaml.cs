namespace Korvus.UILibrary
{

    public partial class AColorChanger : System.Windows.Controls.UserControl
    {
        public AColorChanger(string title)
        {
            InitializeComponent();
            ColorChangerTitle.Content = title;
        }
    }
}