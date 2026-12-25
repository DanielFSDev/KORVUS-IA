using Korvus.AILogic;
using Korvus.Class;
using Korvus.MouseMovementLibraries.GHubSupport;
using Korvus.UILibrary;
using Class;
using InputLogic;
using MouseMovementLibraries.ArduinoSupport;
using MouseMovementLibraries.InterceptionSupport;
using Other;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UILibrary;
using UISections;

namespace Korvus.Controls
{
    public partial class KorvusMenuControl : UserControl
    {
        private MainWindow? _mainWindow;
        private bool _isInitialized;
        private bool _isDisposed;
        private bool _interceptionElevationPending;
        private bool _suppressMouseMethodSelectionChanged;
        private TextBlock? _interceptionInfoText;

        private readonly Dictionary<string, bool> _localMinimizeState = new()
        {
            { "Aim Assist", false },
            { "Aim Config", false },
            { "Visual Overlay", false }
        };

        public StackPanel AimAssistPanel => AimAssist;
        public StackPanel AimConfigPanel => AimConfig;
        public StackPanel VisualOverlayPanel => VisualOverlay;
        public ScrollViewer KorvusMenuScrollViewer => KorvusMenu;

        public KorvusMenuControl()
        {
            InitializeComponent();
        }

        public void Initialize(MainWindow mainWindow)
        {
            if (_isInitialized) return;

            _mainWindow = mainWindow;
            _isInitialized = true;

            LoadMinimizeStatesFromGlobal();

            AIManager.ImageSizeUpdated += OnImageSizeChanged;
            MouseManager.MouseMovementFallback += OnMouseMovementFallback;
            InterceptionMouseManager.DevicesChanged += OnInterceptionDevicesChanged;

            LoadAimAssist();
            LoadAimConfig();
            LoadVisualOverlay();

            ApplyMinimizeStates();
        }

        #region Minimize State Management

        private void LoadMinimizeStatesFromGlobal()
        {
            foreach (var key in _localMinimizeState.Keys.ToList())
            {
                if (Dictionary.minimizeState.ContainsKey(key))
                {
                    _localMinimizeState[key] = Dictionary.minimizeState[key];
                }
            }
        }

        private void SaveMinimizeStatesToGlobal()
        {
            foreach (var kvp in _localMinimizeState)
            {
                Dictionary.minimizeState[kvp.Key] = kvp.Value;
            }
        }

        private void ApplyMinimizeStates()
        {
            ApplyPanelState("Aim Assist", AimAssistPanel);
            ApplyPanelState("Aim Config", AimConfigPanel);
            ApplyPanelState("Visual Overlay", VisualOverlayPanel);
        }

        private void ApplyPanelState(string stateName, StackPanel panel)
        {
            if (_localMinimizeState.TryGetValue(stateName, out bool isMinimized))
            {
                SetPanelVisibility(panel, !isMinimized);
            }
        }

        private void SetPanelVisibility(StackPanel panel, bool isVisible)
        {
            foreach (UIElement child in panel.Children)
            {

                bool shouldStayVisible = child is ATitle || child is ASpacer || child is ARectangleBottom;

                child.Visibility = shouldStayVisible
                    ? Visibility.Visible
                    : (isVisible ? Visibility.Visible : Visibility.Collapsed);
            }
        }

        private void TogglePanel(string stateName, StackPanel panel)
        {
            if (!_localMinimizeState.ContainsKey(stateName)) return;

            _localMinimizeState[stateName] = !_localMinimizeState[stateName];

            SetPanelVisibility(panel, !_localMinimizeState[stateName]);

            SaveMinimizeStatesToGlobal();
        }

        #endregion

        #region Menu Section Loaders

        private void LoadAimAssist()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, AimAssist);

