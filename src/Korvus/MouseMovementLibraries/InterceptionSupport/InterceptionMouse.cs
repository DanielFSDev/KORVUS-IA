using Other;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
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
    ///
    /// Diagnostics: writes interception.log next to Korvus.exe (devices found, filter,
    /// stroke/macro/send counters every 5s). Ask for that file when troubleshooting.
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
        private const int SummaryIntervalMs = 5000;
        private const int PhysicalInputProbeDurationMs = 15000;
        private const string InterceptionZipUrl = "https://github.com/oblitum/Interception/releases/download/v1.0.1/Interception.zip";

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

        // ---- Diagnostics (interception.log next to Korvus.exe) ----
        private static readonly string DiagLogPath = Path.Combine(AppContext.BaseDirectory, "interception.log");
        private static readonly object DiagLock = new();
        private static long _diagMaxBytes = 2 * 1024 * 1024;

        // Counters touched by the worker thread only (plain fields OK).
        private static int _statPhysStrokes;
        private static int _statPhysButtonStrokes;
        private static long _statPhysDx;
        private static long _statPhysDy;
        private static int _statCombinedSends;
        private static int _statMacroFlushes;
        private static long _statMacroX;
        private static long _statMacroY;
        private static int _statSendFailures;
        private static int _statRecvFailures;
        private static int _statMacroDroppedNoDevice;
        private static long _physicalProbeDeadlineMs;
        private static int _probePhysicalStrokes;
        private static int _probeMovementStrokes;
        private static int _probeButtonStrokes;

        private static string _deviceSummary = "Interception não conectado.";
        private static IntPtr _lastPredicatePtr = IntPtr.Zero;
        public static string DeviceSummary => _deviceSummary;
        public static event Action? DevicesChanged;

        private static string DecodeHwid(IntPtr buffer, int len)
        {
            if (len >= 4 && Marshal.ReadByte(buffer, 1) == 0 && Marshal.ReadByte(buffer, 3) == 0)
                return Marshal.PtrToStringUni(buffer, len / 2)?.Trim('\0') ?? "";
            return Marshal.PtrToStringAnsi(buffer, len)?.Trim('\0') ?? "";
        }

        private static string FirstHwidName(string hwid)
        {
            foreach (string part in hwid.Split('\0'))
            {
                string t = part.Trim();
                if (t.Length > 0)
                    return t;
            }
            return hwid.Trim();
        }

        private static string BuildDeviceSummary(IntPtr context)
        {
            var lines = new List<string>();
            var empties = new List<string>();

            IntPtr buffer = Marshal.AllocHGlobal(1024);
            try
            {
                int activeMouse = _lastMouseDevice;
                for (int device = 1; device <= 20; device++)
                {
                    bool mouse = device >= MouseDeviceFirst;
                    uint size = interception_get_hardware_id(context, device, buffer, 1024);
                    if (size > 0)
                    {
                        int len = (int)Math.Min(size, 512u);
                        string name = FirstHwidName(DecodeHwid(buffer, len));
                        string used = mouse && device == activeMouse ? " [em uso]" : "";
                        lines.Add($"{(mouse ? "Mouse" : "Teclado")} {device}: {name}{used}");
                    }
                    else
                    {
                        empties.Add((mouse ? "M" : "K") + device);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            var sb = new StringBuilder();
            if (lines.Count == 0)
                sb.Append("nenhum device conectado");
            else
                sb.Append(string.Join("  |  ", lines));
            if (empties.Count > 0)
                sb.Append($"  [vazios: {string.Join(",", empties)}]");
            return sb.ToString();
        }

        private static void RefreshDeviceSummary(IntPtr context)
        {
            string summary = BuildDeviceSummary(context);
            if (string.Equals(summary, _deviceSummary, StringComparison.Ordinal))
                return;
            _deviceSummary = summary;
            try { DevicesChanged?.Invoke(); } catch { }
        }

        private static void Diag(string message)
        {
            try
            {
                lock (DiagLock)
                {
                    if (File.Exists(DiagLogPath) && new FileInfo(DiagLogPath).Length > _diagMaxBytes)
                    {
                        string old = DiagLogPath + ".old";
                        try { File.Delete(old); } catch { }
                        try { File.Move(DiagLogPath, old); } catch { }
                    }
                    File.AppendAllText(DiagLogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
                }
            }
            catch
            {
                // logging best-effort
            }

            // Espelha SEMPRE no debug.txt (mesmo arquivo que o usuário já envia), mesmo com Debug Mode desligado.
            try
            {
                LogManager.WriteDebugLine(LogLevel.Info, $"[INTERCEPTION] {message}");
            }
            catch
            {
            }
        }

        static InterceptionMouseManager()
        {
            InstallDllResolver();
            try
            {
                // Garante limpeza do filtro mesmo em encerramentos fora do fluxo normal do WPF.
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    try { Dispose(); } catch { }
                };
            }
            catch
            {
            }
        }

        private static void InstallDllResolver()
        {
            if (_resolverInstalled)
                return;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(InterceptionMouseManager).Assembly, ResolveInterceptionDll);
                _resolverInstalled = true;
                Diag("dll resolver instalado");
            }
            catch (Exception ex)
            {
                // Resolver é opcional: o carregamento padrão (pasta do exe / System32) continua valendo.
                Diag($"dll resolver NAO instalado: {ex.Message}");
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
                {
                    Diag($"dll carregada: {candidate}");
                    return handle;
                }
            }

            Diag("interception.dll NAO encontrada (pasta do exe, bin\\ e System32)");
            return IntPtr.Zero;
        }

        private static bool HasInterceptionDll()
        {
            string baseDir = AppContext.BaseDirectory;
            return File.Exists(Path.Combine(baseDir, "interception.dll"))
                || File.Exists(Path.Combine(baseDir, "bin", "interception.dll"))
                || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "interception.dll"));
        }

        private static string DownloadInterceptionZip()
        {
            string tempZip = Path.Combine(Path.GetTempPath(), "korvus_interception_v1.0.1.zip");
            if (File.Exists(tempZip) && new FileInfo(tempZip).Length > 100_000)
                return tempZip;

            Diag($"baixando {InterceptionZipUrl}");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KorvusIA/1.0");
            byte[] data = http.GetByteArrayAsync(InterceptionZipUrl).GetAwaiter().GetResult();
            File.WriteAllBytes(tempZip, data);
            Diag($"zip baixado: {data.Length} bytes -> {tempZip}");
            return tempZip;
        }

        private static bool TryExtractZipEntry(string zipPath, string entrySuffix, string destPath)
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry? entry = archive.Entries.FirstOrDefault(e =>
                e.FullName.Replace('\\', '/').EndsWith(entrySuffix, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return false;

            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            entry.ExtractToFile(destPath, overwrite: true);
            return true;
        }

        private static bool EnsureInterceptionDll(string reason)
        {
            string dest = Path.Combine(AppContext.BaseDirectory, "interception.dll");
            try
            {
                Diag($"interception.dll ausente ({reason}); baixando release oficial v1.0.1...");
                string zip = DownloadInterceptionZip();
                string archEntry = Environment.Is64BitProcess ? "library/x64/interception.dll" : "library/x86/interception.dll";
                bool ok = TryExtractZipEntry(zip, archEntry, dest);
                Diag(ok ? $"dll {(Environment.Is64BitProcess ? "x64" : "x86")} extraida para {dest}" : $"entrada {archEntry} nao encontrada no zip");
                return ok && File.Exists(dest);
            }
            catch (Exception ex)
            {
                Diag($"download/extract da dll falhou: {ex.Message}");
                return false;
            }
        }

        private static bool TryInstallInterceptionDriver()
        {
            try
            {
                string zip = DownloadInterceptionZip();
                string tempDir = Path.Combine(Path.GetTempPath(), "korvus_interception_install");
                Directory.CreateDirectory(tempDir);
                string installer = Path.Combine(tempDir, "install-interception.exe");
                if (!File.Exists(installer) || new FileInfo(installer).Length < 100_000)
                {
                    if (!TryExtractZipEntry(zip, "command line installer/install-interception.exe", installer))
                    {
                        Diag("installer nao encontrado no zip");
                        return false;
                    }
                }

                Diag($"executando install-interception.exe /install (elevado={Environment.IsPrivilegedProcess})");
                var psi = new ProcessStartInfo
                {
                    FileName = installer,
                    Arguments = "/install",
                    UseShellExecute = true,
                    Verb = Environment.IsPrivilegedProcess ? "" : "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    CreateNoWindow = true
                };
                using Process? proc = Process.Start(psi);
                if (proc == null)
                {
                    Diag("installer nao iniciou");
                    return false;
                }

                bool exited = proc.WaitForExit(60000);
                Diag($"installer terminou={exited} exit={(exited ? proc.ExitCode : -1)}");
                return exited && proc.ExitCode == 0;
            }
            catch (Exception ex)
            {
                Diag($"instalacao automatica do driver falhou: {ex.Message}");
                return false;
            }
        }

        private static IntPtr GetInterceptionDllHandle()
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "interception.dll"),
                Path.Combine(baseDir, "bin", "interception.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "interception.dll"),
                "interception.dll",
            };

            foreach (string candidate in candidates)
            {
                if (NativeLibrary.TryLoad(candidate, out IntPtr handle))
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
                    uint size = interception_get_hardware_id(context, device, buffer, 1024);
                    if (size > 0)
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

        private static void LogDeviceProbe(IntPtr context)
        {
            IntPtr buffer = Marshal.AllocHGlobal(1024);
            try
            {
                for (int device = MouseDeviceFirst; device <= MouseDeviceLast; device++)
                {
                    uint size = interception_get_hardware_id(context, device, buffer, 1024);
                    ushort filter = interception_get_filter(context, device);
                    if (size > 0)
                    {
                        int len = (int)Math.Min(size, 256u);
                        string hwid;
                        if (len >= 4 && Marshal.ReadByte(buffer, 1) == 0 && Marshal.ReadByte(buffer, 3) == 0)
                            hwid = Marshal.PtrToStringUni(buffer, len / 2)?.Trim('\0') ?? "";
                        else
                            hwid = Marshal.PtrToStringAnsi(buffer, len)?.Trim('\0') ?? "";
                        Diag($"device {device}: hwid len={size} '{hwid}' filtro=0x{filter:X4}");
                    }
                    else
                    {
                        Diag($"device {device}: ausente/vazio (filtro=0x{filter:X4})");
                    }
                }
            }
            catch (Exception ex)
            {
                Diag($"probe falhou: {ex.Message}");
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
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

                Assembly assembly = typeof(InterceptionMouseManager).Assembly;
                string build = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                    ?? assembly.GetName().Version?.ToString()
                    ?? "desconhecida";
                Diag($"=== CONNECT === exe={Environment.ProcessPath} elevado={Environment.IsPrivilegedProcess} os={Environment.OSVersion.VersionString} arquitetura={RuntimeInformation.ProcessArchitecture} build={build}");

                if (!Environment.IsPrivilegedProcess)
                {
                    const string message = "Interception não capturou entradas nesta execução sem elevação. Feche o Korvus e execute-o como administrador para usar esse método.";
                    Diag("conexao recusada: execute o Korvus como administrador para habilitar a captura Interception");
                    LogManager.Log(LogLevel.Error, message, true, 9000);
                    return false;
                }

                if (!HasInterceptionDll())
                {
                    if (!EnsureInterceptionDll("connect"))
                    {
                        Diag("falha: sem interception.dll e download automatico nao funcionou");
                        LogManager.Log(LogLevel.Error,
                            "Interception: interception.dll ausente e o download automático falhou. Baixe o Interception v1.0.1 e coloque interception.dll (x64) ao lado do Korvus.exe.",
                            true, 9000);
                        return false;
                    }
                }

                try
                {
                    IntPtr context = interception_create_context();
                    if (context == IntPtr.Zero)
                    {
                        Diag("create_context retornou 0; tentando instalar o driver automaticamente");
                        bool installed = TryInstallInterceptionDriver();
                        if (installed)
                        {
                            LogManager.Log(LogLevel.Warning,
                                "Interception: driver instalado automaticamente. REINICIE o PC e selecione Interception novamente.",
                                true, 9000);
                        }
                        else
                        {
                            LogManager.Log(LogLevel.Error,
                                "Interception: driver não respondeu e a instalação automática falhou. Rode install-interception.exe /install como admin e reinicie o PC.",
                                true, 9000);
                        }
                        return false;
                    }

                    Diag($"context ok 0x{context.ToInt64():X}");

                    // Prefer o predicado nativo exportado pela própria DLL (mesmo usado nos samples oficiais).
                    // Se o callback gerenciado falhar em algum cenário, o nativo ainda aplica o filtro.
                    IntPtr predicatePtr = MousePredicatePtr;
                    IntPtr dllHandle = GetInterceptionDllHandle();
                    if (dllHandle != IntPtr.Zero &&
                        NativeLibrary.TryGetExport(dllHandle, "interception_is_mouse", out IntPtr nativePredicate))
                    {
                        predicatePtr = nativePredicate;
                        Diag("predicado: nativo interception_is_mouse");
                    }
                    else
                    {
                        Diag("predicado: callback gerenciado (fallback)");
                    }

                    interception_set_filter(context, predicatePtr, FilterMouseAll);
                    _lastPredicatePtr = predicatePtr;
                    Diag("filtro MOUSE_ALL aplicado; probe de devices 11..20:");
                    LogDeviceProbe(context);

                    _context = context;
                    _connected = true;
                    _running = true;
                    ResetWorkerCounters();

                    // Seed the output device with a physically present mouse so macro-only moves
                    // (aim assist without hand movement) work before the first captured stroke.
                    int activeMouse = FindActiveMouseDevice(context);
                    _lastMouseDevice = activeMouse;

                    if (activeMouse >= 0)
                    {
                        ushort applied = interception_get_filter(context, activeMouse);
                        // O get_filter retorna 0 mesmo com o filtro funcionando em alguns drivers/DLLs
                        // (a prova real de captura é o contador "fisicos" nos resumos 5s).
                        Diag($"device escolhido: {activeMouse} (get_filter=0x{applied:X4}; leitura informativa, validacao funcional pelo teste fisico)");
                        LogManager.Log(LogLevel.Info,
                            $"Interception ativo: mouse device {activeMouse} — movimento físico + macro combinados em um único evento.",
                            true, 3500);
                    }
                    else
                    {
                        Diag("nenhum mouse fisico respondeu ao probe; primeiro evento fisico definira o device");
                        LogManager.Log(LogLevel.Warning,
                            "Interception ativo, mas nenhum mouse físico respondeu ainda; o primeiro evento físico define o device.",
                            true, 5000);
                    }

                    Interlocked.Exchange(ref _macroX, 0);
                    Interlocked.Exchange(ref _macroY, 0);
                    Interlocked.Exchange(ref _pendingLeftDown, 0);
                    Interlocked.Exchange(ref _pendingLeftUp, 0);
                    Interlocked.Exchange(ref _probePhysicalStrokes, 0);
                    Interlocked.Exchange(ref _probeMovementStrokes, 0);
                    Interlocked.Exchange(ref _probeButtonStrokes, 0);
                    long probeDeadlineMs = Environment.TickCount64 + PhysicalInputProbeDurationMs;
                    Interlocked.Exchange(ref _physicalProbeDeadlineMs, probeDeadlineMs);
                    Diag($"TESTE FISICO: mova o mouse e clique nos proximos {PhysicalInputProbeDurationMs / 1000}s; resultado sera registrado automaticamente.");

                    RefreshDeviceSummary(context);
                    Diag($"entradas: {_deviceSummary}");

                    _worker = new Thread(WorkerLoop)
                    {
                        IsBackground = true,
                        Name = "KorvusInterceptionMouse",
                        Priority = ThreadPriority.Highest
                    };
                    _worker.Start();

                    return true;
                }
                catch (DllNotFoundException ex)
                {
                    Diag($"DllNotFoundException: {ex.Message}");
                    LogManager.Log(LogLevel.Error,
                        "Interception: interception.dll (x64) não encontrada. Coloque a DLL ao lado do Korvus.exe, em bin\\ ou no System32.",
                        true, 8000);
                    return false;
                }
                catch (BadImageFormatException ex)
                {
                    Diag($"BadImageFormatException: {ex.Message}");
                    LogManager.Log(LogLevel.Error,
                        "Interception: interception.dll precisa ser a versão 64 bits.",
                        true, 7000);
                    return false;
                }
                catch (Exception ex)
                {
                    Diag($"falha ao conectar: {ex}");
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

                Diag("=== DISPOSE ===");
                _connected = false;
                _running = false;
                try { _worker?.Join(1500); } catch { }
                _worker = null;

                long probeDeadlineMs = Interlocked.Exchange(ref _physicalProbeDeadlineMs, 0);
                if (probeDeadlineMs != 0)
                {
                    bool probeCompleted = Environment.TickCount64 >= probeDeadlineMs;
                    string result = _probePhysicalStrokes > 0
                        ? "captura fisica confirmada"
                        : "nenhum evento fisico recebido; confirme que o mouse foi movido/clicado durante a janela";
                    Diag($"{(probeCompleted ? "RESULTADO TESTE FISICO" : "TESTE FISICO INTERROMPIDO")}: {result}; eventos={_probePhysicalStrokes} movimentos={_probeMovementStrokes} botoes={_probeButtonStrokes}");
                }

                // Limpa o filtro explicitamente antes de fechar os handles: se o driver ficasse
                // "preso" ao filtro, o mouse fisico ficaria congelado (sem ninguem para repassar).
                try
                {
                    if (_context != IntPtr.Zero && _lastPredicatePtr != IntPtr.Zero)
                    {
                        interception_set_filter(_context, _lastPredicatePtr, 0);
                        Diag("filtro zerado (0x0000) antes de destruir contexto");
                    }
                }
                catch (Exception ex)
                {
                    Diag($"falha ao zerar filtro no dispose: {ex.Message}");
                }

                try { interception_destroy_context(_context); } catch { }
                _context = IntPtr.Zero;
                _lastPredicatePtr = IntPtr.Zero;
                _lastMouseDevice = -1;
                Interlocked.Exchange(ref _macroX, 0);
                Interlocked.Exchange(ref _macroY, 0);
                Interlocked.Exchange(ref _pendingLeftDown, 0);
                Interlocked.Exchange(ref _pendingLeftUp, 0);

                if (!string.Equals(_deviceSummary, "Interception não conectado.", StringComparison.Ordinal))
                {
                    _deviceSummary = "Interception não conectado.";
                    try { DevicesChanged?.Invoke(); } catch { }
                }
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

        private static bool SendStroke(IntPtr context, int device, ref InterceptionMouseStroke stroke)
        {
            int sent = interception_send(context, device, ref stroke, 1);
            if (sent <= 0)
            {
                _statSendFailures++;
                return false;
            }
            return true;
        }

        private static void EmitSummaryIfDue(ref long nextSummaryMs, IntPtr context)
        {
            long now = Environment.TickCount64;
            if (now < nextSummaryMs)
                return;
            nextSummaryMs = now + SummaryIntervalMs;

            RefreshDeviceSummary(context);

            long probeDeadlineMs = Volatile.Read(ref _physicalProbeDeadlineMs);
            bool probeActive = probeDeadlineMs != 0;
            if (_statPhysStrokes == 0 && _statCombinedSends == 0 && _statMacroFlushes == 0 &&
                _statMacroDroppedNoDevice == 0 && _statSendFailures == 0 && _statRecvFailures == 0 && !probeActive)
                return;

            Diag($"resumo 5s: fisicos={_statPhysStrokes} (dx={_statPhysDx} dy={_statPhysDy} botoes={_statPhysButtonStrokes}) " +
                 $"combinados={_statCombinedSends} macroFlush={_statMacroFlushes} (dx={_statMacroX} dy={_statMacroY}) " +
                 $"semDevice={_statMacroDroppedNoDevice} sendFail={_statSendFailures} recvFail={_statRecvFailures} " +
                 $"device={_lastMouseDevice} testeFisico(eventos={_probePhysicalStrokes},movimentos={_probeMovementStrokes},botoes={_probeButtonStrokes})");

            if (probeActive && now >= probeDeadlineMs)
            {
                int physicalStrokes = Volatile.Read(ref _probePhysicalStrokes);
                int movementStrokes = Volatile.Read(ref _probeMovementStrokes);
                int buttonStrokes = Volatile.Read(ref _probeButtonStrokes);
                string result = physicalStrokes > 0
                    ? "captura fisica confirmada"
                    : "nenhum evento fisico recebido; confirme que o mouse foi movido/clicado durante a janela";
                Diag($"RESULTADO TESTE FISICO: {result}; eventos={physicalStrokes} movimentos={movementStrokes} botoes={buttonStrokes}");
                Interlocked.CompareExchange(ref _physicalProbeDeadlineMs, 0, probeDeadlineMs);
            }

            ResetWorkerCounters();
        }

        private static void ResetWorkerCounters()
        {
            _statPhysStrokes = 0;
            _statPhysButtonStrokes = 0;
            _statPhysDx = 0;
            _statPhysDy = 0;
            _statCombinedSends = 0;
            _statMacroFlushes = 0;
            _statMacroX = 0;
            _statMacroY = 0;
            _statSendFailures = 0;
            _statRecvFailures = 0;
            _statMacroDroppedNoDevice = 0;
        }

        private static void WorkerLoop()
        {
            long nextSummaryMs = Environment.TickCount64 + SummaryIntervalMs;
            int loggedDevice = -1;

            while (_running)
            {
                try
                {
                    IntPtr context = _context;
                    if (context == IntPtr.Zero)
                        break;

                    int device = interception_wait_with_timeout(context, PollTimeoutMs);
                    if (device >= MouseDeviceFirst && device <= MouseDeviceLast)
                    {
                        if (device != _lastMouseDevice)
                        {
                            _lastMouseDevice = device;
                            if (device != loggedDevice)
                            {
                                loggedDevice = device;
                                Diag($"stroke fisico recebido do device {device}");
                            }
                        }

                        var stroke = new InterceptionMouseStroke();
                        if (interception_receive(context, device, ref stroke, 1) > 0)
                        {
                            FlushPendingClicks(context, device);
                            HandleStroke(context, device, ref stroke);
                            EmitSummaryIfDue(ref nextSummaryMs, context);
                            continue;
                        }
                        else
                        {
                            _statRecvFailures++;
                        }
                    }

                    int fallbackDevice = _lastMouseDevice;
                    if (fallbackDevice >= MouseDeviceFirst && fallbackDevice <= MouseDeviceLast)
                    {
                        FlushPendingClicks(context, fallbackDevice);
                        FlushMacroMovement(context, fallbackDevice);
                    }
                    else if (_connected)
                    {
                        int pendingX = Volatile.Read(ref _macroX);
                        int pendingY = Volatile.Read(ref _macroY);
                        if ((pendingX != 0 || pendingY != 0) && Interlocked.CompareExchange(ref _macroX, 0, pendingX) == pendingX)
                        {
                            Interlocked.Exchange(ref _macroY, 0);
                            _statMacroDroppedNoDevice++;
                        }
                    }

                    EmitSummaryIfDue(ref nextSummaryMs, context);
                }
                catch (Exception ex)
                {
                    // Nunca deixa a thread de interceptacao morrer com o filtro ativo (congelaria o mouse).
                    Diag($"erro no worker de interceptacao: {ex.Message}");
                    Thread.Sleep(5);
                }
            }
        }

        private static void HandleStroke(IntPtr context, int device, ref InterceptionMouseStroke stroke)
        {
            if (Environment.TickCount64 < Volatile.Read(ref _physicalProbeDeadlineMs))
                Interlocked.Increment(ref _probePhysicalStrokes);

            bool isRelativeMove = stroke.state == 0 && stroke.rolling == 0 && (stroke.flags & MouseMoveAbsoluteFlag) == 0;

            if (!isRelativeMove)
            {
                if (Environment.TickCount64 < Volatile.Read(ref _physicalProbeDeadlineMs))
                    Interlocked.Increment(ref _probeButtonStrokes);

                // Botão/roda/absoluto: passa intacto (depois de escoar macro pendente para preservar ordem).
                _statPhysButtonStrokes++;
                FlushMacroMovement(context, device);
                SendStroke(context, device, ref stroke);
                return;
            }

            if (Environment.TickCount64 < Volatile.Read(ref _physicalProbeDeadlineMs))
                Interlocked.Increment(ref _probeMovementStrokes);

            _statPhysStrokes++;
            _statPhysDx += stroke.x;
            _statPhysDy += stroke.y;

            int macroX = Interlocked.Exchange(ref _macroX, 0);
            int macroY = Interlocked.Exchange(ref _macroY, 0);
            int totalX = stroke.x + macroX;
            int totalY = stroke.y + macroY;
            _statMacroX += macroX;
            _statMacroY += macroY;

            if (totalX == 0 && totalY == 0)
                return;

            var combined = new InterceptionMouseStroke
            {
                x = totalX,
                y = totalY
            };
            if (SendStroke(context, device, ref combined))
                _statCombinedSends++;
        }

        private static void FlushMacroMovement(IntPtr context, int device)
        {
            int macroX = Interlocked.Exchange(ref _macroX, 0);
            int macroY = Interlocked.Exchange(ref _macroY, 0);
            _statMacroX += macroX;
            _statMacroY += macroY;
            if (macroX == 0 && macroY == 0)
                return;

            var stroke = new InterceptionMouseStroke { x = macroX, y = macroY };
            if (SendStroke(context, device, ref stroke))
                _statMacroFlushes++;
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
                    SendStroke(context, device, ref s);
                    downs--;
                }

                if (ups > 0)
                {
                    var s = new InterceptionMouseStroke { state = MouseLeftButtonUpState };
                    SendStroke(context, device, ref s);
                    ups--;
                }
            }
        }
    }
}
