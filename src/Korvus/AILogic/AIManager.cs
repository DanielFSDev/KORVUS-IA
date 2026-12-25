using AILogic;
using Korvus.Casino;
using Korvus.Class;
using Class;
using InputLogic;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Newtonsoft.Json.Linq;
using Other;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using Visuality;
using static AILogic.MathUtil;
using static Other.LogManager;

namespace Korvus.AILogic
{
    internal class AIManager : IDisposable
    {
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
        private static extern uint TimeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
        private static extern uint TimeEndPeriod(uint uPeriod);

        private static readonly TimeSpan BenchmarkWarmupMinimumDuration = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan BenchmarkWarmupMaximumDuration = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan BenchmarkSampleDuration = TimeSpan.FromSeconds(10);
        private const int BenchmarkWarmupMinimumInferences = 30;
        private const int BenchmarkStabilityWindow = 8;

        #region Variables

        private int _currentImageSize;
        private readonly object _sizeLock = new object();
        private volatile bool _sizeChangePending = false;

        public void PauseForSizeChange()
        {
            lock (_sizeLock)
            {
                _sizeChangePending = true;
            }
        }

        public int IMAGE_SIZE => _currentImageSize;
        private int NUM_DETECTIONS { get; set; } = 8400;
        private bool IsDynamicModel { get; set; } = false;
        internal bool IsDynamic => IsDynamicModel;
        internal string ModelPath => _modelPath;

        public static bool CurrentModelIsDynamic { get; private set; } = false;
        public static volatile bool ExternalAutoPause;
        public static volatile bool ExternalUnfocusedPause;
        public static volatile bool ExternalAbBenchmarkPause;
        public static volatile bool ExternalCasinoPause;
        public static volatile bool ExternalTriggerPause;
        public static volatile bool ExternalRobRunFocused;
        public static volatile bool LastReticleOnEnemy;
        private static int _lastReticleStateRaw;
        public static ReticleState LastReticleState
        {
            get => (ReticleState)Volatile.Read(ref _lastReticleStateRaw);
            private set => Volatile.Write(ref _lastReticleStateRaw, (int)value);
        }
        public static volatile int AutoMissCaptureCount;
        private static double _lastInferenceMs;
        public static double LastInferenceMs => Volatile.Read(ref _lastInferenceMs);
        private int ModelFixedSize { get; set; } = 640;
        private int NUM_CLASSES { get; set; } = 1;
        private Dictionary<int, string> _modelClasses = new Dictionary<int, string>
        {
            { 0, "enemy" }
        };
        public Dictionary<int, string> ModelClasses => _modelClasses;
        public static event Action<Dictionary<int, string>>? ClassesUpdated;
        public static event Action<int>? ImageSizeUpdated;
        public static event Action<bool>? DynamicModelStatusChanged;

        private const int SAVE_FRAME_COOLDOWN_MS = 500;

        private DateTime lastSavedTime = DateTime.MinValue;
        private readonly Queue<ulong> _recentSavedFrameHashes = new(32);
        private static int _savedCapturesSinceQuotaCheck;
        private static long _lastQuotaCheckTicks;
        private long _lastRealDetectionTicks;
        private long _lastRedReticleTicks;
        private long _redReticleNoBoxSinceTicks;
        private long _lastAutoMissSaveTicks;
        private float _lastTargetBoxHeightPx;
        private bool _lastTargetUsedWideCrop;
        private long _lastCloseTargetTicks;
        private long _lastCenterTargetTicks;
        private long _lastEngagedWideCropTicks;
        private long _nextAimDiagTicks;
        private long _nextMoveDiagTicks;
        private string _diagReticleInfo = "";
        private string _diagDetectionInfo = "";
        private int _diagFramesSaved;
        private long _lastDiagFrameSaveTicks;

        private void TrySaveDiagFrame(Bitmap? frame)
        {
            if (frame is null)
                return;

            Bitmap sourceFrame = frame;
            if (_diagFramesSaved >= 60 ||
                !Dictionary.toggleState.TryGetValue("Debug Mode", out var dbg) || dbg != true)
                return;

            long now = Stopwatch.GetTimestamp();
            if (now - _lastDiagFrameSaveTicks < Stopwatch.Frequency / 4)
                return;

            _lastDiagFrameSaveTicks = now;
            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debug_frames");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, $"frame_{_diagFramesSaved:D2}_{DateTime.Now:HHmmssfff}.png");
                using var clone = new Bitmap(sourceFrame);
                clone.Save(path, ImageFormat.Png);
                _diagFramesSaved++;
            }
            catch
            {
            }
        }

        private void LogAimDiag(string message)
        {
            if (!Dictionary.toggleState.TryGetValue("Debug Mode", out var dbg) || dbg != true)
                return;

            long now = Stopwatch.GetTimestamp();
            if (now < Volatile.Read(ref _nextAimDiagTicks))
                return;

            Volatile.Write(ref _nextAimDiagTicks, now + Stopwatch.Frequency / 4);
            LogManager.Log(LogLevel.Info, "[AIMDIAG] " + message);
        }

        private void LogMoveDiag(string message)
        {
            if (!Dictionary.toggleState.TryGetValue("Debug Mode", out var dbg) || dbg != true)
                return;

            long now = Stopwatch.GetTimestamp();
            if (now < Volatile.Read(ref _nextMoveDiagTicks))
                return;

            Volatile.Write(ref _nextMoveDiagTicks, now + Stopwatch.Frequency / 4);
            LogManager.Log(LogLevel.Info, "[AIMDIAG] " + message);
        }
        private AimProcessingDecisions.AdaptiveCombatAdjustments _currentAdaptive = new(0.38f, 1.0, 1.0, "Padrão");
        private readonly List<Prediction> _reusableRawPredictions = new(32);
        private readonly List<Prediction> _reusableFilteredPredictions = new(24);
        private readonly List<(RectangleF Rect, NameplateState State)> _preFilterNameplates = new(24);
        private readonly List<NameplateState> _reusableNameplates = new(24);
        private readonly List<Prediction> _reusableWideRawPredictions = new(32);
        private readonly List<Prediction> _reusableWidePredictions = new(24);
        private readonly List<Prediction> _reusableSinglePrediction = new(1);
        private List<string>? _outputNames;
        private RectangleF LastDetectionBox;
        private readonly List<OverlayDetection> _lastFrameDetections = new(16);
        private KalmanPrediction kalmanPrediction;
        private WiseTheFoxPrediction wtfpredictionManager;
        private ShalloePredictionV2 shalloePrediction;

        private int ScreenWidth => DisplayManager.ScreenWidth;
        private int ScreenHeight => DisplayManager.ScreenHeight;
        private int ScreenLeft => DisplayManager.ScreenLeft;
        private int ScreenTop => DisplayManager.ScreenTop;

        private readonly RunOptions? _modeloptions;
        private InferenceSession? _onnxModel;
        private System.IO.FileStream? _modelLockStream;
        private readonly string _modelPath;
        private bool _usingAccelerator;

        private Task? _aiLoopTask;
        private CancellationTokenSource? _aiLoopCancellation;
        private volatile bool _isAiLoopRunning;
        private volatile bool _benchmarkMode;
        private volatile bool _suppressOutputActions;
        private volatile bool _lastPredictionRanInference;
        private readonly SemaphoreSlim _inferenceGate = new(1, 1);
        private bool _disposed;

        private double CenterXTranslated = 0;
        private double CenterYTranslated = 0;

        private int iterationCount = 0;
        private long totalTime = 0;

        private int detectedX { get; set; }
        private int detectedY { get; set; }

        public double AIConf = 0;

        private DenseTensor<float>? _reusableTensor;
        private float[]? _reusableInputArray;
        private float[]? _reusableReticleSnapshot;
        private List<NamedOnnxValue>? _reusableInputs;

        private readonly Dictionary<string, BenchmarkData> _benchmarks = new();
        private readonly object _benchmarkLock = new();

        private readonly object _overlaySync = new();
        private OverlayRenderPayload? _pendingOverlayPayload;
        private int _overlayDispatchScheduled;

        private sealed record OverlayRenderPayload(
            DetectedPlayerWindow Window,
            bool Clear,
            OverlayDetection[]? Detections,
            bool ShowConfidence,
            bool ShowTracers,
            string TracerPosition,
            double OverlayOpacity,
            bool DynamicConfidenceColors);

        private readonly CaptureManager _captureManager = new();
        private readonly TargetLockSelector _targetLock = new();
        private readonly TemporalDetectionFilter _temporalFilter = new();
        private volatile bool _displayResetPending;
        public Task<bool> InitializationTask { get; }
        public bool IsLoaded => _onnxModel != null && _outputNames != null;
        #endregion Variables

        #region Benchmarking

        private class BenchmarkData
        {
            public long TotalTime { get; set; }
            public int CallCount { get; set; }
            public long MinTime { get; set; } = long.MaxValue;
            public long MaxTime { get; set; }
            public double AverageTime => CallCount > 0 ? (double)TotalTime / CallCount : 0;
        }

        private static readonly IDisposable NoopBenchmark = new NullScope();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private IDisposable Benchmark(string name)
        {
            return _benchmarkMode ? new BenchmarkScope(this, name) : NoopBenchmark;
        }

        private sealed class NullScope : IDisposable
        {
            public void Dispose() { }
        }

        private class BenchmarkScope : IDisposable
        {
            private readonly AIManager _manager;
            private readonly string _name;
            private readonly Stopwatch _sw;

            public BenchmarkScope(AIManager manager, string name)
            {
                _manager = manager;
                _name = name;
                _sw = Stopwatch.StartNew();
            }

            public void Dispose()
            {
                _sw.Stop();
                _manager.RecordBenchmark(_name, _sw.ElapsedMilliseconds);
            }
        }

        private void RecordBenchmark(string name, long elapsedMs)
        {
            lock (_benchmarkLock)
            {
                if (!_benchmarks.TryGetValue(name, out var data))
                {
                    data = new BenchmarkData();
                    _benchmarks[name] = data;
                }

                data.TotalTime += elapsedMs;
                data.CallCount++;
                data.MinTime = Math.Min(data.MinTime, elapsedMs);
                data.MaxTime = Math.Max(data.MaxTime, elapsedMs);
            }
        }

        public void PrintBenchmarks()
        {
            lock (_benchmarkLock)
            {
                var lines = new List<string>
                {
                    "=== AIManager Performance Benchmarks ==="
                };

                foreach (var kvp in _benchmarks.OrderBy(x => x.Key))
                {
                    var data = kvp.Value;
                    lines.Add($"{kvp.Key}: Avg={data.AverageTime:F2}ms, Min={data.MinTime}ms, Max={data.MaxTime}ms, Count={data.CallCount}");
                }

                lines.Add($"Overall FPS: {(iterationCount > 0 ? 1000.0 / (totalTime / (double)iterationCount) : 0):F2}");

                Log(LogLevel.Info, string.Join(Environment.NewLine, lines));
            }
        }

        #endregion Benchmarking

        public AIManager(string modelPath)
        {
            _modelPath = modelPath;

            _currentImageSize = AimSettings.ImageSize;
            DisplayManager.DisplayChanged += OnDisplayChanged;

            if (AimSettings.ScreenCaptureMethod == "DirectX")
            {
                _captureManager.InitializeDxgiDuplication();
            }

            kalmanPrediction = new KalmanPrediction();
            wtfpredictionManager = new WiseTheFoxPrediction();
            shalloePrediction = new ShalloePredictionV2();

            _modeloptions = new RunOptions();

            InitializationTask = Task.Run(() => InitializeModel(modelPath));
        }

        #region Models

