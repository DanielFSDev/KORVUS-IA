using Korvus.AILogic;
using Korvus.Class;
using Korvus.Controls;
using Korvus.MouseMovementLibraries.GHubSupport;
using Korvus.Other;
using Korvus.Theme;
using Korvus.UILibrary;
using Class;
using InputLogic;
using Other;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using UILibrary;
using Visuality;

namespace Korvus
{
    public partial class MainWindow : Window
    {
        #region Managers and Windows

        private readonly Lazy<InputBindingManager> _bindingManager = new(() => new InputBindingManager());
        private readonly RawMouseInputListener _rawMouseInputListener = new();
        private static readonly Lazy<GithubManager> _githubManager = new(() => new GithubManager());
        private readonly Lazy<UI> _uiManager = new(() => new UI());
        private Lazy<FileManager>? _fileManager;

        private static readonly Lazy<FOV> _fovWindow = new(() =>
        {
            var window = new FOV();

            window.ForceReposition();
            return window;
        });

        private static readonly Lazy<DetectedPlayerWindow> _dpWindow = new(() =>
        {
            var window = new DetectedPlayerWindow();

            window.ForceReposition();
            return window;
        });

        internal InputBindingManager bindingManager => _bindingManager.Value;
        internal FileManager fileManager => _fileManager?.Value ?? throw new InvalidOperationException("FileManager not initialized");
        public static FOV FOVWindow => _fovWindow.Value;
        public static DetectedPlayerWindow DPWindow => _dpWindow.Value;
        public static GithubManager githubManager => _githubManager.Value;
        public UI uiManager => _uiManager.Value;

        #endregion

        #region UI State
        public SettingsMenuControl? SettingsMenuControlInstance { get; set; }
        internal Dictionary<string, AToggle> toggleInstances = new();
        private readonly Dictionary<string, UserControl?> _menuControls = new();
        private readonly Dictionary<string, bool> _menuInitialized = new();
        private UserControl? _currentControl;
        private string _currentMenu = "KorvusMenu";
        private bool _currentlySwitching;
        private ScrollViewer? CurrentScrollViewer;
        public double ActualFOV { get; set; } = 640;
        private double _currentGradientAngle;
        private bool _isShuttingDown;
        private bool _sessionSavedOnExit;
        private static bool _startupComplete;
        private static MainWindow? _instance;
        private DispatcherTimer? _autoSaveTimer;
        internal static bool IsStartupComplete => _startupComplete;
        private DispatcherTimer? _robRunSessionTimer;
        private DispatcherTimer? _robRunFastCombatTimer;
        private readonly RobRunSessionMonitor _robRunSessionMonitor = new();
        private readonly RobRunFastCombatTracker _robRunFastCombatTracker = new();
        private readonly RobRunFarmTracker _robRunFarmTracker = new();
        private RobRunRosterMonitor? _rosterMonitor;
        private RobRunSessionInfo? _lastRobRunSession;
        private FastCombatStateSnapshot _lastFastCombatState;
        private bool _hasFastCombatState;
        private volatile bool _robRunGameRunning;
        private int _fastCombatPollInFlight;
        private int _sessionPollInFlight;
        private readonly List<AnimationClock> _ambientClocks = new();
        private bool _ambientEffectsPaused;
        private RobRunFarmSnapshot? _lastRobRunFarm;
        private Korvus.Visuality.RobRunFarmWindow? _robRunFarmWindow;
        private Korvus.Visuality.RobRunHudOverlay? _robRunHudOverlay;
        private string _lastAppliedWeaponItem = "";
        private bool _isSavingDiagnosticMiss;

        private static readonly string[] MenuNames = { "KorvusMenu", "CasinoMenu", "ModelMenu", "SettingsMenu", "AboutMenu" };

        #endregion

        #region Initialization

        public MainWindow()
        {
            InitializeComponent();
            _instance = this;
            _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _autoSaveTimer.Tick += (_, _) =>
            {
                _autoSaveTimer?.Stop();
                if (!_isShuttingDown && !FileManager.CurrentlyLoadingModel)
                {
                    SaveAllConfigurations();
                }
            };
        }

        internal static void RequestAutoSave()
        {
            var inst = _instance;
            if (!_startupComplete || inst == null || inst._isShuttingDown || FileManager.CurrentlyLoadingModel)
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;

            dispatcher.BeginInvoke(() =>
            {
                if (!inst._isShuttingDown && !FileManager.CurrentlyLoadingModel && inst._autoSaveTimer != null)
                {
                    inst._autoSaveTimer.Stop();
                    inst._autoSaveTimer.Start();
                }
            });
        }

        internal static void SaveSessionOnExit()
        {
            var inst = _instance;
            if (inst == null || inst._sessionSavedOnExit || !_startupComplete)
                return;

            inst._sessionSavedOnExit = true;
            inst._autoSaveTimer?.Stop();
            inst.SaveAllConfigurations();
        }

        internal static bool SaveCurrentConfigurations()
        {
            var inst = _instance;
            return inst != null && _startupComplete && inst.SaveAllConfigurations();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                SaveDictionary.EnsureDirectoriesExist();

                InitializeMenus();
                InitializeFileManagerEarly();

                await LoadConfigurationsAsync();

                LoadInitialMenu();

                await InitializeApplicationAsync();
                _startupComplete = true;
                if (_menuControls.TryGetValue("KorvusMenu", out UserControl? menu)
                    && menu is KorvusMenuControl korvusMenu
                    && korvusMenu.TryCompletePendingInterceptionElevation())
                {
                    return;
                }

                _rawMouseInputListener.Attach(this);
                fileManager.TryAutoLoadLastModel();
                ApplyThemeGradients();
                ThemeManager.LoadMediaSettings();
                CreateAmbientEffects();
                PlayWindowEntrance();
                EnhanceUiVisuals();
                StateChanged += (_, _) => UpdateAmbientEffectsPlayback();
                Activated += (_, _) => UpdateAmbientEffectsPlayback();
                Deactivated += (_, _) => UpdateAmbientEffectsPlayback();
                UpdateAmbientEffectsPlayback();
                StartRobRunSessionMonitor();
            }
            catch (Exception ex)
            {
                ShowError($"Error during startup: {ex.Message}", ex);
            }
        }

        private void CreateAmbientEffects()
        {
            try
            {
                if (AmbientCanvas == null)
                    return;

                double w = ActualWidth > 0 ? ActualWidth : Width;
                double h = ActualHeight > 0 ? ActualHeight : Height;
                var rng = new Random();

                for (int i = 0; i < 7; i++)
                {
                    double size = rng.Next(70, 150);
                    var orb = new System.Windows.Shapes.Ellipse
                    {
                        Width = size,
                        Height = size,
                        IsHitTestVisible = false,
                        Fill = new RadialGradientBrush(
                            Color.FromArgb(45, 239, 68, 68),
                            Color.FromArgb(0, 239, 68, 68)),
                        Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 35 }
                    };

                    Canvas.SetLeft(orb, rng.NextDouble() * Math.Max(1, w - size));
                    Canvas.SetTop(orb, rng.NextDouble() * Math.Max(1, h - size));

                    var transform = new TranslateTransform();
                    orb.RenderTransform = transform;
                    AmbientCanvas.Children.Add(orb);

                    var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

                    double driftX = rng.Next(25, 70) * (rng.Next(2) == 0 ? 1 : -1);
                    double driftY = rng.Next(25, 70) * (rng.Next(2) == 0 ? 1 : -1);

                    StartManagedAmbientAnimation(
                        transform,
                        TranslateTransform.XProperty,
                        new DoubleAnimation(0, driftX, TimeSpan.FromSeconds(rng.Next(9, 16)))
                        {
                            RepeatBehavior = RepeatBehavior.Forever,
                            AutoReverse = true,
                            EasingFunction = ease,
                            BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * 4)
                        });

                    StartManagedAmbientAnimation(
                        transform,
                        TranslateTransform.YProperty,
                        new DoubleAnimation(0, driftY, TimeSpan.FromSeconds(rng.Next(10, 18)))
                        {
                            RepeatBehavior = RepeatBehavior.Forever,
                            AutoReverse = true,
                            EasingFunction = ease,
                            BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * 4)
                        });

