using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace Korvus.Other
{
    /// <summary>
    /// Snapshot da contagem de jogadores capturada pelo RobRunHelper (processo elevado).
    /// </summary>
    public sealed record RobRunRosterSnapshot(int Players, bool HasSnapshot, string RoomId);

    /// <summary>
    /// Mantém o RobRunHelper (sniffer UDP elevado) rodando e lê o estado JSON que ele grava.
    /// O helper conta jogadores a partir do snapshot inicial da sala e dos joins seguintes.
    /// </summary>
    public sealed class RobRunRosterMonitor : IDisposable
    {
        private readonly string _helperExe;
        private readonly string _sessionsJson;
        private readonly string _stateJson;
        private readonly object _sync = new();

        private Process? _helper;
        private CancellationTokenSource? _cts;
        private Task? _pollTask;
        private DateTime _lastSpawnAttemptUtc = DateTime.MinValue;
        private DateTime _startedAtUtc = DateTime.MinValue;
        private int _quickFailures;
        private bool _warnedMissingHelper;
        private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "robrun_monitor.log");

        private static void LogLine(string message)
        {
            try
            {
                File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch
            {
                // logging best-effort
            }
        }

        private bool IsHelperAlive()
        {
            if (_helper == null)
                return false;
            try
            {
                return !Process.GetProcessById(_helper.Id).HasExited;
            }
            catch
            {
                return false;
            }
        }

        public RobRunRosterSnapshot? Snapshot { get; private set; }
        public bool HelperRunning { get; private set; }
        public event Action? Changed;

        public RobRunRosterMonitor(string helperExe, string sessionsJson, string stateJson)
        {
            _helperExe = helperExe;
            _sessionsJson = sessionsJson;
            _stateJson = stateJson;
        }

        /// <summary>
        /// Garante que o helper elevado está rodando (pede UAC na primeira vez)
        /// e mantém o loop de leitura do estado JSON ativo.
        /// </summary>
        public void EnsureRunning()
        {
            lock (_sync)
            {
                if (IsHelperAlive())
                {
                    // Sobreviveu: zera o contador de falhas rápidas.
                    if (_quickFailures > 0 && _startedAtUtc != DateTime.MinValue && (DateTime.UtcNow - _startedAtUtc).TotalSeconds > 30)
                        _quickFailures = 0;
                    return;
                }

                // Processa a morte uma única vez (depois _startedAtUtc volta a MinValue).
                if (_startedAtUtc != DateTime.MinValue)
                {
                    if ((DateTime.UtcNow - _startedAtUtc).TotalSeconds < 15)
                        _quickFailures++;
                    _startedAtUtc = DateTime.MinValue;

                    LogLine($"helper morto (quickFailures={_quickFailures})");
                    HelperRunning = false;
                    Snapshot = null;
                    Changed?.Invoke();
                }

                // Backoff progressivo; desiste após 3 mortes rápidas (sem flood de UAC).
                double backoffSeconds = Math.Min(120.0, 10.0 + (_quickFailures * 20.0));
                if ((DateTime.UtcNow - _lastSpawnAttemptUtc).TotalSeconds < backoffSeconds)
                    return;

                if (_quickFailures >= 3)
                    return;

                // O helper exige o JSON de sessão existir; sem ele ele morre na hora.
                if (!File.Exists(_sessionsJson))
                    return;

                _lastSpawnAttemptUtc = DateTime.UtcNow;

                if (!File.Exists(_helperExe))
                {
                    if (!_warnedMissingHelper)
                    {
                        _warnedMissingHelper = true;
                        global::Other.LogManager.Log(global::Other.LogManager.LogLevel.Warning, $"RobRunHelper.exe não encontrado em {_helperExe}.", true, 6000);
                    }
                    return;
                }

                try
                {
                    string dumpPath = Path.Combine(Path.GetDirectoryName(_stateJson) ?? AppContext.BaseDirectory, "robrun_packets.bin");
                    var psi = new ProcessStartInfo
                    {
                        FileName = _helperExe,
                        Arguments = $"--session-file \"{_sessionsJson}\" --out \"{_stateJson}\" --dump \"{dumpPath}\"",
                        Verb = "runas",
                        UseShellExecute = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        CreateNoWindow = true
                    };

                    _helper = Process.Start(psi);
                    HelperRunning = true;
                    _startedAtUtc = DateTime.UtcNow;
                    LogLine($"spawn ok pid={_helper?.Id}");

                    _cts ??= new CancellationTokenSource();
                    _pollTask ??= Task.Run(PollLoopAsync);
                    Changed?.Invoke();
                }
                catch (Exception ex)
                {
                    LogLine($"spawn erro: {ex.Message}");
                    global::Other.LogManager.Log(global::Other.LogManager.LogLevel.Warning, $"RobRunHelper não iniciou (UAC cancelado?): {ex.Message}", true, 6000);
                }
            }
        }

        private async Task PollLoopAsync()
        {
            CancellationToken token = _cts!.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (!IsHelperAlive())
                    {
                        HelperRunning = false;
                        Snapshot = null;
                        Changed?.Invoke();
                    }
                    else if (File.Exists(_stateJson))
                    {
                        RobRunRosterSnapshot? parsed = TryReadState();
                        if (parsed != Snapshot)
                        {
                            Snapshot = parsed;
                            Changed?.Invoke();
                        }
                    }
                }
                catch
                {
                    // O helper pode estar reescrevendo o arquivo neste instante; tenta de novo no próximo tick.
                }

                try
                {
                    await Task.Delay(1000, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private RobRunRosterSnapshot? TryReadState()
        {
            using var stream = new FileStream(_stateJson, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return null;

            int players = root.TryGetProperty("Players", out JsonElement playersEl) && playersEl.ValueKind == JsonValueKind.Number
                ? playersEl.GetInt32()
                : 0;
            bool hasSnapshot = root.TryGetProperty("HasSnapshot", out JsonElement snapEl) && snapEl.ValueKind == JsonValueKind.True;
            string roomId = root.TryGetProperty("RoomId", out JsonElement roomEl) && roomEl.ValueKind == JsonValueKind.String
                ? roomEl.GetString() ?? ""
                : "";

            if (string.IsNullOrEmpty(roomId))
                return null;

            return new RobRunRosterSnapshot(players, hasSnapshot, roomId);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _cts?.Cancel();
                try
                {
                    if (_helper != null && !_helper.HasExited)
                    {
                        _helper.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // processo já saiu
                }
                _helper?.Dispose();
                _helper = null;
                _cts?.Dispose();
                _cts = null;
                _pollTask = null;
                Snapshot = null;
                HelperRunning = false;
            }
        }
    }
}