        private async Task<bool> InitializeModel(string modelPath)
        {
            using (Benchmark("ModelInitialization"))
            {

                string engineName = OnnxModelSessionFactory.BuildEngineDisplayName;
                try
                {
                    if (!await LoadModelAsync(modelPath, useAccelerator: true))
                    {
                        return false;
                    }

                    _usingAccelerator = true;
                    Log(LogLevel.Info, $"Modelo carregado via {engineName}.", true, 3000);
                    return true;
                }
                catch (Exception ex)
                {
                    Log(LogLevel.Error, $"Erro ao iniciar o modelo via {engineName}: {ex.Message}\n\nUsando CPU (desempenho pode ser pior).", true);

                    try
                    {
                        bool loaded = await LoadModelAsync(modelPath, useAccelerator: false);
                        _usingAccelerator = loaded ? false : _usingAccelerator;
                        if (loaded)
                        {
                            Log(LogLevel.Info, "Modelo carregado via CPU (ONNX Runtime).", true, 3000);
                        }
                        return loaded;
                    }
                    catch (Exception e)
                    {
                        Log(LogLevel.Error, $"Erro ao iniciar o modelo via CPU: {e.Message}", true);
                        return false;
                    }
                }
            }
        }

        private Task<bool> LoadModelAsync(string modelPath, bool useAccelerator)
        {
            try
            {
                OnnxModelLoadResult loadedModel = OnnxModelSessionFactory.Load(modelPath, useAccelerator);
                _onnxModel = loadedModel.Session;
                _outputNames = loadedModel.OutputNames;
                _modelLockStream = loadedModel.ModelLockStream;

                if (!ValidateOnnxShape())
                {
                    DisposeLoadedModel();
                    return Task.FromResult(false);
                }
            }
            catch
            {
                DisposeLoadedModel();
                throw;
            }

            _isAiLoopRunning = true;
            _aiLoopCancellation?.Dispose();
            _aiLoopCancellation = new CancellationTokenSource();
            CancellationToken loopCancellation = _aiLoopCancellation.Token;
            _aiLoopTask = Task.Factory.StartNew(
                () => AiLoopAsync(loopCancellation),
                loopCancellation,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default).Unwrap();
            return Task.FromResult(true);
        }

        private void DisposeLoadedModel()
        {
            _onnxModel?.Dispose();
            _onnxModel = null;
            _outputNames = null;
            _modelLockStream?.Dispose();
            _modelLockStream = null;
        }

        private bool ValidateOnnxShape()
        {
            if (_onnxModel != null)
            {
                var inputMetadata = _onnxModel.InputMetadata;
                var outputMetadata = _onnxModel.OutputMetadata;

                Log(LogLevel.Info, "=== Model Metadata ===");
                Log(LogLevel.Info, "Input Metadata:");

                bool isDynamic = false;
                int fixedInputSize = 0;

                foreach (var kvp in inputMetadata)
                {
                    string dimensionsStr = string.Join("x", kvp.Value.Dimensions);
                    Log(LogLevel.Info, $"  Name: {kvp.Key}, Dimensions: {dimensionsStr}");

                    if (kvp.Value.Dimensions.Any(d => d == -1))
                    {
                        isDynamic = true;
                    }
                    else if (kvp.Value.Dimensions.Length == 4)
                    {

                        fixedInputSize = kvp.Value.Dimensions[2];
                    }
                }

                Log(LogLevel.Info, "Output Metadata:");
                foreach (var kvp in outputMetadata)
                {
                    string dimensionsStr = string.Join("x", kvp.Value.Dimensions);
                    Log(LogLevel.Info, $"  Name: {kvp.Key}, Dimensions: {dimensionsStr}");
                }

                IsDynamicModel = isDynamic;
                CurrentModelIsDynamic = isDynamic;

                if (IsDynamicModel)
                {

                    NUM_DETECTIONS = CalculateNumDetections(IMAGE_SIZE);
                    LoadClasses();
                    ImageSizeUpdated?.Invoke(IMAGE_SIZE);
                    Log(LogLevel.Info, $"Loaded dynamic model - using selected image size {IMAGE_SIZE}x{IMAGE_SIZE} with {NUM_DETECTIONS} detections", true, 3000);
                }
                else
                {

                    ModelFixedSize = fixedInputSize;

                    var supportedSizes = new[] { "640", "512", "416", "320", "256", "160" };
                    var fixedSizeStr = fixedInputSize.ToString();

                    if (!supportedSizes.Contains(fixedSizeStr))
                    {
                        Log(LogLevel.Error,
                            $"Model requires unsupported size {fixedInputSize}x{fixedInputSize}. Supported sizes are: {string.Join(", ", supportedSizes)}",
                            true, 10000);
                        return false;
                    }

                    NUM_DETECTIONS = CalculateNumDetections(fixedInputSize);
                    _currentImageSize = fixedInputSize;

                    if (fixedInputSize != AimSettings.ImageSize)
                    {

                        Log(LogLevel.Warning,
                            $"Fixed-size model expects {fixedInputSize}x{fixedInputSize}. Automatically adjusting Image Size setting.",
                            true, 3000);

                        AimSettings.ImageSize = fixedInputSize;

                        Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            try
                            {
                                var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                                if (mainWindow?.SettingsMenuControlInstance != null)
                                {
                                    mainWindow.SettingsMenuControlInstance.UpdateImageSizeDropdown(fixedSizeStr);
                                }
                            }
                            catch { }
                        });
                    }

                    ImageSizeUpdated?.Invoke(fixedInputSize);
                    LoadClasses();

                    var expectedShape = new int[] { 1, 4 + NUM_CLASSES, NUM_DETECTIONS };
                    if (outputMetadata.Count == 0 || !outputMetadata.Values.All(metadata => metadata.Dimensions.SequenceEqual(expectedShape)))
                    {
                        Log(LogLevel.Error,
                            $"Output shape does not match the expected shape of {string.Join("x", expectedShape)}.\nThis model will not work with KORVUS IA, please use an YOLOv8 model converted to ONNXv8.",
                            true, 10000);
                        return false;
                    }

                    Log(LogLevel.Info, $"Loaded fixed-size model: {fixedInputSize}x{fixedInputSize}", true, 2000);
                }

                DynamicModelStatusChanged?.Invoke(IsDynamicModel);

