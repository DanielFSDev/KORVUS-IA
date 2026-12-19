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

    public sealed record CasinoStateSnapshot(
        bool IsRunning,
        bool IsWindowConnected,
        string WindowInfo,
        string EngineStatus,
        bool AutoBetEnabled,
        string AutoBetStatus,
        int AutoBetsExecuted,
        RealAutoBetStats RealBetStats,
        int TotalSpins,
        int SessionSpins,
        RouletteSpinRow? LastSpin,
        IReadOnlyList<RouletteSpinRow> RecentSpins,
        StrategyRecommendation ActiveRecommendation,
        IReadOnlyList<StrategyState> TopStrategies,
        IReadOnlyList<CasinoOnnxDetection> OnnxDetections,
        BitmapSource? WindowPreview,
        BitmapSource? RoiPreview,
        DateTime LastTick);

    internal sealed class CasinoManager : IDisposable
    {
        private const double SpinCooldownSeconds = 22.0;
        private const int LeaderHysteresisSpins = 3;

        private sealed record PendingRealBet(IReadOnlyList<string> Targets, int ClicksPerTarget, string StrategyKey);

        private readonly object _stateLock = new();
        private readonly RouletteVisionEngine _nativeVision = new();
        private readonly CasinoOnnxModelEngine _onnxEngine = new();
        private readonly RoulettePaperSimulator _simulator = new();
        private readonly CasinoAutoBetController _autoBet = new();

        private CasinoSettings _settings;
        private List<RouletteSpinRow> _rows;
        private RoulettePrediction _currentPrediction;
        private string _sessionId;

        // Hysteresis state for Auto #1 leader stability
        private string? _stickyLeaderKey;
        private string? _challengerKey;
        private int _challengerStreak;

        // Real Auto-Bet tracking & Paroli progression
        private PendingRealBet? _pendingRealBet;
        private int _realBetsSettled;
        private int _realHits;
        private int _realNetUnits;
        private int _realConsecutiveLosses;
        private int _realParoliStep;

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
            get { lock (_stateLock) return _settings; }
        }

        public bool IsRunning
        {
            get { lock (_stateLock) return _isRunning; }
        }

        public bool AutoBetEnabled
        {
            get { lock (_stateLock) return _autoBetEnabled; }
        }

        public CasinoManager()
        {
            _settings = CasinoSettings.Load();
            _sessionId = $"ses_{DateTime.Now:yyyyMMdd_HHmmss}";
            _rows = RoulettePaperSimulator.LoadCsvHistory(CasinoSettings.HistoryCsvPath);
            _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);

            if (_settings.EngineMode == CasinoEngineMode.CasinoOnnxModel &&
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
        }

        public List<string> GetAvailableOnnxModels() => CasinoOnnxModelEngine.ListAvailableModels();

        public CasinoOnnxModelInfo? GetLoadedOnnxModelInfo() => _onnxEngine.CurrentModel;

        public bool SelectEngineMode(CasinoEngineMode mode, string? onnxModelFileName, out string status)
        {
            lock (_stateLock)
            {
                _settings.EngineMode = mode;
                if (!string.IsNullOrWhiteSpace(onnxModelFileName))
                    _settings.SelectedOnnxModel = onnxModelFileName;

                if (mode == CasinoEngineMode.CasinoOnnxModel)
                {
                    if (string.IsNullOrWhiteSpace(_settings.SelectedOnnxModel))
                    {
                        status = "Selecione ou importe um modelo .onnx exclusivo do Cassino em bin/models/casino.";
                        _engineStatus = status;
                        _settings.Save();
                        EmitSnapshot(null, null);
                        return false;
                    }

                    bool ok = _onnxEngine.LoadModel(_settings.SelectedOnnxModel, out string loadMsg);
                    _engineStatus = ok ? $"ONNX: {loadMsg}" : loadMsg;
                    status = _engineStatus;
                    _settings.Save();
                    EmitSnapshot(null, null);
                    return ok;
                }

                _onnxEngine.Unload();
                _engineStatus = _nativeVision.IsReady
                    ? "Motor Nativo (Templates Roleta 10/10)"
                    : "Aviso: templates embutidos indisponíveis";
                status = _engineStatus;
                _settings.Save();
                EmitSnapshot(null, null);
                return true;
            }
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
                File.Copy(sourceFilePath, destPath, overwrite: true);
                importedName = safeName;

                return SelectEngineMode(CasinoEngineMode.CasinoOnnxModel, safeName, out status);
            }
            catch (Exception ex)
            {
                status = $"Falha ao importar modelo: {ex.Message}";
                return false;
            }
        }

        public void Start()
        {
            lock (_stateLock)
            {
                if (_isRunning || _disposed)
                    return;

                _isRunning = true;
                _windowInfo = $"Procurando janela \"{_settings.TargetWindowTitle}\"...";
                _loopCts = new CancellationTokenSource();
                var ct = _loopCts.Token;
                _loopTask = Task.Run(() => CaptureLoopAsync(ct), ct);
            }

            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Leitor ativado.", true, 2000);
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
                _autoBetEnabled = false;
                _isWindowConnected = false;
                _windowInfo = "Leitor desativado";
                _autoBet.SetStatus("Desativado");
                cts = _loopCts;
                _loopCts = null;
            }

            CancelPendingAutoBet();
            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }

            HideOverlay();
            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Leitor desativado.", true, 2000);
            EmitSnapshot(null, null);
        }

        public void SetAutoBetEnabled(bool enabled)
        {
            lock (_stateLock)
            {
                if (enabled && !_isRunning)
                {
                    _autoBetEnabled = false;
                    _autoBet.SetStatus("Ative o leitor do Cassino primeiro");
                }
                else
                {
                    _autoBetEnabled = enabled;
                    _autoBet.SetStatus(enabled ? "Armado — aguardando próximo giro" : "Desativado");
                }
            }

            if (!enabled)
                CancelPendingAutoBet();

            LogManager.Log(
                enabled ? LogManager.LogLevel.Warning : LogManager.LogLevel.Info,
                enabled
                    ? "[Cassino] Auto-Aposta ATIVADO (pressione Emergency Stop ou mova o mouse para pausar)."
                    : "[Cassino] Auto-Aposta desativado.",
                true,
                3000);

            EmitSnapshot(null, null);
        }

        public void EmergencyDisableAutoBet(string reason = "Parada de emergência")
        {
            bool wasEnabled;
            lock (_stateLock)
            {
                wasEnabled = _autoBetEnabled;
                _autoBetEnabled = false;
                _autoBet.SetStatus($"Pausado ({reason})");
            }

            CancelPendingAutoBet();
            if (wasEnabled)
                EmitSnapshot(null, null);
        }

        public void UpdateSettings(Action<CasinoSettings> mutator, bool regeneratePrediction = false)
        {
            lock (_stateLock)
            {
                string prevRanking = _settings.RankingMode;
                string prevPinned = _settings.PinnedStrategyKey;
                mutator(_settings);
                _settings.Normalize();
                _settings.Save();
                if (prevRanking != _settings.RankingMode || prevPinned != _settings.PinnedStrategyKey)
                    ResetLeaderHysteresis();
                if (regeneratePrediction)
                    _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
            }

            if (!_settings.OverlayEnabled)
                HideOverlay();

            EmitSnapshot(null, null);
        }

        public void ResetSimulationSession()
        {
            lock (_stateLock)
            {
                _simulator.Reset();
                _autoBet.ResetSessionCounter();
                ResetLeaderHysteresis();
                ResetRealBetStats();
                _sessionId = $"ses_{DateTime.Now:yyyyMMdd_HHmmss}";
                _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
            }

            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Sessão, placar real e banca simulada resetados.", true, 2000);
            EmitSnapshot(null, null);
        }

        public void ClearHistory()
        {
            lock (_stateLock)
            {
                _rows.Clear();
                _simulator.Reset();
                _autoBet.ResetSessionCounter();
                ResetLeaderHysteresis();
                ResetRealBetStats();
                _currentPrediction = RouletteCore.GeneratePrediction(_rows, _settings.MovingWindow);
                try
                {
                    if (File.Exists(CasinoSettings.HistoryCsvPath))
                        File.Delete(CasinoSettings.HistoryCsvPath);
                }
                catch { }
            }

            LogManager.Log(LogManager.LogLevel.Info, "[Cassino] Histórico de giros limpo.", true, 2000);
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
            _pendingRealBet = null;
            _realBetsSettled = 0;
            _realHits = 0;
            _realNetUnits = 0;
            _realConsecutiveLosses = 0;
            _realParoliStep = 0;
        }

        private int GetActiveParoliMultiplierLocked(string strategyKey)
        {
            bool useParoli = _settings.AutoBetUseParoliProgression ||
                             string.Equals(strategyKey, "paroli", StringComparison.OrdinalIgnoreCase);
            return useParoli ? (1 << Math.Clamp(_realParoliStep, 0, 2)) : 1;
        }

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
                stickyLeaderKey: null);

            if (!rawTop.IsActionable || string.IsNullOrEmpty(rawTop.Key))
            {
                ResetLeaderHysteresis();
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
                stickyLeaderKey: _stickyLeaderKey);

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
            if (_pendingRealBet == null)
                return null;

            var bet = _pendingRealBet;
            _pendingRealBet = null;

            var (hit, netUnits, _) = RouletteCore.EvaluateRealTargetsBet(bet.Targets, bet.ClicksPerTarget, newRow);
            _realBetsSettled++;
            _realNetUnits += netUnits;

            if (hit)
            {
                _realHits++;
                _realConsecutiveLosses = 0;
                _realParoliStep = (_realParoliStep + 1) % 3;
            }
            else if (netUnits < 0)
            {
                _realConsecutiveLosses++;
                _realParoliStep = 0;
            }

            if (_autoBetEnabled)
            {
                if (_settings.AutoBetStopWinUnits > 0 && _realNetUnits >= _settings.AutoBetStopWinUnits)
                {
                    _autoBetEnabled = false;
                    string msg = $"Stop-Win atingido (+{_realNetUnits} un.) — Auto-Aposta pausado!";
                    _autoBet.SetStatus(msg);
                    return msg;
                }

                if (_settings.AutoBetStopLossUnits > 0 && _realNetUnits <= -_settings.AutoBetStopLossUnits)
                {
                    _autoBetEnabled = false;
                    string msg = $"Stop-Loss atingido ({_realNetUnits} un.) — Auto-Aposta pausado!";
                    _autoBet.SetStatus(msg);
                    return msg;
                }

                if (_settings.AutoBetMaxConsecutiveLosses > 0 && _realConsecutiveLosses >= _settings.AutoBetMaxConsecutiveLosses)
                {
                    _autoBetEnabled = false;
                    string msg = $"Stop: {_realConsecutiveLosses} erros seguidos — Auto-Aposta pausado!";
                    _autoBet.SetStatus(msg);
                    return msg;
                }
            }

            return null;
        }

        public CasinoStateSnapshot GetSnapshot(BitmapSource? preview = null, BitmapSource? roi = null)
        {
            lock (_stateLock)
            {
                var snapStrategies = _simulator.Snapshot();
                var rec = RouletteCore.ResolveRecommendation(
                    snapStrategies,
                    _currentPrediction,
                    _settings.PinnedStrategyKey,
                    _simulator.SessionSpins,
                    _settings.WarmupSpins,
                    _settings.RequireProfit,
                    _settings.RankingMode,
                    _stickyLeaderKey);

                var top6 = snapStrategies.Values
                    .OrderByDescending(s => RouletteCore.GetRankingKey(s, _settings.RankingMode))
                    .Take(6)
                    .ToList();

                var recent = _rows.Count > 18
                    ? _rows.Skip(_rows.Count - 18).Reverse().ToList()
                    : _rows.AsEnumerable().Reverse().ToList();

                var realStats = new RealAutoBetStats(
                    _realBetsSettled,
                    _realHits,
                    _realNetUnits,
                    _realConsecutiveLosses,
                    _realParoliStep,
                    GetActiveParoliMultiplierLocked(rec.Key),
                    _pendingRealBet != null);

                return new CasinoStateSnapshot(
                    IsRunning: _isRunning,
                    IsWindowConnected: _isWindowConnected,
                    WindowInfo: _windowInfo,
                    EngineStatus: _engineStatus,
                    AutoBetEnabled: _autoBetEnabled,
                    AutoBetStatus: _autoBet.LastStatus,
                    AutoBetsExecuted: _autoBet.AutoBetsExecutedThisSession,
                    RealBetStats: realStats,
                    TotalSpins: _rows.Count,
                    SessionSpins: _simulator.SessionSpins,
                    LastSpin: _rows.Count > 0 ? _rows[^1] : null,
                    RecentSpins: recent,
                    ActiveRecommendation: rec,
                    TopStrategies: top6,
                    OnnxDetections: _lastOnnxDetections.ToList(),
                    WindowPreview: preview,
                    RoiPreview: roi,
                    LastTick: DateTime.Now);
            }
        }

        private async Task CaptureLoopAsync(CancellationToken ct)
        {
            bool diamondActive = false;
            int noneStreak = 0;
            var pendingReads = new List<(int Num, double Conf)>();
            long lastSpinTicks = 0;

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

                    lock (_stateLock)
                    {
                        targetTitle = _settings.TargetWindowTitle;
                        targetClass = _settings.TargetWindowClass;
                        mode = _settings.EngineMode;
                        onnxMinConf = _settings.OnnxMinConfidence;
                        wantPreview = _settings.ShowLivePreview;
                        wantOverlay = _settings.OverlayEnabled;
                    }

                    CapturedWindowFrame? frame = WindowCaptureHelper.CaptureWindow(targetTitle, targetClass);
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

                    RouletteDetectionResult? detection;
                    List<CasinoOnnxDetection> onnxDets = new();

                    if (mode == CasinoEngineMode.CasinoOnnxModel && _onnxEngine.CurrentModel != null)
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
                            bool confirmed = pendingReads.Count >= 2 &&
                                             pendingReads[^1].Num == pendingReads[^2].Num;

                            if (confirmed)
                            {
                                diamondActive = true;
                                lastSpinTicks = nowTicks;
                                pendingReads.Clear();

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
                                            curSession = _rows[^1].SessionId;
                                        }
                                        else
                                        {
                                            _sessionId = $"ses_{now:yyyyMMdd_HHmmss}";
                                            curSession = _sessionId;
                                        }
                                    }

                                    var newRow = RouletteCore.CreateRow(
                                        nextRound,
                                        now,
                                        detection.Number,
                                        detection.Confidence,
                                        curSession,
                                        interval);

                                    string? stopReason = SettlePendingRealBetAndCheckStopsLocked(newRow);
                                    _simulator.Settle(newRow, _currentPrediction);
                                    _rows.Add(newRow);
                                    RoulettePaperSimulator.AppendCsvRow(CasinoSettings.HistoryCsvPath, newRow);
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
                                        _stickyLeaderKey);

                                    triggerAutoBetNow = _autoBetEnabled && betRec.IsActionable;
                                    if (!string.IsNullOrEmpty(stopReason))
                                    {
                                        LogManager.Log(LogManager.LogLevel.Warning, $"[Cassino] {stopReason}", true, 4000);
                                    }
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
                        UpdateOverlay(frame, snapshot.ActiveRecommendation, onnxDets, snapshot.RealBetStats);
                    }
                    else
                    {
                        HideOverlay();
                    }

                    StateUpdated?.Invoke(snapshot);

                    if (triggerAutoBetNow && betRec != null)
                    {
                        LaunchAutoBet(frame, betRec);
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

        private void LaunchAutoBet(CapturedWindowFrame frame, StrategyRecommendation rec)
        {
            CancelPendingAutoBet();
            var betCts = new CancellationTokenSource();
            _betCts = betCts;

            CasinoSettings settingsCopy;
            int paroliMult;
            lock (_stateLock)
            {
                settingsCopy = new CasinoSettings
                {
                    AutoBetDelaySeconds = _settings.AutoBetDelaySeconds,
                    AutoBetClickIntervalMs = _settings.AutoBetClickIntervalMs,
                    AutoBetClicksPerTarget = _settings.AutoBetClicksPerTarget,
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
            string strategyKey = rec.Key;

            _ = Task.Run(async () =>
            {
                var (placed, aborted, effClicks, _) = await _autoBet.ExecuteBetAsync(
                    frame.Hwnd,
                    frame.Left,
                    frame.Top,
                    frame.Width,
                    frame.Height,
                    targetsCopy,
                    settingsCopy,
                    paroliMult,
                    betCts.Token);

                lock (_stateLock)
                {
                    if (placed && effClicks > 0)
                    {
                        _pendingRealBet = new PendingRealBet(targetsCopy, effClicks, strategyKey);
                    }
                    if (aborted)
                    {
                        _autoBetEnabled = false;
                    }
                }

                EmitSnapshot(null, null);
            }, betCts.Token);
        }

        private void CancelPendingAutoBet()
        {
            var prev = Interlocked.Exchange(ref _betCts, null);
            try { prev?.Cancel(); } catch { }
            try { prev?.Dispose(); } catch { }
        }

        private void UpdateOverlay(
            CapturedWindowFrame frame,
            StrategyRecommendation rec,
            List<CasinoOnnxDetection> onnxDets,
            RealAutoBetStats realStats)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            dispatcher.BeginInvoke(() =>
            {
                if (_disposed || !_isRunning)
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
                    _autoBetEnabled,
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
            _onnxEngine.Dispose();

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
