using System;
using System.Management;
using System.Text.RegularExpressions;

namespace MouseMovementLibraries.ArduinoSupport
{
    public static class ArduinoSpoofer
    {
        private static readonly Regex HexIdRegex = new("^[0-9A-Fa-f]{4}$", RegexOptions.Compiled);

        public static string? FindComPortByVidPid(string vid, string pid)
        {
            if (string.IsNullOrWhiteSpace(vid) || string.IsNullOrWhiteSpace(pid) ||
                !HexIdRegex.IsMatch(vid) || !HexIdRegex.IsMatch(pid))
            {
                return null;
            }

            try
            {
                using var searcher = new ManagementObjectSearcher($"SELECT DeviceID FROM Win32_SerialPort WHERE PNPDeviceID LIKE '%VID_{vid}&PID_{pid}%'");
                foreach (ManagementBaseObject device in searcher.Get())
                {
                    return device["DeviceID"]?.ToString()?.Replace("\\\\.\\", "");
                }
            }
            catch { }
            return null;
        }

        public static string? AutoDetectArduinoPort()
        {
            try
            {
                var targetIds = new[]
                {
                    (Vid: "2341", Pid: "8036"),
                    (Vid: "2341", Pid: "8037"),
                    (Vid: "1532", Pid: "00A4"),
                    (Vid: "1532", Pid: "029D"),
                    (Vid: "1532", Pid: "0273"),
                    (Vid: "046D", Pid: "C548"),
                    (Vid: "046D", Pid: "C539"),
                    (Vid: "046D", Pid: "C547")
                };

                using var searcher = new ManagementObjectSearcher("SELECT Dependent FROM Win32_USBControllerDevice");
                foreach (ManagementBaseObject device in searcher.Get())
                {
                    string dependent = device["Dependent"]?.ToString() ?? "";
                    foreach (var (vid, pid) in targetIds)
                    {
                        if (dependent.Contains("VID_" + vid, StringComparison.OrdinalIgnoreCase) &&
                            dependent.Contains("PID_" + pid, StringComparison.OrdinalIgnoreCase))
                        {
                            string? port = FindComPortByVidPid(vid, pid);
                            if (!string.IsNullOrEmpty(port))
                            {
                                return port;
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