                    StartManagedAmbientAnimation(
                        orb,
                        OpacityProperty,
                        new DoubleAnimation(0.25, 0.8, TimeSpan.FromSeconds(rng.Next(4, 9)))
                        {
                            RepeatBehavior = RepeatBehavior.Forever,
                            AutoReverse = true,
                            EasingFunction = ease
                        });
                }
            }
            catch
            {

            }
        }

        private void StartManagedAmbientAnimation(IAnimatable target, DependencyProperty property, AnimationTimeline animation)
        {
            var clock = animation.CreateClock();
            target.ApplyAnimationClock(property, clock);
            _ambientClocks.Add(clock);
        }

        private void UpdateAmbientEffectsPlayback()
        {
            if (_isShuttingDown)
                return;

            bool shouldPause = WindowState == WindowState.Minimized || !IsActive;
            if (shouldPause == _ambientEffectsPaused)
                return;

            _ambientEffectsPaused = shouldPause;

            if (AmbientCanvas != null)
                AmbientCanvas.Visibility = shouldPause ? Visibility.Collapsed : Visibility.Visible;

            for (int i = 0; i < _ambientClocks.Count; i++)
            {
                var controller = _ambientClocks[i].Controller;
                if (controller == null)
                    continue;

                if (shouldPause)
                    controller.Pause();
                else
                    controller.Resume();
            }
        }

        private void PlayWindowEntrance()
        {
            try
            {
                if (MainBorder == null)
                    return;

                MainBorder.Opacity = 0;
                MainBorder.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(350))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
            }
            catch
            {

            }
        }

        private void EnhanceUiVisuals()
        {
            try
            {
                if (KorvusLogo != null)
                {
                    var glow = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Color.FromRgb(239, 68, 68),
                        BlurRadius = 14,
                        ShadowDepth = 0,
                        Opacity = 0.65
                    };
                    KorvusLogo.Effect = glow;
                    StartManagedAmbientAnimation(
                        glow,
                        System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                        new DoubleAnimation(10, 22, TimeSpan.FromSeconds(2.2))
                        {
                            RepeatBehavior = RepeatBehavior.Forever,
                            AutoReverse = true,
                            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                        });
                }

                if (Exit != null)
                {
                    Brush normal = Exit.Foreground;
                    Exit.MouseEnter += (_, _) => Exit.Foreground = new SolidColorBrush(Color.FromRgb(255, 90, 90));
                    Exit.MouseLeave += (_, _) => Exit.Foreground = normal;
                }
            }
            catch
            {

            }
        }

        private void InitializeMenus()
        {
            foreach (var menu in MenuNames)
            {
                _menuControls[menu] = null;
                _menuInitialized[menu] = false;
            }
        }

        private void InitializeFileManagerEarly()
        {
            var modelMenu = new ModelMenuControl();
            modelMenu.Initialize(this);
            _menuControls["ModelMenu"] = modelMenu;
            InitializeFileManager(modelMenu);
        }

        private void LoadInitialMenu()
        {
            LoadMenu("KorvusMenu");

            _currentMenu = "KorvusMenu";
        }

        private Task InitializeApplicationAsync()
        {
            CheckRunningFromTemp();

            DisplayManager.Initialize();

            InitializeWindows();

            EnsureRequiredFiles();

            SetupKeybindings();
            ConfigurePropertyChangers();
            ApplyInitialSettings();
            ListenForKeybinds();

            DisplayManager.DisplayChanged += OnDisplayChanged;
            return Task.CompletedTask;
        }

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {
            DisplayManager.ForceUpdateWindows();

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is { HasShutdownStarted: false, HasShutdownFinished: false })
            {
                dispatcher.BeginInvoke(KeepWindowInsideActiveMonitor);
            }
        }

        private void KeepWindowInsideActiveMonitor()
        {
            try
            {
                var work = DisplayManager.WorkingArea;
                double sx = DisplayManager.CurrentDpiScaleX;
                double sy = DisplayManager.CurrentDpiScaleY;
                var (leftDip, topDip, widthDip, heightDip) = DisplayScaleMath.PhysicalBoundsToDip(
                    work.Left, work.Top, work.Width, work.Height, sx, sy);

                double winW = ActualWidth > 0 ? ActualWidth : Width;
                double winH = ActualHeight > 0 ? ActualHeight : Height;

                if (Left < leftDip || Left + winW > leftDip + widthDip)
                {
                    Left = Math.Clamp(Left, leftDip, leftDip + Math.Max(0, widthDip - winW));
                }

                if (Top < topDip || Top + winH > topDip + heightDip)
                {
                    Top = Math.Clamp(Top, topDip, topDip + Math.Max(0, heightDip - winH));
                }
            }
            catch
            {
            }
        }

        private void CheckRunningFromTemp()
        {
            if (Directory.GetCurrentDirectory().Contains("Temp"))
            {
                MessageBox.Show(
                    "Hi, it is made aware that you are running Korvus without extracting it from the zip file. " +
                    "Please extract Korvus from the zip file or Korvus will not be able to run properly.\n\nThank you.",
                    "Korvus");
            }
        }

        private void InitializeWindows()
        {

            var fov = FOVWindow;
            var dpw = DPWindow;

            fov.ForceReposition();
            dpw.ForceReposition();

            Dictionary.DetectedPlayerOverlay = dpw;
            Dictionary.FOVWindow = fov;
        }

        private void EnsureRequiredFiles()
        {
            var labelsPath = "bin\\labels\\labels.txt";
            var labelsDir = Path.GetDirectoryName(labelsPath);

            if (!string.IsNullOrEmpty(labelsDir) && !Directory.Exists(labelsDir))
            {
                Directory.CreateDirectory(labelsDir);
            }

            if (!File.Exists(labelsPath))
            {
                File.WriteAllText(labelsPath, "Enemy");
            }
        }

        private async Task LoadConfigurationsAsync()
        {

            await Task.Run(() =>
            {

                var configs = new[]
                {
                    (Dictionary.minimizeState, "bin\\minimize.cfg"),
                    (Dictionary.bindingSettings, "bin\\binding.cfg"),
                    (Dictionary.colorState, "bin\\colors.cfg"),
                    (Dictionary.filelocationState, "bin\\filelocations.cfg"),
                    (Dictionary.dropdownState, "bin\\dropdown.cfg"),
                    (Dictionary.toggleState, "bin\\toggles.cfg")
                };

                foreach (var (dict, path) in configs)
                {
                    SaveDictionary.LoadJSON(dict, path);
                }
            });

            NormalizeLoadedMouseMovementMethod();
            LoadConfig();
            ApplyThemeColorFromConfig();
        }

        private static void NormalizeLoadedMouseMovementMethod()
        {
            string? rawMethod = Dictionary.dropdownState.TryGetValue("Mouse Movement Method", out var current)
                ? current?.ToString()
                : null;
            string normalized = AimSettings.NormalizeMouseMovementMethod(rawMethod);
            if (!string.Equals(rawMethod, normalized, StringComparison.Ordinal))
            {
                LogManager.Log(
                    LogManager.LogLevel.Warning,
                    $"Unknown mouse movement method '{rawMethod ?? string.Empty}' in config; defaulting to '{normalized}'.");
                Dictionary.dropdownState["Mouse Movement Method"] = normalized;
            }
        }

        private void ApplyThemeColorFromConfig()
        {
            if (Dictionary.colorState.TryGetValue("Theme Color", out var themeColor))
            {
                var colorString = themeColor?.ToString();
                if (!string.IsNullOrEmpty(colorString))
                {
                    try
                    {
                        ThemeManager.SetThemeColor(colorString);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private void SetupKeybindings()
        {
            var keybinds = new[]
            {
                "Aim Keybind", "Second Aim Keybind", "Dynamic FOV Keybind",
                "Emergency Stop Keybind", "Model Switch Keybind", "Save Miss Keybind", "Range Preset Keybind"
            };

            foreach (var keybind in keybinds)
            {
                string keyValue = Dictionary.bindingSettings.TryGetValue(keybind, out var rawKey)
                    ? rawKey?.ToString() ?? ""
                    : keybind switch
                    {
                        "Save Miss Keybind" => "F11",
                        "Range Preset Keybind" => "F9",
                        _ => ""
                    };
                if (!string.IsNullOrWhiteSpace(keyValue))
                {
                    bindingManager.SetupDefault(keybind, keyValue);
                }
            }

            string casinoStopKey = Korvus.Casino.CasinoSettings.Load().AutoBetStopKey;
            UpdateCasinoAutoBetStopKey(casinoStopKey);
        }

        internal void UpdateCasinoAutoBetStopKey(string key)
        {
            string normalized = Korvus.Casino.CasinoSettings.IsValidFunctionKey(key)
                ? key.Trim().ToUpperInvariant()
                : "F8";
            bindingManager.SetupDefault("Casino AutoBet Stop Keybind", normalized);
        }

        private void ConfigurePropertyChangers()
        {
            PropertyChanger.ReceiveNewConfig = LoadConfig;
        }

        private void ApplyInitialSettings()
        {

            ActualFOV = Convert.ToDouble(Dictionary.sliderSettings["FOV Size"]);
            PropertyChanger.PostNewFOVSize(ActualFOV);
            PropertyChanger.PostColor((Color)ColorConverter.ConvertFromString(Dictionary.colorState["FOV Color"].ToString()));

            var dpSettings = new[]
            {
                ("Detected Player Color", (Action<object>)(c => PropertyChanger.PostDPColor((Color)c))),
                ("AI Confidence Font Size", (Action<object>)(s => PropertyChanger.PostDPFontSize((int)(double)s))),
                ("Corner Radius", (Action<object>)(r => PropertyChanger.PostDPWCornerRadius((int)(double)r))),
                ("Border Thickness", (Action<object>)(t => PropertyChanger.PostDPWBorderThickness((double)t))),
                ("Opacity", (Action<object>)(o => PropertyChanger.PostDPWOpacity((double)o)))
            };

            foreach (var (key, action) in dpSettings)
            {
                if (key.Contains("Color"))
                {
                    action(ColorConverter.ConvertFromString(Dictionary.colorState[key].ToString()));
                }
                else
                {
                    action(Convert.ToDouble(Dictionary.sliderSettings[key]));
                }
            }

            ShowHideFOVWindow();
            ShowHideDPWindow();
        }

        private void ShowError(string message, Exception ex)
        {
            MessageBox.Show($"{message}\n\nStack trace: {ex.StackTrace}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void ApplyThemeGradients()
        {
            if (!Dictionary.colorState.TryGetValue("Theme Color", out var themeColor)) return;

            var colorString = themeColor?.ToString();
            if (string.IsNullOrEmpty(colorString)) return;

            try
            {
                var color = (Color)ColorConverter.ConvertFromString(colorString);

                var gradientMappings = new Dictionary<string, Func<Color, Color>>
                {
                    ["GradientThemeStop"] = c => Color.FromRgb((byte)(c.R * 0.3), (byte)(c.G * 0.3), (byte)(c.B * 0.3)),

                    ["HighlighterGradient1"] = _ => Color.FromArgb(0xB0, 0x3F, 0xA9, 0xFF),
                    ["HighlighterGradient2"] = _ => Color.FromArgb(0x40, 0x3F, 0xA9, 0xFF)
                };

                foreach (var (elementName, colorTransform) in gradientMappings)
                {
                    if (FindName(elementName) is GradientStop gradientStop)
                    {
                        gradientStop.Color = colorTransform(color);
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private void InitializeFileManager(ModelMenuControl modelMenu)
        {
            if (_fileManager == null)
            {
                _fileManager = new Lazy<FileManager>(() => new FileManager(
                    modelMenu.ModelListBoxControl,
                    modelMenu.SelectedModelNotifierControl,
                    modelMenu.ConfigsListBoxControl,
                    modelMenu.SelectedConfigNotifierControl));

                try
                {
                    var fm = _fileManager.Value;
                }
                catch (Exception)
                {
                }
            }
        }

        internal async Task<bool> ChangeImageSizeAsync(string newSize)
        {
            if (string.IsNullOrWhiteSpace(newSize))
                return false;

            newSize = newSize.Trim();
            if (!int.TryParse(newSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out int requestedSize) || requestedSize <= 0)
                return false;

            await FileManager.ModelOperationLock.WaitAsync();
            FileManager.CurrentlyLoadingModel = true;
            string? previousSize = null;
            string? loadedModel = null;
            string? modelPath = null;
            bool shouldAutoSave = false;

            try
            {
                if (FileManager.AIManager == null || Dictionary.lastLoadedModel == "N/A")
                {
                    Dictionary.dropdownState["Image Size"] = newSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(newSize);
                    shouldAutoSave = true;
                    LogManager.Log(LogManager.LogLevel.Info, $"Image size set to {newSize}x{newSize} (no model loaded)", true, 2000);
                    return true;
                }

                AIManager managerToReplace = FileManager.AIManager;
                previousSize = managerToReplace.IMAGE_SIZE > 0
                    ? managerToReplace.IMAGE_SIZE.ToString(CultureInfo.InvariantCulture)
                    : (Convert.ToString((object)Dictionary.dropdownState["Image Size"], CultureInfo.InvariantCulture) ?? "640");
                loadedModel = Dictionary.lastLoadedModel;

                if (requestedSize == managerToReplace.IMAGE_SIZE)
                {
                    Dictionary.dropdownState["Image Size"] = newSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(newSize);
                    return true;
                }

                if (!managerToReplace.IsDynamic)
                {
                    string fixedSizeStr = managerToReplace.IMAGE_SIZE.ToString(CultureInfo.InvariantCulture);
                    Dictionary.dropdownState["Image Size"] = fixedSizeStr;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(fixedSizeStr);
                    LogManager.Log(
                        LogManager.LogLevel.Warning,
                        $"O modelo atual possui tamanho fixo ({fixedSizeStr}x{fixedSizeStr}); não é possível alterar para {newSize}x{newSize}.",
                        true,
                        4000);
                    return false;
                }

                modelPath = (!string.IsNullOrWhiteSpace(managerToReplace.ModelPath) && File.Exists(managerToReplace.ModelPath))
                    ? managerToReplace.ModelPath
                    : FileManager.ResolveModelPath(loadedModel);

                if (string.IsNullOrWhiteSpace(modelPath))
                {
                    Dictionary.dropdownState["Image Size"] = previousSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(previousSize);
                    LogManager.Log(
                        LogManager.LogLevel.Error,
                        $"Arquivo do modelo '{loadedModel}' não encontrado para recarregar em {newSize}x{newSize}.",
                        true,
                        5000);
                    return false;
                }

                LogManager.Log(LogManager.LogLevel.Info, $"Image size changing to {newSize}");

                managerToReplace.PauseForSizeChange();
                await Task.Delay(100);

                FileManager.AIManager = null;
                managerToReplace.Dispose();

                Dictionary.dropdownState["Image Size"] = newSize;

                var manager = new AIManager(modelPath);
                bool loaded = await manager.InitializationTask;

                if (loaded)
                {
                    FileManager.AIManager = manager;
                    Dictionary.lastLoadedModel = loadedModel;
                    string actualSize = AimSettings.ImageSize.ToString(CultureInfo.InvariantCulture);
                    Dictionary.dropdownState["Image Size"] = actualSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(actualSize);
                    shouldAutoSave = true;

                    if (actualSize == newSize)
                    {
                        LogManager.Log(LogManager.LogLevel.Info, $"Successfully changed image size to {actualSize}x{actualSize}", true, 2000);
                        return true;
                    }

                    LogManager.Log(
                        LogManager.LogLevel.Warning,
                        $"Model loaded at {actualSize}x{actualSize}; requested {newSize}x{newSize} was not applied.",
                        true,
                        5000);
                    return false;
                }

                manager.Dispose();
                FileManager.AIManager = null;
                Dictionary.dropdownState["Image Size"] = previousSize;
                SettingsMenuControlInstance?.UpdateImageSizeDropdown(previousSize);
                LogManager.Log(LogManager.LogLevel.Error, $"Model could not reload at {newSize}x{newSize}. Restoring {previousSize}x{previousSize}.", true, 5000);

                var restoredManager = new AIManager(modelPath);
                if (await restoredManager.InitializationTask)
                {
                    FileManager.AIManager = restoredManager;
                    Dictionary.lastLoadedModel = loadedModel;
                    string actualSize = AimSettings.ImageSize.ToString(CultureInfo.InvariantCulture);
                    Dictionary.dropdownState["Image Size"] = actualSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(actualSize);
                }
                else
                {
                    restoredManager.Dispose();
                    FileManager.AIManager = null;
                    Dictionary.lastLoadedModel = "N/A";
                }
                return false;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(previousSize))
                {
                    Dictionary.dropdownState["Image Size"] = previousSize;
                    SettingsMenuControlInstance?.UpdateImageSizeDropdown(previousSize);
                }

                LogManager.Log(LogManager.LogLevel.Error, $"Error changing image size: {ex.Message}", true, 5000);
                if (FileManager.AIManager == null &&
                    !string.IsNullOrWhiteSpace(modelPath) &&
                    File.Exists(modelPath))
                {
                    try
                    {
                        var restoredManager = new AIManager(modelPath);
                        if (await restoredManager.InitializationTask)
                        {
                            FileManager.AIManager = restoredManager;
                            if (!string.IsNullOrWhiteSpace(loadedModel))
                            {
                                Dictionary.lastLoadedModel = loadedModel;
                            }

                            string actualSize = AimSettings.ImageSize.ToString(CultureInfo.InvariantCulture);
                            Dictionary.dropdownState["Image Size"] = actualSize;
                            SettingsMenuControlInstance?.UpdateImageSizeDropdown(actualSize);
                        }
                        else
                        {
                            restoredManager.Dispose();
                            FileManager.AIManager = null;
                            Dictionary.lastLoadedModel = "N/A";
                        }
                    }
                    catch
                    {
                        Dictionary.lastLoadedModel = "N/A";
                    }
                }

                return false;
            }
            finally
            {
                FileManager.CurrentlyLoadingModel = false;
                FileManager.ModelOperationLock.Release();
                if (shouldAutoSave)
                {
                    RequestAutoSave();
                }
            }
        }

        internal async Task<bool> ApplyPerformanceRecommendationAsync(PerformanceRecommendation recommendation)
        {
            if (recommendation.CanChangeImageSize &&
                recommendation.SuggestedImageSize != AimSettings.ImageSize)
            {
                bool changed = await ChangeImageSizeAsync(recommendation.SuggestedImageSize.ToString());
                if (!changed)
                    return false;
            }

            Dictionary.sliderSettings["AI FPS Limit"] = recommendation.SuggestedFpsLimit;
            if (uiManager.S_AIFpsLimit != null)
            {
                uiManager.S_AIFpsLimit.Slider.Value = recommendation.SuggestedFpsLimit;
            }

            return true;
        }

        #endregion

        #region Window Events

        private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => DragMove();
        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

        private static readonly SolidColorBrush BrushDotOnline = FreezeBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush BrushDotMenu = FreezeBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush BrushDotOffline = FreezeBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush BrushDotRepeated = FreezeBrush(Color.FromRgb(0xF9, 0x73, 0x16));
        private static readonly SolidColorBrush BrushDotDisconnect = FreezeBrush(Color.FromRgb(0xEF, 0x44, 0x44));

        private static readonly SolidColorBrush BrushBarDefaultBg = FreezeBrush(Color.FromArgb(0xCC, 0x0A, 0x0B, 0x0F));
        private static readonly SolidColorBrush BrushBarDefaultBorder = FreezeBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush BrushBarRepeatedBg = FreezeBrush(Color.FromArgb(0xD8, 0x26, 0x14, 0x08));
        private static readonly SolidColorBrush BrushBarRepeatedBorder = FreezeBrush(Color.FromArgb(0x99, 0xF9, 0x73, 0x16));
        private static readonly SolidColorBrush BrushBarDisconnectBg = FreezeBrush(Color.FromArgb(0xD8, 0x29, 0x0B, 0x0E));
        private static readonly SolidColorBrush BrushBarDisconnectBorder = FreezeBrush(Color.FromArgb(0x99, 0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush BrushBarHighPingBg = FreezeBrush(Color.FromArgb(0xD4, 0x24, 0x1B, 0x07));
        private static readonly SolidColorBrush BrushBarHighPingBorder = FreezeBrush(Color.FromArgb(0x88, 0xF5, 0x9E, 0x0B));

        private static readonly SolidColorBrush BrushBadgeRepeatedBg = FreezeBrush(Color.FromArgb(0x3D, 0xF9, 0x73, 0x16));
        private static readonly SolidColorBrush BrushBadgeRepeatedBorder = FreezeBrush(Color.FromArgb(0xBB, 0xF9, 0x73, 0x16));
        private static readonly SolidColorBrush BrushBadgeRepeatedFg = FreezeBrush(Color.FromRgb(0xFF, 0xD6, 0xA5));
        private static readonly SolidColorBrush BrushBadgeDisconnectBg = FreezeBrush(Color.FromArgb(0x3D, 0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush BrushBadgeDisconnectBorder = FreezeBrush(Color.FromArgb(0xBB, 0xEF, 0x44, 0x44));
        private static readonly SolidColorBrush BrushBadgeDisconnectFg = FreezeBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
        private static readonly SolidColorBrush BrushBadgeHighPingBg = FreezeBrush(Color.FromArgb(0x38, 0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush BrushBadgeHighPingBorder = FreezeBrush(Color.FromArgb(0xAA, 0xF5, 0x9E, 0x0B));
        private static readonly SolidColorBrush BrushBadgeHighPingFg = FreezeBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
        private static readonly SolidColorBrush BrushFarmBtnNormalBg = FreezeBrush(Color.FromArgb(0x18, 0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush BrushFarmBtnNormalBorder = FreezeBrush(Color.FromArgb(0x44, 0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush BrushFarmBtnReadyBg = FreezeBrush(Color.FromArgb(0x55, 0x22, 0xC5, 0x5E));
        private static readonly SolidColorBrush BrushFarmBtnReadyBorder = FreezeBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
        private static readonly SolidColorBrush BrushBadgePausedBg = FreezeBrush(Color.FromArgb(0x33, 0x38, 0xBD, 0xF8));
        private static readonly SolidColorBrush BrushBadgePausedBorder = FreezeBrush(Color.FromArgb(0xAA, 0x38, 0xBD, 0xF8));
        private static readonly SolidColorBrush BrushBadgePausedFg = FreezeBrush(Color.FromRgb(0xBA, 0xE6, 0xFD));
        private static readonly SolidColorBrush BrushHudBtnOffBg = FreezeBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush BrushHudBtnOffBorder = FreezeBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush BrushHudBtnOffFg = FreezeBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF));

        private static SolidColorBrush FreezeBrush(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        private void StartRobRunSessionMonitor()
        {
            UpdateRobRunSessionFooter();
            _robRunSessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _robRunSessionTimer.Tick += (_, _) =>
            {
                if (!_isShuttingDown)
                {
                    UpdateRobRunSessionFooter();

                    foreach (string warning in SafeJsonFile.TakePendingWarnings())
                        LogManager.Log(LogManager.LogLevel.Warning, warning, true, 8000);
                }
            };
            _robRunSessionTimer.Start();

            // Fast 75ms incremental combat log watcher eliminates the 1-second delay when exiting a car or switching weapons.
            _robRunFastCombatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            _robRunFastCombatTimer.Tick += (_, _) =>
            {
                if (!_isShuttingDown)
                    PollFastCombatState();
            };
            _robRunFastCombatTimer.Start();
        }

        private void PollFastCombatState()
        {
            if (!_robRunGameRunning)
                return;

            if (Interlocked.CompareExchange(ref _fastCombatPollInFlight, 1, 0) != 0)
                return;

            // Offload file I/O (including initial multi-MB Player.log catch-up) off the WPF UI thread.
            _ = Task.Run(() =>
            {
                try
                {
                    var fast = _robRunFastCombatTracker.Poll(gameRunning: true);
                    if (_isShuttingDown || !_robRunGameRunning)
                        return;

                    bool nonCombatPause = AimSettings.AutoPauseNonCombat && fast.IsNonCombatState;
                    AIManager.ExternalAutoPause = fast.ShouldAutoPauseAim || nonCombatPause;

                    string activeWeapon = fast.InRoom ? fast.CurrentItemInHands : "";
                    RecoilControlManager.CurrentWeaponKey = activeWeapon;
                    WeaponProfileManager.ActiveWeaponKey = activeWeapon;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_isShuttingDown || !_robRunGameRunning)
                            return;

                        try
                        {
                            ApplyAutoWeaponModeCore(
                                gameRunning: true,
                                inRoom: fast.InRoom,
                                currentItemInHands: fast.CurrentItemInHands,
                                currentItemKind: fast.CurrentItemKind,
                                currentItemDisplay: RobRunSessionInfo.FormatHeldItemDisplay(fast.CurrentItemInHands),
                                isRecentBaseInteraction: fast.IsRecentBaseInteraction(DateTime.Now));

                            bool changed = !_hasFastCombatState
                                || fast.CharacterState != _lastFastCombatState.CharacterState
                                || fast.GameState != _lastFastCombatState.GameState
                                || fast.InRoom != _lastFastCombatState.InRoom
                                || !string.Equals(fast.CurrentItemInHands, _lastFastCombatState.CurrentItemInHands, StringComparison.OrdinalIgnoreCase);

                            _lastFastCombatState = fast;
                            _hasFastCombatState = true;

                            var currentInfo = _lastRobRunSession;
                            if (changed && currentInfo != null && _robRunHudOverlay != null && _robRunHudOverlay.IsVisible)
                            {
                                var liveInfo = RobRunFastCombatTracker.MergeIntoSessionInfo(currentInfo, fast, hasFastState: true);
                                SyncRobRunHudOverlay(liveInfo, _lastRobRunFarm);
                            }
                        }
                        catch
                        {
                        }
                    }));
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _fastCombatPollInFlight, 0);
                }
            });
        }

        private void UpdateRobRunSessionFooter()
        {
            if (_isShuttingDown)
                return;

            if (Interlocked.CompareExchange(ref _sessionPollInFlight, 1, 0) != 0)
                return;

            // Offload process enumeration and Player.log / JSON I/O off the WPF UI thread.
            _ = Task.Run(() =>
            {
                try
                {
                    var info = _robRunSessionMonitor.Poll();
                    string foregroundProcess = GameFocusMonitor.GetForegroundProcessName();
                    var farm = _robRunFarmTracker.Poll(info.InRoom ? info.RoomId : null);

                    if (_isShuttingDown)
                        return;

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!_isShuttingDown)
                        {
                            ApplyRobRunSessionFooter(info, farm, foregroundProcess);
                        }
                    }));
                }
                catch
                {
                }
                finally
                {
                    Interlocked.Exchange(ref _sessionPollInFlight, 0);
                }
            });
        }

        private void ApplyRobRunSessionFooter(RobRunSessionInfo info, RobRunFarmSnapshot farm, string foregroundProcess)
        {
            try
            {
                _lastRobRunSession = info;
                _lastRobRunFarm = farm;
                _robRunGameRunning = info.GameRunning;

                if (!info.GameRunning)
                {
                    _hasFastCombatState = false;
                    _lastFastCombatState = default;
                }

                // When the 75ms incremental tracker is active, keep it as the single source of truth
                // for real-time combat state so the 1s footer poll never reverts pause/weapon state.
                bool useFastCombatAuthority = info.GameRunning && _hasFastCombatState;
                var effectiveInfo = RobRunFastCombatTracker.MergeIntoSessionInfo(info, _lastFastCombatState, useFastCombatAuthority);
                MaybeLogDiagSnapshot(effectiveInfo, foregroundProcess);

                if (!useFastCombatAuthority)
                {
                    bool nonCombatPause = AimSettings.AutoPauseNonCombat && info.GameRunning && info.IsNonCombatState;
                    AIManager.ExternalAutoPause = info.ShouldAutoPauseAim || nonCombatPause;
                }
                AIManager.ExternalRobRunFocused = GameFocusMonitor.IsRobRunFocused(info.GameRunning, foregroundProcess);
                AIManager.ExternalUnfocusedPause = GameFocusMonitor.ShouldPauseForUnfocusedGame(
                    AimSettings.LowPowerWhenUnfocused,
                    info.GameRunning,
                    foregroundProcess);

                if (RobRunSessionText != null)
                {
                    RobRunSessionText.Text = info.DisplayText;
                    RobRunSessionText.ToolTip = info.TooltipText;
                }

                bool loadingAlert = info.GameRunning && info.GameState == RobRunGameState.Loading;
                bool disconnectAlert = info.GameRunning && info.HasDisconnectAlert && !info.InRoom && !loadingAlert;
                bool menuPausedAlert = info.GameRunning && info.GameState == RobRunGameState.InMenu && !info.InRoom && !disconnectAlert;
                bool repeatedAlert = info.GameRunning && info.InRoom && info.IsRepeatedRoom;
                bool policeFullAlert = info.GameRunning && info.InRoom && info.PoliceSlotsFull;
                bool highPingAlert = info.GameRunning && info.IsHighPing;

                if (RobRunSessionDot != null)
                {
                    RobRunSessionDot.Fill = disconnectAlert
                        ? BrushDotDisconnect
                        : repeatedAlert
                            ? BrushDotRepeated
                            : (policeFullAlert || highPingAlert)
                                ? BrushDotMenu
                                : info.InRoom
                                    ? BrushDotOnline
                                    : (info.GameRunning ? BrushDotMenu : BrushDotOffline);
                }

                if (RobRunSessionBar != null)
                {
                    if (disconnectAlert)
                    {
                        RobRunSessionBar.Background = BrushBarDisconnectBg;
                        RobRunSessionBar.BorderBrush = BrushBarDisconnectBorder;
                    }
                    else if (repeatedAlert)
                    {
                        RobRunSessionBar.Background = BrushBarRepeatedBg;
                        RobRunSessionBar.BorderBrush = BrushBarRepeatedBorder;
                    }
                    else if (policeFullAlert || highPingAlert)
                    {
                        RobRunSessionBar.Background = BrushBarHighPingBg;
                        RobRunSessionBar.BorderBrush = BrushBarHighPingBorder;
                    }
                    else
                    {
                        RobRunSessionBar.Background = BrushBarDefaultBg;
                        RobRunSessionBar.BorderBrush = BrushBarDefaultBorder;
                    }
                }

                if (RobRunAlertBadge != null && RobRunAlertBadgeText != null)
                {
                    string badgeText = info.AlertBadgeText;
                    if (string.IsNullOrEmpty(badgeText))
                    {
                        RobRunAlertBadge.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        RobRunAlertBadgeText.Text = badgeText;
                        if (disconnectAlert)
                        {
                            RobRunAlertBadge.Background = BrushBadgeDisconnectBg;
                            RobRunAlertBadge.BorderBrush = BrushBadgeDisconnectBorder;
                            RobRunAlertBadgeText.Foreground = BrushBadgeDisconnectFg;
                        }
                        else if (loadingAlert || menuPausedAlert)
                        {
                            RobRunAlertBadge.Background = BrushBadgePausedBg;
                            RobRunAlertBadge.BorderBrush = BrushBadgePausedBorder;
                            RobRunAlertBadgeText.Foreground = BrushBadgePausedFg;
                        }
                        else if (repeatedAlert)
                        {
                            RobRunAlertBadge.Background = BrushBadgeRepeatedBg;
                            RobRunAlertBadge.BorderBrush = BrushBadgeRepeatedBorder;
                            RobRunAlertBadgeText.Foreground = BrushBadgeRepeatedFg;
                        }
                        else
                        {
                            RobRunAlertBadge.Background = BrushBadgeHighPingBg;
                            RobRunAlertBadge.BorderBrush = BrushBadgeHighPingBorder;
                            RobRunAlertBadgeText.Foreground = BrushBadgeHighPingFg;
                        }
                        RobRunAlertBadge.Visibility = Visibility.Visible;
                    }
                }

                if (HistorySessionButton != null)
                {
                    int count = info.History.Count;
                    HistorySessionButton.IsEnabled = count > 0;
                    HistorySessionButton.Content = count > 0 ? $"Histórico ({count})" : "Histórico";
                }

                if (CopySessionButton != null)
                {
                    CopySessionButton.IsEnabled = info.InRoom && !string.IsNullOrEmpty(info.RoomId);
                }

                foreach (var completed in farm.NewlyCompletedTimers)
                {
                    LogManager.Log(LogManager.LogLevel.Info, $"⏰ Timer ROB RUN pronto: {completed.Name}!", true, 6000);
                }

                if (FarmSessionButton != null)
                {
                    DateTime now = DateTime.Now;
                    var nextTimer = farm.NextUrgentTimer(now);
                    if (nextTimer != null)
                    {
                        bool finished = nextTimer.IsFinished(now);
                        FarmSessionButton.Content = finished
                            ? "⏰ PRONTO!"
                            : $"Farm • {RobRunSessionFormat.FormatDuration(nextTimer.GetRemaining(now))}";
                        FarmSessionButton.Background = finished ? BrushFarmBtnReadyBg : BrushFarmBtnNormalBg;
                        FarmSessionButton.BorderBrush = finished ? BrushFarmBtnReadyBorder : BrushFarmBtnNormalBorder;
                    }
                    else
                    {
                        FarmSessionButton.Content = farm.ProfitPerHour > 0
                            ? $"Farm • {RobRunFarmTracker.FormatMoney(farm.ProfitPerHour)}/h"
                            : (farm.TotalFarmActions > 0 ? $"Farm ({farm.TotalFarmActions})" : "Farm");
                        FarmSessionButton.Background = BrushFarmBtnNormalBg;
                        FarmSessionButton.BorderBrush = BrushFarmBtnNormalBorder;
                    }
                }

                if (_robRunFarmWindow != null && _robRunFarmWindow.IsVisible)
                {
                    _robRunFarmWindow.UpdateSnapshot(farm, info.InRoom ? info.RoomId : "");
                }

                if (!useFastCombatAuthority)
                {
                    string activeWeapon = info.InRoom ? info.CurrentItemInHands : "";
                    RecoilControlManager.CurrentWeaponKey = activeWeapon;
                    WeaponProfileManager.ActiveWeaponKey = activeWeapon;
                    ApplyAutoWeaponMode(info);

                    if (info.GameRunning)
                    {
                        PollFastCombatState();
                    }
                }
                SyncRobRunHudOverlay(effectiveInfo, farm);
            }
            catch
            {
            }
        }

        private void ApplyAutoWeaponMode(RobRunSessionInfo info)
        {
            ApplyAutoWeaponModeCore(
                gameRunning: info.GameRunning,
                inRoom: info.InRoom,
                currentItemInHands: info.CurrentItemInHands,
                currentItemKind: info.CurrentItemKind,
                currentItemDisplay: info.CurrentItemDisplay,
                isRecentBaseInteraction: info.IsRecentBaseInteraction);
        }

        private void ApplyAutoWeaponModeCore(
            bool gameRunning,
            bool inRoom,
            string currentItemInHands,
            RobRunHeldItemKind currentItemKind,
            string currentItemDisplay,
            bool isRecentBaseInteraction)
        {
            bool baseInteractionPause = AimSettings.AutoPauseNonCombat
                && gameRunning
                && isRecentBaseInteraction
                && !InputBindingManager.IsHoldingBinding("Aim Keybind")
                && !InputBindingManager.IsHoldingBinding("Second Aim Keybind");

            if (!AimSettings.AutoWeaponMode || !gameRunning || !inRoom)
            {
                if (baseInteractionPause && !AIManager.ExternalTriggerPause)
                    MouseManager.ResetSprayState();
                AIManager.ExternalTriggerPause = baseInteractionPause;
                _lastAppliedWeaponItem = "";
                return;
            }

            if (currentItemKind is RobRunHeldItemKind.Consumable or RobRunHeldItemKind.Utility || baseInteractionPause)
            {
                if (!AIManager.ExternalTriggerPause)
                {
                    AIManager.ExternalTriggerPause = true;
                    MouseManager.ResetSprayState();
                }
                if (currentItemKind is RobRunHeldItemKind.Consumable or RobRunHeldItemKind.Utility)
                    _lastAppliedWeaponItem = currentItemInHands;
                return;
            }

            AIManager.ExternalTriggerPause = false;

            if (currentItemKind == RobRunHeldItemKind.None)
                return;

            if (string.Equals(_lastAppliedWeaponItem, currentItemInHands, StringComparison.OrdinalIgnoreCase))
                return;

            _lastAppliedWeaponItem = currentItemInHands;

            if (Dictionary.lastLoadedModel == "N/A")
                return;

            if (currentItemKind == RobRunHeldItemKind.AutomaticWeapon)
            {
                if (Dictionary.toggleState["Spray Mode"] != true)
                {
                    Dictionary.toggleState["Spray Mode"] = true;
                    if (uiManager.T_SprayMode != null) UpdateToggleUI(uiManager.T_SprayMode, true);
                }
                if (Dictionary.toggleState["Auto Trigger"] == true)
                {
                    Dictionary.toggleState["Auto Trigger"] = false;
                    if (uiManager.T_AutoTrigger != null) UpdateToggleUI(uiManager.T_AutoTrigger, false);
                }
                UpdateAimAssistSliderVisibility();
                _robRunHudOverlay?.ShowFlashNotice($"Arma Auto: Modo Spray ({currentItemDisplay})", 2.2);
            }
            else if (currentItemKind == RobRunHeldItemKind.SemiAutoWeapon)
            {
                if (Dictionary.toggleState["Spray Mode"] == true)
                {
                    Dictionary.toggleState["Spray Mode"] = false;
                    MouseManager.ResetSprayState();
                    if (uiManager.T_SprayMode != null) UpdateToggleUI(uiManager.T_SprayMode, false);
                }
                if (Dictionary.toggleState["Auto Trigger"] != true)
                {
                    Dictionary.toggleState["Auto Trigger"] = true;
                    if (uiManager.T_AutoTrigger != null) UpdateToggleUI(uiManager.T_AutoTrigger, true);
                }
                UpdateAimAssistSliderVisibility();
                _robRunHudOverlay?.ShowFlashNotice($"Arma Semi: TriggerBOT ({currentItemDisplay})", 2.2);
            }
        }

        private long _lastDiagSnapshotMs;
        private string _lastDiagSignature = string.Empty;

        private static string DiagHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 16777619; }
                return h.ToString("X8");
            }
        }

        private void MaybeLogDiagSnapshot(RobRunSessionInfo info, string foregroundProcess)
        {
            if (!Dictionary.toggleState.TryGetValue("Debug Mode", out var dm) || dm != true)
                return;

            var toggles = new System.Text.StringBuilder();
            foreach (var kv in Dictionary.toggleState) toggles.Append(kv.Key).Append('=').Append(kv.Value).Append("; ");
            var dropdowns = new System.Text.StringBuilder();
            foreach (var kv in Dictionary.dropdownState) dropdowns.Append(kv.Key).Append('=').Append(kv.Value).Append("; ");
            var sliders = new System.Text.StringBuilder();
            foreach (var kv in Dictionary.sliderSettings) sliders.Append(kv.Key).Append('=').Append(kv.Value).Append("; ");
            var bindings = new System.Text.StringBuilder();
            foreach (var kv in Dictionary.bindingSettings) bindings.Append(kv.Key).Append('=').Append(kv.Value).Append("; ");

            string sig = DiagHash($"{Dictionary.lastLoadedModel}|{info.RoomId}|{info.NodeName}|{info.GameState}|{info.CurrentRoleDisplay}|{info.GameRunning}|{info.InRoom}|{foregroundProcess}|{toggles}|{dropdowns}|{sliders}|{bindings}");
            long now = Environment.TickCount64;
            if (sig == _lastDiagSignature && now - _lastDiagSnapshotMs < 60000)
                return;
            _lastDiagSnapshotMs = now;
            _lastDiagSignature = sig;

            bool inter = global::MouseMovementLibraries.InterceptionSupport.InterceptionMouseManager.IsAvailable;
            LogManager.Log(LogManager.LogLevel.Info,
                $"[SNAP] exe={Environment.ProcessPath} elevado={Environment.IsPrivilegedProcess} os=\"{System.Runtime.InteropServices.RuntimeInformation.OSDescription}\" " +
                $"jogo={info.GameRunning} estado={info.GameState} sala={info.RoomId} no={info.NodeName} endpoint={info.Endpoint} papel={info.CurrentRoleDisplay} ping={info.PingMs} fg={foregroundProcess} " +
                $"modelo={Dictionary.lastLoadedModel} engine={AimSettings.SelectedEngine} metodo={AimSettings.MouseMovementMethod} interConectado={inter} " +
                $"reticle={AIManager.LastReticleState} infMs={AIManager.LastInferenceMs:F1} " +
                $"tela={DisplayManager.ScreenWidth}x{DisplayManager.ScreenHeight}@{DisplayManager.ScreenLeft},{DisplayManager.ScreenTop} dpi={DisplayManager.CurrentDpiScaleX:F2}x{DisplayManager.CurrentDpiScaleY:F2} stretch={DisplayManager.CurrentHorizontalStretchFactor:F2}");
            LogManager.Log(LogManager.LogLevel.Info, $"[SNAP] toggles: {toggles}");
            LogManager.Log(LogManager.LogLevel.Info, $"[SNAP] dropdowns: {dropdowns}");
            LogManager.Log(LogManager.LogLevel.Info, $"[SNAP] sliders: {sliders}");
            LogManager.Log(LogManager.LogLevel.Info, $"[SNAP] bindings: {bindings}");
        }

        private static (string Text, bool IsPaused) BuildHudAiStatus(RobRunSessionInfo info)
        {
            if (Dictionary.lastLoadedModel == "N/A")
                return ("Modelo OFF", true);

            if (AIManager.ExternalAbBenchmarkPause)
                return ("Pausada (Bench A/B)", true);

            if (AIManager.ExternalCasinoPause)
                return ("Pausada (Cassino)", true);

            if (AIManager.ExternalUnfocusedPause)
                return ("Pausada (Alt+Tab)", true);

            if (AIManager.ExternalAutoPause)
            {
                if (AimSettings.AutoPauseNonCombat && info.GameRunning && info.IsNonCombatState && !string.IsNullOrEmpty(info.CharacterStateDisplay))
                    return ($"Pausada ({info.CharacterStateDisplay})", true);
                return ("Pausada (Menu/Load)", true);
            }

            if (AIManager.ExternalTriggerPause)
            {
                if (AimSettings.AutoPauseNonCombat && info.GameRunning && info.IsRecentBaseInteraction)
                    return ("Tiro pausado (Base)", true);
                if (AimSettings.AutoWeaponMode)
                    return ("Tiro pausado (Item)", true);
            }

            var activeModes = new List<string>(6);
            if (AimSettings.AimAssist) activeModes.Add(AimSettings.StrongEnemyLock ? "Mira+" : "Mira");
            if (AimSettings.SprayMode) activeModes.Add("Spray");
            if (AimSettings.AutoTrigger) activeModes.Add("Trigger");
            if (AimSettings.RecoilControl) activeModes.Add("RCS");
            if (AimSettings.EnemyReticleCheck || AimSettings.IgnoreGreenAllyReticle)
            {
                string dot = AIManager.LastReticleState switch
                {
                    ReticleState.EnemyRed => "🔴",
                    ReticleState.AllyGreen => "🟢",
                    _ => "⚪"
                };
                activeModes.Add(dot);
            }
            if (AimSettings.AutoWeaponMode) activeModes.Add("AutoArma");
            var rangeAdj = WeaponProfileManager.GetRangeAdjustments(WeaponProfileManager.ActiveRangePreset);
            if (!string.IsNullOrEmpty(rangeAdj.ShortTag))
                activeModes.Add($"[{rangeAdj.ShortTag}]");

            if (activeModes.Count == 0)
                return ("Inativa", false);

            double ms = AIManager.LastInferenceMs;
            string modeStr = string.Join("•", activeModes);
            if (ms > 0.1 && Dictionary.lastLoadedModel != "N/A")
                return (string.Create(CultureInfo.InvariantCulture, $"{modeStr} • {ms:F0}ms"), false);

            return (modeStr, false);
        }

        private static bool IsRobRunHudEnabled() =>
            !Dictionary.toggleState.TryGetValue("ROB RUN HUD Overlay", out var val) || val == true;

        private void SyncRobRunHudOverlay(RobRunSessionInfo info, RobRunFarmSnapshot? farm)
        {
            bool enabled = IsRobRunHudEnabled();
            bool moveMode = _robRunHudOverlay?.IsMoveMode == true;

            if (HudOverlaySessionButton != null)
            {
                HudOverlaySessionButton.Content = enabled ? "HUD ●" : "HUD";
                HudOverlaySessionButton.Background = enabled ? BrushBadgePausedBg : BrushHudBtnOffBg;
                HudOverlaySessionButton.BorderBrush = enabled ? BrushBadgePausedBorder : BrushHudBtnOffBorder;
                HudOverlaySessionButton.Foreground = enabled ? BrushBadgePausedFg : BrushHudBtnOffFg;
            }

            if (MoveHudSessionButton != null)
            {
                MoveHudSessionButton.IsEnabled = enabled;
                MoveHudSessionButton.Background = moveMode ? BrushBadgePausedBg : BrushHudBtnOffBg;
                MoveHudSessionButton.BorderBrush = moveMode ? BrushBadgePausedBorder : BrushHudBtnOffBorder;
                MoveHudSessionButton.Foreground = moveMode ? BrushBadgePausedFg : BrushHudBtnOffFg;
            }

            if (!enabled)
            {
                if (_robRunHudOverlay != null)
                {
                    if (_robRunHudOverlay.IsMoveMode)
                        _robRunHudOverlay.SetMoveMode(false);
                    if (_robRunHudOverlay.IsVisible)
                        _robRunHudOverlay.Hide();
                }
                return;
            }

            if (_robRunHudOverlay == null)
            {
                _robRunHudOverlay = new Korvus.Visuality.RobRunHudOverlay();
                _robRunHudOverlay.MoveModeChanged += _ => Dispatcher.BeginInvoke(UpdateRobRunSessionFooter);
            }

            if (!_robRunHudOverlay.IsVisible)
            {
                _robRunHudOverlay.Show();
            }

            var (aiText, aiPaused) = BuildHudAiStatus(info);

            _rosterMonitor ??= new RobRunRosterMonitor(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RobRunHelper.exe"),
                RobRunSessionMonitor.HistoryFilePath,
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "robrun_roster.json"));
            _rosterMonitor.EnsureRunning();

            _robRunHudOverlay.UpdateHud(info, farm, aiText, aiPaused, _rosterMonitor.Snapshot, Dictionary.lastLoadedModel);
        }

        private void HudOverlaySessionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_robRunHudOverlay?.IsMoveMode == true)
                {
                    _robRunHudOverlay.SetMoveMode(false);
                    UpdateRobRunSessionFooter();
                    return;
                }

                bool next = !IsRobRunHudEnabled();
                Dictionary.toggleState["ROB RUN HUD Overlay"] = next;
                RequestAutoSave();
                UpdateRobRunSessionFooter();
            }
            catch
            {
            }
        }

        private void HudOverlaySessionButton_RightClick(object sender, MouseButtonEventArgs e)
        {
            try
            {
                _robRunHudOverlay?.ResetPositionAndOpacity();
                _robRunHudOverlay?.ShowFlashNotice("Posição/opacidade resetadas", 2.0);
                e.Handled = true;
            }
            catch
            {
            }
        }

        private void MoveHudSessionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!IsRobRunHudEnabled())
                {
                    Dictionary.toggleState["ROB RUN HUD Overlay"] = true;
                    UpdateRobRunSessionFooter();
                }

                if (_robRunHudOverlay != null)
                {
                    bool next = !_robRunHudOverlay.IsMoveMode;
                    _robRunHudOverlay.SetMoveMode(next);
                    UpdateRobRunSessionFooter();
                }
            }
            catch
            {
            }
        }

        private void FarmSessionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_robRunFarmWindow == null)
                {
                    _robRunFarmWindow = new Korvus.Visuality.RobRunFarmWindow(_robRunFarmTracker, UpdateRobRunSessionFooter)
                    {
                        Owner = this
                    };
                }

                if (_robRunFarmWindow.IsVisible)
                {
                    _robRunFarmWindow.Hide();
                }
                else
                {
                    string activeRoom = _lastRobRunSession?.InRoom == true ? _lastRobRunSession.RoomId : "";
                    var snap = _lastRobRunFarm ?? _robRunFarmTracker.Poll(string.IsNullOrEmpty(activeRoom) ? null : activeRoom);
                    _robRunFarmWindow.UpdateSnapshot(snap, activeRoom);
                    _robRunFarmWindow.Show();
                    _robRunFarmWindow.Activate();
                }
            }
            catch
            {
            }
        }

        private void HistorySessionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastRobRunSession == null || _lastRobRunSession.History.Count == 0 || HistorySessionButton == null)
                return;

            try
            {
                var menu = new ContextMenu
                {
                    Background = FreezeBrush(Color.FromRgb(0x14, 0x16, 0x1D)),
                    BorderBrush = FreezeBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
                    Foreground = FreezeBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
                    PlacementTarget = HistorySessionButton,
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Top
                };

                DateTime now = DateTime.Now;
                var seenRoomIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var repeatedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in _lastRobRunSession.History)
                {
                    if (!seenRoomIds.Add(entry.RoomId))
                        repeatedIds.Add(entry.RoomId);
                }

                int limit = Math.Min(_lastRobRunSession.History.Count, 12);
                for (int i = 0; i < limit; i++)
                {
                    var entry = _lastRobRunSession.History[i];
                    string prefix = repeatedIds.Contains(entry.RoomId) ? "↻ " : "";
                    var item = new MenuItem
                    {
                        Header = prefix + entry.FormatSummary(now),
                        Foreground = entry.EndedByDisconnect
                            ? BrushBadgeDisconnectFg
                            : repeatedIds.Contains(entry.RoomId)
                                ? BrushBadgeRepeatedFg
                                : FreezeBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
                        Background = FreezeBrush(Color.FromRgb(0x14, 0x16, 0x1D)),
                        ToolTip = "Clique para copiar os dados desta sala"
                    };
                    item.Click += (_, _) =>
                    {
                        try
                        {
                            Clipboard.SetText(entry.CopyText);
                            LogManager.Log(LogManager.LogLevel.Info, $"Sala do histórico copiada: {entry.RoomId}", true, 2200);
                        }
                        catch
                        {
                        }
                    };
                    menu.Items.Add(item);
                }

                menu.Items.Add(new Separator());
                var clearItem = new MenuItem
                {
                    Header = "Limpar histórico de salas",
                    Foreground = BrushBadgeDisconnectFg,
                    Background = FreezeBrush(Color.FromRgb(0x14, 0x16, 0x1D))
                };
                clearItem.Click += (_, _) =>
                {
                    _robRunSessionMonitor.ClearHistory();
                    UpdateRobRunSessionFooter();
                };
                menu.Items.Add(clearItem);

                menu.IsOpen = true;
            }
            catch
            {
            }
        }

        private void CopySessionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastRobRunSession == null || !_lastRobRunSession.InRoom)
                return;

            try
            {
                Clipboard.SetText(_lastRobRunSession.CopyText);
                LogManager.Log(LogManager.LogLevel.Info, $"Sessão copiada: {_lastRobRunSession.CopyText}", true, 2500);
            }
            catch
            {
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isShuttingDown)
                return;

            _isShuttingDown = true;
            _robRunGameRunning = false;
            _hasFastCombatState = false;
            AIManager.ExternalAutoPause = false;
            AIManager.ExternalUnfocusedPause = false;
            AIManager.ExternalAbBenchmarkPause = false;
            AIManager.ExternalCasinoPause = false;
            AIManager.ExternalTriggerPause = false;
            AIManager.ExternalRobRunFocused = false;
            _autoSaveTimer?.Stop();
            _robRunSessionTimer?.Stop();
            _robRunFastCombatTimer?.Stop();
            for (int i = 0; i < _ambientClocks.Count; i++)
            {
                try { _ambientClocks[i].Controller?.Stop(); } catch { }
            }
            _ambientClocks.Clear();
            try { _robRunFarmWindow?.Close(); } catch { }
            _robRunFarmWindow = null;
            try { _robRunHudOverlay?.Close(); } catch { }
            _robRunHudOverlay = null;
            try { _rosterMonitor?.Dispose(); } catch { }
            _rosterMonitor = null;

            try
            {
                if (_fileManager?.IsValueCreated == true)
                {
                    fileManager.Dispose();
                }

                if (_menuControls["KorvusMenu"] is KorvusMenuControl korvusmenu)
                    korvusmenu.Dispose();

                if (_menuControls.TryGetValue("CasinoMenu", out var casinoCtrl) && casinoCtrl is CasinoMenuControl casinoMenu)
                    casinoMenu.Dispose();

                if (_menuControls["SettingsMenu"] is SettingsMenuControl settingsMenu)
                    settingsMenu.Dispose();

                if (!_sessionSavedOnExit && _startupComplete)
                {
                    _sessionSavedOnExit = true;
                    SaveAllConfigurations();
                }

                CloseWindows();
                CleanupDrivers();
                FileManager.AIManager?.Dispose();

                DisplayManager.DisplayChanged -= OnDisplayChanged;
                DisplayManager.Dispose();
            }
            catch (Exception ex)
            {
                try { LogManager.Log(LogManager.LogLevel.Warning, $"Erro no encerramento: {ex.Message}"); } catch { }
                try { CleanupDrivers(); } catch { }
            }

            Application.Current.Shutdown();
        }

        private void CloseWindows()
        {
            FOVWindow.Close();
            DPWindow.Close();
        }

        private void CleanupDrivers()
        {
            try { MouseManager.EmergencyReleaseMouseButton(); } catch { }
            try { _rawMouseInputListener.Dispose(); } catch { }
            try { LGMouse.Close(); } catch { }
            try { global::MouseMovementLibraries.ArduinoSupport.ArduinoManager.Dispose(); } catch { }
            // Sempre zera o filtro do Interception (se falhar, o mouse físico ficaria congelado).
            try { global::MouseMovementLibraries.InterceptionSupport.InterceptionMouseManager.Dispose(); } catch { }

            try
            {
                if (_bindingManager.IsValueCreated)
                {
                    _bindingManager.Value.Dispose();
                }
            }
            catch
            {
            }

            try
            {
                if (_githubManager.IsValueCreated)
                {
                    _githubManager.Value.Dispose();
                }
            }
            catch
            {
            }
        }

        private bool SaveAllConfigurations()
        {
            Dictionary.colorState["Theme Color"] = ThemeManager.GetThemeColorHex();

            bool saved = SaveDictionary.WriteJSON(Dictionary.sliderSettings
                .Concat(Dictionary.dropdownState)

                .GroupBy(kvp => kvp.Key)
                .ToDictionary(g => g.Key, g => g
                .First().Value));
            saved &= SaveDictionary.WriteJSON(Dictionary.minimizeState, "bin\\minimize.cfg");
            saved &= SaveDictionary.WriteJSON(Dictionary.bindingSettings, "bin\\binding.cfg");
            saved &= SaveDictionary.WriteJSON(Dictionary.dropdownState, "bin\\dropdown.cfg");
            saved &= SaveDictionary.WriteJSON(Dictionary.colorState, "bin\\colors.cfg");
            saved &= SaveDictionary.WriteJSON(Dictionary.filelocationState, "bin\\filelocations.cfg");
            saved &= SaveDictionary.WriteJSON(Dictionary.toggleState, "bin\\toggles.cfg");
            return saved;
        }

        #endregion

        #region Menu Management

        private UserControl GetOrCreateMenuControl(string menuName)
        {
            if (_menuControls[menuName] != null)
                return _menuControls[menuName]!;

            var newControl = menuName == "ModelMenu" && _menuControls["ModelMenu"] != null
                ? _menuControls["ModelMenu"]!
                : CreateMenuControl(menuName);

            _menuControls[menuName] = newControl;

            if (!_menuInitialized[menuName])
            {
                InitializeMenuControl(menuName, newControl);
                _menuInitialized[menuName] = true;
            }

            return newControl;
        }

        private UserControl CreateMenuControl(string menuName) => menuName switch
        {
            "KorvusMenu" => new KorvusMenuControl(),
            "CasinoMenu" => new CasinoMenuControl(),
            "ModelMenu" => new ModelMenuControl(),
            "SettingsMenu" => new SettingsMenuControl(),
            "AboutMenu" => new AboutMenuControl(),
            _ => throw new ArgumentException($"Unknown menu: {menuName}")
        };

        private void InitializeMenuControl(string menuName, UserControl control)
        {
            try
            {
                switch (control)
                {
                    case KorvusMenuControl korvusmenu:
                        korvusmenu.Initialize(this);
                        CurrentScrollViewer = korvusmenu.KorvusMenuScrollViewer;
                        LoadDropdownStates();
                        break;

                    case CasinoMenuControl casinoMenu:
                        casinoMenu.Initialize(this);
                        CurrentScrollViewer = casinoMenu.CasinoMenuScrollViewer;
                        break;

                    case ModelMenuControl modelMenu:
                        if (!_menuInitialized["ModelMenu"])
                            modelMenu.Initialize(this);
                        break;

                    case SettingsMenuControl settingsMenu:
                        settingsMenu.Initialize(this);
                        LoadDropdownStates();
                        SettingsMenuControlInstance = settingsMenu;
                        break;

                    case AboutMenuControl aboutMenu:
                        aboutMenu.Initialize(this);
                        break;
                }
            }
            catch (Exception)
            {
            }
        }

        private void LoadMenu(string menuName)
        {
            var control = GetOrCreateMenuControl(menuName);
            ContentArea.Children.Clear();
            ContentArea.Children.Add(control);
            _currentControl = control;
            UpdateCurrentScrollViewer(menuName, control);
        }

        private void UpdateCurrentScrollViewer(string menuName, UserControl control)
        {
            CurrentScrollViewer = control switch
            {
                KorvusMenuControl korvusmenu => korvusmenu.KorvusMenuScrollViewer,
                CasinoMenuControl casino => casino.CasinoMenuScrollViewer,
                ModelMenuControl model => model.ModelMenuScrollViewer,
                SettingsMenuControl settings => settings.SettingsMenuScrollViewer,
                AboutMenuControl about => about.AboutMenuScrollViewer,
                _ => CurrentScrollViewer
            };
        }

        private async void MenuSwitch(object sender, RoutedEventArgs e)
        {
            if (sender is not Button { Tag: string newMenuName } ||
                !IsValidMenu(newMenuName) ||
                _currentlySwitching ||
                _currentMenu == newMenuName) return;

            _currentlySwitching = true;

            try
            {
                MoveNavPill((FrameworkElement)sender);

                await SwitchToMenu(newMenuName);
                _currentMenu = newMenuName;
            }
            catch (Exception)
            {
            }
            finally
            {
                _currentlySwitching = false;
            }
        }

        private void MoveNavPill(FrameworkElement tab)
        {
            try
            {
                if (NavTabs == null || NavPillTransform == null || tab == null || tab.ActualWidth <= 0)
                    return;

                GeneralTransform gt = tab.TransformToAncestor(NavTabs);
                Point pos = gt.Transform(new Point(0, 0));

                var anim = new DoubleAnimation(pos.X, TimeSpan.FromMilliseconds(240))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                NavPillTransform.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            catch
            {

            }
        }

        private bool IsValidMenu(string? menuName) =>
            !string.IsNullOrEmpty(menuName) && _menuControls.ContainsKey(menuName!);

        private async Task SwitchToMenu(string menuName)
        {
            if (_currentControl != null)
            {
                Animator.FadeOut(_currentControl);
                await Task.Delay(150);
            }

            LoadMenu(menuName);
            Animator.Fade(_currentControl!);
        }

        #endregion

        #region Toggle Actions

        internal void Toggle_Action(string title)
        {
            var actions = new Dictionary<string, Action>
            {
                ["FOV"] = () =>
                {
                    ShowHideFOVWindow();
                    if (Dictionary.toggleState[title])
                    {
                        LogManager.Log(LogManager.LogLevel.Info, $"Círculo do FOV ativado ({ActualFOV:F0} px).", true, 2000);
                    }
                },
                ["Sticky Aim"] = () => UpdateSliderVisibility(uiManager),
                ["Show Detected Player"] = () =>
                {
                    ShowHideDPWindow();
                    if (!Dictionary.toggleState[title])
                    {
                        DPWindow.ClearDetections();
                    }
                    else if (Dictionary.lastLoadedModel == "N/A")
                    {
                        LogManager.Log(LogManager.LogLevel.Warning, "Carregue um modelo na aba Modelos para exibir as caixas.", true, 4000);
                    }
                    else
                    {
                        LogManager.Log(LogManager.LogLevel.Info, "Caixas nos Personagens ativadas.", true, 2000);
                    }
                },
                ["Show AI Confidence"] = () => DPWindow.DetectedPlayerConfidence.Visibility = GetToggleVisibility(title, true),
                ["Mouse Background Effect"] = () => { if (!Dictionary.toggleState[title]) RotaryGradient.Angle = 0; },
                ["UI TopMost"] = () => Topmost = Dictionary.toggleState[title],
                ["StreamGuard"] = () =>
                {
                    StreamGuardManager.ApplyStreamGuardToAllWindows(Dictionary.toggleState[title]);
                },
                ["EMA Smoothening"] = () =>
                {
                    MouseManager.IsEMASmoothingEnabled = Dictionary.toggleState[title];

                    if (Dictionary.toggleState[title])
                    {
                        if (uiManager.S_EMASmoothing is { } emaSlider)
                        {
                            MouseManager.smoothingFactor = emaSlider.Slider.Value;
                        }
                    }
                },
                ["X Axis Percentage Adjustment"] = () => UpdateSliderVisibility(uiManager),
                ["Y Axis Percentage Adjustment"] = () => UpdateAimConfigSliderVisibility(),
                ["Yield to Manual Mouse"] = () =>
                {
                    if (!AimSettings.YieldToManualMouse)
                        ManualMouseYieldTracker.Shared.Reset();
                    UpdateAimConfigSliderVisibility();
                },
                ["Constant AI Tracking"] = () =>
                {
                    if (!Dictionary.toggleState["Constant AI Tracking"] &&
                        !(InputBindingManager.IsHoldingBinding("Aim Keybind") || InputBindingManager.IsHoldingBinding("Second Aim Keybind")))
                    {
                        MouseManager.ResetSprayState();
                    }
                },
                ["Auto Trigger"] = () =>
                {
                    UpdateAimAssistSliderVisibility();
                    if (!Dictionary.toggleState["Auto Trigger"] && !Dictionary.toggleState["Spray Mode"])
                    {
                        MouseManager.ResetSprayState();
                    }
                },
                ["Spray Mode"] = () =>
                {
                    if (Dictionary.toggleState["Spray Mode"])
                    {
                        if (Dictionary.lastLoadedModel == "N/A")
                        {
                            Dictionary.toggleState["Spray Mode"] = false;
                            if (uiManager.T_SprayMode != null)
                                UpdateToggleUI(uiManager.T_SprayMode, false);
                            LogManager.Log(LogManager.LogLevel.Warning, "Please load a model first", true);
                            UpdateAimAssistSliderVisibility();
                            return;
                        }
                    }
                    else
                    {
                        MouseManager.ResetSprayState();
                    }

                    UpdateAimAssistSliderVisibility();
                },
                ["Spray On-Target Gate"] = () => UpdateAimAssistSliderVisibility(),
                ["Recoil Control (RCS)"] = () =>
                {
                    if (!AimSettings.RecoilControl)
                        MouseManager.ResetRecoilState();
                    UpdateAimAssistSliderVisibility();
                }
            };

            if (actions.TryGetValue(title, out var action))
            {
                action();
            }
        }
        private static void UpdateSliderVisibility(UI uiManager)
        {
            bool thresholdEnabled = Dictionary.toggleState["Sticky Aim"];

            if (uiManager.S_StickyAimThreshold != null)
                uiManager.S_StickyAimThreshold.Visibility = thresholdEnabled ? Visibility.Visible : Visibility.Collapsed;

            if (uiManager.S_YOffset != null)
                uiManager.S_YOffset.Visibility = Visibility.Visible;

            if (uiManager.S_XOffset != null)
                uiManager.S_XOffset.Visibility = Visibility.Visible;
        }

        private Visibility GetToggleVisibility(string title, bool collapsed = false) =>
            Dictionary.toggleState[title]
                ? Visibility.Visible
                : (collapsed ? Visibility.Collapsed : Visibility.Hidden);

        private static void ShowHideFOVWindow()
        {
            if (Dictionary.toggleState["FOV"])
            {
                FOVWindow.Show();
                FOVWindow.ForceReposition();
            }
            else
            {
                FOVWindow.Hide();
            }
        }

        private static void ShowHideDPWindow()
        {
            if (Dictionary.toggleState["Show Detected Player"])
            {
                DPWindow.Show();

                DPWindow.ForceReposition();
            }
            else
            {
                DPWindow.ClearDetections();
                DPWindow.Hide();
            }
        }

        #endregion

        #region UI Helper Methods

        public void UpdateToggleUI(AToggle toggle, bool isEnabled)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                if (isEnabled)
                    toggle.EnableSwitch();
                else
                    toggle.DisableSwitch();
            });
        }

        public ComboBoxItem AddDropdownItem(ADropdown dropdown, string title)
        {
            var dropdownitem = new ComboBoxItem
            {
                Content = UILabels.T(title),
                Tag = title,

                Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)),
                FontFamily = TryFindResource("Atkinson Hyperlegible") as FontFamily
            };

            dropdownitem.Selected += (s, e) =>
            {
                Dictionary.dropdownState[dropdown.DictionaryPath] = title;
            };

            dropdown.DropdownBox.Items.Add(dropdownitem);
            return dropdownitem;
        }

        #endregion

        #region Keybind Handling

        private void ListenForKeybinds()
        {
            bindingManager.OnBindingPressed += HandleKeybindPressed;
            bindingManager.OnBindingReleased += HandleKeybindReleased;
        }

        private void HandleKeybindPressed(string bindingId)
        {
            var handlers = new Dictionary<string, Action>
            {
                ["Model Switch Keybind"] = HandleModelSwitch,
                ["Dynamic FOV Keybind"] = () => ApplyDynamicFOV(true),
                ["Emergency Stop Keybind"] = HandleEmergencyStop,
                ["Save Miss Keybind"] = HandleSaveMissFrame,
                ["Range Preset Keybind"] = HandleCycleRangePreset,
                ["Casino AutoBet Stop Keybind"] = HandleCasinoAutoBetStopKey
            };

            handlers.GetValueOrDefault(bindingId)?.Invoke();
        }

        private void HandleKeybindReleased(string bindingId)
        {
            var handlers = new Dictionary<string, Action>
            {
                ["Dynamic FOV Keybind"] = () => ApplyDynamicFOV(false),
                ["Aim Keybind"] = ReleaseSprayIfDisengaged,
                ["Second Aim Keybind"] = ReleaseSprayIfDisengaged
            };

            handlers.GetValueOrDefault(bindingId)?.Invoke();
        }

        private static void ReleaseSprayIfDisengaged()
        {
            if (!AimSettings.ConstantAiTracking &&
                !(InputBindingManager.IsHoldingBinding("Aim Keybind") || InputBindingManager.IsHoldingBinding("Second Aim Keybind")))
            {
                MouseManager.ResetSprayState();
            }
        }

        private void HandleModelSwitch()
        {
            if (!Dictionary.toggleState["Enable Model Switch Keybind"] || FileManager.CurrentlyLoadingModel)
                return;

            if (_menuControls["ModelMenu"] is ModelMenuControl modelMenu)
            {
                var modelListBox = modelMenu.ModelListBoxControl;
                modelListBox.SelectedIndex = (modelListBox.SelectedIndex >= 0 &&
                    modelListBox.SelectedIndex < modelListBox.Items.Count - 1)
                    ? modelListBox.SelectedIndex + 1
                    : 0;
            }
        }

        private void ApplyDynamicFOV(bool apply)
        {
            if (!Dictionary.toggleState["Dynamic FOV"])
            {
                FOVWindow.Circle.BeginAnimation(FrameworkElement.WidthProperty, null);
                FOVWindow.Circle.BeginAnimation(FrameworkElement.HeightProperty, null);
                FOVWindow.RectangleShape.BeginAnimation(FrameworkElement.WidthProperty, null);
                FOVWindow.RectangleShape.BeginAnimation(FrameworkElement.HeightProperty, null);

                FOVWindow.UpdateFOVSize(ActualFOV);
                return;
            }
            var targetSize = apply ? Convert.ToDouble(Dictionary.sliderSettings["Dynamic FOV Size"]) : ActualFOV;
            Dictionary.sliderSettings["FOV Size"] = targetSize;
            AnimateFOVSize(targetSize);
        }

        private void AnimateFOVSize(double targetSize)
        {
            double targetDipWidth = targetSize / DisplayManager.CurrentDpiScaleX;
            double targetDipHeight = targetSize / DisplayManager.CurrentDpiScaleY;
            var duration = TimeSpan.FromMilliseconds(500);
            Animator.WidthShift(duration, FOVWindow.Circle, FOVWindow.Circle.ActualWidth, targetDipWidth);
            Animator.HeightShift(duration, FOVWindow.Circle, FOVWindow.Circle.ActualHeight, targetDipHeight);
            Animator.WidthShift(duration, FOVWindow.RectangleShape, FOVWindow.RectangleShape.ActualWidth, targetDipWidth);
            Animator.HeightShift(duration, FOVWindow.RectangleShape, FOVWindow.RectangleShape.ActualHeight, targetDipHeight);
        }

        private void HandleCycleRangePreset()
        {
            var next = WeaponProfileManager.CycleRangePreset();
            var adj = WeaponProfileManager.GetRangeAdjustments(next);
            string icon = next switch
            {
                CombatRangePreset.Cqb => "🎯",
                CombatRangePreset.LongRange => "🔭",
                _ => "⚖"
            };
            string msg = $"{icon} Preset: {adj.DisplayName}";
            LogManager.Log(LogManager.LogLevel.Info, msg, true, 2200);
            _robRunHudOverlay?.ShowFlashNotice(msg, 2.4);
            UpdateRobRunSessionFooter();
        }

        private async void HandleSaveMissFrame()
        {
            if (_isSavingDiagnosticMiss || _isShuttingDown)
                return;

            var aiManager = FileManager.AIManager;
            if (aiManager == null || !aiManager.IsLoaded)
            {
                LogManager.Log(LogManager.LogLevel.Warning, "[F11] Carregue um modelo ONNX antes de salvar falha de detecção.", true, 2500);
                _robRunHudOverlay?.ShowFlashNotice("F11: carregue um modelo primeiro", 2.5);
                return;
            }

            _isSavingDiagnosticMiss = true;
            try
            {
                var (ok, summary, imagePath) = await aiManager.CaptureDiagnosticMissFrameAsync();
                LogManager.Log(
                    ok ? LogManager.LogLevel.Info : LogManager.LogLevel.Warning,
                    ok ? $"[F11] {summary} ({imagePath})" : $"[F11] {summary}",
                    true,
                    3500);
                _robRunHudOverlay?.ShowFlashNotice(ok ? $"📸 {summary}" : $"⚠ {summary}", 3.2);
            }
            finally
            {
                _isSavingDiagnosticMiss = false;
            }
        }

        private void HandleCasinoAutoBetStopKey()
        {
            if (_menuControls.TryGetValue("CasinoMenu", out var casinoCtrl) && casinoCtrl is CasinoMenuControl casinoMenu)
                casinoMenu.StopAutoBetByHotkey();
        }

        private void HandleEmergencyStop()
        {
            var features = new[] { "Aim Assist", "Constant AI Tracking", "Auto Trigger", "Spray Mode", "Auto Weapon Mode", "Recoil Control (RCS)" };
            var toggles = new[] { uiManager.T_AimAligner, uiManager.T_ConstantAITracking, uiManager.T_AutoTrigger, uiManager.T_SprayMode, uiManager.T_AutoWeaponMode, uiManager.T_RecoilControl };
            AIManager.ExternalTriggerPause = false;
            _lastAppliedWeaponItem = "";
            MouseManager.ResetRecoilState();

            for (int i = 0; i < features.Length; i++)
            {
                Dictionary.toggleState[features[i]] = false;
                if (toggles[i] is { } toggleControl)
                    UpdateToggleUI(toggleControl, false);
            }
            UpdateAimAssistSliderVisibility();
            MouseManager.EmergencyReleaseMouseButton();
            if (_menuControls.TryGetValue("CasinoMenu", out var casinoCtrl) && casinoCtrl is CasinoMenuControl casinoMenu)
                casinoMenu.EmergencyDisableAutoBet();
            LogManager.Log(LogManager.LogLevel.Info, "[Emergency Stop Keybind] Disabled all AI features.", true);
        }

        #endregion

        #region UI Effects

        private void Main_Background_Gradient(object sender, MouseEventArgs e)
        {
            if (!Dictionary.toggleState["Mouse Background Effect"]) return;

            var mousePosition = WinAPICaller.GetCursorPosition();
            var translatedMousePos = PointFromScreen(new Point(mousePosition.X, mousePosition.Y));

            var targetAngle = Math.Atan2(
                translatedMousePos.Y - (MainBorder.ActualHeight * 0.5),
                translatedMousePos.X - (MainBorder.ActualWidth * 0.5)) * (180 / Math.PI);

            _currentGradientAngle = CalculateSmoothedAngle(targetAngle);
            RotaryGradient.Angle = _currentGradientAngle;
        }

        private double CalculateSmoothedAngle(double targetAngle)
        {
            const double fullCircle = 360;
            const double halfCircle = 180;
            const double clamp = 1;

            var angleDifference = (targetAngle - _currentGradientAngle + fullCircle) % fullCircle;
            if (angleDifference > halfCircle)
                angleDifference -= fullCircle;

            var clampedDifference = Math.Max(Math.Min(angleDifference, clamp), -clamp);
            return (_currentGradientAngle + clampedDifference + fullCircle) % fullCircle;
        }

        #endregion

        #region Configuration Management

        private void LoadDropdownStates()
        {

            var dropdownConfigs = new[]
            {

                (uiManager.D_PredictionMethod, "Prediction Method", new Dictionary<string, int>
                {
                    ["Kalman Filter"] = 0,
                    ["Shall0e's Prediction"] = 1,
                    ["wisethef0x's EMA Prediction"] = 2
                }),
                (uiManager.D_DetectionAreaType, "Detection Area Type", new Dictionary<string, int>
                {
                    ["Closest to Center Screen"] = 0,
                    ["Closest to Mouse"] = 1
                }),
                (uiManager.D_AimingBoundariesAlignment, "Aiming Boundaries Alignment", new Dictionary<string, int>
                {
                    ["Top"] = 0,
                    ["Center"] = 1,
                    ["Bottom"] = 2
                }),

                (uiManager.D_MouseMovementMethod, "Mouse Movement Method", new Dictionary<string, int>
                {
                    ["Redragon (SendInput)"] = 0,
                    ["Arduino"] = 1,
                    ["Interception"] = 2
                }),
                (uiManager.D_ScreenCaptureMethod, "Screen Capture Method", new Dictionary<string, int>
                {
                    ["DirectX"] = 0,
                    ["GDI+"] = 1
                }),
                (uiManager.D_ImageSize, "Image Size", new Dictionary<string, int>
                {
                    ["640"] = 0,
                    ["512"] = 1,
                    ["416"] = 2,
                    ["320"] = 3,
                    ["256"] = 4,
                    ["160"] = 5
                }),
            };

            foreach (var (dropdown, key, mappings) in dropdownConfigs)
            {
                if (dropdown == null)
                {
                    continue;
                }

                if (Dictionary.dropdownState.TryGetValue(key, out var value))
                {
                    var stringValue = value?.ToString() ?? "";

                    if (key == "Mouse Movement Method")
                    {
                        string normalized = AimSettings.NormalizeMouseMovementMethod(stringValue);
                        if (!string.Equals(stringValue, normalized, StringComparison.Ordinal))
                        {
                            LogManager.Log(LogManager.LogLevel.Warning, $"No mapping found for '{stringValue}' in '{key}' dropdown. Defaulting to '{normalized}'.");
                            Dictionary.dropdownState[key] = normalized;
                        }

                        SelectDropdownItemByName(dropdown, normalized);
                        continue;
                    }

                    if (mappings.TryGetValue(stringValue, out int index))
                    {
                        dropdown.DropdownBox.SelectedIndex = index;
                    }
                    else
                    {
                        LogManager.Log(LogManager.LogLevel.Warning, $"No mapping found for '{stringValue}' in '{key}' dropdown.");
                    }
                }
            }

            if (uiManager.D_ArduinoComPort != null && Dictionary.dropdownState.TryGetValue("Arduino COM Port", out var activePortObj))
            {
                string activePort = activePortObj?.ToString() ?? "Auto";
                int matchIdx = 0;
                for (int i = 0; i < uiManager.D_ArduinoComPort.DropdownBox.Items.Count; i++)
                {
                    if (uiManager.D_ArduinoComPort.DropdownBox.Items[i] is ComboBoxItem item && item.Content?.ToString() == activePort)
                    {
                        matchIdx = i;
                        break;
                    }
                }
                uiManager.D_ArduinoComPort.DropdownBox.SelectedIndex = matchIdx;
            }

            UpdateAimAssistSliderVisibility();
            UpdateAimConfigSliderVisibility();
        }

        internal static void ApplyConfigLoadDefaults(IDictionary<string, dynamic> sliderSettings)
        {
            sliderSettings["AI FPS Limit"] = 0;
        }

        private void LoadConfig(string path = "bin\\configs\\Default.cfg", bool loading_from_configlist = false)
        {
            ApplyConfigLoadDefaults(Dictionary.sliderSettings);
            SaveDictionary.LoadJSON(Dictionary.sliderSettings, path);
            SaveDictionary.LoadJSON(Dictionary.dropdownState, path);
            NormalizeLoadedMouseMovementMethod();

            if (!loading_from_configlist || _menuControls["KorvusMenu"] == null || !_menuInitialized["KorvusMenu"])
                return;

            try
            {
                ShowSuggestedModelIfSpecified();
                ApplyConfigToSliders();
                ApplyConfigToDropdowns();
            }
            catch (Exception e)
            {
                MessageBox.Show($"Error loading config, possibly outdated\n{e}");
            }
        }

        private void ShowSuggestedModelIfSpecified()
        {
            if (Dictionary.sliderSettings.TryGetValue("Suggested Model", out var model))
            {
                var suggestedModel = model?.ToString() ?? "N/A";
                if (suggestedModel != "N/A" && !string.IsNullOrEmpty(suggestedModel))
                {
                    MessageBox.Show(
                        $"The creator of this model suggests you use this model:\n{suggestedModel}",
                        "Suggested Model - Korvus");
                }
            }
        }

        private void ApplyConfigToSliders()
        {
            var sliderConfigs = new[]
            {
                ("FOV Size", uiManager.S_FOVSize, 640.0),
                ("Mouse Sensitivity (+/-)", uiManager.S_MouseSensitivity, 50),
                ("AI FPS Limit", uiManager.S_AIFpsLimit, 0.0),
                ("Mouse Jitter", uiManager.S_MouseJitter, 0.0),
                ("Sticky Aim Threshold", uiManager.S_StickyAimThreshold, 50),
                ("EMA Smoothening", uiManager.S_EMASmoothing, 0.5),
                ("Y Offset (Up/Down)", uiManager.S_YOffset, 0.0),
                ("Y Offset (%)", uiManager.S_YOffsetPercent, 18.0),
                ("X Offset (Left/Right)", uiManager.S_XOffset, 0.0),
                ("Auto Trigger Delay", uiManager.S_AutoTriggerDelay, 0.25),
                ("Spray Click Delay", uiManager.S_SprayClickDelay, 0.05),
                ("Spray Hold Grace", uiManager.S_SprayHoldGrace, 110.0),
                ("Spray Gate Tolerance", uiManager.S_SprayGateTolerance, 0.75),
                ("RCS Strength", uiManager.S_RecoilStrength, 100.0),
                ("Aim Deadzone", uiManager.S_AimDeadzone, 4.0),
                ("Micro Slowdown Radius", uiManager.S_MicroSlowdownRadius, 18.0),
                ("Manual Yield Duration", uiManager.S_ManualYieldDuration, 150.0),
                ("Strafe Lead (ms)", uiManager.S_StrafeLeadMs, 0.0),
                ("Capture Disk Quota (MB)", uiManager.S_CaptureDiskQuotaMb, 250.0),
                ("AI Minimum Confidence", uiManager.S_AIMinimumConfidence, 50.0),
                ("Kalman Lead Time", uiManager.S_KalmanLeadTime, 0.10),
                ("WiseTheFox Lead Time", uiManager.S_WiseTheFoxLeadTime, 0.15),
                ("Shalloe Lead Multiplier", uiManager.S_ShalloeLeadMultiplier, 3.0),
                ("Border Thickness", uiManager.S_DPBorderThickness, 1.5),
                ("Opacity", uiManager.S_DPOpacity, 1.0)
            };

            ApplySliderValues(sliderConfigs, Dictionary.sliderSettings);
        }

        private void ApplyConfigToDropdowns()
        {
            var dropdownConfigs = new[]
            {

                ("Prediction Method", uiManager.D_PredictionMethod, new Dictionary<string, int>
                {
                    ["Kalman Filter"] = 0,
                    ["Shall0e's Prediction"] = 1,
                    ["wisethef0x's EMA Prediction"] = 2
                }),

                ("Detection Area Type", uiManager.D_DetectionAreaType, new Dictionary<string, int>
                {
                    ["Closest to Center Screen"] = 0,
                    ["Closest to Mouse"] = 1
                }),

                ("Aiming Boundaries Alignment", uiManager.D_AimingBoundariesAlignment, new Dictionary<string, int>
                {
                    ["Top"] = 0,
                    ["Center"] = 1,
                    ["Bottom"] = 2
                }),

                ("Mouse Movement Method", uiManager.D_MouseMovementMethod, new Dictionary<string, int>
                {
                    ["Redragon (SendInput)"] = 0,
                    ["Arduino"] = 1
                }),

                ("Image Size", uiManager.D_ImageSize, new Dictionary<string, int>
                {
                    ["640"] = 0,
                    ["512"] = 1,
                    ["416"] = 2,
                    ["320"] = 3,
                    ["256"] = 4,
                    ["160"] = 5
                }),

                ("Movement Path", uiManager.D_MovementPath, new Dictionary<string, int>
                {
                    ["Cubic Bezier"] = 0,
                    ["Exponential"] = 1,
                    ["Linear"] = 2,
                    ["Adaptive"] = 3,
                    ["Perlin Noise"] = 4
                }),

                ("Tracer Position", uiManager.D_TracerPosition, new Dictionary<string, int>
                {
                    ["Bottom"] = 0,
                    ["Middle"] = 1,
                    ["Top"] = 2,
                }),

                ("Target Class", uiManager.D_TargetClass, new Dictionary<string, int>
                {
                    ["Best Confidence"] = 0,
                })
            };

            ApplyDropdownValues(dropdownConfigs, Dictionary.dropdownState);

            if (uiManager.D_ArduinoComPort != null && Dictionary.dropdownState.TryGetValue("Arduino COM Port", out var activePortObj))
            {
                string activePort = activePortObj?.ToString() ?? "Auto";
                int matchIdx = 0;
                for (int i = 0; i < uiManager.D_ArduinoComPort.DropdownBox.Items.Count; i++)
                {
                    if (uiManager.D_ArduinoComPort.DropdownBox.Items[i] is ComboBoxItem item && item.Content?.ToString() == activePort)
                    {
                        matchIdx = i;
                        break;
                    }
                }
                uiManager.D_ArduinoComPort.DropdownBox.SelectedIndex = matchIdx;
            }
        }

        public void UpdateAimAssistSliderVisibility()
        {

            if (Dictionary.minimizeState.TryGetValue("Aim Assist", out var collapsed) && collapsed == true)
            {
                if (uiManager.S_StickyAimThreshold != null)
                    uiManager.S_StickyAimThreshold.Visibility = Visibility.Collapsed;
                if (uiManager.S_AutoTriggerDelay != null)
                    uiManager.S_AutoTriggerDelay.Visibility = Visibility.Collapsed;
                if (uiManager.S_SprayClickDelay != null)
                    uiManager.S_SprayClickDelay.Visibility = Visibility.Collapsed;
                if (uiManager.S_SprayHoldGrace != null)
                    uiManager.S_SprayHoldGrace.Visibility = Visibility.Collapsed;
                if (uiManager.S_SprayGateTolerance != null)
                    uiManager.S_SprayGateTolerance.Visibility = Visibility.Collapsed;
                if (uiManager.S_RecoilStrength != null)
                    uiManager.S_RecoilStrength.Visibility = Visibility.Collapsed;
                return;
            }

            if (uiManager.S_StickyAimThreshold != null)
            {
                uiManager.S_StickyAimThreshold.Visibility = Dictionary.toggleState["Sticky Aim"]
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (uiManager.S_AutoTriggerDelay != null)
            {
                uiManager.S_AutoTriggerDelay.Visibility = Dictionary.toggleState["Auto Trigger"]
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            bool sprayOn = Dictionary.toggleState["Spray Mode"];
            if (uiManager.S_SprayClickDelay != null)
            {
                uiManager.S_SprayClickDelay.Visibility = sprayOn
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (uiManager.S_SprayHoldGrace != null)
            {
                uiManager.S_SprayHoldGrace.Visibility = sprayOn
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (uiManager.S_SprayGateTolerance != null)
            {
                uiManager.S_SprayGateTolerance.Visibility = (sprayOn && AimSettings.SprayOnTargetGate)
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (uiManager.S_RecoilStrength != null)
            {
                uiManager.S_RecoilStrength.Visibility = AimSettings.RecoilControl
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public void UpdateAimConfigSliderVisibility()
        {

            if (Dictionary.minimizeState.TryGetValue("Aim Config", out var collapsed) && collapsed == true)
            {
                if (uiManager.S_YOffset != null) uiManager.S_YOffset.Visibility = Visibility.Collapsed;
                if (uiManager.S_YOffsetPercent != null) uiManager.S_YOffsetPercent.Visibility = Visibility.Collapsed;
                if (uiManager.S_XOffset != null) uiManager.S_XOffset.Visibility = Visibility.Collapsed;
                if (uiManager.S_AimDeadzone != null) uiManager.S_AimDeadzone.Visibility = Visibility.Collapsed;
                if (uiManager.S_MicroSlowdownRadius != null) uiManager.S_MicroSlowdownRadius.Visibility = Visibility.Collapsed;
                if (uiManager.S_ManualYieldDuration != null) uiManager.S_ManualYieldDuration.Visibility = Visibility.Collapsed;
                if (uiManager.S_StrafeLeadMs != null) uiManager.S_StrafeLeadMs.Visibility = Visibility.Collapsed;
                if (uiManager.D_ArduinoComPort != null) uiManager.D_ArduinoComPort.Visibility = Visibility.Collapsed;
                return;
            }

            if (uiManager.S_YOffset != null)
                uiManager.S_YOffset.Visibility = Visibility.Visible;

            if (uiManager.S_YOffsetPercent != null)
                uiManager.S_YOffsetPercent.Visibility = Dictionary.toggleState["Y Axis Percentage Adjustment"]
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            if (uiManager.S_XOffset != null)
                uiManager.S_XOffset.Visibility = Visibility.Visible;

            if (uiManager.S_AimDeadzone != null)
                uiManager.S_AimDeadzone.Visibility = Visibility.Visible;

            if (uiManager.S_MicroSlowdownRadius != null)
                uiManager.S_MicroSlowdownRadius.Visibility = Visibility.Visible;

            if (uiManager.S_ManualYieldDuration != null)
                uiManager.S_ManualYieldDuration.Visibility = AimSettings.YieldToManualMouse
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            if (uiManager.S_StrafeLeadMs != null)
                uiManager.S_StrafeLeadMs.Visibility = Visibility.Visible;

            bool isArduino = AimSettings.MouseMovementMethod == "Arduino";
            if (uiManager.D_ArduinoComPort != null)
                uiManager.D_ArduinoComPort.Visibility = isArduino ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ApplySliderValues((string key, ASlider? slider, double defaultValue)[] configs, IDictionary<string, dynamic> source)
        {
            foreach (var (key, slider, defaultValue) in configs)
            {
                if (slider != null && source.TryGetValue(key, out var value))
                {
                    slider.Slider.Value = Convert.ToDouble(value);
                }
                else if (slider != null)
                {
                    slider.Slider.Value = defaultValue;
                }
            }
        }

        private void ApplyDropdownValues((string key, ADropdown? dropdown, Dictionary<string, int> mappings)[] configs, IDictionary<string, dynamic> source)
        {
            foreach (var (key, dropdown, mappings) in configs)
            {
                if (dropdown != null && source.TryGetValue(key, out var value))
                {
                    var stringValue = value?.ToString() ?? "";
                    if (key == "Mouse Movement Method")
                    {
                        string normalized = AimSettings.NormalizeMouseMovementMethod(stringValue);
                        if (!string.Equals(stringValue, normalized, StringComparison.Ordinal))
                        {
                            LogManager.Log(LogManager.LogLevel.Warning, $"No mapping found for '{stringValue}' in '{key}' dropdown. Defaulting to '{normalized}'.");
                            source[key] = normalized;
                        }

                        SelectDropdownItemByName(dropdown, normalized);
                        continue;
                    }

                    if (mappings.TryGetValue(stringValue, out int index))
                    {
                        dropdown.DropdownBox.SelectedIndex = index;
                    }
                    else
                    {
                        LogManager.Log(LogManager.LogLevel.Warning, $"No mapping found for '{stringValue}' in '{key}' dropdown.");
                    }
                }
            }
        }

        private static void SelectDropdownItemByName(ADropdown dropdown, string itemName)
        {
            for (int i = 0; i < dropdown.DropdownBox.Items.Count; i++)
            {
                if (dropdown.DropdownBox.Items[i] is ComboBoxItem item)
                {
                    string? candidate = item.Tag?.ToString() ?? item.Content?.ToString();
                    if (string.Equals(candidate, itemName, StringComparison.Ordinal))
                    {
                        dropdown.DropdownBox.SelectedIndex = i;
                        return;
                    }
                }
            }
        }

        #endregion

        #region System Information

        private static string? GetProcessorName() => GetSpecs.GetSpecification("Win32_Processor", "Name");
        private static string? GetVideoControllerName() => GetSpecs.GetSpecification("Win32_VideoController", "Name");
        private static string? GetFormattedMemorySize()
        {
            var totalMemorySize = long.Parse(GetSpecs.GetSpecification("CIM_OperatingSystem", "TotalVisibleMemorySize")!);
            return Math.Round(totalMemorySize / (1024.0 * 1024.0), 0).ToString();
        }

        #endregion

        #region Unimplemented Methods (For Controls)

        public AToggle AddToggle(StackPanel panel, string title) =>
            throw new NotImplementedException("Use control's internal implementation");

        public AKeyChanger AddKeyChanger(StackPanel panel, string title, string keybind) =>
            throw new NotImplementedException("Use control's internal implementation");

        public AColorChanger AddColorChanger(StackPanel panel, string title) =>
            throw new NotImplementedException("Use control's internal implementation");

        public ASlider AddSlider(StackPanel panel, string title, string label, double frequency, double buttonsteps, double min, double max) =>
            throw new NotImplementedException("Use control's internal implementation");

        public ADropdown AddDropdown(StackPanel panel, string title) =>
            throw new NotImplementedException("Use control's internal implementation");

        public AFileLocator AddFileLocator(StackPanel panel, string title, string filter = "All files (*.*)|*.*", string DLExtension = "") =>
            throw new NotImplementedException("Use control's internal implementation");

        #endregion
    }

}
