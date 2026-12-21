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
using System.Windows;
using Visuality;
using static AILogic.MathUtil;
using static Other.LogManager;

namespace Korvus.AILogic
{
    internal class AIManager : IDisposable
    {
        private static readonly TimeSpan BenchmarkWarmupMinimumDuration = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan BenchmarkWarmupMaximumDuration = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan BenchmarkSampleDuration = TimeSpan.FromSeconds(10);
        private const int BenchmarkWarmupMinimumInferences = 30;
        private const int BenchmarkStabilityWindow = 8;

        #region Variables

        private int _currentImageSize;
        private readonly object _sizeLock = new object();
        private volatile bool _sizeChangePending = false;

        public void RequestSizeChange(int newSize)
        {
            lock (_sizeLock)
            {
                _sizeChangePending = true;
            }
        }

        public int IMAGE_SIZE => _currentImageSize;
        private int NUM_DETECTIONS { get; set; } = 8400;
        private bool IsDynamicModel { get; set; } = false;

        public static bool CurrentModelIsDynamic { get; private set; } = false;
        public static volatile bool ExternalAutoPause;
        public static volatile bool LastReticleOnEnemy;
        private static int _lastReticleStateRaw;
        public static ReticleState LastReticleState
        {
            get => (ReticleState)Volatile.Read(ref _lastReticleStateRaw);
            private set => Volatile.Write(ref _lastReticleStateRaw, (int)value);
        }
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
        private long _lastRedReticleTicks;
        private long _lastCloseTargetTicks;
        private readonly List<Prediction> _reusableRawPredictions = new(32);
        private readonly List<Prediction> _reusableFilteredPredictions = new(24);
        private readonly List<Prediction> _reusableWideRawPredictions = new(32);
        private readonly List<Prediction> _reusableWidePredictions = new(24);
        private List<string>? _outputNames;
        private RectangleF LastDetectionBox;
        private readonly List<OverlayDetection> _lastFrameDetections = new(16);
        private KalmanPrediction kalmanPrediction;
        private WiseTheFoxPrediction wtfpredictionManager;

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
        private List<NamedOnnxValue>? _reusableInputs;

        private readonly Dictionary<string, BenchmarkData> _benchmarks = new();
        private readonly object _benchmarkLock = new();

        private readonly CaptureManager _captureManager = new();
        private readonly TargetLockSelector _targetLock = new();
        private readonly TemporalDetectionFilter _temporalFilter = new();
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

            if (AimSettings.ScreenCaptureMethod == "DirectX")
            {
                _captureManager.InitializeDxgiDuplication();
            }

            kalmanPrediction = new KalmanPrediction();
            wtfpredictionManager = new WiseTheFoxPrediction();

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
                    if (!outputMetadata.Values.All(metadata => metadata.Dimensions.SequenceEqual(expectedShape)))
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
                            if (int.TryParse(item.Key, out int classId) && item.Value.Type == JTokenType.String)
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
            if (ExternalAutoPause)
                return false;

            if (AimSettings.ShowDetectedPlayer)
                return true;

            bool activeInput = AimSettings.ConstantAiTracking
                               || InputLogic.InputBindingManager.IsHoldingBinding("Aim Keybind")
                               || InputLogic.InputBindingManager.IsHoldingBinding("Second Aim Keybind");

            return activeInput && (AimSettings.AimAssist || AimSettings.AutoTrigger);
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

            Stopwatch stopwatch = new();
            DetectedPlayerWindow? DetectedPlayerOverlay = Dictionary.DetectedPlayerOverlay;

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
                                        closestPrediction = await GetClosestPrediction();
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
                                        continue;
                                    }

                                    DisableOverlay(Dictionary.DetectedPlayerOverlay);

                                    // If ROB RUN's center reticle dot turned red (e.g. enemy inside a car or close-up torso missed by YOLO),
                                    // allow AutoTrigger/Spray Mode to fire directly from the verified red enemy reticle.
                                    if (AimSettings.EnemyReticleCheck && LastReticleOnEnemy &&
                                        !(AimSettings.IgnoreGreenAllyReticle && LastReticleState == ReticleState.AllyGreen))
                                    {
                                        await AutoTrigger(hasYoloBox: false);
                                        continue;
                                    }