            builder
                .AddTitle("Aim Assist", true, t =>
                {
                    uiManager.AT_Aim = t;
                    t.Minimize.Click += (s, e) =>
                    {
                        TogglePanel("Aim Assist", AimAssistPanel);
                        _mainWindow?.UpdateAimAssistSliderVisibility();
                    };
                })
                .AddToggle("Aim Assist", t =>
                {
                    uiManager.T_AimAligner = t;
                    t.Reader.Click += (s, e) =>
                    {
                        if (Dictionary.toggleState["Aim Assist"] && Dictionary.lastLoadedModel == "N/A")
                        {
                            Dictionary.toggleState["Aim Assist"] = false;
                            _mainWindow.UpdateToggleUI(t, false);
                            LogManager.Log(LogManager.LogLevel.Warning, "Please load a model first", true);
                        }
                    };
                }, tooltip: "Turn aim assist on or off. You must load a model first.")
                .AddToggle("Constant AI Tracking", t =>
                {
                    uiManager.T_ConstantAITracking = t;
                    t.Reader.Click += (s, e) =>
                    {
                        if (Dictionary.toggleState["Constant AI Tracking"])
                        {
                            if (Dictionary.lastLoadedModel == "N/A")
                            {
                                Dictionary.toggleState["Constant AI Tracking"] = false;
                                _mainWindow.UpdateToggleUI(t, false);
                            }
                            else
                            {
                                Dictionary.toggleState["Aim Assist"] = true;
                                if (uiManager.T_AimAligner != null)
                                    _mainWindow.UpdateToggleUI(uiManager.T_AimAligner, true);
                            }
                        }
                    };
                }, tooltip: "Always track targets without holding a key. When off, you must hold the aim keybind.")
                .AddKeyChanger("Aim Keybind", k => uiManager.C_Keybind = k,
                    tooltip: "The key you hold to activate aim assist.")
                .AddKeyChanger("Second Aim Keybind", tooltip: "An alternate key to activate aim assist.")
                .AddToggle("Auto Trigger", t =>
                {
                    uiManager.T_AutoTrigger = t;
                    t.Reader.Click += (s, e) =>
                    {
                        if (Dictionary.toggleState["Auto Trigger"] && Dictionary.lastLoadedModel == "N/A")
                        {
                            Dictionary.toggleState["Auto Trigger"] = false;
                            _mainWindow.UpdateToggleUI(t, false);
                            LogManager.Log(LogManager.LogLevel.Warning, "Please load a model first", true);
                        }
                    };
                }, tooltip: "Automatically click when a target is detected in your crosshair area.")
                .AddSlider("Auto Trigger Delay", "Delay", 0.01, 0.01, 0.0, 1.0, s =>
                {
                    uiManager.S_AutoTriggerDelay = s;
                    s.SetValueFormatter(v => $"{v:F2}s");
                    s.Visibility = Dictionary.toggleState["Auto Trigger"] ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "Wait time before firing after detecting a target. Helps avoid accidental shots.")
                .AddToggle("Auto Quick-Scope (ADS)", t =>
                {
                    uiManager.T_AutoQuickScope = t;
                }, tooltip: "Briefly holds right mouse button (ADS) before firing single shots in TriggerBOT when you are not already aiming down sights.")
                .AddToggle("Cursor Check", t =>
                {
                    uiManager.T_CursorCheck = t;
                }, tooltip: "Only trigger when cursor is directly on target. More accurate but may miss some shots.")
                .AddToggle("Enemy Reticle Check", t =>
                {
                    uiManager.T_EnemyReticleCheck = t;
                }, tooltip: "Uses ROB RUN's red center reticle dot to confirm hostile enemies (works in 3rd-person, 1st-person holosight, and inside cars; prevents firing on props/civilians).")
                .AddToggle("Ignore Green Ally Reticle", t =>
                {
                    uiManager.T_IgnoreGreenAllyReticle = t;
                }, tooltip: "Immediately blocks Aim Assist, TriggerBOT, and Spray whenever ROB RUN's center reticle dot turns green (ally/teammate).")
                .AddToggle("Red Reticle Only Aim", t =>
                {
                    uiManager.T_RedReticleOnlyAim = t;
                }, tooltip: "Ultra-safe mode: only moves the crosshair when the red enemy reticle dot is active (with 180ms grace), preventing any pull toward civilians or props.")
                .AddToggle("Strong Enemy Lock", t =>
                {
                    uiManager.T_StrongEnemyLock = t;
                }, tooltip: "Keeps crosshair strongly locked onto a detected enemy even if you move your mouse manually (disables slowdown/damping/EMA lag on enemies; still respects green ally block).")
                .AddToggle("Spray Mode", t =>
                {
                    uiManager.T_SprayMode = t;
                }, tooltip: "Holds down fire continuously while a target is acquired (works independently of Auto Trigger). Good for automatic weapons.")
                .AddSlider("Spray Click Delay", "Delay", 0.005, 0.005, 0.005, 0.5, s =>
                {
                    uiManager.S_SprayClickDelay = s;
                    s.SetValueFormatter(v => $"{v:F3}s");
                    s.Visibility = Dictionary.toggleState["Spray Mode"] ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "Minimum cooldown between spray bursts in Spray Mode.")
                .AddSlider("Spray Hold Grace", "ms", 10, 10, 0, 250, s =>
                {
                    uiManager.S_SprayHoldGrace = s;
                    s.SetValueFormatter(v => $"{v:F0}ms");
                    s.Visibility = Dictionary.toggleState["Spray Mode"] ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "Keeps holding fire briefly if the target flickers for 1-2 frames during spray (muzzle flash/smoke).")
                .AddToggle("Spray On-Target Gate", t =>
                {
                    uiManager.T_SprayOnTargetGate = t;
                }, tooltip: "Only opens fire in Spray Mode when crosshair is close enough to the target box.")
                .AddSlider("Spray Gate Tolerance", "Box", 0.05, 0.05, 0.25, 2.0, s =>
                {
                    uiManager.S_SprayGateTolerance = s;
                    s.SetValueFormatter(v => $"{v:F2}x");
                    bool show = Dictionary.toggleState["Spray Mode"] && AimSettings.SprayOnTargetGate;
                    s.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "How close the crosshair must be to the target box before opening spray (0.5 = inside box, 0.75 = small margin).")
                .AddToggle("Spray Head-to-Chest", t =>
                {
                    uiManager.T_SprayHeadToChest = t;
                }, tooltip: "Starts aiming at the head and smoothly drops toward upper chest during sustained sprays.")
                .AddToggle("Auto-Burst by Distance", t =>
                {
                    uiManager.T_AutoBurstByDistance = t;
                }, tooltip: "Uses controlled bursts (190ms fire / 95ms pause) in Spray Mode when the enemy is far away, and full continuous spray at close/medium range.")
                .AddToggle("Recoil Control (RCS)", t =>
                {
                    uiManager.T_RecoilControl = t;
                }, tooltip: "Applies progressive vertical recoil pull while firing (auto-adapts to weapon from ROB RUN Player.log; works in manual spray too).")
                .AddSlider("RCS Strength", "%", 5, 5, 0, 200, s =>
                {
                    uiManager.S_RecoilStrength = s;
                    s.SetValueFormatter(v => $"{v:F0}%");
                    s.Visibility = AimSettings.RecoilControl ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "Multiplier for recoil compensation strength (100% = preset default).")
                .AddToggle("Auto Weapon Mode", t =>
                {
                    uiManager.T_AutoWeaponMode = t;
                }, tooltip: "Automatically switches between Spray Mode (rifles/SMGs), TriggerBOT (pistols/snipers), and pauses auto-fire while holding armor/healing items (ROB RUN Player.log).")
                .AddToggle("Per-Weapon Fine Overrides", t =>
                {
                    uiManager.T_PerWeaponOverrides = t;
                }, tooltip: "Applies per-weapon fine multipliers (RCS, sensitivity, Y-offset) from bin/weapon_profiles.json without modifying Default.cfg.")
                .AddButton("Edit Weapon Profiles", b =>
                {
                    uiManager.B_EditWeaponProfiles = b;
                    b.Reader.Click += (_, _) =>
                    {
                        try
                        {
                            WeaponProfileManager.GetProfiles();
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = WeaponProfileManager.ProfilesFilePath,
                                UseShellExecute = true
                            });
                            LogManager.Log(LogManager.LogLevel.Info, "Perfis por arma abertos (salve e clique novamente ou reinicie para recarregar).", true, 3500);
                            WeaponProfileManager.ReloadProfiles();
                        }
                        catch (Exception ex)
                        {
                            LogManager.Log(LogManager.LogLevel.Warning, $"Não foi possível abrir weapon_profiles.json: {ex.Message}", true, 3500);
                        }
                    };
                }, tooltip: "Opens bin/weapon_profiles.json so you can customize per-weapon multipliers (KL545, RC556, CB45, DP9, LBR44, etc.).")
                .AddKeyChanger("Range Preset Keybind", k =>
                {
                    uiManager.C_RangePresetKeybind = k;
                }, tooltip: "Cycles combat range preset in-game: Standard -> CQB (Close) -> Long Range.")
                .AddToggle("Auto Pause Non-Combat", t =>
                {
                    uiManager.T_AutoPauseNonCombat = t;
                }, tooltip: "Automatically pauses Aim Assist, Spray, Trigger, and RCS while driving/in vehicle, dead, knocked out, or interacting with base storage/containers (ROB RUN Player.log).")
                .AddSeparator();
        }

        private void LoadAimConfig()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, AimConfig);

            builder
                .AddTitle("Aim Config", true, t =>
                {
                    uiManager.AT_AimConfig = t;
                    t.Minimize.Click += (s, e) =>
                    {
                        TogglePanel("Aim Config", AimConfigPanel);
                        _mainWindow?.UpdateAimConfigSliderVisibility();
                    };
                })
                .AddDropdown("Mouse Movement Method", d =>
                {
                    uiManager.D_MouseMovementMethod = d;
                    d.DropdownBox.SelectedIndex = -1;

                    _mainWindow.AddDropdownItem(d, AimSettings.DefaultMouseMovementMethod);
                    _mainWindow.AddDropdownItem(d, "Arduino");
                    _mainWindow.AddDropdownItem(d, "Interception");

                    d.DropdownBox.SelectionChanged += (s, e) =>
                    {
                        if (_isDisposed || _mainWindow == null)
                            return;

                        if (_suppressMouseMethodSelectionChanged)
                        {
                            _mainWindow.UpdateAimConfigSliderVisibility();
                            return;
                        }

                        string selectedMethod = AimSettings.NormalizeMouseMovementMethod(GetSelectedDropdownMethod(d));
                        HandleMouseMovementMethodChanged(selectedMethod);
                    };
                }, tooltip: "How mouse movements are sent. Redragon (SendInput) works with any standard mouse; Arduino needs a compatible board; Interception needs its kernel driver and x64 DLL, and restarts Korvus with administrator permission when needed.")
                .AddText(tb =>
                {
                    _interceptionInfoText = tb;
                    tb.Visibility = Visibility.Collapsed;
                    UpdateInterceptionDevicesText();
                })
                .AddDropdown("Arduino COM Port", d =>
                {
                    uiManager.D_ArduinoComPort = d;
                    PopulateArduinoComPorts(d);

                    d.DropdownBox.SelectionChanged += (s, e) =>
                    {
                        if (_isDisposed || _mainWindow == null)
                            return;

                        if (d.DropdownBox.SelectedItem is ComboBoxItem item && item.Content != null)
                        {
                            string selectedPort = item.Content.ToString()!;
                            Dictionary.dropdownState["Arduino COM Port"] = selectedPort;

                            if (AimSettings.MouseMovementMethod == "Arduino")
                            {
                                MouseManager.ResetSprayState();
                                ArduinoManager.Dispose();
                                if (!ArduinoManager.Connect())
                                {
                                    ScheduleFallbackToDefaultMethod();
                                }
                            }
                        }
                    };
                }, tooltip: "Select the COM Port of your Arduino, or choose Auto to search automatically.")

                .AddDropdown("Aiming Boundaries Alignment", d =>
                {
                    d.DropdownBox.SelectedIndex = -1;
                    uiManager.D_AimingBoundariesAlignment = d;
                    _mainWindow.AddDropdownItem(d, "Top");
                    _mainWindow.AddDropdownItem(d, "Center");
                    _mainWindow.AddDropdownItem(d, "Bottom");
                }, tooltip: "Where to aim on the detected target box. Center is usually best.");

            AddConfigSliders(builder, uiManager);
            builder.AddSeparator();
        }

