namespace Korvus.Class
{

    public static class PropertyChanger
    {

        public static void PostNewFOVSize(double newsize) => ReceiveFOVSize?.Invoke(newsize);

        public static Action<double>? ReceiveFOVSize { private get; set; } = null;

        public static void PostColor(System.Windows.Media.Color newcolor) => ReceiveColor?.Invoke(newcolor);

        public static Action<System.Windows.Media.Color>? ReceiveColor { private get; set; } = null;

        public static void PostDPColor(System.Windows.Media.Color newcolor) => ReceiveDPColor?.Invoke(newcolor);

        public static Action<System.Windows.Media.Color>? ReceiveDPColor { private get; set; } = null;

        public static void PostDPFontSize(int newint) => ReceiveDPFontSize?.Invoke(newint);

        public static Action<int>? ReceiveDPFontSize { private get; set; } = null;

        public static void PostDPWCornerRadius(int newint) => ReceiveDPWCornerRadius?.Invoke(newint);

        public static Action<int>? ReceiveDPWCornerRadius { private get; set; } = null;

        public static void PostDPWBorderThickness(double newdouble) => ReceiveDPWBorderThickness?.Invoke(newdouble);

        public static Action<double>? ReceiveDPWBorderThickness { private get; set; } = null;

        public static void PostDPWOpacity(double newdouble) => ReceiveDPWOpacity?.Invoke(newdouble);

        public static Action<double>? ReceiveDPWOpacity { private get; set; } = null;

        public static void PostNewConfig(string path, bool load) => ReceiveNewConfig?.Invoke(path, load);

        public static Action<string, bool>? ReceiveNewConfig { private get; set; } = null;
    }
}