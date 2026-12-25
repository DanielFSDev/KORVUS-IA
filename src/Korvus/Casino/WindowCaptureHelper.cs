using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Korvus.Casino
{
    public sealed record CapturedWindowFrame(
        IntPtr Hwnd,
        int Left,
        int Top,
        int Width,
        int Height,
        byte[] BgraPixels,
        string WindowTitle);

    internal static class WindowCaptureHelper
    {
        private const uint DESKTOP_READOBJECTS = 0x0001;
        private const uint DESKTOP_ENUMERATE = 0x0040;
        private const uint PW_RENDERFULLCONTENT = 0x00000002;
        private const uint BI_RGB = 0;
        private const uint DIB_RGB_COLORS = 0;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
            public uint[] bmiColors;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenDesktopW(string lpszDesktop, uint dwFlags, bool fInherit, uint dwDesiredAccess);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseDesktop(IntPtr hDesktop);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDesktopWindows(IntPtr hDesktop, EnumWindowsProc lpfn, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(EnumWindowsProc lpfn, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        public static bool IsWindowInForeground(IntPtr hwnd) =>
            hwnd != IntPtr.Zero && GetForegroundWindow() == hwnd;

        public static IntPtr GetCurrentForegroundWindow() => GetForegroundWindow();

        public static (IntPtr Hwnd, int Left, int Top, int Width, int Height, string Title)? FindTargetWindow(
            string targetTitle, string? targetClass)
        {
            string titleNeedle = (targetTitle ?? string.Empty).Trim();
            string classNeedle = (targetClass ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(titleNeedle))
                return null;

            (IntPtr Hwnd, int Left, int Top, int Width, int Height, string Title)? exactClassMatch = null;
            (IntPtr Hwnd, int Left, int Top, int Width, int Height, string Title)? fallbackMatch = null;
            var titleBuf = new StringBuilder(256);
            var classBuf = new StringBuilder(256);

            bool Callback(IntPtr hwnd, IntPtr _)
            {
                if (!IsWindowVisible(hwnd))
                    return true;

                titleBuf.Clear();
                GetWindowTextW(hwnd, titleBuf, titleBuf.Capacity);
                string title = titleBuf.ToString().Trim();
                if (string.IsNullOrEmpty(title))
                    return true;

                bool exactTitle = string.Equals(title, titleNeedle, StringComparison.OrdinalIgnoreCase);
                bool partialTitle = !exactTitle && title.Contains(titleNeedle, StringComparison.OrdinalIgnoreCase);
                if (!exactTitle && !partialTitle)
                    return true;

                bool classMatches = string.IsNullOrEmpty(classNeedle);
                if (!classMatches)
                {
                    classBuf.Clear();
                    GetClassNameW(hwnd, classBuf, classBuf.Capacity);
                    string cls = classBuf.ToString().Trim();
                    classMatches = string.Equals(cls, classNeedle, StringComparison.OrdinalIgnoreCase);
                }

                if (!classMatches && !exactTitle)
                    return true;

                if (GetWindowRect(hwnd, out RECT rect))
                {
                    int w = rect.Right - rect.Left;
                    int h = rect.Bottom - rect.Top;
                    if (w > 200 && h > 200)
                    {
                        var candidate = (hwnd, rect.Left, rect.Top, w, h, title);
                        if (classMatches)
                        {
                            exactClassMatch = candidate;
                            return false;
                        }

                        fallbackMatch ??= candidate;
                    }
                }

                return true;
            }

            IntPtr hDesk = OpenDesktopW("Default", 0, false, DESKTOP_READOBJECTS | DESKTOP_ENUMERATE);
            if (hDesk != IntPtr.Zero)
            {
                try
                {
                    EnumDesktopWindows(hDesk, Callback, IntPtr.Zero);
                }
                finally
                {
                    CloseDesktop(hDesk);
                }
            }
            else
            {
                EnumWindows(Callback, IntPtr.Zero);
            }

            return exactClassMatch ?? fallbackMatch;
        }

        public static CapturedWindowFrame? CaptureWindow(string targetTitle, string? targetClass)
        {
            byte[]? ignored = null;
            return CaptureWindow(targetTitle, targetClass, ref ignored);
        }

        public static CapturedWindowFrame? CaptureWindow(string targetTitle, string? targetClass, ref byte[]? reuseBuffer)
        {
            var match = FindTargetWindow(targetTitle, targetClass);
            if (match == null)
                return null;

            var (hwnd, left, top, w, h, title) = match.Value;
            IntPtr hdcMem = CreateCompatibleDC(IntPtr.Zero);
            if (hdcMem == IntPtr.Zero)
                return null;

            try
            {
                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = w,
                        biHeight = -h, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = BI_RGB
                    },
                    bmiColors = new uint[3]
                };

                IntPtr hbmp = CreateDIBSection(hdcMem, ref bmi, DIB_RGB_COLORS, out IntPtr bits, IntPtr.Zero, 0);
                if (hbmp == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    if (hbmp != IntPtr.Zero)
                        DeleteObject(hbmp);
                    return null;
                }

                IntPtr oldObj = SelectObject(hdcMem, hbmp);
                try
                {
                    if (!PrintWindow(hwnd, hdcMem, PW_RENDERFULLCONTENT))
                    {
                        if (!PrintWindow(hwnd, hdcMem, 0))
                            return null;
                    }

                    int outLeft = left;
                    int outTop = top;
                    int outW = w;
                    int outH = h;
                    int offsetX = 0;
                    int offsetY = 0;

                    if (GetClientRect(hwnd, out RECT clientRect))
                    {
                        var clientOrigin = new POINT { X = 0, Y = 0 };
                        if (ClientToScreen(hwnd, ref clientOrigin))
                        {
                            int cw = clientRect.Right - clientRect.Left;
                            int ch = clientRect.Bottom - clientRect.Top;
                            int ox = clientOrigin.X - left;
                            int oy = clientOrigin.Y - top;
                            if (cw > 200 && ch > 200 && ox >= 0 && oy >= 0 && ox + cw <= w && oy + ch <= h)
                            {
                                outLeft = clientOrigin.X;
                                outTop = clientOrigin.Y;
                                outW = cw;
                                outH = ch;
                                offsetX = ox;
                                offsetY = oy;
                            }
                        }
                    }

                    int byteCount = outW * outH * 4;
                    if (reuseBuffer == null || reuseBuffer.Length != byteCount)
                    {
                        reuseBuffer = new byte[byteCount];
                    }

                    if (offsetX == 0 && offsetY == 0 && outW == w && outH == h)
                    {
                        Marshal.Copy(bits, reuseBuffer, 0, byteCount);
                    }
                    else
                    {
                        int srcStride = w * 4;
                        int dstStride = outW * 4;
                        for (int y = 0; y < outH; y++)
                        {
                            IntPtr srcRow = IntPtr.Add(bits, (offsetY + y) * srcStride + offsetX * 4);
                            Marshal.Copy(srcRow, reuseBuffer, y * dstStride, dstStride);
                        }
                    }

                    return new CapturedWindowFrame(hwnd, outLeft, outTop, outW, outH, reuseBuffer, title);
                }
                finally
                {
                    SelectObject(hdcMem, oldObj);
                    DeleteObject(hbmp);
                }
            }
            finally
            {
                DeleteDC(hdcMem);
            }
        }

        public static BitmapSource CreatePreviewBitmap(CapturedWindowFrame frame, int maxWidth = 420)
        {
            int dstW = Math.Min(frame.Width, maxWidth);
            int dstH = Math.Max(1, (int)Math.Round(frame.Height * (dstW / (double)frame.Width)));
            byte[] scaled = new byte[dstW * dstH * 4];

            double scaleX = frame.Width / (double)dstW;
            double scaleY = frame.Height / (double)dstH;
            int srcStride = frame.Width * 4;
            int dstStride = dstW * 4;

            for (int y = 0; y < dstH; y++)
            {
                int sy = Math.Min(frame.Height - 1, (int)(y * scaleY));
                int srcRow = sy * srcStride;
                int dstRow = y * dstStride;
                for (int x = 0; x < dstW; x++)
                {
                    int sx = Math.Min(frame.Width - 1, (int)(x * scaleX));
                    int si = srcRow + sx * 4;
                    int di = dstRow + x * 4;
                    scaled[di] = frame.BgraPixels[si];
                    scaled[di + 1] = frame.BgraPixels[si + 1];
                    scaled[di + 2] = frame.BgraPixels[si + 2];
                    scaled[di + 3] = 255;
                }
            }

            var bmp = BitmapSource.Create(dstW, dstH, 96, 96, PixelFormats.Bgra32, null, scaled, dstStride);
            bmp.Freeze();
            return bmp;
        }

        public static BitmapSource CreateCropBitmap(CapturedWindowFrame frame, int x0, int y0, int x1, int y1)
        {
            x0 = Math.Clamp(x0, 0, frame.Width - 1);
            y0 = Math.Clamp(y0, 0, frame.Height - 1);
            x1 = Math.Clamp(x1, x0 + 1, frame.Width);
            y1 = Math.Clamp(y1, y0 + 1, frame.Height);

            int cw = x1 - x0;
            int ch = y1 - y0;
            byte[] crop = new byte[cw * ch * 4];
            int srcStride = frame.Width * 4;
            int dstStride = cw * 4;

            for (int y = 0; y < ch; y++)
            {
                Buffer.BlockCopy(frame.BgraPixels, (y0 + y) * srcStride + x0 * 4, crop, y * dstStride, dstStride);
                for (int x = 0; x < cw; x++)
                    crop[y * dstStride + x * 4 + 3] = 255;
            }

            var bmp = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, crop, dstStride);
            bmp.Freeze();
            return bmp;
        }
    }
}
