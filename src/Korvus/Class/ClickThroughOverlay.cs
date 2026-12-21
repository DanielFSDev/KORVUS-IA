using System.Runtime.InteropServices;

namespace Korvus.Class
{

    internal class ClickThroughOverlay
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        private static readonly object ExcludedLock = new();
        private static readonly HashSet<IntPtr> AlwaysExcludedOverlays = new();

        [DllImport("user32.dll")]
        public static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        public static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint dwAffinity);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr newStyle);

        private static IntPtr GetWindowLongAuto(IntPtr hwnd, int index) =>
            IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong(hwnd, index));

        private static void SetWindowLongAuto(IntPtr hwnd, int index, IntPtr newStyle)
        {
            if (IntPtr.Size == 8)
                SetWindowLongPtr64(hwnd, index, newStyle);
            else
                SetWindowLong(hwnd, index, newStyle.ToInt32());
        }

        public static void MakeClickThrough(IntPtr hwnd, bool excludeFromCapture = true)
        {
            if (hwnd == IntPtr.Zero) return;

            long exStyle = GetWindowLongAuto(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongAuto(hwnd, GWL_EXSTYLE, new IntPtr(exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));

            if (excludeFromCapture)
            {
                ExcludeFromCapture(hwnd);
            }
        }

        public static void SetInteractiveOverlay(IntPtr hwnd, bool interactive, bool excludeFromCapture = true)
        {
            if (hwnd == IntPtr.Zero) return;

            long exStyle = GetWindowLongAuto(hwnd, GWL_EXSTYLE).ToInt64();
            if (interactive)
            {
                exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~(WS_EX_TRANSPARENT | WS_EX_NOACTIVATE);
            }
            else
            {
                exStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            }
            SetWindowLongAuto(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

            if (excludeFromCapture)
            {
                ExcludeFromCapture(hwnd);
            }
        }

        public static void ExcludeFromCapture(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE);
                lock (ExcludedLock)
                {
                    AlwaysExcludedOverlays.Add(hwnd);
                }
            }
            catch
            {
            }
        }

        public static bool IsAlwaysExcludedOverlay(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            lock (ExcludedLock)
            {
                return AlwaysExcludedOverlays.Contains(hwnd);
            }
        }

        public static void UnregisterOverlay(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            lock (ExcludedLock)
            {
                AlwaysExcludedOverlays.Remove(hwnd);
            }
        }
    }
}