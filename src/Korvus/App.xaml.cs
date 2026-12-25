using Korvus.Theme;
using Class;
using System.Windows;
using System.Runtime;
using System.Runtime.InteropServices;
namespace Korvus
{
    public partial class App : Application
    {
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint uMilliseconds);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint uMilliseconds);

        private bool _timerResolutionRaised;

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                string appDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrWhiteSpace(appDir) && System.IO.Directory.Exists(appDir))
                {
                    Environment.CurrentDirectory = appDir;
                }
            }
            catch
            {
            }

            SetupGlobalExceptionHandling();

            int benchFlag = Array.FindIndex(e.Args,
                a => string.Equals(a, Korvus.AILogic.EngineBenchmark.CliFlag, StringComparison.OrdinalIgnoreCase));
            if (benchFlag >= 0)
            {
                string outputPath = benchFlag + 1 < e.Args.Length
                    ? e.Args[benchFlag + 1]
                    : "engine-benchmark.txt";
                Korvus.AILogic.EngineBenchmark.RunHeadlessAndExit(this, outputPath);
                return;
            }

            if (TimeBeginPeriod(1) == 0)
                _timerResolutionRaised = true;

            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

            InitializeTheme();

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            try
            {

                var startupWindow = new StartupWindow();
                startupWindow.Show();

                ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
            catch (Exception ex)
            {

                MessageBox.Show($"Startup animation failed: {ex.Message}\nLaunching main application...",
                              "Korvus", MessageBoxButton.OK, MessageBoxImage.Information);

                var mainWindow = new MainWindow();
                MainWindow = mainWindow;
                mainWindow.Show();

                ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
        }

        private bool _exceptionHandlingReady;

        private void SetupGlobalExceptionHandling()
        {
            if (_exceptionHandlingReady) return;
            _exceptionHandlingReady = true;

            DispatcherUnhandledException += (_, args) =>
            {
                LogCrash("UI", args.Exception);
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                LogCrash("AppDomain", args.ExceptionObject as Exception);

            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                LogCrash("Task", args.Exception);
                args.SetObserved();
            };
        }

        private static void LogCrash(string source, Exception? ex)
        {
            if (ex == null) return;

            try
            {
                System.IO.Directory.CreateDirectory("bin");
                System.IO.File.AppendAllText("bin\\crash.log",
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({source}) {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch { }

            try
            {
                global::Other.LogManager.Log(global::Other.LogManager.LogLevel.Error,
                    $"Erro inesperado tratado ({source}): {ex.Message}");
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { Korvus.MainWindow.SaveSessionOnExit(); } catch { }
            try { global::InputLogic.MouseManager.EmergencyReleaseMouseButton(); } catch { }
            try { global::MouseMovementLibraries.ArduinoSupport.ArduinoManager.Dispose(); } catch { }
            try { global::MouseMovementLibraries.InterceptionSupport.InterceptionMouseManager.Dispose(); } catch { }

            if (_timerResolutionRaised)
            {
                TimeEndPeriod(1);
                _timerResolutionRaised = false;
            }

            base.OnExit(e);
        }

        private void InitializeTheme()
        {
            try
            {

                var colorState = new Dictionary<string, dynamic>
                {
                    { "Theme Color", "#FF000000" }
                };

                SaveDictionary.LoadJSON(colorState, "bin\\colors.cfg");

                if (colorState.TryGetValue("Theme Color", out var themeColor) && themeColor is string colorString)
                {
                    ThemeManager.SetThemeColor(colorString);
                }
                else
                {

                    ThemeManager.SetThemeColor("#FF000000");
                }
            }
            catch (Exception)
            {

                ThemeManager.SetThemeColor("#FF000000");
            }
        }
    }
}