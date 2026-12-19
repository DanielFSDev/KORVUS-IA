using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Class
{
    public partial class WinAPICaller
    {
        #region Variables

        public static float scalingFactorX;
        public static float scalingFactorY;

        public static int ScreenWidth = Screen.PrimaryScreen!.Bounds.Width;
        public static int ScreenHeight = Screen.PrimaryScreen!.Bounds.Height;

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        static WinAPICaller()
        {
            try
            {
                uint sysDpi = GetDpiForSystem();
                if (sysDpi >= 96)
                {
                    scalingFactorX = sysDpi / 96f;
                    scalingFactorY = sysDpi / 96f;
                    return;
                }
            }
            catch
            {
            }

            using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
            scalingFactorX = graphics.DpiX / 96f;
            scalingFactorY = graphics.DpiY / 96f;
        }

        #endregion Variables

        #region P/Invoke signatures

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT lpPoint);

        #endregion P/Invoke signatures

        #region Structures

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        #endregion Structures

        #region Functions

        public static System.Drawing.Point GetCursorPosition()
        {
            if (GetCursorPos(out POINT lpPoint))
            {
                return new System.Drawing.Point(lpPoint.X, lpPoint.Y);
            }
            else
            {
                throw new Exception("Failed to get cursor position.");
            }
        }

        #endregion Functions
    }
}