        private void AddConfigSliders(SectionBuilder builder, UI uiManager)
        {
            builder
                .AddSlider("Mouse Sensitivity (+/-)", "Sensitivity", 5, 1, 1, 150, s =>
                {
                    uiManager.S_MouseSensitivity = s;
                    s.SetValueFormatter(v => $"{v:F0}");
                }, tooltip: "Aim speed: how much of the distance to the target is covered each correction. ~45-65 is a good starting point.")
                .AddToggle("X Axis Only", tooltip: "Corrige apenas o eixo horizontal (X) e deixa o eixo vertical (Y) totalmente livre para você controlar. Bom para controlar o recuo na mão.")
                .AddToggle("Smart Target Filter", t =>
                {
                    uiManager.T_SmartTargetFilter = t;
                }, tooltip: "Filters out false positives using shape/size checks and 2-frame confirmation.")
                .AddToggle("Adaptive Combat Profile", t =>
                {
                    uiManager.T_AdaptiveCombatProfile = t;
                }, tooltip: "Automatically adjusts aim height, deadzone, and sensitivity based on target distance (steadier at long range, snappier up close).")
                .AddToggle("Threat-Based Target Priority", t =>
                {
                    uiManager.T_ThreatTargetPriority = t;
                }, tooltip: "Gives close-range enemies (larger boxes) priority over tiny distant enemies near the crosshair.")
                .AddToggle("Velocity Adaptive Smoothing", t =>
                {
                    uiManager.T_VelocityAdaptiveSmoothing = t;
                }, tooltip: "Uses steadier smoothing on stationary targets and snappier response on fast laterally running targets.")
                .AddToggle("Close-Range Wide Crop", t =>
                {
                    uiManager.T_CloseRangeWideCrop = t;
                }, tooltip: "Automatically captures a wider 480x480 center region (downscaled to 320x320) when an enemy is too close to fit inside the normal 320x320 crop.")
                .AddToggle("Proportion Stability Filter", t =>
                {
                    uiManager.T_ProportionStabilityFilter = t;
                }, tooltip: "Rejects sudden 1-frame bounding-box aspect ratio or area spikes caused by muzzle flash or smoke.")
                .AddToggle("Masking", t =>
                {
                    uiManager.T_Masking = t;
                }, tooltip: "Ignores detections in the bottom-right weapon/viewmodel zone to reduce false positives.")
                .AddToggle("Y Axis Percentage Adjustment", t =>
                {
                    uiManager.T_YAxisPercentageAdjustment = t;
                }, tooltip: "Use exact height percentage on the target box instead of Top/Center/Bottom presets.")
                .AddSlider("Y Offset (%)", "Percent", 1, 1, 5, 95, s =>
                {
                    uiManager.S_YOffsetPercent = s;
                    s.SetValueFormatter(v => $"{v:F0}%");
                    s.Visibility = Dictionary.toggleState["Y Axis Percentage Adjustment"] ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "Exact vertical aim point on the box (15% = head, 38% = upper chest, 50% = center).")
                .AddSlider("Y Offset (Up/Down)", "Offset", 1, 1, -150, 150, s =>
                {
                    uiManager.S_YOffset = s;
                }, tooltip: "Move aim point up (negative) or down (positive) in pixels.")
                .AddSlider("X Offset (Left/Right)", "Offset", 1, 1, -150, 150, s =>
                {
                    uiManager.S_XOffset = s;
                }, tooltip: "Move aim point left (negative) or right (positive) in pixels.")
                .AddSlider("Aim Deadzone", "px", 0.5, 0.5, 0, 15, s =>
                {
                    uiManager.S_AimDeadzone = s;
                    s.SetValueFormatter(v => $"{v:F1}px");
                }, tooltip: "Radius in pixels where crosshair stops micro-moving to prevent jitter.")
                .AddSlider("Micro Slowdown Radius", "px", 2, 2, 0, 40, s =>
                {
                    uiManager.S_MicroSlowdownRadius = s;
                    s.SetValueFormatter(v => $"{v:F0}px");
                }, tooltip: "Smoothly slows aim speed within this pixel radius around the deadzone for steadier tracking.")
                .AddToggle("Yield to Manual Mouse", t =>
                {
                    uiManager.T_YieldToManualMouse = t;
                }, tooltip: "Briefly pauses Aim Assist whenever you move your physical mouse quickly, letting you flick, adjust, or switch targets without fighting the AI.")
                .AddSlider("Manual Yield Duration", "ms", 10, 10, 50, 400, s =>
                {
                    uiManager.S_ManualYieldDuration = s;
                    s.SetValueFormatter(v => $"{v:F0}ms");
                    s.Visibility = AimSettings.YieldToManualMouse ? Visibility.Visible : Visibility.Collapsed;
                }, tooltip: "How long (ms) Aim Assist yields after deliberate physical mouse movement before resuming.")
                .AddSlider("Strafe Lead (ms)", "ms", 10, 10, 0, 200, s =>
                {
                    uiManager.S_StrafeLeadMs = s;
                    s.SetValueFormatter(v => $"{v:F0}ms");
                }, tooltip: "Horizontal lead time (ms) for laterally running/strafing targets. 60-110ms helps compensate ping.");
        }

        private void LoadVisualOverlay()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, VisualOverlay);

