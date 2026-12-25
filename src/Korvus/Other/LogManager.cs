using Korvus.Class;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Visuality;

namespace Other
{
    internal class LogManager
    {
        public enum LogLevel
        {
            Info,
            Warning,
            Error
        }

        private static readonly object FileLock = new();
        private static readonly string DebugFilePath = Path.Combine(AppContext.BaseDirectory, "debug.txt");

        /// <summary>Grava sempre no debug.txt (ao lado do Korvus.exe), independente do Debug Mode.</summary>
        public static void WriteDebugLine(LogLevel lvl, string message)
        {
            string lvlPrefix = lvl.ToString().ToUpperInvariant();
            string line = $"[{DateTime.Now}] [{lvlPrefix}]: {message}{Environment.NewLine}";
            try
            {
                lock (FileLock)
                {
                    File.AppendAllText(DebugFilePath, line);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"debug.txt: {ex.Message}");
            }
        }

        public static void Log(LogLevel lvl, string message, bool notifyUser = false, int waitingTime = 4000)
        {
            if (notifyUser)
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false })
                {
                    dispatcher.BeginInvoke(() =>
                    {
                        if (!dispatcher.HasShutdownStarted)
                        {
                            new NoticeBar(message, waitingTime).Show();
                        }
                    });
                }
            }
#if DEBUG
            Debug.WriteLine(message);
#endif
            if (Dictionary.toggleState.TryGetValue("Debug Mode", out var debugMode) && debugMode == true)
            {
                WriteDebugLine(lvl, message);
            }
        }
    }
}
