using Korvus.AILogic;
using Korvus.Other;
using Korvus.Visuality;
using Other;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Korvus.Casino
{
    public sealed record RealAutoBetStats(
        int BetsSettled,
        int Hits,
        int NetUnits,
        int ConsecutiveLosses,
        int ParoliStep,
        int CurrentParoliMultiplier,
        bool HasPendingBet);

    public sealed record CasinoActivityEntry(
        DateTime Timestamp,
        string Tag,
        string Message,
        string Level);

    public sealed record CasinoStateSnapshot(
        bool IsRunning,
        bool IsWindowConnected,
        string WindowInfo,
        string EngineStatus,
        bool AutoBetEnabled,
        string AutoBetStatus,
        int AutoBetsExecuted,
        bool SimulationModeEnabled,
        string SimulationStatus,
        CasinoSummarySource SummarySource,
        CasinoSessionSummary SessionSummary,
        RealAutoBetStats RealBetStats,
        int TotalSpins,
        int SessionSpins,
        RouletteSpinRow? LastSpin,
        IReadOnlyList<RouletteSpinRow> RecentSpins,
        IReadOnlyDictionary<int, CasinoSpinOutcome> RecentSpinOutcomes,
        StrategyRecommendation ActiveRecommendation,
        IReadOnlyList<StrategyState> TopStrategies,
        IReadOnlyList<CasinoOnnxDetection> OnnxDetections,
        IReadOnlyList<CasinoActivityEntry> ActivityLog,
        BitmapSource? WindowPreview,
        BitmapSource? RoiPreview,
        DateTime LastTick);

    internal sealed class CasinoManager : IDisposable
    {
        private const double SpinCooldownSeconds = 22.0;
        private const int LeaderHysteresisSpins = 3;
        private const int MaxActivityEntries = 150;

        private readonly object _stateLock = new();
        private readonly object _activityLock = new();
        private readonly Queue<CasinoActivityEntry> _activityLog = new(MaxActivityEntries);
        private readonly RouletteVisionEngine _nativeVision = new();
        private readonly CasinoOnnxModelEngine _onnxEngine = new();
        private readonly CasinoOnnxModelEngine _secondaryOnnxEngine = new();
        private readonly RoulettePaperSimulator _simulator = new();
        private readonly CasinoAutoBetController _autoBet;
        private readonly CasinoAntiAfkController _antiAfk = new();
        private readonly CasinoBetSessionTracker _realBetTracker = new();
        private readonly CasinoBetSessionTracker _virtualBetTracker = new();

        private CasinoSettings _settings;
        private List<RouletteSpinRow> _rows;
        private RoulettePrediction _currentPrediction;
        private string _sessionId;
        private bool _forceNewSessionId;

        // Hysteresis state for Auto #1 leader stability
        private string? _stickyLeaderKey;
        private string? _challengerKey;
        private int _challengerStreak;

        // Visual summary & virtual simulation cache
        private bool _simulationModeEnabled;
        private string _simulationStatus = "Desativado (banca virtual sem cliques)";
        private CasinoSummarySource _summarySource = CasinoSummarySource.CsvAllHistory;
        private CasinoSessionSummary? _cachedCsvSummary;
        private string _cachedCsvSummaryKey = string.Empty;
        private readonly Dictionary<int, CasinoSpinOutcome> _liveSpinOutcomes = new();
        private Dictionary<int, CasinoSpinOutcome> _historicalSpinOutcomes = new();
        private string _historicalOutcomesCacheKey = string.Empty;

        private CancellationTokenSource? _loopCts;
        private CancellationTokenSource? _betCts;
        private Task? _loopTask;

        private bool _isRunning;
        private bool _autoBetEnabled; // Always starts false for safety
        private bool _isWindowConnected;
        private string _windowInfo = "Aguardando ativação";
        private string _engineStatus = "Motor Nativo (Templates Roleta 10/10)";
        private List<CasinoOnnxDetection> _lastOnnxDetections = new();

        private CasinoTableOverlay? _overlay;
        private bool _disposed;

        public event Action<CasinoStateSnapshot>? StateUpdated;

        public CasinoSettings Settings
        {
            get { lock (_stateLock) return _settings.Clone(); }
        }

        private void AddActivity(string tag, string message, string level = "info")
        {
            lock (_activityLock)
            {
                if (_activityLog.Count >= MaxActivityEntries)
                    _activityLog.Dequeue();
                _activityLog.Enqueue(new CasinoActivityEntry(DateTime.Now, tag, message, level));
            }
        }

        public void ClearActivityLog()
        {
            lock (_activityLock)
            {
                _activityLog.Clear();
            }
            AddActivity("SISTEMA", "Console de atividade limpo pelo operador.", "info");
            EmitSnapshot(null, null);
        }

        public bool IsRunning
        {
            get { lock (_stateLock) return _isRunning; }
        }

        public bool AutoBetEnabled
        {
            get { lock (_stateLock) return _autoBetEnabled; }
        }

        public bool SimulationModeEnabled
        {
            get { lock (_stateLock) return _simulationModeEnabled; }
        }

        public CasinoSummarySource SummarySource
        {
            get { lock (_stateLock) return _summarySource; }
        }

        public CasinoManager() : this(new CasinoAutoBetController())
        {
        }

        internal CasinoManager(CasinoAutoBetController autoBet)
        {
            _autoBet = autoBet;
            _settings = CasinoSettings.Load();
            _sessionId = $"ses_{DateTime.Now:yyyyMMdd_HHmmss}";
            _rows = RoulettePaperSimulator.LoadCsvHistory(CasinoSettings.HistoryCsvPath);
            _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);

            if (_settings.EngineMode == CasinoEngineMode.EnsembleNativePlusOnnx)
            {
                ConfigureEnsembleEnginesLocked(out _engineStatus);
            }
            else if (_settings.EngineMode == CasinoEngineMode.CasinoOnnxModel &&
                     !string.IsNullOrWhiteSpace(_settings.SelectedOnnxModel))
            {
                if (_onnxEngine.LoadModel(_settings.SelectedOnnxModel, out string msg))
                {
                    _engineStatus = $"ONNX: {msg}";
                }
                else
                {
                    _settings.EngineMode = CasinoEngineMode.NativeRouletteTemplate;
                    _engineStatus = $"Motor Nativo (ONNX indisponível: {msg})";
                }
            }
            else
            {
                _engineStatus = _nativeVision.IsReady
                    ? "Motor Nativo (Templates Roleta 10/10)"
                    : "Aviso: templates embutidos indisponíveis";
            }

            AddActivity("SISTEMA", $"Módulo Cassino KORVUS inicializado ({_rows.Count} giros carregados do histórico).", "success");
            AddActivity("MOTOR", _engineStatus, "info");
        }

        private bool ConfigureEnsembleEnginesLocked(out string status)
        {
            _secondaryOnnxEngine.Unload();
            var activeLabels = new List<string>();

            var availableModels = CasinoOnnxModelEngine.ListAvailableModels();
            string primaryModel = _settings.SelectedOnnxModel;
            if (string.IsNullOrWhiteSpace(primaryModel) && availableModels.Count > 0)
            {
                primaryModel = availableModels[0];
                _settings.SelectedOnnxModel = primaryModel;
            }

            if (!string.IsNullOrWhiteSpace(primaryModel) && _onnxEngine.LoadModel(primaryModel, out _))
            {
                activeLabels.Add(Path.GetFileNameWithoutExtension(primaryModel));
            }
            else
            {
                _onnxEngine.Unload();
            }

            string? secondaryModel = availableModels.FirstOrDefault(m =>
                !string.Equals(m, primaryModel, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(secondaryModel) && _secondaryOnnxEngine.LoadModel(secondaryModel, out _))
            {
                activeLabels.Add(Path.GetFileNameWithoutExtension(secondaryModel));
            }

            if (_nativeVision.IsReady)
            {
                activeLabels.Add("Nativo NCC");
            }

            if (activeLabels.Count == 0)
            {
                status = "Ensemble indisponível: nenhum modelo ONNX nem templates nativos carregados.";
                return false;
            }

            status = $"Ensemble ({activeLabels.Count} motores): {string.Join(" + ", activeLabels)}";
            return true;
        }

        internal static RouletteDetectionResult? ResolveMultiModelConsensus(
            IReadOnlyList<RouletteDetectionResult> votes,
            int activeEngineCount)
        {
            if (votes == null || votes.Count == 0)
                return null;

            if (votes.Count == 1)
            {
                var single = votes[0];
                if (activeEngineCount <= 1)
                    return single;

                // Single-engine fallback when other engines returned null (e.g., partial animation/blur):
                // accept only high-confidence readings to keep accuracy strict without dropping spins.
                bool isNative = single.SourceLabel.Contains("Nativo", StringComparison.OrdinalIgnoreCase);
                double minFallbackConf = isNative ? 0.80 : 0.85;
                if (single.Confidence < minFallbackConf)
                    return null;

                return single with { SourceLabel = $"Ensemble (1/{activeEngineCount} • {single.SourceLabel})" };
            }

            var grouped = votes
                .GroupBy(v => v.Number)
                .Select(g => new
                {
                    Number = g.Key,
                    Count = g.Count(),
                    MaxConf = g.Max(x => x.Confidence),
                    Color = g.First().Color
                })
                .OrderByDescending(x => x.Count)
                .ThenByDescending(x => x.MaxConf)
                .ToList();

            var top = grouped[0];
            bool strictlyAhead = grouped.Count == 1 || top.Count > grouped[1].Count;
            if (top.Count >= 2 && strictlyAhead)
            {
                return new RouletteDetectionResult(
                    top.Number,
                    Math.Round(top.MaxConf, 3),
                    top.Color,
                    $"Ensemble ({top.Count}/{Math.Max(activeEngineCount, votes.Count)} ✓)");
            }

            // Models disagreed with tied votes: reject ambiguous frame and wait 550ms for next tick.
            return null;
        }

        public List<string> GetAvailableOnnxModels() => CasinoOnnxModelEngine.ListAvailableModels();

        public CasinoOnnxModelInfo? GetLoadedOnnxModelInfo() => _onnxEngine.CurrentModel;

        public bool SelectEngineMode(CasinoEngineMode mode, string? onnxModelFileName, out string status)
        {
            bool ok;
            CasinoSettings toSave;
            lock (_stateLock)
            {
                _settings.EngineMode = mode;
                if (!string.IsNullOrWhiteSpace(onnxModelFileName))
                    _settings.SelectedOnnxModel = onnxModelFileName;

                if (mode == CasinoEngineMode.EnsembleNativePlusOnnx)
                {
                    ok = ConfigureEnsembleEnginesLocked(out string ensStatus);
                    _engineStatus = ensStatus;
                    status = ensStatus;
                }
                else
                {
                    _secondaryOnnxEngine.Unload();

                    if (mode == CasinoEngineMode.CasinoOnnxModel)
                    {
                        if (string.IsNullOrWhiteSpace(_settings.SelectedOnnxModel))
                        {
                            status = "Selecione ou importe um modelo .onnx exclusivo do Cassino em bin/models/casino.";
                            _engineStatus = status;
                            ok = false;
                        }
                        else
                        {
                            ok = _onnxEngine.LoadModel(_settings.SelectedOnnxModel, out string loadMsg);
                            _engineStatus = ok ? $"ONNX: {loadMsg}" : loadMsg;
                            status = _engineStatus;
                        }
                    }
                    else
                    {
                        _onnxEngine.Unload();
                        _engineStatus = _nativeVision.IsReady
                            ? "Motor Nativo (Templates Roleta 10/10)"
                            : "Aviso: templates embutidos indisponíveis";
                        status = _engineStatus;
                        ok = true;
                    }
                }

                toSave = _settings.Clone();
            }

            toSave.Save();
            AddActivity("MOTOR", status, ok ? "success" : "warn");
            EmitSnapshot(null, null);
            return ok;
        }

        public bool ImportOnnxModel(string sourceFilePath, out string importedName, out string status)
        {
            importedName = string.Empty;
            try
            {
                CasinoSettings.EnsureDirectories();
                if (!File.Exists(sourceFilePath))
                {
                    status = "Arquivo não encontrado.";
                    return false;
                }

                string ext = Path.GetExtension(sourceFilePath);
                if (!ext.Equals(".onnx", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".korvusmodel", StringComparison.OrdinalIgnoreCase))
                {
                    status = "Selecione um arquivo .onnx ou .korvusmodel.";
                    return false;
                }

                string safeName = Path.GetFileName(sourceFilePath);
                string destPath = Path.Combine(CasinoSettings.ModelsDirectory, safeName);
                string fullSrc = Path.GetFullPath(sourceFilePath);
                string fullDest = Path.GetFullPath(destPath);
                if (!string.Equals(fullSrc, fullDest, StringComparison.OrdinalIgnoreCase))
                    File.Copy(fullSrc, fullDest, overwrite: true);
                importedName = safeName;

                return SelectEngineMode(CasinoEngineMode.CasinoOnnxModel, safeName, out status);
            }
            catch (Exception ex)
            {
                status = $"Falha ao importar modelo: {ex.Message}";
                AddActivity("MOTOR", status, "error");
                return false;
            }
        }

        public void Start()
        {
            string targetTitle;
            lock (_stateLock)
            {
                if (_isRunning || _disposed)
                    return;

                _isRunning = true;
                AIManager.ExternalCasinoPause = true;
                targetTitle = _settings.TargetWindowTitle;
                _windowInfo = $"Procurando janela \"{targetTitle}\"...";
                var loopCts = new CancellationTokenSource();
                _loopCts = loopCts;
                var ct = loopCts.Token;
                // Do not pass ct to Task.Run so CaptureLoopAsync's finally always disposes loopCts.
                _loopTask = Task.Run(() => CaptureLoopAsync(loopCts, ct));
            }

            AddActivity("SISTEMA", $"Leitor ativado (alvo: \"{targetTitle}\") • Assistência de mira FPS pausada automaticamente.", "success");
            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Leitor ativado (assistência de mira pausada automaticamente).", true, 2200);
            EmitSnapshot(null, null);
        }

        public void Stop()
        {
            CancellationTokenSource? cts;
            lock (_stateLock)
            {
                if (!_isRunning)
                    return;

                _isRunning = false;
                AIManager.ExternalCasinoPause = false;
                _autoBetEnabled = false;
                _simulationModeEnabled = false;
                _isWindowConnected = false;
                _windowInfo = "Leitor desativado";
                _autoBet.SetStatus("Desativado");
                _simulationStatus = "Desativado (banca virtual sem cliques)";
                cts = _loopCts;
                _loopCts = null;
            }

            CancelPendingAutoBet();
            _antiAfk.Reset();
            try { cts?.Cancel(); } catch { }

            HideOverlay();
            AddActivity("SISTEMA", "Leitor desativado • Assistência de mira FPS liberada.", "info");
            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Leitor desativado.", true, 2000);
            EmitSnapshot(null, null);
        }

        public void SetAutoBetEnabled(bool enabled)
        {
            string? refusal = null;
            lock (_stateLock)
            {
                if (enabled)
                {
                    _realBetTracker.AcknowledgeLossStreak();
                    refusal = !_isRunning
                        ? "Ative o leitor do Cassino primeiro"
                        : _realBetTracker.GetStopReason(_settings, "Auto-Aposta");
                    if (refusal != null && _isRunning)
                        refusal += " Resete a sessão ou aumente o limite para religar.";
                }

                if (refusal != null)
                {
                    _autoBetEnabled = false;
                    _autoBet.SetStatus(refusal);
                }
                else
                {
                    _autoBetEnabled = enabled;
                    if (enabled && _simulationModeEnabled)
                    {
                        _simulationModeEnabled = false;
                        _simulationStatus = "Pausado (Auto-Aposta real ativado)";
                    }
                    _autoBet.SetStatus(enabled ? "Armado — aguardando próximo giro" : "Desativado");
                }
            }

            if (!enabled || refusal != null)
                CancelPendingAutoBet();

            if (refusal != null)
            {
                AddActivity("AUTO", $"Recusado: {refusal}", "warn");
                LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] Auto-Aposta não foi ligado: {refusal}", true, 4500);
                EmitSnapshot(null, null);
                return;
            }

            string stopKey;
            lock (_stateLock)
                stopKey = _settings.AutoBetStopKey;

            AddActivity("AUTO", enabled ? $"Auto-Aposta ARMADO — aguardando próximo giro (tecla {stopKey} para desativar)." : "Auto-Aposta desativado.", enabled ? "warn" : "info");
            LogManager.Log(
                enabled ? LogManager.LogLevel.Warning : LogManager.LogLevel.Info,
                enabled
                    ? $"[Cassino] Auto-Aposta ATIVADO (pressione {stopKey} para desativar)."
                    : "[Cassino] Auto-Aposta desativado.",
                true,
                3000);

            EmitSnapshot(null, null);
        }

        public void SetSimulationModeEnabled(bool enabled)
        {
            bool cancelledAutoBet = false;
            lock (_stateLock)
            {
                if (enabled && !_isRunning)
                {
                    _simulationModeEnabled = false;
                    _simulationStatus = "Ative o leitor do Cassino primeiro";
                }
                else
                {
                    _simulationModeEnabled = enabled;
                    if (enabled)
                    {
                        if (_autoBetEnabled)
                        {
                            _autoBetEnabled = false;
                            _autoBet.SetStatus("Desativado (Modo Simulação ativo)");
                            cancelledAutoBet = true;
                        }
                        _summarySource = CasinoSummarySource.VirtualLive;
                        _simulationStatus = "ATIVO (banca virtual • sem cliques) — aguardando próximo giro";
                    }
                    else
                    {
                        _simulationStatus = "Desativado (banca virtual sem cliques)";
                    }
                }
            }

            if (cancelledAutoBet)
                CancelPendingAutoBet();

            AddActivity("SIM", enabled ? "Modo Simulação (banca virtual) ATIVADO — sem cliques reais." : "Modo Simulação desativado.", enabled ? "success" : "info");
            LogManager.Log(
                LogManager.LogLevel.Info,
                enabled
                    ? "[Cassino] Modo Simulação (Banca Virtual) ATIVADO — nenhum clique será enviado à mesa."
                    : "[Cassino] Modo Simulação desativado.",
                true,
                2500);

            EmitSnapshot(null, null);
        }

        public void SetSummarySource(CasinoSummarySource source)
        {
            lock (_stateLock)
            {
                _summarySource = source;
                _cachedCsvSummary = null;
            }
            EmitSnapshot(null, null);
        }

        public void EmergencyDisableAutoBet(string reason = "Parada de emergência", bool notifyUser = false)
        {
            bool wasEnabled;
            lock (_stateLock)
            {
                wasEnabled = _autoBetEnabled;
                _autoBetEnabled = false;
                if (wasEnabled)
                    _autoBet.SetStatus($"Desativado ({reason})");
            }

            CancelPendingAutoBet();
            if (wasEnabled)
            {
                AddActivity("STOP", $"Auto-Aposta desativado ({reason}).", "warn");
                if (notifyUser)
                    LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] Auto-Aposta desativado ({reason}).", true, 2500);
                EmitSnapshot(null, null);
            }
        }

        public void UpdateSettings(Action<CasinoSettings> mutator, bool regeneratePrediction = false)
        {
            CasinoSettings toSave;
            bool overlayEnabled;
            lock (_stateLock)
            {
                string prevRanking = _settings.RankingMode;
                string prevPinned = _settings.PinnedStrategyKey;
                mutator(_settings);
                _settings.Normalize();
                toSave = _settings.Clone();
                overlayEnabled = _settings.OverlayEnabled;
                if (prevRanking != _settings.RankingMode || prevPinned != _settings.PinnedStrategyKey)
                    ResetLeaderHysteresis();
                if (regeneratePrediction)
                    _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
            }

            toSave.Save();
            if (!overlayEnabled)
                HideOverlay();

            EmitSnapshot(null, null);
        }

        public void ResetSimulationSession()
        {
            CancelPendingAutoBet();
            lock (_stateLock)
            {
                _simulator.Reset();
                _autoBet.ResetSessionCounter();
                ResetLeaderHysteresis();
                ResetRealBetStats();
                _sessionId = $"ses_{DateTime.Now:yyyyMMdd_HHmmss}";
                _forceNewSessionId = true;
                _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
            }

            AddActivity("SISTEMA", "Sessão, placar real e banca simulada resetados (histórico CSV mantido).", "info");
            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Sessão, placar real e banca simulada resetados.", true, 2000);
            EmitSnapshot(null, null);
        }

        public void ClearHistory()
        {
            CancelPendingAutoBet();

            // Perform backup + delete BEFORE clearing in-memory rows so disk and memory never diverge.
            if (!RoulettePaperSimulator.ClearCsvWithBackup(CasinoSettings.HistoryCsvPath, out string? backupPath))
            {
                AddActivity("CSV", "Falha ao fazer backup/limpar historico_cassino.csv — operação abortada.", "error");
                LogManager.Log(LogManager.LogLevel.Error, "[Cassino] Falha ao limpar historico_cassino.csv (arquivo em uso ou sem permissão).", true, 4000);
                EmitSnapshot(null, null);
                return;
            }

            lock (_stateLock)
            {
                _rows.Clear();
                _liveSpinOutcomes.Clear();
                _historicalSpinOutcomes.Clear();
                _historicalOutcomesCacheKey = string.Empty;
                _simulator.Reset();
                _autoBet.ResetSessionCounter();
                ResetLeaderHysteresis();
                ResetRealBetStats();
                _sessionId = $"ses_{DateTime.Now:yyyyMMdd_HHmmss}";
                _forceNewSessionId = true;
                _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
            }

            string bakInfo = !string.IsNullOrEmpty(backupPath) ? $" (backup salvo em {Path.GetFileName(backupPath)})" : string.Empty;
            AddActivity("CSV", $"Histórico limpo com segurança{bakInfo}.", "warn");
            LogManager.Log(LogManager.LogLevel.Info, $"[Cassino] Histórico de giros limpo{bakInfo}.", true, 2500);
            EmitSnapshot(null, null);
        }

        private void ResetLeaderHysteresis()
        {
            _stickyLeaderKey = null;
            _challengerKey = null;
            _challengerStreak = 0;
        }

        private void ResetRealBetStats()
        {
            _realBetTracker.Reset();
            _virtualBetTracker.Reset();
            _cachedCsvSummary = null;
            if (_simulationModeEnabled)
                _simulationStatus = "ATIVO (banca virtual • sem cliques) — aguardando próximo giro";
        }

        private int GetActiveParoliMultiplierLocked(string strategyKey) =>
            _realBetTracker.GetParoliMultiplier(_settings.AutoBetUseParoliProgression, strategyKey);

        private void UpdateStickyLeaderAfterSpinLocked()
        {
            if (!string.IsNullOrWhiteSpace(_settings.PinnedStrategyKey))
            {
                ResetLeaderHysteresis();
                return;
            }

            var rawTop = RouletteCore.ResolveRecommendation(
                _simulator.Strategies,
                _currentPrediction,
                string.Empty,
                _simulator.SessionSpins,
                _settings.WarmupSpins,
                _settings.RequireProfit,
                _settings.RankingMode,
                stickyLeaderKey: null,
                _settings.AutoBetMaxChipsPerSpin);

            if (!rawTop.IsActionable || string.IsNullOrEmpty(rawTop.Key))
            {
                // Preserve sticky leader if it is still eligible (e.g., rawTop is reversao4 waiting for a trigger).
                if (!string.IsNullOrEmpty(_stickyLeaderKey))
                {
                    var stickyStillValid = RouletteCore.ResolveRecommendation(
                        _simulator.Strategies,
                        _currentPrediction,
                        string.Empty,
                        _simulator.SessionSpins,
                        _settings.WarmupSpins,
                        _settings.RequireProfit,
                        _settings.RankingMode,
                        stickyLeaderKey: _stickyLeaderKey,
                        _settings.AutoBetMaxChipsPerSpin);

                    if (!stickyStillValid.IsActionable ||
                        !string.Equals(stickyStillValid.Key, _stickyLeaderKey, StringComparison.OrdinalIgnoreCase))
                    {
                        ResetLeaderHysteresis();
                    }
                    else
                    {
                        _challengerKey = null;
                        _challengerStreak = 0;
                    }
                }
                else
                {
                    ResetLeaderHysteresis();
                }
                return;
            }

            if (string.IsNullOrEmpty(_stickyLeaderKey))
            {
                _stickyLeaderKey = rawTop.Key;
                _challengerKey = null;
                _challengerStreak = 0;
                return;
            }

            // Check whether current sticky leader is still eligible under active filters
            var stickyCheck = RouletteCore.ResolveRecommendation(
                _simulator.Strategies,
                _currentPrediction,
                string.Empty,
                _simulator.SessionSpins,
                _settings.WarmupSpins,
                _settings.RequireProfit,
                _settings.RankingMode,
                stickyLeaderKey: _stickyLeaderKey,
                _settings.AutoBetMaxChipsPerSpin);

            if (!stickyCheck.IsActionable || !string.Equals(stickyCheck.Key, _stickyLeaderKey, StringComparison.OrdinalIgnoreCase))
            {
                _stickyLeaderKey = rawTop.Key;
                _challengerKey = null;
                _challengerStreak = 0;
                return;
            }

            if (string.Equals(rawTop.Key, _stickyLeaderKey, StringComparison.OrdinalIgnoreCase))
            {
                _challengerKey = null;
                _challengerStreak = 0;
                return;
            }

            // Different challenger leads: require LeaderHysteresisSpins consecutive spins before switching
            if (string.Equals(_challengerKey, rawTop.Key, StringComparison.OrdinalIgnoreCase))
            {
                _challengerStreak++;
            }
            else
            {
                _challengerKey = rawTop.Key;
                _challengerStreak = 1;
            }

            if (_challengerStreak >= LeaderHysteresisSpins)
            {
                _stickyLeaderKey = rawTop.Key;
                _challengerKey = null;
                _challengerStreak = 0;
            }
        }

        private string? SettlePendingRealBetAndCheckStopsLocked(RouletteSpinRow newRow)
        {
            string? stopMsg = _realBetTracker.Settle(newRow, _settings, enforceStops: _autoBetEnabled, modeLabel: "Auto-Aposta");
            if (!string.IsNullOrEmpty(stopMsg))
            {
                _autoBetEnabled = false;
                _autoBet.SetStatus(stopMsg);
            }
            else if (_realBetTracker.LastBetWasVoided)
            {
                const string voided = "Giro não lido: aposta anterior ficou fora do placar";
                _autoBet.SetStatus(voided);
                LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] {voided}.", true, 4000);
            }
            return stopMsg;
        }

        private string? SettlePendingVirtualBetAndCheckStopsLocked(RouletteSpinRow newRow)
        {
            string? stopMsg = _virtualBetTracker.Settle(newRow, _settings, enforceStops: _simulationModeEnabled, modeLabel: "Simulação");
            if (!string.IsNullOrEmpty(stopMsg))
            {
                _simulationModeEnabled = false;
                _simulationStatus = stopMsg;
            }
            return stopMsg;
        }

        private string BuildCsvSummaryCacheKeyLocked() =>
            string.Join('|',
                (int)_summarySource,
                _rows.Count,
                _rows.Count > 0 ? _rows[^1].Round : 0,
                _settings.PinnedStrategyKey,
                _settings.RankingMode,
                _settings.MovingWindow,
                _settings.WarmupSpins,
                _settings.RequireProfit,
                _settings.AutoBetClicksPerTarget,
                _settings.AutoBetMaxChipsPerSpin,
                _settings.AutoBetClickIntervalMs,
                _settings.AutoBetUseParoliProgression);

        private CasinoSettings CloneReplaySettingsLocked() => new()
        {
            PinnedStrategyKey = _settings.PinnedStrategyKey,
            RankingMode = _settings.RankingMode,
            MovingWindow = _settings.MovingWindow,
            WarmupSpins = _settings.WarmupSpins,
            RequireProfit = _settings.RequireProfit,
            AutoBetClicksPerTarget = _settings.AutoBetClicksPerTarget,
            AutoBetMaxChipsPerSpin = _settings.AutoBetMaxChipsPerSpin,
            AutoBetClickIntervalMs = _settings.AutoBetClickIntervalMs,
            AutoBetUseParoliProgression = _settings.AutoBetUseParoliProgression
        };

        private CasinoSessionSummary? TryGetCachedOrVirtualSummaryLocked(string activeStrategyKey, out string? missingCacheKey)
        {
            missingCacheKey = null;
            if (_summarySource == CasinoSummarySource.VirtualLive)
            {
                string label = _simulationModeEnabled
                    ? $"Banca Virtual Ao Vivo ({_simulator.SessionSpins} giros • sem cliques)"
                    : $"Banca Virtual da Sessão ({_simulator.SessionSpins} giros)";
                return _virtualBetTracker.ToSummary(
                    label,
                    _simulator.SessionSpins,
                    _settings.AutoBetUseParoliProgression,
                    activeStrategyKey);
            }

            string cacheKey = BuildCsvSummaryCacheKeyLocked();
            if (_cachedCsvSummary != null && string.Equals(_cachedCsvSummaryKey, cacheKey, StringComparison.Ordinal))
                return _cachedCsvSummary;

            missingCacheKey = cacheKey;
            return null;
        }

        public CasinoStateSnapshot GetSnapshot(BitmapSource? preview = null, BitmapSource? roi = null)
        {
            RouletteSpinRow[]? replayRows = null;
            CasinoSettings? replaySettings = null;
            bool replayOnlyLastSession = false;
            string? replayCacheKey = null;

            RouletteSpinRow[]? outcomeRows = null;
            CasinoSettings? outcomeSettings = null;
            string? outcomeCacheKey = null;

            lock (_stateLock)
            {
                if (_summarySource != CasinoSummarySource.VirtualLive)
                {
                    string cacheKey = BuildCsvSummaryCacheKeyLocked();
                    if (_cachedCsvSummary == null || !string.Equals(_cachedCsvSummaryKey, cacheKey, StringComparison.Ordinal))
                    {
                        replayRows = _rows.ToArray();
                        replaySettings = CloneReplaySettingsLocked();
                        replayOnlyLastSession = _summarySource == CasinoSummarySource.CsvLastSession;
                        replayCacheKey = cacheKey;
                    }
                }

                string histKey = BuildCsvSummaryCacheKeyLocked();
                if (_rows.Count > 0 && !string.Equals(_historicalOutcomesCacheKey, histKey, StringComparison.Ordinal))
                {
                    outcomeRows = replayRows ?? _rows.ToArray();
                    outcomeSettings = replaySettings ?? CloneReplaySettingsLocked();
                    outcomeCacheKey = histKey;
                }
            }

            // Run potentially expensive CSV replay outside _stateLock so vision/UI threads never stall.
            CasinoSessionSummary? computedSummary = replayRows != null && replaySettings != null
                ? CasinoCsvAnalytics.ReplayHistory(replayRows, replaySettings, replayOnlyLastSession)
                : null;
            Dictionary<int, CasinoSpinOutcome>? computedOutcomes = outcomeRows != null && outcomeSettings != null
                ? CasinoCsvAnalytics.ComputeSpinOutcomes(outcomeRows, outcomeSettings)
                : null;

            lock (_stateLock)
            {
                if (computedSummary != null &&
                    replayCacheKey != null &&
                    _summarySource != CasinoSummarySource.VirtualLive &&
                    string.Equals(BuildCsvSummaryCacheKeyLocked(), replayCacheKey, StringComparison.Ordinal))
                {
                    _cachedCsvSummary = computedSummary;
                    _cachedCsvSummaryKey = replayCacheKey;
                }

                if (computedOutcomes != null &&
                    outcomeCacheKey != null &&
                    string.Equals(BuildCsvSummaryCacheKeyLocked(), outcomeCacheKey, StringComparison.Ordinal))
                {
                    _historicalSpinOutcomes = computedOutcomes;
                    _historicalOutcomesCacheKey = outcomeCacheKey;
                }

                var snapStrategies = _simulator.Snapshot();
                var rec = RouletteCore.ResolveRecommendation(
                    snapStrategies,
                    _currentPrediction,
                    _settings.PinnedStrategyKey,
                    _simulator.SessionSpins,
                    _settings.WarmupSpins,
                    _settings.RequireProfit,
                    _settings.RankingMode,
                    _stickyLeaderKey,
                    _settings.AutoBetMaxChipsPerSpin);

                var top6 = snapStrategies.Values
                    .OrderByDescending(s => RouletteCore.GetRankingKey(s, _settings.RankingMode))
                    .Take(6)
                    .ToList();

                var recent = _rows.Count > 18
                    ? _rows.Skip(_rows.Count - 18).Reverse().ToList()
                    : _rows.AsEnumerable().Reverse().ToList();

                var recentOutcomes = new Dictionary<int, CasinoSpinOutcome>(recent.Count);
                foreach (var r in recent)
                {
                    if (_liveSpinOutcomes.TryGetValue(r.Round, out var liveOutcome))
                        recentOutcomes[r.Round] = liveOutcome;
                    else if (_historicalSpinOutcomes.TryGetValue(r.Round, out var histOutcome))
                        recentOutcomes[r.Round] = histOutcome;
                }

                var realStats = _realBetTracker.ToRealAutoBetStats(_settings.AutoBetUseParoliProgression, rec.Key);
                var summary = TryGetCachedOrVirtualSummaryLocked(rec.Key, out _)
                    ?? computedSummary
                    ?? _virtualBetTracker.ToSummary("Cassino", _simulator.SessionSpins, _settings.AutoBetUseParoliProgression, rec.Key);

                CasinoActivityEntry[] activitySnap;
                lock (_activityLock)
                {
                    activitySnap = _activityLog.ToArray();
                }

                return new CasinoStateSnapshot(
                    IsRunning: _isRunning,
                    IsWindowConnected: _isWindowConnected,
                    WindowInfo: _windowInfo,
                    EngineStatus: _engineStatus,
                    AutoBetEnabled: _autoBetEnabled,
                    AutoBetStatus: _autoBet.LastStatus,
                    AutoBetsExecuted: _autoBet.AutoBetsExecutedThisSession,
                    SimulationModeEnabled: _simulationModeEnabled,
                    SimulationStatus: _simulationStatus,
                    SummarySource: _summarySource,
                    SessionSummary: summary,
                    RealBetStats: realStats,
                    TotalSpins: _rows.Count,
                    SessionSpins: _simulator.SessionSpins,
                    LastSpin: _rows.Count > 0 ? _rows[^1] : null,
                    RecentSpins: recent,
                    RecentSpinOutcomes: recentOutcomes,
                    ActiveRecommendation: rec,
                    TopStrategies: top6,
                    OnnxDetections: _lastOnnxDetections.ToList(),
                    ActivityLog: activitySnap,
                    WindowPreview: preview,
                    RoiPreview: roi,
                    LastTick: DateTime.Now);
            }
        }

        private async Task CaptureLoopAsync(CancellationTokenSource ownedCts, CancellationToken ct)
        {
            bool diamondActive = false;
            int noneStreak = 0;
            var pendingReads = new List<(int Num, double Conf)>();
            long lastSpinTicks = GetLastSpinTicksFromHistory();
            byte[]? captureBuffer = null;

            try
            {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    string targetTitle;
                    string targetClass;
                    CasinoEngineMode mode;
                    double onnxMinConf;
                    bool wantPreview;
                    bool wantOverlay;
                    CasinoSettings antiAfkSettings;

                    lock (_stateLock)
                    {
                        targetTitle = _settings.TargetWindowTitle;
                        targetClass = _settings.TargetWindowClass;
                        mode = _settings.EngineMode;
                        onnxMinConf = _settings.OnnxMinConfidence;
                        wantPreview = _settings.ShowLivePreview;
                        wantOverlay = _settings.OverlayEnabled;
                        antiAfkSettings = _settings.Clone();
                    }

                    CapturedWindowFrame? frame = WindowCaptureHelper.CaptureWindow(targetTitle, targetClass, ref captureBuffer);
                    if (frame == null)
                    {
                        lock (_stateLock)
                        {
                            _isWindowConnected = false;
                            _windowInfo = $"Janela \"{targetTitle}\" não encontrada";
                        }
                        HideOverlay();
                        EmitSnapshot(null, null);
                        await Task.Delay(1200, ct);
                        continue;
                    }

                    lock (_stateLock)
                    {
                        _isWindowConnected = true;
                        _windowInfo = $"{frame.WindowTitle} ({frame.Width}x{frame.Height})";
                    }

                    if (antiAfkSettings.AntiAfkEnabled &&
                        await _antiAfk.TryPulseIfIdleAsync(frame.Hwnd, antiAfkSettings, ct))
                    {
                        AddActivity("ANTIAFK", $"Pulso anti-AFK enviado após {antiAfkSettings.AntiAfkIntervalSeconds}s sem atividade (total: {_antiAfk.PulsesSent}).", "info");
                    }

                    RouletteDetectionResult? detection;
                    List<CasinoOnnxDetection> onnxDets = new();

                    if (mode == CasinoEngineMode.EnsembleNativePlusOnnx)
                    {
                        var votes = new List<RouletteDetectionResult>(3);
                        int activeEngines = 0;

                        if (_onnxEngine.CurrentModel != null)
                        {
                            activeEngines++;
                            var (primarySpin, primaryDets) = _onnxEngine.RunInference(frame, onnxMinConf);
                            onnxDets.AddRange(primaryDets);
                            if (primarySpin != null)
                                votes.Add(primarySpin);
                        }

                        if (_secondaryOnnxEngine.CurrentModel != null)
                        {
                            activeEngines++;
                            var (secSpin, secDets) = _secondaryOnnxEngine.RunInference(frame, onnxMinConf);
                            if (onnxDets.Count == 0)
                                onnxDets.AddRange(secDets);
                            if (secSpin != null)
                                votes.Add(secSpin);
                        }

                        if (_nativeVision.IsReady)
                        {
                            activeEngines++;
                            var nativeSpin = _nativeVision.DetectSpin(frame);
                            if (nativeSpin != null)
                                votes.Add(nativeSpin);
                        }

                        detection = ResolveMultiModelConsensus(votes, activeEngines);
                    }
                    else if (mode == CasinoEngineMode.CasinoOnnxModel && _onnxEngine.CurrentModel != null)
                    {
                        (detection, onnxDets) = _onnxEngine.RunInference(frame, onnxMinConf);
                    }
                    else
                    {
                        detection = _nativeVision.DetectSpin(frame);
                    }

                    lock (_stateLock)
                    {
                        _lastOnnxDetections = onnxDets;
                    }

                    bool triggerAutoBetNow = false;
                    StrategyRecommendation? betRec = null;

                    if (detection == null)
                    {
                        noneStreak++;
                        if (noneStreak >= 3)
                            diamondActive = false;
                        pendingReads.Clear();
                    }
                    else
                    {
                        noneStreak = 0;
                        long nowTicks = Environment.TickCount64;
                        bool cooldownElapsed = lastSpinTicks == 0 || (nowTicks - lastSpinTicks) >= (long)(SpinCooldownSeconds * 1000);

                        if (!diamondActive && cooldownElapsed)
                        {
                            pendingReads.Add((detection.Number, detection.Confidence));
                            if (pendingReads.Count > 4)
                                pendingReads.RemoveAt(0);
                            bool confirmed = pendingReads.Count >= 2 &&
                                             pendingReads[^1].Num == pendingReads[^2].Num;

                            if (confirmed)
                            {
                                diamondActive = true;
                                lastSpinTicks = nowTicks;
                                pendingReads.Clear();

                                RouletteSpinRow newRow;
                                CasinoSpinOutcome liveOutcome;
                                string? stopReason;
                                string? simStopReason;
                                bool realBetVoided;
                                lock (_stateLock)
                                {
                                    DateTime now = DateTime.Now;
                                    int nextRound = _rows.Count > 0 ? _rows[^1].Round + 1 : 1;
                                    int? interval = null;
                                    string curSession = _sessionId;
                                    if (_rows.Count > 0)
                                    {
                                        double diff = (now - _rows[^1].Timestamp).TotalSeconds;
                                        if (diff >= 0 && diff <= 600)
                                        {
                                            interval = (int)diff;
                                            if (!_forceNewSessionId && !string.IsNullOrWhiteSpace(_rows[^1].SessionId))
                                                curSession = _rows[^1].SessionId;
                                        }
                                        else
                                        {
                                            _sessionId = $"ses_{now:yyyyMMdd_HHmmss}";
                                            curSession = _sessionId;
                                        }
                                    }
                                    _forceNewSessionId = false;

                                    newRow = RouletteCore.CreateRow(
                                        nextRound,
                                        now,
                                        detection.Number,
                                        detection.Confidence,
                                        curSession,
                                        interval);

                                    // Evaluate whether the recommendation shown before this spin hit or missed.
                                    var prevRec = RouletteCore.ResolveRecommendation(
                                        _simulator.Strategies,
                                        _currentPrediction,
                                        _settings.PinnedStrategyKey,
                                        _simulator.SessionSpins,
                                        _settings.WarmupSpins,
                                        _settings.RequireProfit,
                                        _settings.RankingMode,
                                        _stickyLeaderKey,
                                        _settings.AutoBetMaxChipsPerSpin);

                                    if (prevRec.IsActionable)
                                    {
                                        var (hit, netUnits, _) = RouletteCore.EvaluateRealTargetsBet(
                                            prevRec.TableTargets,
                                            1,
                                            newRow,
                                            prevRec.TargetWeights);
                                        liveOutcome = new CasinoSpinOutcome(
                                            newRow.Round,
                                            hit,
                                            netUnits,
                                            prevRec.Name,
                                            prevRec.TargetDescription);
                                    }
                                    else
                                    {
                                        liveOutcome = new CasinoSpinOutcome(
                                            newRow.Round,
                                            null,
                                            0,
                                            prevRec.Name,
                                            prevRec.TargetDescription);
                                    }
                                    _liveSpinOutcomes[newRow.Round] = liveOutcome;

                                    stopReason = SettlePendingRealBetAndCheckStopsLocked(newRow);
                                    realBetVoided = _realBetTracker.LastBetWasVoided;
                                    simStopReason = SettlePendingVirtualBetAndCheckStopsLocked(newRow);
                                    _simulator.Settle(newRow, _currentPrediction);
                                    _rows.Add(newRow);
                                    _cachedCsvSummary = null;
                                    _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
                                    UpdateStickyLeaderAfterSpinLocked();

                                    betRec = RouletteCore.ResolveRecommendation(
                                        _simulator.Strategies,
                                        _currentPrediction,
                                        _settings.PinnedStrategyKey,
                                        _simulator.SessionSpins,
                                        _settings.WarmupSpins,
                                        _settings.RequireProfit,
                                        _settings.RankingMode,
                                        _stickyLeaderKey,
                                        _settings.AutoBetMaxChipsPerSpin);

                                    if (_simulationModeEnabled && betRec.IsActionable)
                                    {
                                        int simMult = _virtualBetTracker.GetParoliMultiplier(_settings.AutoBetUseParoliProgression, betRec.Key);
                                        int simClicks = RouletteCore.ComputeClicksPerTarget(
                                            betRec.TableTargets,
                                            betRec.TargetWeights,
                                            _settings.AutoBetClicksPerTarget,
                                            simMult,
                                            _settings.AutoBetClickIntervalMs,
                                            _settings.AutoBetMaxChipsPerSpin);
                                        _virtualBetTracker.PlaceBet(betRec.TableTargets, simClicks, betRec.Key, betRec.TargetWeights);
                                        string multTag = simMult > 1 ? $" • Paroli {simMult}x" : string.Empty;
                                        _simulationStatus = $"SIMULAÇÃO • Aposta virtual em {betRec.TableTargets.Count} alvo(s){multTag} (sem cliques)";
                                    }
                                    else if (_simulationModeEnabled && !betRec.IsActionable)
                                    {
                                        _simulationStatus = $"SIMULAÇÃO • {betRec.Name} (aguardando sinal)";
                                    }

                                    triggerAutoBetNow = _autoBetEnabled &&
                                                        !_simulationModeEnabled &&
                                                        betRec.IsActionable &&
                                                        _realBetTracker.GetStopReason(_settings, "Auto-Aposta") == null;
                                }

                                // Append to CSV outside _stateLock so disk I/O never stalls UI/vision threads.
                                bool savedCsv = RoulettePaperSimulator.AppendCsvRow(CasinoSettings.HistoryCsvPath, newRow);
                                if (!savedCsv)
                                {
                                    AddActivity("CSV", $"Falha ao gravar giro #{newRow.Round} ({newRow.Number}) em historico_cassino.csv!", "error");
                                    LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] Falha ao gravar giro #{newRow.Round} no CSV.");
                                }

                                string outcomeTag = liveOutcome.Hit switch
                                {
                                    true => $" • ✓ ACERTOU ({(liveOutcome.NetUnits >= 0 ? "+" : "")}{liveOutcome.NetUnits}u • {liveOutcome.StrategyName})",
                                    false => $" • ✕ ERROU ({liveOutcome.NetUnits}u • {liveOutcome.StrategyName})",
                                    _ => string.Empty
                                };
                                string activityLevel = liveOutcome.Hit switch
                                {
                                    true => "success",
                                    false => "warn",
                                    _ => newRow.Color == "Verde" ? "success" : "info"
                                };
                                AddActivity(
                                    "GIRO",
                                    $"#{newRow.Round} → {newRow.Number} ({newRow.Color}) • conf {newRow.Confidence:P0}{outcomeTag}",
                                    activityLevel);

                                if (realBetVoided)
                                    AddActivity("AUTO", "Giro fora da janela (≥70s): aposta pendente anulada do placar.", "warn");

                                if (!string.IsNullOrEmpty(stopReason))
                                {
                                    AddActivity("STOP", stopReason, "warn");
                                    LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] {stopReason}", true, 4000);
                                }
                                if (!string.IsNullOrEmpty(simStopReason))
                                {
                                    AddActivity("SIM", simStopReason, "info");
                                    LogManager.Log(LogManager.LogLevel.Info, $"[Cassino Simulação] {simStopReason}", true, 4000);
                                }
                            }
                        }
                    }

                    BitmapSource? previewBmp = null;
                    BitmapSource? roiBmp = null;
                    if (wantPreview)
                    {
                        previewBmp = WindowCaptureHelper.CreatePreviewBitmap(frame, maxWidth: 420);
                        var (rx0, ry0, rx1, ry1) = RouletteVisionEngine.GetDiamondRoi(frame.Width, frame.Height);
                        roiBmp = WindowCaptureHelper.CreateCropBitmap(frame, rx0, ry0, rx1, ry1);
                    }

                    var snapshot = GetSnapshot(previewBmp, roiBmp);
                    if (wantOverlay)
                    {
                        UpdateOverlay(frame, snapshot.ActiveRecommendation, onnxDets, snapshot.AutoBetEnabled, snapshot.RealBetStats);
                    }
                    else
                    {
                        HideOverlay();
                    }

                    StateUpdated?.Invoke(snapshot);

                    if (triggerAutoBetNow && betRec != null)
                    {
                        LaunchAutoBet(betRec);
                    }

                    await Task.Delay(550, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] Erro no loop de captura: {ex.Message}");
                    await Task.Delay(1500, ct);
                }
            }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                try { ownedCts.Dispose(); } catch { }
            }
        }

        /// <summary>Restarting the reader while a result is still on screen must not record the same spin twice.</summary>
        private long GetLastSpinTicksFromHistory()
        {
            lock (_stateLock)
            {
                if (_rows.Count == 0)
                    return 0;

                double age = (DateTime.Now - _rows[^1].Timestamp).TotalSeconds;
                return age is >= 0 and < SpinCooldownSeconds
                    ? Environment.TickCount64 - (long)(age * 1000)
                    : 0;
            }
        }

        internal void LaunchAutoBet(StrategyRecommendation rec)
        {
            var betCts = new CancellationTokenSource();
            CasinoSettings settingsCopy;
            int paroliMult;
            lock (_stateLock)
            {
                // An emergency stop may have arrived after the spin was read: never bet once disarmed.
                if (!_autoBetEnabled || !_isRunning)
                {
                    betCts.Dispose();
                    return;
                }

                var prev = Interlocked.Exchange(ref _betCts, betCts);
                try { prev?.Cancel(); } catch { }

                settingsCopy = new CasinoSettings
                {
                    TargetWindowTitle = _settings.TargetWindowTitle,
                    TargetWindowClass = _settings.TargetWindowClass,
                    AutoBetDelaySeconds = _settings.AutoBetDelaySeconds,
                    AutoBetClickIntervalMs = _settings.AutoBetClickIntervalMs,
                    AutoBetClicksPerTarget = _settings.AutoBetClicksPerTarget,
                    AutoBetMaxChipsPerSpin = _settings.AutoBetMaxChipsPerSpin,
                    AutoBetMaxBetsPerSession = _settings.AutoBetMaxBetsPerSession,
                    AutoBetStopWinUnits = _settings.AutoBetStopWinUnits,
                    AutoBetStopLossUnits = _settings.AutoBetStopLossUnits,
                    AutoBetMaxConsecutiveLosses = _settings.AutoBetMaxConsecutiveLosses,
                    AutoBetUseParoliProgression = _settings.AutoBetUseParoliProgression,
                    AutoBetRequireForeground = _settings.AutoBetRequireForeground,
                    AutoBetPauseOnMouseMove = _settings.AutoBetPauseOnMouseMove
                };
                paroliMult = GetActiveParoliMultiplierLocked(rec.Key);
            }

            var targetsCopy = rec.TableTargets.ToList();
            var weightsCopy = rec.TargetWeights;
            string strategyKey = rec.Key;

            _ = Task.Run(async () =>
            {
                try
                {
                    var bet = await _autoBet.ExecuteBetAsync(targetsCopy, settingsCopy, paroliMult, betCts.Token, weightsCopy);

                    lock (_stateLock)
                    {
                        // Score exactly the chips that were clicked, even when the bet was interrupted halfway.
                        if (bet.Placed)
                            _realBetTracker.PlaceBet(bet.UnitsByTarget.Keys.ToList(), 1, strategyKey, bet.UnitsByTarget);
                        if (bet.ShouldDisarm)
                            _autoBetEnabled = false;
                    }

                    AddActivity("AUTO", bet.Status, bet.ShouldDisarm ? "warn" : (bet.Placed ? "success" : "info"));
                    EmitSnapshot(null, null);
                }
                catch (Exception ex)
                {
                    lock (_stateLock)
                    {
                        _autoBetEnabled = false;
                        _autoBet.SetStatus($"Pausado por erro: {ex.Message}");
                    }
                    AddActivity("AUTO", $"Pausado por erro: {ex.Message}", "error");
                    LogManager.Log(LogManager.LogLevel.Error, $"[Cassino Auto-Aposta] {ex.Message}", true, 4000);
                    EmitSnapshot(null, null);
                }
                finally
                {
                    Interlocked.CompareExchange(ref _betCts, null, betCts);
                    try { betCts.Dispose(); } catch { }
                }
            });
        }

        private void CancelPendingAutoBet()
        {
            var prev = Interlocked.Exchange(ref _betCts, null);
            try { prev?.Cancel(); } catch { }
        }

        private void UpdateOverlay(
            CapturedWindowFrame frame,
            StrategyRecommendation rec,
            List<CasinoOnnxDetection> onnxDets,
            bool autoBetEnabled,
            RealAutoBetStats realStats)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(() =>
            {
                bool active;
                lock (_stateLock)
                {
                    active = !_disposed && _isRunning;
                }
                if (!active)
                {
                    _overlay?.HideOverlay();
                    return;
                }

                bool gameInForeground = WindowCaptureHelper.IsWindowInForeground(frame.Hwnd);
                if (!gameInForeground)
                {
                    _overlay?.HideOverlay();
                    return;
                }

                _overlay ??= new CasinoTableOverlay();
                _overlay.SyncOverlay(
                    frame.Left,
                    frame.Top,
                    frame.Width,
                    frame.Height,
                    rec,
                    onnxDets,
                    autoBetEnabled,
                    realStats);
            });
        }

        private void HideOverlay()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(() => _overlay?.HideOverlay());
        }

        private void EmitSnapshot(BitmapSource? preview, BitmapSource? roi)
        {
            StateUpdated?.Invoke(GetSnapshot(preview, roi));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            AIManager.ExternalCasinoPause = false;
            _onnxEngine.Dispose();
            _secondaryOnnxEngine.Dispose();

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null)
            {
                dispatcher.BeginInvoke(() =>
                {
                    try { _overlay?.Close(); } catch { }
                    _overlay = null;
                });
            }
        }
    }
}
