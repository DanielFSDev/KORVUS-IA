using System;
using System.IO.Ports;
using System.Text.RegularExpressions;
using System.Linq;
using Other;
using LogLevel = Other.LogManager.LogLevel;

namespace MouseMovementLibraries.ArduinoSupport
{
    internal sealed class ArduinoInput
    {
        private readonly SerialPort _serialPort;

        public string PortName => _serialPort.PortName;
        public bool IsOpen => _serialPort.IsOpen;

        public ArduinoInput(string targetName)
        {
            string digits = Regex.Match(targetName ?? string.Empty, "\\d+").Value;
            if (string.IsNullOrEmpty(digits))
                throw new ArgumentException("Invalid COM port input.", nameof(targetName));

            _serialPort = new SerialPort("COM" + digits, 115200)
            {
                WriteTimeout = 200
            };
            _serialPort.Open();
        }

        public void SendMouseCommand(int x, int y, int click)
        {
            if (!_serialPort.IsOpen)
                throw new InvalidOperationException("Serial port is not open.");

            _serialPort.Write($"{x},{y},{click}\n");
        }

        public void Close()
        {
            try
            {
                if (_serialPort.IsOpen)
                    _serialPort.Close();
            }
            catch
            {
            }

            _serialPort.Dispose();
        }
    }

    internal static class ArduinoManager
    {
        private static readonly object _gate = new();
        private static ArduinoInput? _input;
        private static string? _connectedPort;

        public static bool IsAvailable
        {
            get
            {
                lock (_gate)
                {
                    return _input?.IsOpen == true;
                }
            }
        }

        public static bool Connect()
        {
            lock (_gate)
            {
                string targetPort = Korvus.Class.AimSettings.ArduinoComPort;

                if (_input?.IsOpen == true)
                {
                    if (targetPort == "Auto" || _connectedPort == targetPort)
                        return true;

                    CloseInputCore();
                }

                string? actualPort = null;
                if (targetPort == "Auto")
                {
                    actualPort = ArduinoSpoofer.AutoDetectArduinoPort();
                    if (string.IsNullOrEmpty(actualPort))
                    {
                        string[] ports = SerialPort.GetPortNames();
                        if (ports.Length > 0)
                        {
                            actualPort = ports.OrderByDescending(p =>
                            {
                                var m = Regex.Match(p, @"\d+");
                                return m.Success ? int.Parse(m.Value) : 0;
                            }).FirstOrDefault();
                        }
                    }
                }
                else
                {
                    actualPort = targetPort;
                }

                if (string.IsNullOrEmpty(actualPort))
                {
                    LogManager.Log(LogLevel.Error, "Arduino not found. Connect it and try again.", true, 5000);
                    return false;
                }

                try
                {
                    _input = new ArduinoInput(actualPort);
                    _connectedPort = actualPort;
                    LogManager.Log(LogLevel.Info, $"Arduino conectado diretamente em {actualPort}.", true, 3000);
                    return true;
                }
                catch (Exception ex)
                {
                    _input = null;
                    _connectedPort = null;
                    LogManager.Log(LogLevel.Error, $"Falha ao conectar no Arduino em {actualPort}: {ex.Message}", true, 5000);
                    return false;
                }
            }
        }

        public static bool SendMove(int dx, int dy)
        {
            lock (_gate)
            {
                if (_input == null || !_input.IsOpen)
                    return false;

                try
                {
                    _input.SendMouseCommand(dx, dy, 0);
                    return true;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Falha ao enviar movimento ao Arduino: {ex.Message}");
                    CloseInputCore();
                    return false;
                }
            }
        }

        public static bool SendClick(bool pressed)
        {
            lock (_gate)
            {
                if (_input == null || !_input.IsOpen)
                    return false;

                try
                {
                    _input.SendMouseCommand(0, 0, pressed ? 1 : 0);
                    return true;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Falha ao enviar clique ao Arduino: {ex.Message}");
                    CloseInputCore();
                    return false;
                }
            }
        }

        private static void CloseInputCore()
        {
            try { _input?.Close(); } catch { }
            _input = null;
            _connectedPort = null;
        }

        public static void Dispose()
        {
            lock (_gate)
            {
                CloseInputCore();
            }
        }
    }
}
