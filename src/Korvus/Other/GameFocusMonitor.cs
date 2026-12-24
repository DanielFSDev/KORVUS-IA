using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Korvus.Other
{
    internal static class GameFocusMonitor
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        public static string GetForegroundProcessName()
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero)
                    return string.Empty;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0)
                    return string.Empty;

                using var proc = Process.GetProcessById((int)pid);
                return proc.ProcessName ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool IsRobRunFocused(
            bool robRunRunning,
            string? foregroundProcessName)
        {
            return robRunRunning &&
                   string.Equals(foregroundProcessName, "ROB RUN", StringComparison.OrdinalIgnoreCase);
        }

        public static bool ShouldPauseForUnfocusedGame(
            bool lowPowerEnabled,
            bool robRunRunning,
            string? foregroundProcessName)
        {
            if (!lowPowerEnabled || !robRunRunning)
                return false;

            if (string.IsNullOrWhiteSpace(foregroundProcessName))
                return false;

            return !string.Equals(foregroundProcessName, "ROB RUN", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(foregroundProcessName, "Korvus", StringComparison.OrdinalIgnoreCase);
        }
    }
}