                                    MouseManager.ResetSprayState();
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

                                totalTime += stopwatch.ElapsedMilliseconds;
                                iterationCount++;
                            }
                            else
                            {
                                if (ExternalAutoPause)
                                {
                                    LastReticleOnEnemy = false;
                                    LastReticleState = ReticleState.Neutral;
                                    DisableOverlay(Dictionary.DetectedPlayerOverlay);
                                    MouseManager.ResetSprayState();
                                    await Task.Delay(10, cancellationToken);
                                }
                                else
                                {
                                    MouseManager.ResetSprayState();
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
            if (_suppressOutputActions || CasinoAutoBetController.IsAutoBettingActive)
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
                InputBindingManager.IsHoldingBinding("Aim Keybind"),
                InputBindingManager.IsHoldingBinding("Second Aim Keybind"),
                AimSettings.ConstantAiTracking))
            {
                CheckSprayRelease();
                return;
            }

            if (AimSettings.EnemyReticleCheck)
            {
                if (!LastReticleOnEnemy)
                {
                    if (AimSettings.SprayMode && MouseManager.IsMouseButtonDown)
                    {
                        MouseManager.ResetSprayState();
                    }
                    return;
                }

                // Reticle dot is confirmed red on an enemy -> fire directly without blocking on YOLO box gate.
                await MouseManager.DoTriggerClick(detectionBox: null);
                return;
            }

            if (!hasYoloBox)
                return;

            if (AimSettings.SprayMode)
            {
                await MouseManager.DoTriggerClick(LastDetectionBox);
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

            if (!AimSettings.AimAssist || !AimSettings.ShowDetectedPlayer) return;

        }
        private void CheckSprayRelease()
        {
            if (!MouseManager.IsMouseButtonDown) return;

            if (!AimSettings.SprayMode || !AimProcessingDecisions.ShouldKeepSprayActive(
                AimSettings.AutoTrigger,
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

        private static void DisableOverlay(DetectedPlayerWindow? DetectedPlayerOverlay)
        {
            if (DetectedPlayerOverlay != null && Application.Current != null)
            {
                Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    DetectedPlayerOverlay.ClearDetections();
                });
            }
        }

        private void UpdateOverlay(DetectedPlayerWindow DetectedPlayerOverlay, Prediction closestPrediction)
        {
            if (Application.Current == null)
                return;

            OverlayDetection[] snapshot = _lastFrameDetections.Count > 0
                ? _lastFrameDetections.ToArray()
                : [new OverlayDetection(LastDetectionBox, closestPrediction.ClassName ?? string.Empty, closestPrediction.Confidence, true)];

            bool showConfidence = AimSettings.ShowAiConfidence;
            bool showTracers = AimSettings.ShowTracers;
            string tracerPosition = AimSettings.TracerPosition;
            double overlayOpacity = AimSettings.OverlayOpacity;

            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                DetectedPlayerOverlay.RenderDetections(
                    snapshot,
                    showConfidence,
                    showTracers,
                    tracerPosition,
                    overlayOpacity);
            });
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
                yAdjustment = rect.Height * 0.45f;
            }
            else if (AimSettings.YAxisPercentageAdjustment)
            {
                yAdjustment = rect.Height * (float)(AimSettings.YOffsetPercent / 100.0);
            }
            else
            {
                yAdjustment = AimSettings.AimingBoundariesAlignment switch
                {
                    "Top" => rect.Height * 0.15f,
                    "Center" => rect.Height * 0.38f,
                    "Bottom" => rect.Height * 0.85f,
                    _ => rect.Height * 0.38f
                };
            }

            float rawDy = (yBase + yAdjustment) - (IMAGE_SIZE * 0.5f);
            return (int)MathF.Round((ScreenHeight * 0.5f) + rawDy - (float)YOffset);
        }

        private void HandleAim(Prediction closestPrediction)
        {
            if (_suppressOutputActions || CasinoAutoBetController.IsAutoBettingActive)
                return;

            if (AimSettings.IgnoreGreenAllyReticle && LastReticleState == ReticleState.AllyGreen)
                return;

            double msSinceRedReticle = _lastRedReticleTicks > 0
                ? (Stopwatch.GetTimestamp() - _lastRedReticleTicks) * 1000.0 / Stopwatch.Frequency
                : double.MaxValue;
            if (!AimProcessingDecisions.ShouldAllowRedReticleOnlyAim(
                AimSettings.RedReticleOnlyAim,
                LastReticleOnEnemy,
                msSinceRedReticle))
            {
                return;
            }

            if (AimSettings.AimAssist &&
                (AimSettings.ConstantAiTracking ||
                 AimSettings.AimAssist && InputBindingManager.IsHoldingBinding("Aim Keybind") ||
                 AimSettings.AimAssist && InputBindingManager.IsHoldingBinding("Second Aim Keybind")))
            {
                if (AimSettings.Predictions)
                {
                    HandlePredictions(kalmanPrediction, closestPrediction, detectedX, detectedY);
                }
                else
                {
                    MouseManager.MoveCrosshair(detectedX, detectedY);
                }
            }
        }

        private void HandlePredictions(KalmanPrediction kalmanPrediction, Prediction closestPrediction, int detectedX, int detectedY)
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

                    MouseManager.MoveCrosshair(predictedPosition.X, predictedPosition.Y);
                    break;

                case "Shall0e's Prediction":

                    ShalloePredictionV2.UpdatePosition(detectedX, detectedY);
                    MouseManager.MoveCrosshair(ShalloePredictionV2.GetSPX(), ShalloePredictionV2.GetSPY());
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
                    MouseManager.MoveCrosshair(wtfpredictedPosition.X, wtfpredictedPosition.Y);
                    break;
            }
        }

        private async Task<Prediction?> GetClosestPrediction(bool useMousePosition = true)
        {
            _lastPredictionRanInference = false;
            Rectangle detectionBox = CreateDetectionBox(useMousePosition);

            if (_reusableInputArray == null || _reusableInputArray.Length != 3 * IMAGE_SIZE * IMAGE_SIZE)
            {
                _reusableInputArray = new float[3 * IMAGE_SIZE * IMAGE_SIZE];
            }
            float[] inputArray = _reusableInputArray;

            bool needBitmap = AimSettings.CollectDataWhilePlaying;
            Rectangle? prepareWideBox = null;
            if (!_benchmarkMode && AimSettings.CloseRangeWideCrop)
            {
                int wideSize = Math.Min(Math.Min(ScreenWidth, ScreenHeight), (int)Math.Round(IMAGE_SIZE * 1.5));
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

            if (!captured) return null;

            ReticleDetectionResult reticleResult = !_benchmarkMode
                ? EnemyReticleDetector.DetectReticle(inputArray, IMAGE_SIZE)
                : new ReticleDetectionResult(ReticleState.Neutral, false, 0, 0f);
            LastReticleState = reticleResult.State;
            bool reticleRed = reticleResult.State == ReticleState.EnemyRed;
            LastReticleOnEnemy = reticleRed;
            if (reticleRed)
            {
                _lastRedReticleTicks = Stopwatch.GetTimestamp();
            }
            else if (AimSettings.IgnoreGreenAllyReticle && reticleResult.State == ReticleState.AllyGreen)
            {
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

                List<Prediction> KDPredictions;
                using (Benchmark("PrepareKDTreeData"))
                {
                    float minConfidence = AimSettings.MinimumConfidence;
                    string selectedClass = AimSettings.TargetClass;
                    bool smartFilter = !_benchmarkMode && AimSettings.SmartTargetFilter;
                    bool maskWeapon = !_benchmarkMode && AimSettings.MaskWeaponZone;
                    bool maskThirdPersonSelf = !_benchmarkMode && AimSettings.ThirdPersonSupport;

                    KDPredictions = PredictionFilter.CreatePredictions(
                        outputTensor,
                        detectionBox,
                        IMAGE_SIZE,
                        NUM_DETECTIONS,
                        NUM_CLASSES,
                        _modelClasses,
                        minConfidence,
                        selectedClass,
                        fovMinX,
                        fovMaxX,
                        fovMinY,
                        fovMaxY,
                        applySmartFilter: smartFilter,
                        maskWeaponZone: maskWeapon,
                        maskThirdPersonSelf: maskThirdPersonSelf,
                        reuseRawBuffer: _reusableRawPredictions,
                        reuseOutputBuffer: _reusableFilteredPredictions);

                    if (!_benchmarkMode)
                    {
                        bool engagedForFilter = AimSettings.ConstantAiTracking
                            || InputBindingManager.IsHoldingBinding("Aim Keybind")
                            || InputBindingManager.IsHoldingBinding("Second Aim Keybind");
                        bool bypassTemporal = reticleRed || (engagedForFilter && _targetLock.HasLock);
                        int requiredHits = (smartFilter && !bypassTemporal) ? 2 : 1;
                        KDPredictions = _temporalFilter.Filter(KDPredictions, requiredHits);
                    }
                }

                bool engaged = AimSettings.ConstantAiTracking
                    || InputBindingManager.IsHoldingBinding("Aim Keybind")
                    || InputBindingManager.IsHoldingBinding("Second Aim Keybind");

                if (KDPredictions.Count == 0 && !_benchmarkMode && AimSettings.CloseRangeWideCrop && prepareWideBox.HasValue)
                {
                    bool recentlyLostCloseTarget = engaged
                        && _lastCloseTargetTicks > 0
                        && ((Stopwatch.GetTimestamp() - _lastCloseTargetTicks) * 1000.0 / Stopwatch.Frequency) <= 450.0;

                    if (reticleRed || recentlyLostCloseTarget)
                    {
                        Rectangle wideBox = prepareWideBox.Value;
                        if (_captureManager.CaptureScaledRegionToFloat(wideBox, inputArray, IMAGE_SIZE))
                        {
                            using var wideResults = _onnxModel.Run(_reusableInputs, _outputNames, _modeloptions);
                            var wideTensor = wideResults[0].AsTensor<float>();
                            if (wideTensor != null)
                            {
                                var widePreds = PredictionFilter.CreatePredictions(
                                    wideTensor,
                                    wideBox,
                                    IMAGE_SIZE,
                                    NUM_DETECTIONS,
                                    NUM_CLASSES,
                                    _modelClasses,
                                    AimSettings.MinimumConfidence,
                                    AimSettings.TargetClass,
                                    0f,
                                    IMAGE_SIZE,
                                    0f,
                                    IMAGE_SIZE,
                                    applySmartFilter: AimSettings.SmartTargetFilter,
                                    maskWeaponZone: AimSettings.MaskWeaponZone,
                                    circularFov: false,
                                    maskThirdPersonSelf: AimSettings.ThirdPersonSupport,
                                    reuseRawBuffer: _reusableWideRawPredictions,
                                    reuseOutputBuffer: _reusableWidePredictions);

                                for (int i = 0; i < widePreds.Count; i++)
                                {
                                    KDPredictions.Add(AimProcessingDecisions.UnscaleWideCropPrediction(
                                        widePreds[i], IMAGE_SIZE, wideBox, detectionBox));
                                }
                            }
                        }
                    }
                }

                if (KDPredictions.Count == 0)
                {
                    _lastFrameDetections.Clear();
                    SaveFrame(frame);
                    return null;
                }

                Prediction? bestCandidate = null;
                double bestScore = double.MaxValue;
                bool threatPriority = AimSettings.ThreatTargetPriority;

                using (Benchmark("LinearSearch"))
                {
                    for (int i = 0; i < KDPredictions.Count; i++)
                    {
                        var p = KDPredictions[i];
                        double score = AimProcessingDecisions.ComputeTargetPriorityScore(p, IMAGE_SIZE, threatPriority);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestCandidate = p;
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
                    finalTarget = _targetLock.SelectTarget(bestCandidate, KDPredictions);
                }
                else
                {
                    _targetLock.Reset();
                    finalTarget = bestCandidate;
                }

                if (finalTarget.HasValue)
                {
                    if (finalTarget.Value.Rectangle.Height >= IMAGE_SIZE * 0.34f)
                    {
                        _lastCloseTargetTicks = Stopwatch.GetTimestamp();
                    }

                    UpdateDetectionBox(finalTarget.Value, detectionBox);
                    UpdateFrameDetections(KDPredictions, finalTarget.Value, detectionBox);
                    SaveFrame(frame, finalTarget);
                    return finalTarget;
                }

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
                        ReloadBenchmarkModelSession(originalSession);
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

        private async Task RunBenchmarkWarmupAsync(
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
                await GetClosestPrediction(useMousePosition: false);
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
            bool originalUsingAccelerator)
        {
            InferenceSession? benchmarkSession = _onnxModel;
            ConfigureBenchmarkImageSize(originalImageSize);
            _onnxModel = originalSession;
            _outputNames = originalOutputNames;
            _usingAccelerator = originalUsingAccelerator;
            NUM_DETECTIONS = originalDetections;

            if (!ReferenceEquals(benchmarkSession, originalSession))
            {
                benchmarkSession?.Dispose();
            }

            if (_onnxModel == null || _outputNames == null)
            {
                throw new InvalidOperationException("Original model session was unavailable after benchmark.");
            }
        }

        private void ReloadBenchmarkModelSession(InferenceSession? preservedSession)
        {
            InferenceSession? previousSession = _onnxModel;
            OnnxModelLoadResult loadedModel = OnnxModelSessionFactory.Load(_modelPath, _usingAccelerator);
            _onnxModel = loadedModel.Session;
            _outputNames = loadedModel.OutputNames;

            if (!ReferenceEquals(previousSession, preservedSession))
            {
                previousSession?.Dispose();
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
                await GetClosestPrediction(useMousePosition: false);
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

                lastSavedTime = DateTime.Now;
                string uuid = Guid.NewGuid().ToString();
                string imagePath = Path.Combine("bin", "images", $"{uuid}.jpg");

                frame.Save(imagePath, ImageFormat.Jpeg);

                if (AimSettings.AutoLabelData && DoLabel.HasValue)
                {
                    var labelPath = Path.Combine("bin", "labels", $"{uuid}.txt");

                    float x = Math.Clamp((DoLabel.Value.Rectangle.X + DoLabel.Value.Rectangle.Width / 2f) / width, 0f, 1f);
                    float y = Math.Clamp((DoLabel.Value.Rectangle.Y + DoLabel.Value.Rectangle.Height / 2f) / height, 0f, 1f);
                    float labelWidth = Math.Clamp(DoLabel.Value.Rectangle.Width / width, 0f, 1f);
                    float labelHeight = Math.Clamp(DoLabel.Value.Rectangle.Height / height, 0f, 1f);

                    string yoloLine = string.Create(
                        CultureInfo.InvariantCulture,
                        $"{DoLabel.Value.ClassId} {x:F6} {y:F6} {labelWidth:F6} {labelHeight:F6}");
                    File.WriteAllText(labelPath, yoloLine);
                }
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

        private void StopAiLoop()
        {
            _isAiLoopRunning = false;
            _aiLoopCancellation?.Cancel();

            try
            {
                Task? loopTask = _aiLoopTask;
                if (loopTask != null && !loopTask.Wait(TimeSpan.FromSeconds(5)))
                {
                    Log(LogLevel.Warning, "AI loop is still stopping; waiting before disposing model resources.");
                    loopTask.Wait();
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
            PrintBenchmarks();
            _captureManager.Dispose();

            _reusableInputArray = null;
            _reusableInputs = null;
            _onnxModel?.Dispose();
            _modelLockStream?.Dispose();
            _modelLockStream = null;
            _modeloptions?.Dispose();
            _inferenceGate.Dispose();
        }
    }
}
