using Other;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using LogLevel = Other.LogManager.LogLevel;

namespace MouseMovementLibraries.InterceptionSupport
{
    /// <summary>
    /// Mouse backend backed by the Interception kernel driver (interception.dll).
    /// Physical mouse strokes are intercepted, merged with the queued macro delta
    /// (aim assist / recoil) and re-emitted as a single relative movement stroke,
    /// so the OS and the game see one continuous physical-device stream.
    /// Requires the Interception driver installed and interception.dll (x64) next to
    /// Korvus.exe, in bin\ or in System32.
    /// </summary>
    internal static class InterceptionMouseManager
    {
        // interception.h: INTERCEPTION_MOUSE(i) = INTERCEPTION_MAX_KEYBOARD + i + 1 = 10 + i + 1
        // => first mouse device = 11 (0xB), last = 20 (0x14). Keyboard devices are 1..10.
        private const int MouseDeviceFirst = 0xB;
        private const int MouseDeviceLast = 0x14;

        // interception.h: INTERCEPTION_FILTER_MOUSE_ALL = 0xFFFF
        private const ushort FilterMouseAll = 0xFFFF;
        private const ushort MouseMoveAbsoluteFlag = 0x0001;
        private const ushort MouseLeftButtonDownState = 0x0001;
        private const ushort MouseLeftButtonUpState = 0x0002;

        private const int PollTimeoutMs = 2;

        [StructLayout(LayoutKind.Explicit, Size = 20)]
        private struct InterceptionMouseStroke
        {
            [FieldOffset(0)] public ushort state;
            [FieldOffset(2)] public ushort flags;
            [FieldOffset(4)] public short rolling;
            [FieldOffset(8)] public int x;
            [FieldOffset(12)] public int y;
            [FieldOffset(16)] public uint information;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InterceptionPredicate(int device);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr interception_create_context();

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void interception_destroy_context(IntPtr context);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void interception_set_filter(IntPtr context, IntPtr predicate, ushort filter);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int interception_wait_with_timeout(IntPtr context, uint milliseconds);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int interception_receive(IntPtr context, int device, ref InterceptionMouseStroke stroke, uint nstroke);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int interception_send(IntPtr context, int device, ref InterceptionMouseStroke stroke, uint nstroke);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern uint interception_get_hardware_id(IntPtr context, int device, IntPtr hardwareIdBuffer, uint bufferSize);

        [DllImport("interception.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ushort interception_get_filter(IntPtr context, int device);

        private static readonly InterceptionPredicate MousePredicate = IsMouseDevice;
        private static readonly IntPtr MousePredicatePtr = Marshal.GetFunctionPointerForDelegate(MousePredicate);

        private static readonly object Gate = new();
        private static IntPtr _context;
        private static volatile bool _connected;
        private static Thread? _worker;
        private static volatile bool _running;
        private static volatile int _lastMouseDevice = -1;
        private static bool _resolverInstalled;

        // Macro deltas (aim assist / recoil) written from the aim thread and drained by the intercept thread.
        private static int _macroX;
        private static int _macroY;
        private static int _pendingLeftDown;
        private static int _pendingLeftUp;

        static InterceptionMouseManager()
        {
            InstallDllResolver();
        }

        private static void InstallDllResolver()
        {
            if (_resolverInstalled)
                return;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(InterceptionMouseManager).Assembly, ResolveInterceptionDll);
                _resolverInstalled = true;
            }
            catch
            {
                // Resolver é opcional: o carregamento padrão (pasta do exe / System32) continua valendo.
            }
        }

        private static IntPtr ResolveInterceptionDll(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (!string.Equals(libraryName, "interception.dll", StringComparison.OrdinalIgnoreCase))
                return IntPtr.Zero;

            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "interception.dll"),
                Path.Combine(baseDir, "bin", "interception.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "interception.dll"),
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
                    return handle;
            }

            return IntPtr.Zero;
        }

        private static int FindActiveMouseDevice(IntPtr context)
        {
            IntPtr buffer = Marshal.AllocHGlobal(1024);
            try
            {
                for (int device = MouseDeviceFirst; device <= MouseDeviceLast; device++)
                {
                    if (interception_get_hardware_id(context, device, buffer, 1024) > 0)
                        return device;
                }
            }
            catch
            {
                // probe é apenas otimização
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return -1;
        }

        private static int IsMouseDevice(int device) =>
            device >= MouseDeviceFirst && device <= MouseDeviceLast ? 1 : 0;

        public static bool IsAvailable => _connected;

        public static bool Connect()
        {
            lock (Gate)
            {
                if (_context != IntPtr.Zero)
                    return true;

                try
                {
                    IntPtr context = interception_create_context();
                    if (context == IntPtr.Zero)
                    {
                        LogManager.Log(LogLevel.Error,
                            "Interception: driver não respondeu. Instale o Interception (install-interception.exe /install) e reinicie o PC.",
                            true, 7000);
                        return false;
                    }

                    interception_set_filter(context, MousePredicatePtr, FilterMouseAll);

                    _context = context;
                    _connected = true;
                    _running = true;

                    // Seed the output device with a physically present mouse so macro-only moves
                    // (aim assist without hand movement) work before the first captured stroke.
                    int activeMouse = FindActiveMouseDevice(context);
                    _lastMouseDevice = activeMouse;

                    if (activeMouse >= 0)
                    {
                        ushort applied = interception_get_filter(context, activeMouse);
                        LogManager.Log(LogLevel.Info,
                            $"Interception ativo: mouse device {activeMouse}, filtro 0x{applied:X4} — movimento físico + macro combinados em um único evento.",
                            true, 3500);
                    }
                    else
                    {
                        LogManager.Log(LogLevel.Warning,
                            "Interception ativo, mas nenhum mouse físico respondeu ainda; o primeiro evento físico define o device.",
                            true, 5000);
                    }

                    Interlocked.Exchange(ref _macroX, 0);
                    Interlocked.Exchange(ref _macroY, 0);
                    Interlocked.Exchange(ref _pendingLeftDown, 0);
                    Interlocked.Exchange(ref _pendingLeftUp, 0);

                    _worker = new Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Name = "KorvusInterceptionMouse",
                        Priority = ThreadPriority.Highest
                    };
                    _worker.Start();

                    return true;
                }
                catch (DllNotFoundException)
                {
                    LogManager.Log(LogLevel.Error,
                        "Interception: interception.dll (x64) não encontrada. Coloque a DLL ao lado do Korvus.exe, em bin\\ ou no System32.",
                        true, 8000);
                    return false;
                }
                catch (BadImageFormatException)
                {
                    LogManager.Log(LogLevel.Error,
                        "Interception: interception.dll precisa ser a versão 64 bits.",
                        true, 7000);
                    return false;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Interception falhou ao conectar: {ex.Message}", true, 6000);
                    return false;
                }
            }
        }

