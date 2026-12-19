using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;
using Visuality;

namespace Other
{
    internal class RequirementsManager
    {

        public static bool IsMemoryIntegrityEnabled()
        {
            try
            {
                string keyPath = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforceCodeIntegrity";
                string valueName = "Enabled";
                object? value = Registry.GetValue(keyPath, valueName, null);
                if (value != null && Convert.ToInt32(value) == 1)
                {
                    LogManager.Log(LogManager.LogLevel.Warning, "Memory Integrity is enabled, please disable it to use Logitech Driver.", true, 7000);
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Could not check Memory Integrity state: {ex.Message}");
            }

            return false;
        }

        public static bool CheckForGhub()
        {
            try
            {
                using Process? process = Process.GetProcessesByName("lghub").FirstOrDefault();
                if (process == null)
                {
                    ShowLGHubNotRunningMessage();
                    return false;
                }

                string? ghubfilepath = process.MainModule?.FileName;
                if (ghubfilepath == null)
                {
                    LogManager.Log(LogManager.LogLevel.Error, "An error occurred. Run as admin and try again.", true);
                    return false;
                }

                FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(ghubfilepath);

                if (versionInfo.ProductVersion?.Contains("2021") != true)
                {
                    ShowLGHubImproperInstallMessage();
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"An error occured: {ex.Message}\nRun as admin and try again.", true);
                return false;
            }
        }

        private static void ShowLGHubNotRunningMessage()
        {
            if (MessageBox.Show("LG HUB is not running, is it installed?", "Korvus - LG HUB Mouse Movement", MessageBoxButton.YesNo, MessageBoxImage.Error) == MessageBoxResult.No)
            {
                if (MessageBox.Show("Would you like to install it?", "Korvus - LG HUB Mouse Movement", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    new LGDownloader().Show();
                }
            }
        }

        private static void ShowLGHubImproperInstallMessage()
        {
             if (MessageBox.Show("LG HUB install is improper, would you like to install it?", "Korvus - LG HUB Mouse Movement", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
            {
                new LGDownloader().Show();
            }
        }
    }
}