                return true;
            }

            return false;
        }

        private void LoadClasses()
        {
            if (_onnxModel == null) return;
            _modelClasses.Clear();

            try
            {
                var metadata = _onnxModel.ModelMetadata;

                if (metadata != null &&
                    metadata.CustomMetadataMap.TryGetValue("names", out string? value) &&
                    !string.IsNullOrEmpty(value))
                {
                    JObject data = JObject.Parse(value);
                    if (data != null && data.Type == JTokenType.Object)
                    {
                        foreach (var item in data)
                        {
                            if (int.TryParse(item.Key, out int classId) && item.Value?.Type == JTokenType.String)
                            {
                                _modelClasses[classId] = item.Value.ToString();
                            }
                        }
                        NUM_CLASSES = _modelClasses.Count > 0 ? _modelClasses.Keys.Max() + 1 : 1;
                        Log(LogLevel.Info, $"Loaded {_modelClasses.Count} class(es) from model metadata: {data.ToString(Newtonsoft.Json.Formatting.None)}", false);
                    }
                    else
                    {
                        Log(LogLevel.Error, "Model metadata 'names' field is not a valid JSON object.", true);
                    }
                }
                else
                {
                    Log(LogLevel.Error, "Model metadata does not contain 'names' field for classes.", true);
                }
                ClassesUpdated?.Invoke(new Dictionary<int, string>(_modelClasses));
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"Error loading classes: {ex.Message}", true);
            }
        }

        #endregion Models

        #region AI

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool ShouldProcess()
        {
            if (ExternalAutoPause || ExternalUnfocusedPause || ExternalAbBenchmarkPause || ExternalCasinoPause)
                return false;

            if (AimSettings.ShowDetectedPlayer)
                return true;

            bool activeInput = AimSettings.ConstantAiTracking
                               || InputLogic.InputBindingManager.IsHoldingBinding("Aim Keybind")
                               || InputLogic.InputBindingManager.IsHoldingBinding("Second Aim Keybind");

            return activeInput && (AimSettings.AimAssist || AimSettings.AutoTrigger || AimSettings.SprayMode);
        }

        private async Task AiLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            }
            catch
            {
            }

            bool timerBoosted = false;
            try
            {
                // Request 1ms Windows timer resolution so Task.Delay(1) wakes in ~1-2ms instead of 15.6ms.
                timerBoosted = TimeBeginPeriod(1) == 0;
            }
            catch
            {
            }

            Stopwatch stopwatch = new();

            try
            {
                while (_isAiLoopRunning && !cancellationToken.IsCancellationRequested)
                {
                    bool sizeChangePending;
                    lock (_sizeLock)
                    {
                        sizeChangePending = _sizeChangePending;
                    }

                    if (_benchmarkMode)
                    {
                        await Task.Delay(10, cancellationToken);
                        continue;
                    }

                    stopwatch.Restart();

                    try
                    {
                        if (sizeChangePending)
                        {
                            await Task.Delay(1, cancellationToken);
                            continue;
                        }

                        _captureManager.HandlePendingDisplayChanges();

                        using (Benchmark("AILoopIteration"))
                        {
                            UpdateFOV();

                            if (ShouldProcess())
                            {

                                Prediction? closestPrediction;
                                using (Benchmark("GetClosestPrediction"))
                                {
                                    await _inferenceGate.WaitAsync(cancellationToken);
                                    try
                                    {
                                        closestPrediction = GetClosestPrediction();
                                    }
                                    finally
                                    {
                                        _inferenceGate.Release();
                                    }
                                }

                                if (closestPrediction == null)
                                {
                                    if (!_lastPredictionRanInference)
                                    {
                                        MouseManager.ApplyRecoilControlTick(allowFiring: CanApplyRecoilControl());
                                        continue;
                                    }

                                    DisableOverlay(Dictionary.DetectedPlayerOverlay);

                                    // If ROB RUN's center reticle dot turned red (e.g. enemy inside a car or close-up torso missed by YOLO),
                                    // allow AutoTrigger/Spray Mode to fire directly from the verified red enemy reticle.
                                    if (AimSettings.EnemyReticleCheck && LastReticleOnEnemy &&
                                        !(AimSettings.IgnoreGreenAllyReticle && LastReticleState == ReticleState.AllyGreen))
                                    {
                                        await AutoTrigger(hasYoloBox: false);
                                        MouseManager.ApplyRecoilControlTick(allowFiring: CanApplyRecoilControl());
                                        continue;
                                    }

                                    double msSinceReal = _lastRealDetectionTicks > 0
                                        ? (Stopwatch.GetTimestamp() - _lastRealDetectionTicks) * 1000.0 / Stopwatch.Frequency
                                        : double.MaxValue;

                                    bool holdThroughMiss = !_suppressOutputActions
                                        && !ExternalAutoPause
                                        && !ExternalUnfocusedPause
                                        && !ExternalAbBenchmarkPause
                                        && !ExternalCasinoPause
                                        && !ExternalTriggerPause
                                        && !CasinoAutoBetController.IsAutoBettingActive
                                        && AimProcessingDecisions.ShouldHoldSprayThroughMiss(
                                            AimSettings.SprayMode,
                                            MouseManager.IsMouseButtonDown,
                                            InputBindingManager.IsHoldingBinding("Aim Keybind"),
                                            InputBindingManager.IsHoldingBinding("Second Aim Keybind"),
                                            AimSettings.ConstantAiTracking,
                                            msSinceReal,
                                            AimSettings.SprayHoldGraceMs);

                                    if (!holdThroughMiss)
                                    {
                                        MouseManager.ResetSprayState();
                                    }

                                    MouseManager.ApplyRecoilControlTick(allowFiring: CanApplyRecoilControl());
                                    continue;
                                }

                                using (Benchmark("CalculateCoordinates"))
                                {
                                    CalculateCoordinates(Dictionary.DetectedPlayerOverlay, closestPrediction.Value);
                                }

                                using (Benchmark("HandleAim"))
                                {
                                    HandleAim(closestPrediction.Value);
                                }

                                using (Benchmark("AutoTrigger"))
                                {
                                    await AutoTrigger();
                                }

                                MouseManager.ApplyRecoilControlTick(allowFiring: CanApplyRecoilControl());

                                totalTime += stopwatch.ElapsedMilliseconds;
                                iterationCount++;
                            }
                            else
                            {
                                if (ExternalUnfocusedPause || ExternalAbBenchmarkPause || ExternalCasinoPause)
                                {
                                    LastReticleOnEnemy = false;
                                    LastReticleState = ReticleState.Neutral;
                                    DisableOverlay(Dictionary.DetectedPlayerOverlay);
                                    MouseManager.ResetSprayState();
                                    MouseManager.ResetRecoilState();
                                    await Task.Delay(100, cancellationToken);
                                }
                                else if (ExternalAutoPause)
                                {
                                    LastReticleOnEnemy = false;
                                    LastReticleState = ReticleState.Neutral;
                                    DisableOverlay(Dictionary.DetectedPlayerOverlay);
                                    MouseManager.ResetSprayState();
                                    MouseManager.ResetRecoilState();
                                    await Task.Delay(10, cancellationToken);
                                }
                                else
                                {
                                    LogAimDiag($"skip process: AutoPause={ExternalAutoPause} Unfocused={ExternalUnfocusedPause} AbBench={ExternalAbBenchmarkPause} Casino={ExternalCasinoPause} Trigger={ExternalTriggerPause}; ShowDetected={AimSettings.ShowDetectedPlayer} AimAssist={AimSettings.AimAssist} Constant={AimSettings.ConstantAiTracking} AimKey={InputBindingManager.IsHoldingBinding("Aim Keybind")} SecondAimKey={InputBindingManager.IsHoldingBinding("Second Aim Keybind")}");
                                    MouseManager.ResetSprayState();
                                    MouseManager.ApplyRecoilControlTick(allowFiring: CanApplyRecoilControl(requireFocusOrAimKey: true));
                                    await Task.Delay(1, cancellationToken);
                                }
                            }
                        }
                    }
                    finally
                    {
                        stopwatch.Stop();
                        await ApplyFpsLimitAsync(stopwatch, cancellationToken);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"AI loop stopped: {ex.Message}", true, 5000);
            }
            finally
            {
                if (timerBoosted)
                {
                    try { TimeEndPeriod(1); } catch { }
                }
                MouseManager.ResetSprayState();
                DisableOverlay(Dictionary.DetectedPlayerOverlay);
            }
        }

        private static async Task ApplyFpsLimitAsync(Stopwatch iterationStopwatch, CancellationToken cancellationToken)
        {

            bool isAiming = AimSettings.ConstantAiTracking
                            || InputLogic.InputBindingManager.IsHoldingBinding("Aim Keybind")
                            || InputLogic.InputBindingManager.IsHoldingBinding("Second Aim Keybind");

            int fpsLimit;
            if (isAiming)
            {
                fpsLimit = AimSettings.AiFpsLimit;
            }
            else if (AimSettings.ShowDetectedPlayer)
            {
                fpsLimit = AimSettings.AiFpsLimit > 0 ? Math.Min(AimSettings.AiFpsLimit, 60) : 60;
            }
            else
            {
                fpsLimit = 30;
            }

            if (fpsLimit <= 0)
                return;

            double targetMilliseconds = 1000.0 / fpsLimit;
            double remainingMilliseconds = targetMilliseconds - iterationStopwatch.Elapsed.TotalMilliseconds;
            if (remainingMilliseconds > 1)
            {
                await Task.Delay((int)Math.Floor(remainingMilliseconds), cancellationToken);
            }
        }

        #region AI Loop Functions

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private async Task AutoTrigger(bool hasYoloBox = true)
        {
            if (_suppressOutputActions || ExternalTriggerPause || ExternalUnfocusedPause || ExternalCasinoPause || CasinoAutoBetController.IsAutoBettingActive)
            {
                MouseManager.ResetSprayState();
                return;
            }

            if (AimSettings.IgnoreGreenAllyReticle && LastReticleState == ReticleState.AllyGreen)
            {
                MouseManager.ResetSprayState();
                return;
            }

            if (!AimProcessingDecisions.ShouldAttemptAutoTrigger(
                AimSettings.AutoTrigger,
                AimSettings.SprayMode,
                InputBindingManager.IsHoldingBinding("Aim Keybind"),
                InputBindingManager.IsHoldingBinding("Second Aim Keybind"),
                AimSettings.ConstantAiTracking))
            {
                CheckSprayRelease();
                return;
            }

            double msSinceRealForBurst = _lastRealDetectionTicks > 0
                ? (Stopwatch.GetTimestamp() - _lastRealDetectionTicks) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            float burstBoxHeight = hasYoloBox
                ? _lastTargetBoxHeightPx
                : (msSinceRealForBurst <= 250.0 ? _lastTargetBoxHeightPx : 0f);
            var rangeAdj = WeaponProfileManager.GetRangeAdjustments(WeaponProfileManager.ActiveRangePreset);
            bool useAutoBurst = rangeAdj.ForceAutoBurst ??
                AimProcessingDecisions.ShouldUseAutoBurst(AimSettings.AutoBurstByDistance, burstBoxHeight, IMAGE_SIZE);

            if (AimSettings.EnemyReticleCheck)
            {
                if (!LastReticleOnEnemy)
                {
                    if (AimSettings.SprayMode && MouseManager.IsMouseButtonDown)
                    {
                        double msSinceReticle = _lastRedReticleTicks > 0
                            ? (Stopwatch.GetTimestamp() - _lastRedReticleTicks) * 1000.0 / Stopwatch.Frequency
                            : double.MaxValue;
                        // When already spraying a YOLO-locked hostile target, allow a wider flicker grace
                        // (420ms at point-blank where muzzle flash/smoke covers the center dot, 260ms at mid/long range).
                        bool isPointBlankBox = hasYoloBox && _lastTargetBoxHeightPx >= IMAGE_SIZE * 0.45f;
                        double effGraceMs = isPointBlankBox
                            ? Math.Max(AimSettings.SprayHoldGraceMs, 420.0)
                            : (hasYoloBox ? Math.Max(AimSettings.SprayHoldGraceMs, 260.0) : AimSettings.SprayHoldGraceMs);
                        if (msSinceReticle > effGraceMs)
                            MouseManager.ResetSprayState();
                    }
                    return;
                }

                // Reticle dot is confirmed red on an enemy -> fire directly without blocking on YOLO box gate.
                await MouseManager.DoTriggerClick(detectionBox: null, bypassSprayGate: true, useAutoBurst: useAutoBurst);
                return;
            }

            if (!hasYoloBox)
                return;

            if (AimSettings.SprayMode)
            {
                await MouseManager.DoTriggerClick(LastDetectionBox, useAutoBurst: useAutoBurst);
                return;
            }

            if (AimSettings.CursorCheck)
            {
                if (MouseManager.IsAimPointInsideBox(LastDetectionBox))
                {
                    await MouseManager.DoTriggerClick(LastDetectionBox);
                }
            }
            else
            {
                await MouseManager.DoTriggerClick();
            }
        }
        private void CheckSprayRelease()
        {
            if (!MouseManager.IsMouseButtonDown) return;

            if (!AimProcessingDecisions.ShouldKeepSprayActive(
                AimSettings.SprayMode,
                InputBindingManager.IsHoldingBinding("Aim Keybind"),
                InputBindingManager.IsHoldingBinding("Second Aim Keybind"),
                AimSettings.ConstantAiTracking))
            {
                MouseManager.ResetSprayState();
            }
        }

        private void UpdateFOV()
        {
            if (AimSettings.DetectionAreaType != "Closest to Mouse" || !AimSettings.ShowFov)
                return;

            try
            {
                var mousePosition = WinAPICaller.GetCursorPosition();

                if (!DisplayManager.IsPointInCurrentDisplay(new System.Windows.Point(mousePosition.X, mousePosition.Y)))
                {
                    return;
                }

                var displayRelativeX = mousePosition.X - DisplayManager.ScreenLeft;
                var displayRelativeY = mousePosition.Y - DisplayManager.ScreenTop;

                var fovWindow = Dictionary.FOVWindow;
                var dispatcher = Application.Current?.Dispatcher;
                if (fovWindow != null && dispatcher != null)
                {
                    dispatcher.BeginInvoke(() =>
                        fovWindow.CenterAtDisplayPoint(displayRelativeX, displayRelativeY));
                }
            }
            catch
            {
            }
        }

        private void DisableOverlay(DetectedPlayerWindow? DetectedPlayerOverlay)
        {
            if (DetectedPlayerOverlay == null || Application.Current == null)
                return;

            ScheduleCoalescedOverlay(new OverlayRenderPayload(
                Window: DetectedPlayerOverlay,
                Clear: true,
                Detections: null,
                ShowConfidence: false,
                ShowTracers: false,
                TracerPosition: string.Empty,
                OverlayOpacity: 1.0,
                DynamicConfidenceColors: false));
        }

        private void UpdateOverlay(DetectedPlayerWindow DetectedPlayerOverlay, Prediction closestPrediction)
        {
            if (Application.Current == null)
                return;

            OverlayDetection[] snapshot = _lastFrameDetections.Count > 0
                ? _lastFrameDetections.ToArray()
                : [new OverlayDetection(LastDetectionBox, closestPrediction.ClassName ?? string.Empty, closestPrediction.Confidence, true)];

            ScheduleCoalescedOverlay(new OverlayRenderPayload(
                Window: DetectedPlayerOverlay,
                Clear: false,
                Detections: snapshot,
                ShowConfidence: AimSettings.ShowAiConfidence,
                ShowTracers: AimSettings.ShowTracers,
                TracerPosition: AimSettings.TracerPosition,
                OverlayOpacity: AimSettings.OverlayOpacity,
                DynamicConfidenceColors: AimSettings.DynamicConfidenceColors));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool CanApplyRecoilControl(bool requireFocusOrAimKey = false)
        {
            if (_suppressOutputActions ||
                ExternalAutoPause ||
                ExternalUnfocusedPause ||
                ExternalAbBenchmarkPause ||
                ExternalCasinoPause ||
                ExternalTriggerPause ||
                CasinoAutoBetController.IsAutoBettingActive)
            {
                return false;
            }

            if (!requireFocusOrAimKey)
                return true;

            return ExternalRobRunFocused ||
                   InputBindingManager.IsHoldingBinding("Aim Keybind") ||
                   InputBindingManager.IsHoldingBinding("Second Aim Keybind");
        }

        private void ScheduleCoalescedOverlay(OverlayRenderPayload payload)
        {
            lock (_overlaySync)
            {
                _pendingOverlayPayload = payload;
            }

            if (Interlocked.CompareExchange(ref _overlayDispatchScheduled, 1, 0) != 0)
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                Interlocked.Exchange(ref _overlayDispatchScheduled, 0);
                return;
            }

            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(FlushPendingOverlay));
        }

        private void FlushPendingOverlay()
        {
            try
            {
                OverlayRenderPayload? latest;
                lock (_overlaySync)
                {
                    latest = _pendingOverlayPayload;
                    _pendingOverlayPayload = null;
                }

                if (latest == null)
                    return;

                if (latest.Clear)
                {
                    latest.Window.ClearDetections();
                }
                else if (latest.Detections != null)
                {
                    latest.Window.RenderDetections(
                        latest.Detections,
                        latest.ShowConfidence,
                        latest.ShowTracers,
                        latest.TracerPosition,
                        latest.OverlayOpacity,
                        latest.DynamicConfidenceColors);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _overlayDispatchScheduled, 0);
                bool hasMore;
                lock (_overlaySync)
                {
                    hasMore = _pendingOverlayPayload != null;
                }
                var dispatcher = Application.Current?.Dispatcher;
                if (hasMore && dispatcher != null && Interlocked.CompareExchange(ref _overlayDispatchScheduled, 1, 0) == 0)
                {
                    dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(FlushPendingOverlay));
                }
            }
        }

        private void CalculateCoordinates(DetectedPlayerWindow? DetectedPlayerOverlay, Prediction closestPrediction)
        {
            AIConf = closestPrediction.Confidence;

            if (AimSettings.ShowDetectedPlayer && DetectedPlayerOverlay != null)
            {
                using (Benchmark("UpdateOverlay"))
                {
                    UpdateOverlay(DetectedPlayerOverlay, closestPrediction);
                }
                if (!AimSettings.AimAssist) return;
            }

            double YOffset = AimSettings.YOffset;
            double XOffset = AimSettings.XOffset;

            var rect = closestPrediction.Rectangle;

            // CaptureTargetSelector crops IMAGE_SIZE x IMAGE_SIZE in 1:1 physical screen pixels.
            float rawDx = (rect.X + rect.Width * 0.5f) - (IMAGE_SIZE * 0.5f);
            detectedX = (int)MathF.Round((ScreenWidth * 0.5f) + rawDx + (float)XOffset);
            detectedY = CalculateDetectedY(YOffset, closestPrediction);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int CalculateDetectedY(double YOffset, Prediction closestPrediction)
        {
            var rect = closestPrediction.Rectangle;
            float yBase = rect.Y;
            float yAdjustment;

            if (PredictionFilter.IsCompactTargetClass(closestPrediction.ClassName))
            {
                // Head / in-vehicle occupant boxes are already centered around the exposed head/upper torso.
                _currentAdaptive = AimProcessingDecisions.ComputeAdaptiveCombat(
                    AimSettings.AdaptiveCombatProfile,
                    rect.Height,
                    IMAGE_SIZE,
                    0.45f);
                yAdjustment = rect.Height * 0.45f;
            }
            else
            {
                float baseRatio;
                double? weaponYOverride = AimSettings.PerWeaponOverrides
                    ? WeaponProfileManager.ResolveForWeapon(WeaponProfileManager.ActiveWeaponKey)?.YOffsetPercentOverride
                    : null;

                if (weaponYOverride.HasValue)
                {
                    baseRatio = (float)(Math.Clamp(weaponYOverride.Value, 5.0, 95.0) / 100.0);
                }
                else if (AimSettings.YAxisPercentageAdjustment)
                {
                    baseRatio = (float)(AimSettings.YOffsetPercent / 100.0);
                }
                else
                {
                    baseRatio = AimSettings.AimingBoundariesAlignment switch
                    {
                        "Top" => 0.18f,
                        "Center" => 0.38f,
                        "Bottom" => 0.85f,
                        _ => 0.38f
                    };
                }

                var rangeAdj = WeaponProfileManager.GetRangeAdjustments(WeaponProfileManager.ActiveRangePreset);
                if (rangeAdj.Preset != CombatRangePreset.Standard)
                {
                    baseRatio = Math.Clamp(baseRatio + rangeAdj.YRatioDelta, MathF.Max(0.10f, rangeAdj.MinYRatio), 0.85f);
                }

                _currentAdaptive = AimProcessingDecisions.ComputeAdaptiveCombat(
                    AimSettings.AdaptiveCombatProfile,
                    rect.Height,
                    IMAGE_SIZE,
                    baseRatio);

                float effectiveRatio = AimProcessingDecisions.CalculateHeadToChestYRatio(
                    _currentAdaptive.EffectiveYRatio,
                    MouseManager.GetActiveSprayDurationMs(),
                    AimSettings.SprayHeadToChest);

                effectiveRatio = AimProcessingDecisions.AdjustYRatioForClippedCloseTarget(
                    effectiveRatio,
                    rect,
                    IMAGE_SIZE,
                    isWideCrop: _lastTargetUsedWideCrop);

                yAdjustment = rect.Height * effectiveRatio;
            }

            float rawDy = (yBase + yAdjustment) - (IMAGE_SIZE * 0.5f);
            return (int)MathF.Round((ScreenHeight * 0.5f) + rawDy - (float)YOffset);
        }

        private void HandleAim(Prediction closestPrediction)
        {
            if (_suppressOutputActions || ExternalUnfocusedPause || ExternalCasinoPause || CasinoAutoBetController.IsAutoBettingActive)
            {
                LogAimDiag($"aim blocked before gate: suppress={_suppressOutputActions} unfocused={ExternalUnfocusedPause} casino={ExternalCasinoPause} autobet={CasinoAutoBetController.IsAutoBettingActive}; {_diagReticleInfo}; {_diagDetectionInfo}");
                return;
            }

            if (AimSettings.IgnoreGreenAllyReticle && LastReticleState == ReticleState.AllyGreen)
            {
                LogAimDiag($"aim blocked: ally green reticle; {_diagDetectionInfo}");
                return;
            }

            double msSinceRedReticle = _lastRedReticleTicks > 0
                ? (Stopwatch.GetTimestamp() - _lastRedReticleTicks) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            // Sync RedReticleOnlyAim grace with active spray/point-blank grace so muzzle flash / smoke never drops aim assist mid-spray.
            bool isFiringNow = MouseManager.IsMouseButtonDown ||
                               Korvus.MouseMovementLibraries.StandardMouseSupport.StandardMouse.IsLeftButtonPhysicallyDown();
            double redAimGraceMs = isFiringNow
                ? (_lastTargetBoxHeightPx >= IMAGE_SIZE * 0.45f
                    ? Math.Max(AimSettings.SprayHoldGraceMs, 420.0)
                    : Math.Max(AimSettings.SprayHoldGraceMs, 260.0))
                : 220.0;
            if (!AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(
                AimSettings.RedReticleOnlyAim,
                LastReticleOnEnemy,
                msSinceRedReticle,
                graceMs: redAimGraceMs))
            {
                LogAimDiag($"GATE BLOCK redOnly={AimSettings.RedReticleOnlyAim} lastOnEnemy={LastReticleOnEnemy} sinceRedMs={msSinceRedReticle:F0} graceMs={redAimGraceMs:F0}; {_diagReticleInfo}; {_diagDetectionInfo}");
                return;
            }

            if (AimSettings.AimAssist &&
                (AimSettings.ConstantAiTracking ||
                 InputBindingManager.IsHoldingBinding("Aim Keybind") ||
                 InputBindingManager.IsHoldingBinding("Second Aim Keybind")))
            {
                if (AimSettings.YieldToManualMouse && ManualMouseYieldTracker.Shared.IsYielding(out double yieldRemMs))
                {
                    MouseManager.ResetMotionState();
                    LogAimDiag($"aim yielded to manual mouse (rem={yieldRemMs:F0}ms); {_diagReticleInfo}; {_diagDetectionInfo}");
                    return;
                }

                var rangeAdj = WeaponProfileManager.GetRangeAdjustments(WeaponProfileManager.ActiveRangePreset);
                double weaponSensMult = AimSettings.PerWeaponOverrides
                    ? (WeaponProfileManager.ResolveForWeapon(WeaponProfileManager.ActiveWeaponKey)?.SensitivityMultiplier ?? 1.0)
                    : 1.0;
                double effDeadzoneScale = _currentAdaptive.DeadzoneScale * rangeAdj.DeadzoneMultiplier;
                double effSensScale = _currentAdaptive.SensitivityScale * rangeAdj.SensitivityMultiplier * weaponSensMult;
                bool strongLock = AimSettings.StrongEnemyLock;

                if (AimSettings.Predictions)
                {
                    HandlePredictions(kalmanPrediction, closestPrediction, detectedX, detectedY, effDeadzoneScale, effSensScale, strongLock);
                }
                else
                {
                    LogMoveDiag($"MOVE detected=({detectedX},{detectedY}) center=({ScreenWidth / 2},{ScreenHeight / 2}) dx={detectedX - (ScreenWidth / 2)} dy={(AimSettings.XAxisOnly ? 0 : detectedY - (ScreenHeight / 2))} sens={AimSettings.MouseSensitivity} strong={strongLock}; {_diagReticleInfo}; {_diagDetectionInfo}");
                    MouseManager.MoveCrosshair(
                        detectedX,
                        detectedY,
                        deadzoneScale: effDeadzoneScale,
                        sensitivityScale: effSensScale,
                        strongEnemyLock: strongLock);
                }
            }
        }

        private void HandlePredictions(
            KalmanPrediction kalmanPrediction,
            Prediction closestPrediction,
            int detectedX,
            int detectedY,
            double deadzoneScale,
            double sensitivityScale,
            bool strongEnemyLock)
        {
            var predictionMethod = AimSettings.PredictionMethod;
            switch (predictionMethod)
            {
                case "Kalman Filter":
                    KalmanPrediction.Detection detection = new()
                    {
                        X = detectedX,
                        Y = detectedY,
                        Timestamp = DateTime.UtcNow
                    };

                    kalmanPrediction.UpdateKalmanFilter(detection);
                    var predictedPosition = kalmanPrediction.GetKalmanPosition();

                    MouseManager.MoveCrosshair(
                        predictedPosition.X,
                        predictedPosition.Y,
                        deadzoneScale: deadzoneScale,
                        sensitivityScale: sensitivityScale,
                        strongEnemyLock: strongEnemyLock);
                    break;

                case "Shall0e's Prediction":

                    shalloePrediction.UpdatePosition(detectedX, detectedY);
                    MouseManager.MoveCrosshair(
                        shalloePrediction.GetSPX(),
                        shalloePrediction.GetSPY(),
                        deadzoneScale: deadzoneScale,
                        sensitivityScale: sensitivityScale,
                        strongEnemyLock: strongEnemyLock);
                    break;

                case "wisethef0x's EMA Prediction":
                    WiseTheFoxPrediction.WTFDetection wtfdetection = new()
                    {
                        X = detectedX,
                        Y = detectedY,
                        Timestamp = DateTime.UtcNow
                    };

                    wtfpredictionManager.UpdateDetection(wtfdetection);
                    var wtfpredictedPosition = wtfpredictionManager.GetEstimatedPosition();
                    MouseManager.MoveCrosshair(
                        wtfpredictedPosition.X,
                        wtfpredictedPosition.Y,
                        deadzoneScale: deadzoneScale,
                        sensitivityScale: sensitivityScale,
                        strongEnemyLock: strongEnemyLock);
                    break;
            }
        }

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {
            _displayResetPending = true;
        }

        private Prediction? GetClosestPrediction(bool useMousePosition = true)
        {
            _lastPredictionRanInference = false;
            if (_displayResetPending)
            {
                _displayResetPending = false;
                _targetLock.Reset();
                _temporalFilter.Reset();
                kalmanPrediction.Reset();
                wtfpredictionManager.Reset();
                shalloePrediction.Reset();
                _lastFrameDetections.Clear();
            }

            Rectangle detectionBox = CreateDetectionBox(useMousePosition);

            if (_reusableInputArray == null || _reusableInputArray.Length != 3 * IMAGE_SIZE * IMAGE_SIZE)
            {
                _reusableInputArray = new float[3 * IMAGE_SIZE * IMAGE_SIZE];
            }
            float[] inputArray = _reusableInputArray;

            bool engaged = AimSettings.ConstantAiTracking
                || InputBindingManager.IsHoldingBinding("Aim Keybind")
                || InputBindingManager.IsHoldingBinding("Second Aim Keybind");

            bool debugModeActive = Dictionary.toggleState.TryGetValue("Debug Mode", out var debugFlag) && debugFlag == true;
            long preCaptureTicks = Stopwatch.GetTimestamp();
            bool wantDiagFrameNow = debugModeActive && _diagFramesSaved < 60 &&
                                    (preCaptureTicks - _lastDiagFrameSaveTicks) >= Stopwatch.Frequency / 4;
            bool needBitmap = AimSettings.CollectDataWhilePlaying || wantDiagFrameNow;
            var rangeAdjForCrop = WeaponProfileManager.GetRangeAdjustments(WeaponProfileManager.ActiveRangePreset);
            bool wideCropEnabled = rangeAdjForCrop.ForceWideCrop ?? AimSettings.CloseRangeWideCrop;
            bool shouldPrepareWideGpuCopy = !_benchmarkMode && wideCropEnabled && (
                engaged ||
                LastReticleOnEnemy ||
                (_lastCloseTargetTicks > 0 && ((preCaptureTicks - _lastCloseTargetTicks) * 1000.0 / Stopwatch.Frequency) <= 1200.0));
            Rectangle? prepareWideBox = null;
            if (shouldPrepareWideGpuCopy)
            {
                int wideSize = Math.Min(Math.Min(ScreenWidth, ScreenHeight), (int)Math.Round(IMAGE_SIZE * 1.85));
                if (wideSize > IMAGE_SIZE)
                {
                    var displayBounds = new Rectangle(ScreenLeft, ScreenTop, ScreenWidth, ScreenHeight);
                    prepareWideBox = CaptureTargetSelector.SelectDetectionBox(
                        AimSettings.DetectionAreaType,
                        wideSize,
                        displayBounds,
                        default,
                        false);
                }
            }

            Bitmap? frame;
            bool captured;
            using (Benchmark("ScreenGrab"))
            {
                captured = _captureManager.CaptureToFloat(detectionBox, inputArray, IMAGE_SIZE,
                    allowStaleCache: _benchmarkMode, needBitmap: needBitmap, out frame, prepareWideBox: prepareWideBox);
            }

            if (!captured)
            {
                // A normal DXGI WaitTimeout just means the game hasn't presented a new frame yet;
                // do not wipe active reticle/detection state or spam capture-failed diagnostics.
                if (_captureManager.LastCaptureWasTimeout)
                    return null;

                LogAimDiag($"capture failed box={detectionBox} display={DisplayManager.ScreenLeft},{DisplayManager.ScreenTop},{DisplayManager.ScreenWidth}x{DisplayManager.ScreenHeight} reticle={LastReticleState}");
                // Never let stale red-reticle state or last-frame boxes auto-fire on a dead frame.
                LastReticleOnEnemy = false;
                _lastFrameDetections.Clear();
                return null;
            }

            ReticleDetectionResult reticleResult = !_benchmarkMode
                ? EnemyReticleDetector.DetectReticle(inputArray, IMAGE_SIZE)
                : new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);
            LastReticleState = reticleResult.State;
            bool reticleRed = reticleResult.State == ReticleState.EnemyRed;
            int centerIdx = (IMAGE_SIZE / 2 * IMAGE_SIZE) + (IMAGE_SIZE / 2);
            int centerPlane = IMAGE_SIZE * IMAGE_SIZE;
            _diagReticleInfo = $"reticle={reticleResult.State} red={reticleRed} corePx={reticleResult.CoreColorPixels} ring={reticleResult.RingColorRatio:F2} center=({inputArray[centerIdx]:F2},{inputArray[centerPlane + centerIdx]:F2},{inputArray[centerPlane * 2 + centerIdx]:F2})";
            LastReticleOnEnemy = reticleRed;
            if (reticleRed)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                _lastRedReticleTicks = nowTicks;
                _lastRealDetectionTicks = nowTicks;
                _lastCloseTargetTicks = nowTicks;
            }
            else if (AimSettings.IgnoreGreenAllyReticle && reticleResult.State == ReticleState.AllyGreen)
            {
                _redReticleNoBoxSinceTicks = 0;
                _lastTargetBoxHeightPx = 0f;
                _targetLock.Reset();
                _lastFrameDetections.Clear();
                MouseManager.ResetSprayState();
                // Mark as processed so AiLoopAsync immediately clears any stale overlay box.
                _lastPredictionRanInference = true;
                return null;
            }

            IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? results = null;
            Tensor<float>? outputTensor = null;

            try
            {

                if (_reusableTensor == null || _reusableTensor.Dimensions[2] != IMAGE_SIZE)
                {
                    _reusableTensor = new DenseTensor<float>(inputArray, new int[] { 1, 3, IMAGE_SIZE, IMAGE_SIZE });
                    _reusableInputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("images", _reusableTensor) };
                }
                else
                {

                }

                if (_onnxModel == null) return null;
                using (Benchmark("ModelInference"))
                {
                    long inferStart = Stopwatch.GetTimestamp();
                    results = _onnxModel.Run(_reusableInputs, _outputNames, _modeloptions);
                    double inferMs = (Stopwatch.GetTimestamp() - inferStart) * 1000.0 / Stopwatch.Frequency;
                    Volatile.Write(ref _lastInferenceMs, inferMs);
                    _lastPredictionRanInference = true;
                    outputTensor = results[0].AsTensor<float>();
                }

                if (outputTensor == null)
                {
                    Log(LogLevel.Error, "Model inference returned null output tensor.", true, 2000);
                    SaveFrame(frame);
                    return null;
                }

                float FovSize = (float)AimSettings.FovSize;
                float fovMinX = (IMAGE_SIZE - FovSize) / 2.0f;
                float fovMaxX = (IMAGE_SIZE + FovSize) / 2.0f;
                float fovMinY = (IMAGE_SIZE - FovSize) / 2.0f;
                float fovMaxY = (IMAGE_SIZE + FovSize) / 2.0f;

                float minConfidence = AimSettings.MinimumConfidence;
                string selectedClass = AimSettings.TargetClass;
                bool smartFilter = !_benchmarkMode && AimSettings.SmartTargetFilter;
                bool maskWeapon = !_benchmarkMode && AimSettings.MaskWeaponZone;
                bool maskThirdPersonSelf = !_benchmarkMode && AimSettings.ThirdPersonSupport;
                bool filterBlueAllies = !_benchmarkMode && AimSettings.IgnoreGreenAllyReticle;
                float horizontalStretch = (float)DisplayManager.CurrentHorizontalStretchFactor;

                List<Prediction> KDPredictions;
                using (Benchmark("PrepareKDTreeData"))
                {
                    long nowPrimaryTicks = Stopwatch.GetTimestamp();
                    bool recentlyLockedAtCenter = !_benchmarkMode && engaged &&
                        _lastCenterTargetTicks > 0 &&
                        ((nowPrimaryTicks - _lastCenterTargetTicks) * 1000.0 / Stopwatch.Frequency) <= 320.0;

                    // When ROB RUN's red center dot already confirmed an enemy under the crosshair,
                    // accept lower-confidence close-range YOLO boxes so high MinConf never drops point-blank torsos.
                    // Also allow center-only occlusion continuity (50% min conf) when already locked at center
                    // so 1st-person iron sights covering the lower torso don't drop the target.
                    float primaryMinConf = (!_benchmarkMode && reticleRed)
                        ? MathF.Min(minConfidence, 0.35f)
                        : (recentlyLockedAtCenter
                            ? MathF.Min(minConfidence, 0.50f)
                            : minConfidence);

                    KDPredictions = PredictionFilter.CreatePredictions(
                        outputTensor,
                        detectionBox,
                        IMAGE_SIZE,
                        NUM_DETECTIONS,
                        NUM_CLASSES,
                        _modelClasses,
                        primaryMinConf,
                        selectedClass,
                        fovMinX,
                        fovMaxX,
                        fovMinY,
                        fovMaxY,
                        applySmartFilter: smartFilter,
                        maskWeaponZone: maskWeapon,
                        maskThirdPersonSelf: maskThirdPersonSelf,
                        reuseRawBuffer: _reusableRawPredictions,
                        reuseOutputBuffer: _reusableFilteredPredictions,
                        allowCloseRangeFullFrame: !_benchmarkMode && (reticleRed || recentlyLockedAtCenter),
                        horizontalStretchFactor: horizontalStretch);

                    // Keep below-MinConf boxes ONLY when they physically cover/touch the center crosshair.
                    if (!_benchmarkMode && primaryMinConf < minConfidence)
                    {
                        float halfImg = IMAGE_SIZE * 0.5f;
                        float centerMargin = reticleRed ? 18f : 24f;
                        for (int i = KDPredictions.Count - 1; i >= 0; i--)
                        {
                            var p = KDPredictions[i];
                            if (p.Confidence >= minConfidence)
                                continue;

                            var r = p.Rectangle;
                            bool coversCenter = halfImg >= (r.Left - centerMargin) && halfImg <= (r.Right + centerMargin) &&
                                                halfImg >= (r.Top - centerMargin) && halfImg <= (r.Bottom + centerMargin);
                            if (!coversCenter)
                                KDPredictions.RemoveAt(i);
                        }
                    }

                    if (!_benchmarkMode)
                    {
                        bool anyRedNameplate = false;
                        _preFilterNameplates.Clear();
                        for (int i = KDPredictions.Count - 1; i >= 0; i--)
                        {
                            var rect = KDPredictions[i].Rectangle;
                            var np = EnemyReticleDetector.DetectAboveBoxNameplate(inputArray, IMAGE_SIZE, rect, horizontalStretch);
                            if (filterBlueAllies && np == NameplateState.AllyBlue)
                            {
                                KDPredictions.RemoveAt(i);
                            }
                            else
                            {
                                if (np == NameplateState.EnemyRed)
                                    anyRedNameplate = true;
                                _preFilterNameplates.Add((rect, np));
                            }
                        }

                        bool bypassTemporal = reticleRed || anyRedNameplate || (engaged && _targetLock.HasLock);
                        int requiredHits = (smartFilter && !bypassTemporal) ? 2 : 1;
                        KDPredictions = _temporalFilter.Filter(
                            KDPredictions,
                            requiredHits,
                            enableProportionStabilityFilter: AimSettings.ProportionStabilityFilter);

                        // Reuse already-scanned nameplate states (zero second pixel scan in LinearSearch).
                        _reusableNameplates.Clear();
                        for (int i = 0; i < KDPredictions.Count; i++)
                        {
                            var rect = KDPredictions[i].Rectangle;
                            NameplateState matched = NameplateState.None;
                            for (int j = 0; j < _preFilterNameplates.Count; j++)
                            {
                                if (_preFilterNameplates[j].Rect == rect)
                                {
                                    matched = _preFilterNameplates[j].State;
                                    break;
                                }
                            }
                            _reusableNameplates.Add(matched);
                        }
                    }
                }

                bool usedWideCrop = false;
                int primaryCount = KDPredictions.Count;
                _diagDetectionInfo = $"primaryBoxes={primaryCount} stretch={horizontalStretch:F2} wideEnabled={wideCropEnabled}";
                float[]? primaryReticleSnapshot = null;
                if (KDPredictions.Count == 0 && !_benchmarkMode && wideCropEnabled && prepareWideBox.HasValue)
                {
                    long nowWideTicks = Stopwatch.GetTimestamp();
                    bool recentlyLostCloseTarget = engaged
                        && (_targetLock.HasLock ||
                            (_lastCloseTargetTicks > 0
                             && ((nowWideTicks - _lastCloseTargetTicks) * 1000.0 / Stopwatch.Frequency) <= 1200.0));

                    // Proactive wide-crop probe when engaged (45ms cadence when searching,
                    // while reticleRed, active lock, and recentlyLostCloseTarget trigger immediately on 0ms).
                    bool engagedWideProbe = engaged
                        && (_lastEngagedWideCropTicks == 0
                            || ((nowWideTicks - _lastEngagedWideCropTicks) * 1000.0 / Stopwatch.Frequency) >= 45.0);

                    if (reticleRed || recentlyLostCloseTarget || engagedWideProbe)
                    {
                        _lastEngagedWideCropTicks = nowWideTicks;

                        // Preserve the true 1:1 320x320 frame in a reusable buffer (avoids multi-MB LOH allocs per frame).
                        if (reticleRed && AimSettings.AutoCaptureRedMiss)
                        {
                            if (_reusableReticleSnapshot == null || _reusableReticleSnapshot.Length != inputArray.Length)
                            {
                                _reusableReticleSnapshot = new float[inputArray.Length];
                            }
                            Array.Copy(inputArray, _reusableReticleSnapshot, inputArray.Length);
                            primaryReticleSnapshot = _reusableReticleSnapshot;
                        }

                        Rectangle wideBox = prepareWideBox.Value;
                        if (_captureManager.CaptureScaledRegionToFloat(wideBox, inputArray, IMAGE_SIZE))
                        {
                            using var wideResults = _onnxModel.Run(_reusableInputs, _outputNames, _modeloptions);
                            var wideTensor = wideResults[0].AsTensor<float>();
                            if (wideTensor != null)
                            {
                                float wideMinConf = reticleRed
                                    ? MathF.Min(minConfidence, 0.30f)
                                    : (recentlyLostCloseTarget
                                        ? MathF.Max(0.35f, minConfidence - 0.14f)
                                        : MathF.Max(0.42f, minConfidence - 0.08f));

                                var widePreds = PredictionFilter.CreatePredictions(
                                    wideTensor,
                                    wideBox,
                                    IMAGE_SIZE,
                                    NUM_DETECTIONS,
                                    NUM_CLASSES,
                                    _modelClasses,
                                    wideMinConf,
                                    selectedClass,
                                    0f,
                                    IMAGE_SIZE,
                                    0f,
                                    IMAGE_SIZE,
                                    applySmartFilter: smartFilter,
                                    maskWeaponZone: maskWeapon,
                                    circularFov: false,
                                    maskThirdPersonSelf: maskThirdPersonSelf,
                                    reuseRawBuffer: _reusableWideRawPredictions,
                                    reuseOutputBuffer: _reusableWidePredictions,
                                    allowCloseRangeFullFrame: true,
                                    horizontalStretchFactor: horizontalStretch);

                                for (int i = 0; i < widePreds.Count; i++)
                                {
                                    if (filterBlueAllies &&
                                        EnemyReticleDetector.DetectAboveBoxNameplate(inputArray, IMAGE_SIZE, widePreds[i].Rectangle, horizontalStretch) == NameplateState.AllyBlue)
                                    {
                                        continue;
                                    }

                                    Prediction unscaled = AimProcessingDecisions.UnscaleWideCropPrediction(
                                        widePreds[i], IMAGE_SIZE, wideBox, detectionBox);

                                    if (!AimProcessingDecisions.ShouldAcceptWideCropPrediction(
                                        unscaled, IMAGE_SIZE, FovSize, reticleRed, minConfidence))
                                    {
                                        continue;
                                    }

                                    KDPredictions.Add(unscaled);
                                }
                                usedWideCrop = KDPredictions.Count > 0;
                            }
                        }
                    }
                }

                if (!_benchmarkMode && reticleRed)
                {
                    RedReticleMissTracker.Shared.RecordRedReticleFrame(
                        Path.GetFileName(_modelPath),
                        hadYoloDetection: KDPredictions.Count > 0);
                }

                if (KDPredictions.Count == 0)
                {
                    LogAimDiag($"{_diagReticleInfo}; {_diagDetectionInfo}; wideUsed={usedWideCrop}; engaged={engaged} -> NO TARGET");
                    if (!_benchmarkMode && reticleRed)
                    {
                        MaybeAutoCaptureRedReticleMiss(primaryReticleSnapshot ?? inputArray, IMAGE_SIZE, reticleResult);
                    }
                    else
                    {
                        _redReticleNoBoxSinceTicks = 0;
                    }

                    if (!_benchmarkMode && engaged)
                    {
                        Prediction? extrapolated = _targetLock.SelectTarget(null, KDPredictions, IMAGE_SIZE, AimSettings.StrafeLeadMs);
                        if (extrapolated.HasValue)
                        {
                            _lastTargetBoxHeightPx = extrapolated.Value.Rectangle.Height;
                            UpdateDetectionBox(extrapolated.Value, detectionBox);
                            _reusableSinglePrediction.Clear();
                            _reusableSinglePrediction.Add(extrapolated.Value);
                            UpdateFrameDetections(_reusableSinglePrediction, extrapolated.Value, detectionBox);
                            return extrapolated;
                        }
                    }

                    // Preserve _lastTargetBoxHeightPx briefly (< 250ms) when red reticle is active so Auto-Burst stays smooth.
                    if (!reticleRed)
                        _lastTargetBoxHeightPx = 0f;
                    _lastTargetUsedWideCrop = false;
                    _lastFrameDetections.Clear();
                    SaveFrame(frame);
                    return null;
                }

                _redReticleNoBoxSinceTicks = 0;
                _lastRealDetectionTicks = Stopwatch.GetTimestamp();

                Prediction? bestCandidate = null;
                double bestScore = double.MaxValue;
                bool bestCoversRedCenter = false;
                bool threatPriority = AimSettings.ThreatTargetPriority;

                using (Benchmark("LinearSearch"))
                {
                    float halfImg = IMAGE_SIZE * 0.5f;
                    for (int i = 0; i < KDPredictions.Count; i++)
                    {
                        var p = KDPredictions[i];
                        double score = AimProcessingDecisions.ComputeTargetPriorityScore(p, IMAGE_SIZE, threatPriority);
                        bool coversCenter = false;
                        if (!_benchmarkMode && reticleRed)
                        {
                            var r = p.Rectangle;
                            if (halfImg >= r.Left && halfImg <= r.Right && halfImg >= r.Top && halfImg <= r.Bottom)
                            {
                                // Always lock onto the enemy directly under the confirmed red reticle dot.
                                score -= 120.0;
                                coversCenter = true;
                            }
                        }
                        if (!_benchmarkMode && !usedWideCrop &&
                            i < _reusableNameplates.Count &&
                            _reusableNameplates[i] == NameplateState.EnemyRed)
                        {
                            score -= 45.0;
                        }
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestCandidate = p;
                            bestCoversRedCenter = coversCenter;
                        }
                    }
                }

                if (_benchmarkMode)
                {
                    return bestCandidate;
                }

                Prediction? finalTarget;
                if (engaged)
                {
                    finalTarget = _targetLock.SelectTarget(
                        bestCandidate,
                        KDPredictions,
                        IMAGE_SIZE,
                        AimSettings.StrafeLeadMs,
                        forcePreferBestCandidate: reticleRed && bestCoversRedCenter);
                }
                else
                {
                    _targetLock.Reset();
                    finalTarget = bestCandidate;
                }

                if (finalTarget.HasValue)
                {
                    LogAimDiag($"{_diagReticleInfo}; {_diagDetectionInfo}; wideUsed={usedWideCrop}; engaged={engaged}; TARGET conf={finalTarget.Value.Confidence:F2} rect={finalTarget.Value.Rectangle} class={finalTarget.Value.ClassName}");
                    _lastTargetBoxHeightPx = finalTarget.Value.Rectangle.Height;
                    _lastTargetUsedWideCrop = usedWideCrop;
                    if (_lastTargetBoxHeightPx >= IMAGE_SIZE * 0.34f)
                    {
                        _lastCloseTargetTicks = Stopwatch.GetTimestamp();
                    }

                    var fr = finalTarget.Value.Rectangle;
                    float fHalf = IMAGE_SIZE * 0.5f;
                    if (MathF.Abs((fr.X + fr.Width * 0.5f) - fHalf) <= 55f &&
                        MathF.Abs((fr.Y + fr.Height * 0.5f) - fHalf) <= 65f)
                    {
                        _lastCenterTargetTicks = Stopwatch.GetTimestamp();
                    }

                    UpdateDetectionBox(finalTarget.Value, detectionBox);
                    UpdateFrameDetections(KDPredictions, finalTarget.Value, detectionBox);
                    TrySaveDiagFrame(frame);
                    SaveFrame(frame, finalTarget);
                    return finalTarget;
                }

                _lastTargetBoxHeightPx = 0f;
                _lastTargetUsedWideCrop = false;
                _lastFrameDetections.Clear();
                return null;
            }
            finally
            {

                results?.Dispose();
            }
        }

        private Rectangle CreateDetectionBox(bool useMousePosition = true)
        {
            string detectionAreaType = AimSettings.DetectionAreaType;
            System.Drawing.Point mousePosition = default;
            bool mouseOnCurrentDisplay = false;

            if (useMousePosition && detectionAreaType == "Closest to Mouse")
            {
                mousePosition = WinAPICaller.GetCursorPosition();
                mouseOnCurrentDisplay = DisplayManager.IsPointInCurrentDisplay(new System.Windows.Point(mousePosition.X, mousePosition.Y));
            }

            var displayBounds = new Rectangle(
                DisplayManager.ScreenLeft,
                DisplayManager.ScreenTop,
                DisplayManager.ScreenWidth,
                DisplayManager.ScreenHeight);

            return CaptureTargetSelector.SelectDetectionBox(
                detectionAreaType,
                IMAGE_SIZE,
                displayBounds,
                mousePosition,
                mouseOnCurrentDisplay);
        }

        private void UpdateDetectionBox(Prediction target, Rectangle detectionBox)
        {
            float translatedXMin = target.Rectangle.X + detectionBox.Left;
            float translatedYMin = target.Rectangle.Y + detectionBox.Top;
            LastDetectionBox = new(translatedXMin, translatedYMin,
                target.Rectangle.Width, target.Rectangle.Height);

            CenterXTranslated = target.CenterXTranslated;
            CenterYTranslated = target.CenterYTranslated;
        }

        private void UpdateFrameDetections(List<Prediction> predictions, Prediction primaryTarget, Rectangle detectionBox)
        {
            _lastFrameDetections.Clear();

            bool primaryAdded = false;
            for (int i = 0; i < predictions.Count; i++)
            {
                Prediction p = predictions[i];
                bool isPrimary = !primaryAdded && PredictionFilter.ComputeIoU(p.Rectangle, primaryTarget.Rectangle) > 0.45f;
                if (isPrimary)
                    primaryAdded = true;

                var rect = new RectangleF(
                    p.Rectangle.X + detectionBox.Left,
                    p.Rectangle.Y + detectionBox.Top,
                    p.Rectangle.Width,
                    p.Rectangle.Height);

                _lastFrameDetections.Add(new OverlayDetection(
                    rect,
                    p.ClassName ?? string.Empty,
                    p.Confidence,
                    isPrimary));
            }

            if (!primaryAdded)
            {
                _lastFrameDetections.Add(new OverlayDetection(
                    LastDetectionBox,
                    primaryTarget.ClassName ?? string.Empty,
                    primaryTarget.Confidence,
                    true));
            }
        }

        public async Task<PerformanceBenchmarkReport> RunPerformanceBenchmarkAsync(
            IProgress<PerformanceBenchmarkProgress>? progress = null,
            CancellationToken cancellationToken = default,
            PerformanceGoal goal = PerformanceGoal.Balanced)
        {
            if (!IsLoaded)
                throw new InvalidOperationException("Load a model before running the performance helper.");

            int originalImageSize = IMAGE_SIZE;
            int originalDetections = NUM_DETECTIONS;
            InferenceSession? originalSession = _onnxModel;
            List<string>? originalOutputNames = _outputNames;
            FileStream? originalModelLockStream = _modelLockStream;
            bool originalUsingAccelerator = _usingAccelerator;
            bool originalSizeChangePending;

            lock (_sizeLock)
            {
                originalSizeChangePending = _sizeChangePending;
                _sizeChangePending = false;
            }

            int[] supportedSizes = [640, 512, 416, 320, 256, 160];
            int[] sizes = IsDynamicModel
                ? supportedSizes
                    .OrderBy(size => size == originalImageSize ? 0 : 1)
                    .ThenByDescending(size => size)
                    .ToArray()
                : [ModelFixedSize];

            var results = new List<PerformanceBenchmarkSizeResult>(sizes.Length);
            _benchmarkMode = true;
            _suppressOutputActions = true;
            bool gateEntered = false;
            Exception? benchmarkException = null;
            Exception? restoreException = null;

            try
            {
                await Task.Delay(80, cancellationToken);
                await _inferenceGate.WaitAsync(cancellationToken);
                gateEntered = true;
                _targetLock.Reset();

                for (int i = 0; i < sizes.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int size = sizes[i];

                    progress?.Report(new PerformanceBenchmarkProgress(
                        i + 1,
                        sizes.Length,
                        size,
                        $"Preparing {size}px model"));

                    ConfigureBenchmarkImageSize(size);
                    if (i > 0 || size != originalImageSize)
                    {
                        ReloadBenchmarkModelSession(originalSession, originalModelLockStream);
                    }

                    progress?.Report(new PerformanceBenchmarkProgress(
                        i + 1,
                        sizes.Length,
                        size,
                        $"Warming up {size}px"));

                    await RunBenchmarkWarmupAsync(
                        cancellationToken,
                        progress,
                        i + 1,
                        sizes.Length,
                        size);

                    progress?.Report(new PerformanceBenchmarkProgress(
                        i + 1,
                        sizes.Length,
                        size,
                        $"Testing {size}px"));

                    PerformanceBenchmarkSizeResult result = await RunBenchmarkSampleAsync(
                        BenchmarkSampleDuration,
                        true,
                        cancellationToken,
                        progress,
                        i + 1,
                        sizes.Length,
                        size,
                        "Testing");

                    results.Add(result);
                }
            }
            catch (Exception ex)
            {
                benchmarkException = ex;
            }
            finally
            {
                try
                {
                    if (gateEntered)
                    {
                        RestoreBenchmarkState(
                            originalImageSize,
                            originalDetections,
                            originalSession,
                            originalOutputNames,
                            originalModelLockStream,
                            originalUsingAccelerator);
                    }
                }
                catch (Exception ex)
                {
                    restoreException = ex;
                    Log(LogLevel.Error, $"Performance helper could not restore the model session: {ex.Message}", true, 5000);
                }
                finally
                {
                    _targetLock.Reset();
                    _suppressOutputActions = false;
                    _benchmarkMode = false;

                    if (gateEntered)
                    {
                        _inferenceGate.Release();
                    }

                    lock (_sizeLock)
                    {
                        _sizeChangePending = _sizeChangePending || originalSizeChangePending;
                    }
                }
            }

            ThrowIfBenchmarkFailed(benchmarkException, restoreException);

            var recommendations = PerformanceRecommendationBuilder.BuildChoices(
                results,
                originalImageSize,
                !IsDynamicModel,
                goal);
            var recommendation = recommendations.Primary;

            progress?.Report(new PerformanceBenchmarkProgress(
                sizes.Length,
                sizes.Length,
                recommendation.SuggestedImageSize,
                "Complete"));

            return new PerformanceBenchmarkReport(results, recommendation, !IsDynamicModel, recommendations, goal);
        }

        private static void ThrowIfBenchmarkFailed(Exception? benchmarkException, Exception? restoreException)
        {
            if (restoreException != null)
            {
                throw new InvalidOperationException(
                    "Performance helper could not restore the model session. Reload the model before applying settings.",
                    restoreException);
            }

            if (benchmarkException != null)
            {
                ExceptionDispatchInfo.Capture(benchmarkException).Throw();
            }
        }

        private Task RunBenchmarkWarmupAsync(
            CancellationToken cancellationToken,
            IProgress<PerformanceBenchmarkProgress>? progress,
            int stepIndex,
            int totalSteps,
            int imageSize)
        {
            var warmupStopwatch = Stopwatch.StartNew();
            var progressStopwatch = Stopwatch.StartNew();
            var recentFrameTimes = new Queue<double>(BenchmarkStabilityWindow);
            int inferenceCount = 0;

            while (warmupStopwatch.Elapsed < BenchmarkWarmupMaximumDuration)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var frameStopwatch = Stopwatch.StartNew();
                GetClosestPrediction(useMousePosition: false);
                frameStopwatch.Stop();

                if (_lastPredictionRanInference)
                {
                    inferenceCount++;
                    recentFrameTimes.Enqueue(frameStopwatch.Elapsed.TotalMilliseconds);
                    if (recentFrameTimes.Count > BenchmarkStabilityWindow)
                    {
                        recentFrameTimes.Dequeue();
                    }
                }

                if (progress != null && progressStopwatch.ElapsedMilliseconds >= 250)
                {
                    double requiredProgress = Math.Min(
                        warmupStopwatch.Elapsed.TotalMilliseconds / BenchmarkWarmupMinimumDuration.TotalMilliseconds,
                        inferenceCount / (double)BenchmarkWarmupMinimumInferences);
                    double maxProgress = warmupStopwatch.Elapsed.TotalMilliseconds / BenchmarkWarmupMaximumDuration.TotalMilliseconds;
                    int secondsLeft = Math.Max(0, (int)Math.Ceiling((BenchmarkWarmupMinimumDuration - warmupStopwatch.Elapsed).TotalSeconds));

                    progress.Report(new PerformanceBenchmarkProgress(
                        stepIndex,
                        totalSteps,
                        imageSize,
                        $"Warming up {imageSize}px ({secondsLeft}s minimum, {inferenceCount} frames)",
                        Math.Clamp(Math.Max(requiredProgress, maxProgress), 0, 1)));
                    progressStopwatch.Restart();
                }

                if (warmupStopwatch.Elapsed >= BenchmarkWarmupMinimumDuration &&
                    inferenceCount >= BenchmarkWarmupMinimumInferences &&
                    IsBenchmarkWarmupStable(recentFrameTimes))
                {
                    break;
                }
            }

            return Task.CompletedTask;
        }

        private static bool IsBenchmarkWarmupStable(IReadOnlyCollection<double> recentFrameTimes)
        {
            if (recentFrameTimes.Count < BenchmarkStabilityWindow)
                return false;

            double average = recentFrameTimes.Average();
            double max = recentFrameTimes.Max();
            return max <= Math.Max(100, average * 2.5);
        }

        private void ConfigureBenchmarkImageSize(int imageSize)
        {
            _currentImageSize = imageSize;
            NUM_DETECTIONS = CalculateNumDetections(imageSize);
            _reusableInputArray = null;
            _reusableTensor = null;
            _reusableInputs = null;
        }

        private void RestoreBenchmarkState(
            int originalImageSize,
            int originalDetections,
            InferenceSession? originalSession,
            List<string>? originalOutputNames,
            FileStream? originalModelLockStream,
            bool originalUsingAccelerator)
        {
            InferenceSession? benchmarkSession = _onnxModel;
            FileStream? benchmarkLockStream = _modelLockStream;
            ConfigureBenchmarkImageSize(originalImageSize);
            _onnxModel = originalSession;
            _outputNames = originalOutputNames;
            _modelLockStream = originalModelLockStream;
            _usingAccelerator = originalUsingAccelerator;
            NUM_DETECTIONS = originalDetections;

            if (!ReferenceEquals(benchmarkSession, originalSession))
            {
                benchmarkSession?.Dispose();
            }

            if (!ReferenceEquals(benchmarkLockStream, originalModelLockStream))
            {
                benchmarkLockStream?.Dispose();
            }

            if (_onnxModel == null || _outputNames == null)
            {
                throw new InvalidOperationException("Original model session was unavailable after benchmark.");
            }
        }

        private void ReloadBenchmarkModelSession(InferenceSession? preservedSession, FileStream? preservedLockStream)
        {
            InferenceSession? previousSession = _onnxModel;
            FileStream? previousLockStream = _modelLockStream;
            OnnxModelLoadResult loadedModel = OnnxModelSessionFactory.Load(_modelPath, _usingAccelerator);
            _onnxModel = loadedModel.Session;
            _outputNames = loadedModel.OutputNames;
            _modelLockStream = loadedModel.ModelLockStream;

            if (!ReferenceEquals(previousSession, preservedSession))
            {
                previousSession?.Dispose();
            }

            if (!ReferenceEquals(previousLockStream, preservedLockStream))
            {
                previousLockStream?.Dispose();
            }
        }

        private async Task<PerformanceBenchmarkSizeResult> RunBenchmarkSampleAsync(
            TimeSpan duration,
            bool collectMetrics,
            CancellationToken cancellationToken,
            IProgress<PerformanceBenchmarkProgress>? progress = null,
            int stepIndex = 0,
            int totalSteps = 0,
            int imageSize = 0,
            string phase = "")
        {
            using var sampler = new ResourceUsageSampler();
            var sampleStopwatch = Stopwatch.StartNew();
            var peakWindowStopwatch = Stopwatch.StartNew();
            var progressStopwatch = Stopwatch.StartNew();
            int frameCount = 0;
            int peakWindowFrameCount = 0;
            double maxFps = 0;

            if (collectMetrics)
            {
                sampler.Start();
            }

            while (sampleStopwatch.Elapsed < duration)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var frameStopwatch = Stopwatch.StartNew();
                GetClosestPrediction(useMousePosition: false);
                frameStopwatch.Stop();
                bool ranInference = _lastPredictionRanInference;

                if (progress != null &&
                    progressStopwatch.ElapsedMilliseconds >= 250 &&
                    totalSteps > 0)
                {
                    double stepProgress = Math.Clamp(sampleStopwatch.Elapsed.TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
                    int secondsLeft = Math.Max(0, (int)Math.Ceiling((duration - sampleStopwatch.Elapsed).TotalSeconds));
                    progress.Report(new PerformanceBenchmarkProgress(
                        stepIndex,
                        totalSteps,
                        imageSize,
                        $"{phase} {imageSize}px ({secondsLeft}s left)",
                        stepProgress));
                    progressStopwatch.Restart();
                }

                if (!collectMetrics)
                    continue;

                if (!ranInference)
                    continue;

                frameCount++;
                peakWindowFrameCount++;

                if (peakWindowStopwatch.ElapsedMilliseconds >= 500)
                {
                    maxFps = Math.Max(maxFps, peakWindowFrameCount / peakWindowStopwatch.Elapsed.TotalSeconds);
                    peakWindowFrameCount = 0;
                    peakWindowStopwatch.Restart();
                }
            }

            if (!collectMetrics)
            {
                return new PerformanceBenchmarkSizeResult(
                    IMAGE_SIZE,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    false,
                    0);
            }

            TimeSpan sampleElapsed = sampleStopwatch.Elapsed;
            TimeSpan peakWindowElapsed = peakWindowStopwatch.Elapsed;
            sampleStopwatch.Stop();
            peakWindowStopwatch.Stop();

            ResourceUsageSummary resourceUsage = await sampler.FinishAsync();
            double averageFps = CalculateBenchmarkAverageFps(frameCount, sampleElapsed);
            if (peakWindowFrameCount > 0 && peakWindowElapsed.TotalSeconds > 0)
            {
                maxFps = Math.Max(maxFps, peakWindowFrameCount / peakWindowElapsed.TotalSeconds);
            }

            return new PerformanceBenchmarkSizeResult(
                IMAGE_SIZE,
                averageFps,
                Math.Max(maxFps, averageFps),
                resourceUsage.AverageCpuPercent,
                resourceUsage.PeakCpuPercent,
                resourceUsage.AverageGpuPercent,
                resourceUsage.PeakGpuPercent,
                resourceUsage.GpuAvailable,
                frameCount);
        }

        internal static double CalculateBenchmarkAverageFps(int frameCount, TimeSpan sampleElapsed)
        {
            return sampleElapsed.TotalSeconds > 0
                ? frameCount / sampleElapsed.TotalSeconds
                : 0;
        }

        #endregion AI Loop Functions

        #endregion AI

        #region Screen Capture

        private void SaveFrame(Bitmap? frame, Prediction? DoLabel = null)
        {
            if (_suppressOutputActions)
                return;

            if (!AimSettings.CollectDataWhilePlaying) return;

            if (AimSettings.ConstantAiTracking && !AimSettings.AutoLabelData) return;

            if ((DateTime.Now - lastSavedTime).TotalMilliseconds < SAVE_FRAME_COOLDOWN_MS) return;

            try
            {
                if (frame == null) return;

                int width = frame.Width;
                int height = frame.Height;
                if (width <= 0 || height <= 0) return;

                if (AimSettings.DeduplicateCapturedFrames)
                {
                    ulong frameHash = TrainingCaptureHelper.ComputeDHash64(frame);
                    if (TrainingCaptureHelper.IsNearDuplicate(frameHash, _recentSavedFrameHashes, maxHammingDistance: 6))
                        return;

                    _recentSavedFrameHashes.Enqueue(frameHash);
                    while (_recentSavedFrameHashes.Count > 32)
                        _recentSavedFrameHashes.Dequeue();
                }

                lastSavedTime = DateTime.Now;
                string uuid = Guid.NewGuid().ToString();
                string imagesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "images");
                Directory.CreateDirectory(imagesDir);
                string imagePath = Path.Combine(imagesDir, $"{uuid}.jpg");

                frame.Save(imagePath, ImageFormat.Jpeg);

                if (AimSettings.AutoLabelData && DoLabel.HasValue)
                {
                    // Intersect with saved image bounds [0..width, 0..height] so unscaled Wide-Crop boxes stay valid YOLO labels.
                    var rect = DoLabel.Value.Rectangle;
                    float x0 = Math.Clamp(rect.Left, 0f, width);
                    float y0 = Math.Clamp(rect.Top, 0f, height);
                    float x1 = Math.Clamp(rect.Right, 0f, width);
                    float y1 = Math.Clamp(rect.Bottom, 0f, height);
                    float clippedW = x1 - x0;
                    float clippedH = y1 - y0;

                    if (clippedW >= 2f && clippedH >= 2f)
                    {
                        string labelsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "labels");
                        Directory.CreateDirectory(labelsDir);
                        var labelPath = Path.Combine(labelsDir, $"{uuid}.txt");

                        float x = Math.Clamp((x0 + clippedW * 0.5f) / width, 0f, 1f);
                        float y = Math.Clamp((y0 + clippedH * 0.5f) / height, 0f, 1f);
                        float labelWidth = Math.Clamp(clippedW / width, 0f, 1f);
                        float labelHeight = Math.Clamp(clippedH / height, 0f, 1f);

                        string yoloLine = string.Create(
                            CultureInfo.InvariantCulture,
                            $"{DoLabel.Value.ClassId} {x:F6} {y:F6} {labelWidth:F6} {labelHeight:F6}");
                        File.WriteAllText(labelPath, yoloLine);
                    }
                }

                MaybeEnforceCaptureDiskQuota();
            }
            catch (ArgumentException)
            {

            }
            catch (Exception ex)
            {
                Log(LogLevel.Error, $"SaveFrame failed: {ex.Message}");
            }
        }

        #endregion Screen Capture

        public async Task<(bool Ok, string Summary, string? ImagePath)> CaptureDiagnosticMissFrameAsync()
        {
            if (_disposed || _onnxModel == null || _outputNames == null)
                return (false, "Nenhum modelo ONNX carregado.", null);

            bool acquired = await _inferenceGate.WaitAsync(1000);
            if (!acquired)
                return (false, "Motor ocupado; tente novamente.", null);

            IDisposableReadOnlyCollection<DisposableNamedOnnxValue>? results = null;
            try
            {
                int imgSize = IMAGE_SIZE;
                Rectangle detectionBox = CreateDetectionBox(useMousePosition: true);
                float[] inputBuf = new float[3 * imgSize * imgSize];

                if (!_captureManager.CaptureToFloat(detectionBox, inputBuf, imgSize, allowStaleCache: true, needBitmap: true, out Bitmap? frame) || frame == null)
                    return (false, "Falha ao capturar frame da tela.", null);

                var tensor = new DenseTensor<float>(inputBuf, new[] { 1, 3, imgSize, imgSize });
                var inputs = new List<NamedOnnxValue> { NamedOnnxValue.CreateFromTensor("images", tensor) };

                long t0 = Stopwatch.GetTimestamp();
                results = _onnxModel.Run(inputs, _outputNames, _modeloptions);
                double inferMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                Tensor<float>? outputTensor = results[0].AsTensor<float>();
                if (outputTensor == null)
                    return (false, "Inferência retornou tensor nulo.", null);

                float maxRawConf = 0f;
                var rawCandidates = new List<Prediction>(32);
                for (int i = 0; i < NUM_DETECTIONS; i++)
                {
                    float xc = outputTensor[0, 0, i];
                    float yc = outputTensor[0, 1, i];
                    float w = outputTensor[0, 2, i];
                    float h = outputTensor[0, 3, i];
                    if (w <= 0f || h <= 0f) continue;

                    int bestClassId = 0;
                    float bestConf = 0f;
                    if (NUM_CLASSES == 1)
                    {
                        bestConf = outputTensor[0, 4, i];
                    }
                    else
                    {
                        for (int c = 0; c < NUM_CLASSES; c++)
                        {
                            float conf = outputTensor[0, 4 + c, i];
                            if (conf > bestConf) { bestConf = conf; bestClassId = c; }
                        }
                    }

                    if (bestConf > maxRawConf)
                        maxRawConf = bestConf;

                    if (bestConf >= 0.15f)
                    {
                        rawCandidates.Add(new Prediction
                        {
                            Rectangle = new RectangleF(xc - w / 2f, yc - h / 2f, w, h),
                            Confidence = bestConf,
                            ClassId = bestClassId,
                            ClassName = _modelClasses.GetValueOrDefault(bestClassId, $"Class_{bestClassId}"),
                            CenterXTranslated = xc / imgSize,
                            CenterYTranslated = yc / imgSize,
                            ScreenCenterX = detectionBox.Left + xc,
                            ScreenCenterY = detectionBox.Top + yc
                        });
                    }
                }

                var kept = rawCandidates.Count > 1
                    ? PredictionFilter.ApplyNonMaxSuppression(rawCandidates, iouThreshold: 0.45f, maxDetections: 10)
                    : rawCandidates;

                string diagDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "diagnostics");
                System.IO.Directory.CreateDirectory(diagDir);

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", System.Globalization.CultureInfo.InvariantCulture);
                string pngPath = System.IO.Path.Combine(diagDir, $"miss_{stamp}.png");
                string txtPath = System.IO.Path.Combine(diagDir, $"miss_{stamp}.txt");

                using (var clone = (Bitmap)frame.Clone())
                {
                    clone.Save(pngPath, System.Drawing.Imaging.ImageFormat.Png);
                }

                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
                sb.AppendLine($"Model: {System.IO.Path.GetFileName(_modelPath)} ({imgSize}x{imgSize}, {inferMs:F1}ms)");
                sb.AppendLine($"MinConfidence: {AimSettings.MinimumConfidence:P0} | FOV: {AimSettings.FovSize:F0} | SmartFilter: {AimSettings.SmartTargetFilter}");
                sb.AppendLine($"MaxRawConfidence: {maxRawConf:P1} | RawDetections(>=15%): {kept.Count}");
                sb.AppendLine();
                for (int i = 0; i < kept.Count; i++)
                {
                    var p = kept[i];
                    float ar = p.Rectangle.Height > 0 ? p.Rectangle.Width / p.Rectangle.Height : 0f;
                    float cx = p.Rectangle.X + p.Rectangle.Width * 0.5f;
                    float cy = p.Rectangle.Y + p.Rectangle.Height * 0.5f;
                    sb.AppendLine(string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"#{i + 1}: {p.ClassName} conf={p.Confidence:P1} box=({p.Rectangle.Width:F1}x{p.Rectangle.Height:F1} ar={ar:F2}) center=({cx:F0},{cy:F0})"));
                }

                System.IO.File.WriteAllText(txtPath, sb.ToString(), System.Text.Encoding.UTF8);
                MaybeEnforceCaptureDiskQuota(force: true);

                string summary = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"Miss salvo • top raw {maxRawConf * 100f:F0}% ({kept.Count} cx)");
                return (true, summary, pngPath);
            }
            catch (Exception ex)
            {
                return (false, $"Erro ao salvar diagnóstico: {ex.Message}", null);
            }
            finally
            {
                results?.Dispose();
                _inferenceGate.Release();
            }
        }

        private void MaybeAutoCaptureRedReticleMiss(float[] chwInput, int imageSize, ReticleDetectionResult reticle)
        {
            if (!AimSettings.AutoCaptureRedMiss || _suppressOutputActions)
                return;

            long now = Stopwatch.GetTimestamp();
            if (_redReticleNoBoxSinceTicks == 0)
            {
                _redReticleNoBoxSinceTicks = now;
                return;
            }

            double redDurationMs = (now - _redReticleNoBoxSinceTicks) * 1000.0 / Stopwatch.Frequency;
            if (redDurationMs < 150.0)
                return;

            double sinceLastSaveMs = _lastAutoMissSaveTicks > 0
                ? (now - _lastAutoMissSaveTicks) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            if (sinceLastSaveMs < 5000.0)
                return;

            _lastAutoMissSaveTicks = now;
            _redReticleNoBoxSinceTicks = 0;

            float[] snapshot = new float[chwInput.Length];
            Array.Copy(chwInput, snapshot, chwInput.Length);
            string modelName = Path.GetFileName(_modelPath);
            float minConf = AimSettings.MinimumConfidence;

            _ = Task.Run(() => SaveAutoRedMissSnapshot(snapshot, imageSize, modelName, minConf, reticle));
        }

        private static unsafe void SaveAutoRedMissSnapshot(
            float[] chwRgb,
            int imageSize,
            string modelName,
            float minConf,
            ReticleDetectionResult reticle)
        {
            try
            {
                string diagDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "diagnostics");
                Directory.CreateDirectory(diagDir);

                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                string pngPath = Path.Combine(diagDir, $"autored_{stamp}.png");
                string txtPath = Path.Combine(diagDir, $"autored_{stamp}.txt");

                int plane = imageSize * imageSize;
                using (var bmp = new Bitmap(imageSize, imageSize, PixelFormat.Format24bppRgb))
                {
                    var bd = bmp.LockBits(new Rectangle(0, 0, imageSize, imageSize), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        byte* scan = (byte*)bd.Scan0;
                        int stride = bd.Stride;
                        for (int y = 0; y < imageSize; y++)
                        {
                            byte* row = scan + (long)y * stride;
                            int rowOffset = y * imageSize;
                            for (int x = 0; x < imageSize; x++)
                            {
                                int idx = rowOffset + x;
                                row[x * 3] = (byte)Math.Clamp((int)MathF.Round(chwRgb[plane * 2 + idx] * 255f), 0, 255);
                                row[x * 3 + 1] = (byte)Math.Clamp((int)MathF.Round(chwRgb[plane + idx] * 255f), 0, 255);
                                row[x * 3 + 2] = (byte)Math.Clamp((int)MathF.Round(chwRgb[idx] * 255f), 0, 255);
                            }
                        }
                    }
                    finally
                    {
                        bmp.UnlockBits(bd);
                    }
                    bmp.Save(pngPath, ImageFormat.Png);
                }

                string info = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Auto-Capture Red Reticle Miss (150ms+ sem caixa YOLO)\nTimestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\nModel: {modelName} ({imageSize}x{imageSize})\nMinConf: {minConf:P0}\nReticle: {reticle.State} (Halo1P={reticle.IsFirstPersonHalo}, CorePx={reticle.CoreColorPixels}, RingRatio={reticle.RingColorRatio:F2})\n");
                File.WriteAllText(txtPath, info, System.Text.Encoding.UTF8);

                Interlocked.Increment(ref AutoMissCaptureCount);
                MaybeEnforceCaptureDiskQuota();
            }
            catch
            {
            }
        }

        private static void MaybeEnforceCaptureDiskQuota(bool force = false)
        {
            double quotaMb = AimSettings.CaptureDiskQuotaMb;
            if (quotaMb <= 0.0)
                return;

            long nowTicks = Stopwatch.GetTimestamp();
            int count = Interlocked.Increment(ref _savedCapturesSinceQuotaCheck);
            double elapsedSec = _lastQuotaCheckTicks > 0
                ? (nowTicks - _lastQuotaCheckTicks) / (double)Stopwatch.Frequency
                : double.MaxValue;

            if (!force && count < 10 && elapsedSec < 15.0)
                return;

            Interlocked.Exchange(ref _savedCapturesSinceQuotaCheck, 0);
            Volatile.Write(ref _lastQuotaCheckTicks, nowTicks);

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _ = Task.Run(() => TrainingCaptureHelper.EnforceDiskQuota(
                new (string, string?)[]
                {
                    (Path.Combine(baseDir, "bin", "images"), Path.Combine(baseDir, "bin", "labels")),
                    (Path.Combine(baseDir, "bin", "diagnostics"), null)
                },
                quotaMb));
        }

        private void StopAiLoop()
        {
            _isAiLoopRunning = false;
            _aiLoopCancellation?.Cancel();

            try
            {
                Task? loopTask = _aiLoopTask;
                if (loopTask != null && !loopTask.Wait(TimeSpan.FromSeconds(5)))
                {
                    if (!loopTask.Wait(TimeSpan.FromSeconds(10)))
                        Log(LogLevel.Warning, "AI loop did not stop within 15s; detaching and continuing disposal.");
                }
            }
            catch (AggregateException ex) when (ex.InnerExceptions.All(inner => inner is OperationCanceledException))
            {
            }
            catch (Exception ex)
            {
                Log(LogLevel.Warning, $"AI loop did not stop cleanly: {ex.Message}");
            }
            finally
            {
                _aiLoopCancellation?.Dispose();
                _aiLoopCancellation = null;
                _aiLoopTask = null;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            lock (_sizeLock)
            {
                _sizeChangePending = true;
            }

            StopAiLoop();
            DisplayManager.DisplayChanged -= OnDisplayChanged;
            RedReticleMissTracker.Shared.Flush();
            PrintBenchmarks();
            _captureManager.Dispose();

            _reusableInputArray = null;
            _reusableReticleSnapshot = null;
            _reusableInputs = null;
            _onnxModel?.Dispose();
            _modelLockStream?.Dispose();
            _modelLockStream = null;
            _modeloptions?.Dispose();
            _inferenceGate.Dispose();
        }
    }
}