            builder
                .AddTitle("Visual Overlay", true, t =>
                {
                    uiManager.AT_DetectedPlayer = t;
                    t.Minimize.Click += (s, e) => TogglePanel("Visual Overlay", VisualOverlayPanel);
                })
                .AddToggle("FOV", t =>
                {
                    uiManager.T_FOV = t;
                }, tooltip: "Shows a transparent circle on screen representing the area considered by Aim Assist.")
                .AddSlider("FOV Size", "Size", 10, 10, 60, 640, s =>
                {
                    uiManager.S_FOVSize = s;
                    s.SetValueFormatter(v => $"{v:F0} px");
                    s.Slider.ValueChanged += (_, _) =>
                    {
                        double fovValue = s.Slider.Value;
                        _mainWindow.ActualFOV = fovValue;
                        PropertyChanger.PostNewFOVSize(fovValue);
                    };
                }, tooltip: "Diameter of the area where the AI detects targets. Updates the FOV circle in real time.")
                .AddColorChanger("FOV Color", c =>
                {
                    uiManager.CC_FOVColor = c;
                    AttachColorPicker(c, "FOV Color", color => PropertyChanger.PostColor(color));
                })
                .AddToggle("Show Detected Player", t =>
                {
                    uiManager.T_ShowDetectedPlayer = t;
                }, tooltip: "Draws bounding boxes around all detected characters on screen, highlighting the primary target.")
                .AddToggle("Show AI Confidence", t =>
                {
                    uiManager.T_ShowAIConfidence = t;
                }, tooltip: "Displays the AI confidence percentage above each detected character box.")
                .AddToggle("Dynamic Confidence Colors", t =>
                {
                    uiManager.T_DynamicConfidenceColors = t;
                }, tooltip: "Colors detection boxes by confidence tier (Green >= 75%, Yellow 55-74%, Red < 55%).")
                .AddToggle("Show Tracers", t =>
                {
                    uiManager.T_ShowTracers = t;
                }, tooltip: "Draws a guide line from the screen to the primary detected target.")
                .AddColorChanger("Detected Player Color", c =>
                {
                    uiManager.CC_DetectedPlayerColor = c;
                    AttachColorPicker(c, "Detected Player Color", color => PropertyChanger.PostDPColor(color));
                })
                .AddSlider("Border Thickness", "Thickness", 0.5, 0.5, 1.0, 5.0, s =>
                {
                    uiManager.S_DPBorderThickness = s;
                    s.SetValueFormatter(v => $"{v:F1} px");
                    s.Slider.ValueChanged += (_, _) => PropertyChanger.PostDPWBorderThickness(s.Slider.Value);
                }, tooltip: "Thickness of the detection box borders.")
                .AddSlider("Opacity", "Opacity", 0.05, 0.05, 0.1, 1.0, s =>
                {
                    uiManager.S_DPOpacity = s;
                    s.SetValueFormatter(v => $"{v * 100:F0}%");
                    s.Slider.ValueChanged += (_, _) => PropertyChanger.PostDPWOpacity(s.Slider.Value);
                }, tooltip: "Transparency level of the character detection boxes.")
                .AddSeparator();
        }

        private void AttachColorPicker(AColorChanger colorChanger, string stateKey, Action<Color> onColorChanged)
        {
            colorChanger.Reader.Click += (_, _) =>
            {
                Color initialColor = Colors.Cyan;
                if (Dictionary.colorState.TryGetValue(stateKey, out var raw) && raw != null)
                {
                    try
                    {
                        string? colorText = Convert.ToString(raw);
                        if (!string.IsNullOrWhiteSpace(colorText) && ColorConverter.ConvertFromString(colorText) is Color parsed)
                        {
                            initialColor = parsed;
                        }
                    }
                    catch
                    {
                    }
                }

                var picker = new ColorPicker(initialColor, UILabels.T(stateKey))
                {
                    Owner = _mainWindow
                };

                picker.ColorChanged += selectedColor =>
                {
                    Dictionary.colorState[stateKey] = selectedColor.ToString();
                    var brush = new SolidColorBrush(selectedColor);
                    brush.Freeze();
                    colorChanger.ColorChangingBorder.Background = brush;
                    onColorChanged(selectedColor);
                    MainWindow.RequestAutoSave();
                };

                picker.ShowDialog();
            };
        }

        #endregion

        #region Helper Methods

        private void OnImageSizeChanged(int imageSize)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
                return;

            dispatcher.BeginInvoke(() =>
            {
                if (_mainWindow?.uiManager.S_FOVSize != null)
                    UpdateFovSizeSlider(_mainWindow.uiManager.S_FOVSize, imageSize);
                if (_mainWindow?.uiManager.S_DynamicFOVSize != null)
                    UpdateFovSizeSlider(_mainWindow.uiManager.S_DynamicFOVSize, imageSize);
            });
        }
        private void UpdateFovSizeSlider(ASlider slider, int imageSize = 640)
        {
            if (slider.Slider == null) return;
            if (imageSize < slider.Slider.Value)
            {
                slider.Slider.Value = imageSize;
            }
            slider.Slider.Maximum = imageSize;
        }

        private static string? GetSelectedDropdownMethod(ADropdown dropdown)
        {
            if (dropdown.DropdownBox.SelectedItem is ComboBoxItem item)
                return item.Tag?.ToString() ?? item.Content?.ToString();

            return null;
        }

        private void HandleMouseMovementMethodChanged(string selectedMethod)
        {
            MouseManager.ResetSprayState();

            if (selectedMethod != "LG HUB")
                LGMouse.Close();

            if (selectedMethod != "Arduino")
                ArduinoManager.Dispose();

            if (selectedMethod != "Interception")
                InterceptionMouseManager.Dispose();

            MouseManager.ClearRuntimeFallback();
            Dictionary.dropdownState["Mouse Movement Method"] = selectedMethod;

            if (selectedMethod == "Interception" && !Environment.IsPrivilegedProcess)
            {
                if (!MainWindow.IsStartupComplete)
                {
                    _interceptionElevationPending = true;
                    LogManager.WriteDebugLine(LogManager.LogLevel.Info,
                        "[INTERCEPTION] elevacao sera solicitada ao terminar a inicializacao");
                    return;
                }

                if (TryRestartElevatedForInterception())
                {
                    Application.Current?.Shutdown();
                    return;
                }

                ScheduleFallbackToDefaultMethod();
                if (!MainWindow.SaveCurrentConfigurations())
                {
                    LogManager.Log(LogManager.LogLevel.Error,
                        "Não foi possível salvar as configurações após falhar a solicitação de elevação.",
                        true, 7000);
                }
                return;
            }

            bool activated = selectedMethod switch
            {
                "LG HUB" => new LGHubMain().Load(),
                "Arduino" => ArduinoManager.Connect(),
                "Interception" => InterceptionMouseManager.Connect(),
                _ => true
            };

            LogManager.Log(LogManager.LogLevel.Info, $"[MOUSE] Mouse Movement Method: {selectedMethod} (ativado={activated})");

            if (!activated)
            {
                if (selectedMethod == "LG HUB")
                    LGMouse.Close();
                else if (selectedMethod == "Arduino")
                    ArduinoManager.Dispose();
                else if (selectedMethod == "Interception")
                    InterceptionMouseManager.Dispose();

                ScheduleFallbackToDefaultMethod();
                return;
            }

            _mainWindow?.UpdateAimConfigSliderVisibility();
            UpdateInterceptionDevicesText();
        }

        internal bool TryCompletePendingInterceptionElevation()
        {
            if (!_interceptionElevationPending)
                return false;

            _interceptionElevationPending = false;
            if (TryRestartElevatedForInterception())
            {
                Application.Current?.Shutdown();
                return true;
            }

            ScheduleFallbackToDefaultMethod();
            if (!MainWindow.SaveCurrentConfigurations())
            {
                LogManager.Log(LogManager.LogLevel.Error,
                    "Não foi possível salvar as configurações após falhar a solicitação de elevação.",
                    true, 7000);
            }
            return false;
        }

        private static bool TryRestartElevatedForInterception()
        {
            string? executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                LogManager.Log(LogManager.LogLevel.Error,
                    "Não foi possível localizar o executável do Korvus para solicitar elevação.",
                    true, 7000);
                return false;
            }

            if (!MainWindow.SaveCurrentConfigurations())
            {
                LogManager.Log(LogManager.LogLevel.Error,
                    "Não foi possível salvar as configurações antes de reiniciar o Korvus como administrador.",
                    true, 7000);
                return false;
            }

            try
            {
                using Process? elevatedProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = executablePath,
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = true,
                    Verb = "runas"
                });

                if (elevatedProcess == null)
                {
                    LogManager.Log(LogManager.LogLevel.Error,
                        "O Windows não iniciou o Korvus com elevação.",
                        true, 7000);
                    return false;
                }

                LogManager.WriteDebugLine(LogManager.LogLevel.Info,
                    "[INTERCEPTION] relancamento elevado solicitado pelo usuario");
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                LogManager.Log(LogManager.LogLevel.Warning,
                    "Solicitação do UAC cancelada; Interception não foi ativado.",
                    true, 7000);
                return false;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or System.Security.SecurityException)
            {
                LogManager.Log(LogManager.LogLevel.Error,
                    $"Falha ao reiniciar o Korvus como administrador: {ex.Message}",
                    true, 7000);
                return false;
            }
        }

        private void OnMouseMovementFallback(string fallbackMethod)
        {
            if (_isDisposed)
                return;

            ScheduleSelectMethodByName(AimSettings.NormalizeMouseMovementMethod(fallbackMethod));
        }

        private void OnInterceptionDevicesChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || _isDisposed)
                return;

            dispatcher.BeginInvoke(new Action(UpdateInterceptionDevicesText));
        }

        private void UpdateInterceptionDevicesText()
        {
            if (_interceptionInfoText == null)
                return;

            bool visible = AimSettings.MouseMovementMethod == "Interception";
            _interceptionInfoText.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible)
                return;

            bool connected = InterceptionMouseManager.IsAvailable;
            _interceptionInfoText.Text = "Entradas Interception: " + InterceptionMouseManager.DeviceSummary;
            _interceptionInfoText.Foreground = connected ? Brushes.LightGreen : Brushes.LightGray;
        }

        private void ScheduleFallbackToDefaultMethod()
        {
            ScheduleSelectMethodByName(AimSettings.DefaultMouseMovementMethod);
        }

        private void ScheduleSelectMethodByName(string methodName)
        {
            Dictionary.dropdownState["Mouse Movement Method"] = methodName;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
                return;

            dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isDisposed || _mainWindow == null)
                    return;

                var dropdown = _mainWindow.uiManager.D_MouseMovementMethod;
                if (dropdown?.DropdownBox == null)
                    return;

                int targetIndex = FindDropdownIndexByName(dropdown, methodName);
                if (targetIndex < 0)
                    return;

                _suppressMouseMethodSelectionChanged = true;
                try
                {
                    if (dropdown.DropdownBox.SelectedIndex != targetIndex)
                    {
                        dropdown.DropdownBox.SelectedIndex = targetIndex;
                    }
                    Dictionary.dropdownState["Mouse Movement Method"] = methodName;
                    _mainWindow.UpdateAimConfigSliderVisibility();
                }
                finally
                {
                    _suppressMouseMethodSelectionChanged = false;
                }
            }));
        }

        private static int FindDropdownIndexByName(ADropdown dropdown, string methodName)
        {
            for (int i = 0; i < dropdown.DropdownBox.Items.Count; i++)
            {
                if (dropdown.DropdownBox.Items[i] is ComboBoxItem item)
                {
                    string? itemName = item.Tag?.ToString() ?? item.Content?.ToString();
                    if (string.Equals(itemName, methodName, StringComparison.Ordinal))
                        return i;
                }
            }

            return -1;
        }

        private void PopulateArduinoComPorts(ADropdown d)
        {
            d.DropdownBox.Items.Clear();
            _mainWindow!.AddDropdownItem(d, "Auto");

            try
            {
                string[] ports = System.IO.Ports.SerialPort.GetPortNames();
                var sortedPorts = ports.Distinct().OrderByDescending(p => {
                    var m = System.Text.RegularExpressions.Regex.Match(p, @"\d+");
                    return m.Success ? int.Parse(m.Value) : 0;
                });
                foreach (string port in sortedPorts)
                {
                    _mainWindow!.AddDropdownItem(d, port);
                }
            }
            catch { }

            string savedPort = "Auto";
            if (Dictionary.dropdownState.TryGetValue("Arduino COM Port", out var p))
            {
                savedPort = p?.ToString() ?? "Auto";
            }

            int idxToSelect = 0;
            for (int i = 0; i < d.DropdownBox.Items.Count; i++)
            {
                if (d.DropdownBox.Items[i] is ComboBoxItem item && item.Content?.ToString() == savedPort)
                {
                    idxToSelect = i;
                    break;
                }
            }
            d.DropdownBox.SelectedIndex = idxToSelect;
        }

        public void Dispose()
        {
            _isDisposed = true;
            AIManager.ImageSizeUpdated -= OnImageSizeChanged;
            MouseManager.MouseMovementFallback -= OnMouseMovementFallback;
            InterceptionMouseManager.DevicesChanged -= OnInterceptionDevicesChanged;
            try { InterceptionMouseManager.Dispose(); } catch { }
            SaveMinimizeStatesToGlobal();
            _mainWindow = null;
        }

        #endregion

        #region Section Builder

        private class SectionBuilder
        {
            private readonly KorvusMenuControl _parent;
            private readonly StackPanel _panel;

            public SectionBuilder(KorvusMenuControl parent, StackPanel panel)
            {
                _parent = parent;
                _panel = panel;
            }

            public SectionBuilder AddTitle(string title, bool canMinimize, Action<ATitle>? configure = null)
            {
                var titleControl = new ATitle(UILabels.T(title), canMinimize, title);
                configure?.Invoke(titleControl);
                _panel.Children.Add(titleControl);
                return this;
            }

            public SectionBuilder AddToggle(string title, Action<AToggle>? configure = null, string? tooltip = null)
            {
                var toggle = _parent.CreateToggle(title, tooltip);
                configure?.Invoke(toggle);
                _panel.Children.Add(toggle);
                return this;
            }

            public SectionBuilder AddKeyChanger(string title, Action<AKeyChanger>? configure = null, string? defaultKey = null, string? tooltip = null)
            {
                var key = defaultKey ?? Dictionary.bindingSettings[title];
                var keyChanger = _parent.CreateKeyChanger(title, key, tooltip);
                configure?.Invoke(keyChanger);
                _panel.Children.Add(keyChanger);
                return this;
            }

            public SectionBuilder AddSlider(string title, string label, double frequency, double buttonSteps,
                double min, double max, Action<ASlider>? configure = null, string? tooltip = null)
            {
                var slider = _parent.CreateSlider(title, label, frequency, buttonSteps, min, max, tooltip);
                configure?.Invoke(slider);
                _panel.Children.Add(slider);
                return this;
            }

            public SectionBuilder AddDropdown(string title, Action<ADropdown>? configure = null, string? tooltip = null)
            {
                var dropdown = _parent.CreateDropdown(title, tooltip);
                configure?.Invoke(dropdown);
                _panel.Children.Add(dropdown);
                return this;
            }

            public SectionBuilder AddColorChanger(string title, Action<AColorChanger>? configure = null)
            {
                var colorChanger = _parent.CreateColorChanger(title);
                configure?.Invoke(colorChanger);
                _panel.Children.Add(colorChanger);
                return this;
            }

            public SectionBuilder AddButton(string title, Action<APButton>? configure = null, string? tooltip = null)
            {
                var button = new APButton(UILabels.T(title), UILabels.T(tooltip));
                configure?.Invoke(button);
                _panel.Children.Add(button);
                return this;
            }

            public SectionBuilder AddFileLocator(string title, Action<AFileLocator>? configure = null,
                string filter = "All files (*.*)|*.*", string dlExtension = "")
            {
                var fileLocator = new AFileLocator(title, title, filter, dlExtension);
                configure?.Invoke(fileLocator);
                _panel.Children.Add(fileLocator);
                return this;
            }

            public SectionBuilder AddSeparator()
            {
                _panel.Children.Add(new ARectangleBottom());
                _panel.Children.Add(new ASpacer());
                return this;
            }

            public SectionBuilder AddText(Action<TextBlock>? configure = null)
            {
                var tb = new TextBlock
                {
                    Foreground = Brushes.LightGray,
                    FontSize = 11,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, 2, 8, 6)
                };
                configure?.Invoke(tb);
                _panel.Children.Add(tb);
                return this;
            }
        }

        #endregion

        #region Control Creation Methods

        private AToggle CreateToggle(string title, string? tooltip = null)
        {
            var toggle = new AToggle(UILabels.T(title), UILabels.T(tooltip));
            _mainWindow!.toggleInstances[title] = toggle;

            if (Dictionary.toggleState[title])
                toggle.EnableSwitch();
            else
                toggle.DisableSwitch();

            toggle.Reader.Click += (sender, e) =>
            {
                Dictionary.toggleState[title] = !Dictionary.toggleState[title];
                _mainWindow.UpdateToggleUI(toggle, Dictionary.toggleState[title]);
                _mainWindow.Toggle_Action(title);
                MainWindow.RequestAutoSave();
            };

            return toggle;
        }

        private AKeyChanger CreateKeyChanger(string title, string keybind, string? tooltip = null)
        {
            var keyChanger = new AKeyChanger(UILabels.T(title), keybind, UILabels.T(tooltip));

            keyChanger.Reader.Click += (sender, e) =>
            {
                keyChanger.KeyNotifier.Content = "...";
                _mainWindow!.bindingManager.StartListeningForBinding(title);

                Action<string, string>? bindingSetHandler = null;
                bindingSetHandler = (bindingId, key) =>
                {
                    if (bindingId == title)
                    {
                        keyChanger.KeyNotifier.Content = KeybindNameManager.ConvertToRegularKey(key);
                        Dictionary.bindingSettings[bindingId] = key;
                        _mainWindow.bindingManager.OnBindingSet -= bindingSetHandler;
                        MainWindow.RequestAutoSave();
                    }
                };

                _mainWindow.bindingManager.OnBindingSet += bindingSetHandler;
            };

            return keyChanger;
        }

        private ASlider CreateSlider(string title, string label, double frequency, double buttonSteps,
            double min, double max, string? tooltip = null)
        {
            var slider = new ASlider(UILabels.T(title), UILabels.T(label), buttonSteps, UILabels.T(tooltip))
            {
                Slider = { Minimum = min, Maximum = max, TickFrequency = frequency }
            };

            slider.Slider.Value = Dictionary.sliderSettings.TryGetValue(title, out var value) ? value : min;
            slider.Slider.ValueChanged += (s, e) =>
            {
                Dictionary.sliderSettings[title] = slider.Slider.Value;
                MainWindow.RequestAutoSave();
            };

            return slider;
        }

        private ADropdown CreateDropdown(string title, string? tooltip = null) => new(UILabels.T(title), title, UILabels.T(tooltip));

        private AColorChanger CreateColorChanger(string title)
        {
            var colorChanger = new AColorChanger(UILabels.T(title));
            colorChanger.ColorChangingBorder.Background =
                (Brush)new BrushConverter().ConvertFromString(Dictionary.colorState[title]);
            return colorChanger;
        }

        #endregion
    }
}