        public static void Dispose()
        {
            lock (Gate)
            {
                if (_context == IntPtr.Zero)
                    return;

                _connected = false;
                _running = false;
                try { _worker?.Join(1500); } catch { }
                _worker = null;

                try { interception_destroy_context(_context); } catch { }
                _context = IntPtr.Zero;
                _lastMouseDevice = -1;
                Interlocked.Exchange(ref _macroX, 0);
                Interlocked.Exchange(ref _macroY, 0);
                Interlocked.Exchange(ref _pendingLeftDown, 0);
                Interlocked.Exchange(ref _pendingLeftUp, 0);
            }
        }

        /// <summary>Enfileira o delta do macro (aim assist / recoil) para ser somado ao próximo movimento físico.</summary>
        public static bool SendMove(int dx, int dy)
        {
            if (!_connected)
                return false;

            if (dx != 0) Interlocked.Add(ref _macroX, dx);
            if (dy != 0) Interlocked.Add(ref _macroY, dy);
            return true;
        }

        /// <summary>Enfileira um clique esquerdo sintético enviado pelo mesmo device físico.</summary>
        public static bool SendClick(bool down)
        {
            if (!_connected)
                return false;

            if (down) Interlocked.Increment(ref _pendingLeftDown);
            else Interlocked.Increment(ref _pendingLeftUp);
            return true;
        }

        private static void WorkerLoop()
        {
            while (_running)
            {
                IntPtr context = _context;
                if (context == IntPtr.Zero)
                    break;

                int device = interception_wait_with_timeout(context, PollTimeoutMs);
                if (device >= MouseDeviceFirst && device <= MouseDeviceLast)
                {
                    _lastMouseDevice = device;
                    var stroke = new InterceptionMouseStroke();
                    if (interception_receive(context, device, ref stroke, 1) > 0)
                    {
                        FlushPendingClicks(context, device);
                        HandleStroke(context, device, ref stroke);
                        continue;
                    }
                }

                int fallbackDevice = _lastMouseDevice;
                if (fallbackDevice >= MouseDeviceFirst && fallbackDevice <= MouseDeviceLast)
                {
                    FlushPendingClicks(context, fallbackDevice);
                    FlushMacroMovement(context, fallbackDevice);
                }
            }
        }

        private static void HandleStroke(IntPtr context, int device, ref InterceptionMouseStroke stroke)
        {
            bool isRelativeMove = stroke.state == 0 && stroke.rolling == 0 && (stroke.flags & MouseMoveAbsoluteFlag) == 0;

            if (!isRelativeMove)
            {
                // Botão/roda/absoluto: passa intacto (depois de escoar macro pendente para preservar ordem).
                FlushMacroMovement(context, device);
                interception_send(context, device, ref stroke, 1);
                return;
            }

            int macroX = Interlocked.Exchange(ref _macroX, 0);
            int macroY = Interlocked.Exchange(ref _macroY, 0);
            int totalX = stroke.x + macroX;
            int totalY = stroke.y + macroY;
            if (totalX == 0 && totalY == 0)
                return;

            var combined = new InterceptionMouseStroke
            {
                x = totalX,
                y = totalY
            };
            interception_send(context, device, ref combined, 1);
        }

        private static void FlushMacroMovement(IntPtr context, int device)
        {
            int macroX = Interlocked.Exchange(ref _macroX, 0);
            int macroY = Interlocked.Exchange(ref _macroY, 0);
            if (macroX == 0 && macroY == 0)
                return;

            var stroke = new InterceptionMouseStroke { x = macroX, y = macroY };
            interception_send(context, device, ref stroke, 1);
        }

        private static void FlushPendingClicks(IntPtr context, int device)
        {
            int downs = Interlocked.Exchange(ref _pendingLeftDown, 0);
            int ups = Interlocked.Exchange(ref _pendingLeftUp, 0);
            while (downs > 0 || ups > 0)
            {
                if (downs > 0)
                {
                    var s = new InterceptionMouseStroke { state = MouseLeftButtonDownState };
                    interception_send(context, device, ref s, 1);
                    downs--;
                }

                if (ups > 0)
                {
                    var s = new InterceptionMouseStroke { state = MouseLeftButtonUpState };
                    interception_send(context, device, ref s, 1);
                    ups--;
                }
            }
        }
    }
}
