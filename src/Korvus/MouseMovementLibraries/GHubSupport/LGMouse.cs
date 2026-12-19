using Korvus.MouseMovementLibraries.GHubSupport.dist;
using System.Runtime.InteropServices;

namespace Korvus.MouseMovementLibraries.GHubSupport
{
    internal class LGMouse
    {
        private static readonly object _deviceLock = new();
        private static nint Input = nint.Zero;
        private static Properties.IO_STATUS_BLOCK io = new();

        private static readonly int MouseIoSize = Marshal.SizeOf<Struct.MOUSE_IO>();

        private const int FILE_SYNCHRONOUS_IO_NONALERT = 0x00000020;
        private const int FILE_NON_DIRECTORY_FILE = 0x00000040;
        private const int FILE_ATTRIBUTE_NORMAL = 0x00000080;
        private const int SYNCHRONIZE = 0x00100000;
        private const int GENERIC_WRITE = 0x40000000;

        public static int Initialize(string name)
        {
            Properties.OBJECT_ATTRIBUTES Attributes = new(name, 0);
            int Status = WinAPI.NtCreateFile(out Input, GENERIC_WRITE | SYNCHRONIZE, ref Attributes, ref io, nint.Zero, FILE_ATTRIBUTE_NORMAL, 0, 3, FILE_NON_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT, nint.Zero, 0);
            Attributes.Dispose();
            if (Status < 0)
            {
                Input = nint.Zero;
            }
            return Status;
        }

        public static bool Open()
        {
            lock (_deviceLock)
            {
                return OpenCore();
            }
        }

        private static bool OpenCore()
        {
            if (Input != nint.Zero)
            {
                return true;
            }

            for (int num = 9; num >= 0; num--)
            {
                int Status = Initialize("\\??\\ROOT#SYSTEM#000" + num + "#{1abc05c0-c378-41b9-9cef-df1aba82b015}");
                if (Status >= 0 && Input != nint.Zero) return true;
            }

            Input = nint.Zero;
            return false;
        }

        public static void Close()
        {
            lock (_deviceLock)
            {
                CloseCore();
            }
        }

        private static void CloseCore()
        {
            if (Input != nint.Zero)
            {
                _ = WinAPI.ZwClose(Input);
                Input = nint.Zero;
            }
        }

        public static bool Call(Struct.MOUSE_IO buffer)
        {
            if (Input == nint.Zero)
                return false;

            Properties.IO_STATUS_BLOCK block = new();
            return 0 == WinAPI.NtDeviceIoControlFile(Input, nint.Zero, nint.Zero, nint.Zero, ref block, 0x2a2010, ref buffer, MouseIoSize, nint.Zero, 0);
        }

        public static bool Move(int button, int x, int y, int wheel)
        {
            lock (_deviceLock)
            {
                if (Input == nint.Zero && !OpenCore())
                {
                    return false;
                }

                sbyte moveX = (sbyte)Math.Clamp(x, -127, 127);
                sbyte moveY = (sbyte)Math.Clamp(y, -127, 127);

                var mouseIo = new Struct.MOUSE_IO
                {
                    Unk1 = 0,
                    Button = (byte)button,
                    X = unchecked((byte)moveX),
                    Y = unchecked((byte)moveY),
                    Wheel = (byte)wheel
                };

                if (Call(mouseIo))
                    return true;

                CloseCore();
                if (!OpenCore())
                {
                    return false;
                }

                if (Call(mouseIo))
                    return true;

                CloseCore();
                return false;
            }
        }
    }
}