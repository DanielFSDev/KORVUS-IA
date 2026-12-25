using Korvus.AILogic;
using Korvus.Class;
using Korvus.UILibrary;
using Other;
using System.Windows;
using System.Windows.Controls;
using UILibrary;
using Visuality;
using LogLevel = Other.LogManager.LogLevel;

namespace Korvus.Controls
{
    public partial class SettingsMenuControl : UserControl
    {
        private MainWindow? _mainWindow;
        private bool _isInitialized;
        private bool _suppressImageSizeSelectionChanged;

        private readonly Dictionary<string, bool> _localMinimizeState = new()
        {
            { "Model Settings", false },
            { "Settings Menu", false },
            { "Theme Settings", false },
            { "Screen Settings", false }
        };

        public StackPanel ModelSettingsPanel => ModelSettings;
        public StackPanel SettingsConfigPanel => SettingsConfig;
        public StackPanel ThemeMenuPanel => ThemeMenu;
        public StackPanel DisplaySelectMenuPanel => DisplaySelectMenu;
        public ScrollViewer SettingsMenuScrollViewer => SettingsMenu;

        public SettingsMenuControl()
        {
            InitializeComponent();
        }

        public void Initialize(MainWindow mainWindow)
        {
            if (_isInitialized) return;

            _mainWindow = mainWindow;
            _isInitialized = true;

            LoadMinimizeStatesFromGlobal();

            LoadModelSettings();
            LoadSettingsConfig();
            LoadThemeMenu();
            LoadDisplaySelectMenu();

            ApplyMinimizeStates();

            DisplayManager.DisplayChanged += OnDisplayChanged;

            AIManager.ClassesUpdated += OnClassesChanged;

            AIManager.DynamicModelStatusChanged += OnDynamicModelStatusChanged;

            UpdateDynamicModelDropdownsVisibility(AIManager.CurrentModelIsDynamic);
            UpdateTargetClassDropdown(_mainWindow!.uiManager.D_TargetClass!);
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
            ApplyPanelState("Model Settings", ModelSettingsPanel);
            ApplyPanelState("Settings Menu", SettingsConfigPanel);
            ApplyPanelState("Theme Settings", ThemeMenuPanel);
            ApplyPanelState("Screen Settings", DisplaySelectMenuPanel);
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

        private void LoadModelSettings()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, ModelSettings);

            builder
                .AddTitle("Model Settings", true, t =>
                {
                    uiManager.AT_ModelSettings = t;
                    t.Minimize.Click += (s, e) => TogglePanel("Model Settings", ModelSettingsPanel);
                })

                .AddDropdown("Image Size", d =>
                {
                    uiManager.D_ImageSize = d;

                    _mainWindow.AddDropdownItem(d, "640");
                    _mainWindow.AddDropdownItem(d, "512");
                    _mainWindow.AddDropdownItem(d, "416");
                    _mainWindow.AddDropdownItem(d, "320");
                    _mainWindow.AddDropdownItem(d, "256");
                    _mainWindow.AddDropdownItem(d, "160");

                    var currentSize = Dictionary.dropdownState["Image Size"];
                    for (int i = 0; i < d.DropdownBox.Items.Count; i++)
                    {
                        if ((d.DropdownBox.Items[i] as ComboBoxItem)?.Content?.ToString() == currentSize)
                        {
                            d.DropdownBox.SelectedIndex = i;
                            break;
                        }
                    }

                    d.DropdownBox.SelectionChanged += async (s, e) =>
                    {
                        if (_suppressImageSizeSelectionChanged)
                            return;

                        if (d.DropdownBox.SelectedItem == null || e.AddedItems.Count == 0)
                            return;

                        var newSize = (d.DropdownBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
                        if (string.IsNullOrEmpty(newSize))
                            return;

                        await _mainWindow!.ChangeImageSizeAsync(newSize);
                    };
                }, tooltip: "Resolution the AI uses for detection. Smaller = faster but less accurate.")
                .AddSlider("AI FPS Limit", "FPS", 5, 5, 0, 240, s =>
                {
                    uiManager.S_AIFpsLimit = s;
                    s.SetValueFormatter(value => value <= 0 ? "Ilimitado" : $"{value:F0} FPS");
                }, tooltip: "Caps the AI loop to reduce CPU/GPU load. 0 keeps Korvus running at full speed.")
                .AddDropdown("Target Class", d =>
                {
                    d.DropdownBox.SelectedIndex = 0;
                    uiManager.D_TargetClass = d;
                    _mainWindow.AddDropdownItem(d, "Best Confidence");
                    UpdateTargetClassDropdown(d);
                }, tooltip: "Which type of target to aim at. Best Confidence picks the most certain detection.")
                .AddSlider("AI Minimum Confidence", "% Confidence", 1, 1, 1, 100, s =>
                {
                    uiManager.S_AIMinimumConfidence = s;
                    s.Slider.PreviewMouseLeftButtonUp += (sender, e) =>
                    {
                        var value = s.Slider.Value;
                        if (value >= 95)
                            LogManager.Log(LogLevel.Warning, "The minimum confidence you have set for Korvus to be too high and may be unable to detect players.", true);
                        else if (value <= 35)
                            LogManager.Log(LogLevel.Warning, "The minimum confidence you have set for Korvus may be too low can cause false positives.", true);
                    };
                }, tooltip: "How sure the AI must be before targeting. Higher = fewer false detections but may miss targets.")
                .AddKeyChanger("Emergency Stop Keybind", k => uiManager.C_EmergencyKeybind = k,
                    tooltip: "Press this key to immediately stop all aim assist functions.")
                .AddToggle("Auto-Capture Red Reticle Miss", t => uiManager.T_AutoCaptureRedMiss = t,
                    tooltip: "Automatically saves a diagnostic frame whenever the red enemy reticle stays active for 150ms+ with zero YOLO detections (5s cooldown).")
                .AddToggle("Deduplicate Captured Frames", t => uiManager.T_DeduplicateCapturedFrames = t,
                    tooltip: "Uses a 64-bit perceptual hash (dHash) to skip saving visually identical frames during gameplay.")
                .AddSlider("Capture Disk Quota (MB)", "MB", 50, 25, 0, 2000, s =>
                {
                    uiManager.S_CaptureDiskQuotaMb = s;
                    s.SetValueFormatter(v => v <= 0 ? "Ilim." : $"{v:F0} MB");
                }, tooltip: "Maximum disk space (MB) for bin/images and bin/diagnostics; deletes oldest pairs automatically (0 = unlimited).")
                .AddButton("Quick YOLO Labeler", b =>
                {
                    uiManager.B_OpenQuickLabeler = b;
                    b.Reader.Click += (_, _) =>
                    {
                        var win = new Korvus.Visuality.QuickLabelerWindow { Owner = _mainWindow };
                        win.ShowDialog();
                    };
                }, tooltip: "Opens the built-in YOLO labeler to box saved miss frames and export directly to tools/robrun-trainer/dataset/raw.")
                .AddButton("Red Reticle Miss Report", b =>
                {
                    uiManager.B_RedReticleMissReport = b;
                    b.Reader.Click += (_, _) =>
                    {
                        RedReticleMissTracker.Shared.Flush();
                        string report = RedReticleMissTracker.Shared.FormatReport();
                        MessageBox.Show(report, "KORVUS IA • Taxa de Falhas na Mira Vermelha", MessageBoxButton.OK, MessageBoxImage.Information);
                    };
                }, tooltip: "Shows per-model statistics of how often the red enemy reticle appeared with zero YOLO detections.")
                .AddButton("Compare Models A/B", b =>
                {
                    uiManager.B_CompareModelsAb = b;
                    b.Reader.Click += async (_, _) => await RunCompareModelsAbAsync(b);
                }, tooltip: "Runs all local ONNX models side-by-side on saved frames (bin/diagnostics and bin/images) and compares detection rate, confidence, and latency.")
                .AddSeparator();
        }

        private async Task RunCompareModelsAbAsync(APButton button)
        {
            button.IsEnabled = false;
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var models = ModelAbComparator.CollectModelPaths(baseDir);
                if (models.Count == 0)
                {
                    LogManager.Log(LogLevel.Warning, "Nenhum arquivo .onnx encontrado em bin/models.", true, 4000);
                    return;
                }

                var images = ModelAbComparator.CollectBenchmarkImagePaths(baseDir, maxImages: 40);
                if (images.Count == 0)
                {
                    LogManager.Log(LogLevel.Warning, "Nenhuma imagem salva em bin/diagnostics ou bin/images. Pressione F11 em jogo ou ative Auto-Salvar Falhas primeiro.", true, 5500);
                    return;
                }

                LogManager.Log(LogLevel.Info, $"Comparando {models.Count} modelo(s) em {images.Count} frame(s)...", true, 2500);

                AIManager.ExternalAbBenchmarkPause = true;
                await Task.Delay(50);
                float minConf = AimSettings.MinimumConfidence;
                bool smartFilter = AimSettings.SmartTargetFilter;
                int dynamicSize = AimSettings.ImageSize;
                var results = await ModelAbComparator.CompareModelsAsync(models, images, minConf, smartFilter, dynamicSize);
                string report = ModelAbComparator.FormatReport(results, minConf);

                try
                {
                    string diagDir = System.IO.Path.Combine(baseDir, "bin", "diagnostics");
                    System.IO.Directory.CreateDirectory(diagDir);
                    string outPath = System.IO.Path.Combine(diagDir, $"ab_benchmark_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                    System.IO.File.WriteAllText(outPath, report, System.Text.Encoding.UTF8);
                }
                catch
                {
                }

                MessageBox.Show(report, "KORVUS IA • Comparação A/B de Modelos", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogManager.Log(LogLevel.Error, $"Erro na comparação A/B: {ex.Message}", true, 5000);
            }
            finally
            {
                AIManager.ExternalAbBenchmarkPause = false;
                button.IsEnabled = true;
            }
        }

        private void LoadSettingsConfig()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, SettingsConfig);

            builder
                .AddTitle("Settings Menu", true, t =>
                {
                    uiManager.AT_SettingsMenu = t;
                    t.Minimize.Click += (s, e) => TogglePanel("Settings Menu", SettingsConfigPanel);
                })
                .AddToggle("Low Power When Unfocused", t => uiManager.T_LowPowerWhenUnfocused = t,
                    tooltip: "Automatically pauses AI capture and inference when you Alt+Tab out of ROB RUN to save GPU/CPU.")
                .AddToggle("Mouse Background Effect", t => uiManager.T_MouseBackgroundEffect = t,
                    tooltip: "Show a visual effect on the UI when moving your mouse.")
                .AddToggle("Debug Mode", t => uiManager.T_DebugMode = t,
                    tooltip: "Show extra information useful for troubleshooting problems.")
                .AddSeparator();
        }

        private void LoadDisplaySelectMenu()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, DisplaySelectMenu);

            builder
                .AddTitle("Screen Settings", true, t =>
                {
                    uiManager.AT_DisplaySelector = t;
                    t.Minimize.Click += (s, e) =>
                        TogglePanel("Screen Settings", DisplaySelectMenuPanel);
                })
                .AddToggle("StreamGuard", t => uiManager.T_StreamGuard = t,
                    tooltip: "Hide the overlay from screen recordings and streams. - Appears in system tray.")
                .AddSeparator();

            uiManager.DisplaySelector = new ADisplaySelector();
            uiManager.DisplaySelector.RefreshDisplays();

            var insertIndex = DisplaySelectMenu.Children.Count - 2;
            DisplaySelectMenu.Children.Insert(insertIndex, uiManager.DisplaySelector);

            var refreshButton = new APButton(UILabels.T("Refresh Displays"), UILabels.T("Update the list of available monitors."));
            refreshButton.Reader.Click += (s, e) =>
            {
                try
                {
                    DisplayManager.RefreshDisplays();
                    uiManager.DisplaySelector.RefreshDisplays();
                    LogManager.Log(LogLevel.Info, "Display list refreshed successfully.", true);
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Error refreshing displays: {ex.Message}", true);
                }
            };
            DisplaySelectMenu.Children.Insert(insertIndex + 1, refreshButton);
        }

        private void LoadThemeMenu()
        {
            var uiManager = _mainWindow!.uiManager;
            var builder = new SectionBuilder(this, ThemeMenu);

            builder
                .AddTitle("Theme Settings", true, t =>
                {
                    uiManager.AT_ThemeColorWheel = t;
                    t.Minimize.Click += (s, e) =>
                        TogglePanel("Theme Settings", ThemeMenuPanel);
                })
                .AddSeparator();

            uiManager.ThemeColorWheel = new AColorWheel();
            uiManager.ThemeColorWheel.Title = "Cor do Tema";

            if (uiManager.ThemeColorWheel.FindName("ArrowButton") is Button arrowButton)
                arrowButton.Visibility = Visibility.Visible;

            var insertIndex = ThemeMenu.Children.Count - 2;
            ThemeMenu.Children.Insert(insertIndex, uiManager.ThemeColorWheel);
        }

        #endregion

        #region Helper Methods

        private void OnDisplayChanged(object? sender, DisplayChangedEventArgs e)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    string modeSuffix = e.DisplayInfo?.IsStretched == true
                        ? " (Tela Esticada)"
                        : (e.DisplayInfo?.IsUltrawide == true ? " (Ultrawide)" : string.Empty);
                    LogManager.Log(LogLevel.Info,
                        $"Monitor {e.DisplayIndex + 1} atualizado: {e.Bounds.Width:0}x{e.Bounds.Height:0}{modeSuffix}", true);
                    UpdateDisplayRelatedSettings(e);
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogLevel.Error, $"Failed to update display-related settings: {ex.Message}");
                }
            });
        }

        private void UpdateDisplayRelatedSettings(DisplayChangedEventArgs e)
        {
            Dictionary.sliderSettings["SelectedDisplay"] = e.DisplayIndex;
        }

        public void UpdateImageSizeDropdown(string newSize, bool suppressSelectionChanged = true)
        {
            if (_mainWindow?.uiManager.D_ImageSize != null)
            {
                var dropdown = _mainWindow.uiManager.D_ImageSize;
                _suppressImageSizeSelectionChanged = suppressSelectionChanged;
                try
                {
                    for (int i = 0; i < dropdown.DropdownBox.Items.Count; i++)
                    {
                        if ((dropdown.DropdownBox.Items[i] as ComboBoxItem)?.Content?.ToString() == newSize)
                        {
                            dropdown.DropdownBox.SelectedIndex = i;
                            break;
                        }
                    }
                }
                finally
                {
                    _suppressImageSizeSelectionChanged = false;
                }
            }
        }

        private void OnClassesChanged(Dictionary<int, string> classes)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
                return;

            dispatcher.BeginInvoke(() =>
            {
                if (_mainWindow?.uiManager.D_TargetClass != null)
                {
                    UpdateTargetClassDropdown(_mainWindow.uiManager.D_TargetClass, classes);
                }
            });
        }

        private void OnDynamicModelStatusChanged(bool isDynamic)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
                return;

            dispatcher.BeginInvoke(() =>
            {
                UpdateDynamicModelDropdownsVisibility(isDynamic);
            });
        }

        private void UpdateDynamicModelDropdownsVisibility(bool isDynamic)
        {

            var imageSizeVisibility = isDynamic ? Visibility.Visible : Visibility.Collapsed;

            if (_mainWindow?.uiManager.D_ImageSize != null)
            {
                _mainWindow.uiManager.D_ImageSize.Visibility = imageSizeVisibility;
            }
        }

        private void UpdateTargetClassDropdown(ADropdown dropdown, Dictionary<int, string>? _classes = null)
        {
            if (dropdown?.DropdownBox == null) return;
            var visibility = _classes != null && _classes.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
            dropdown.Visibility = visibility;
            _mainWindow!.uiManager.D_TargetClass!.Visibility = visibility;

            string? selection = (dropdown.DropdownBox.SelectedItem as ComboBoxItem)?.Content?.ToString();

            var removedItems = dropdown.DropdownBox.Items.Cast<ComboBoxItem>()
                .Where(item => item.Content?.ToString() != "Best Confidence")
                .ToList();

            foreach (var item in removedItems)
            {
                dropdown.DropdownBox.Items.Remove(item);
            }

            var classes = _classes ?? FileManager.AIManager?.ModelClasses ?? new Dictionary<int, string>();

            foreach (var kvp in classes.OrderBy(x => x.Key))
            {
                _mainWindow!.AddDropdownItem(dropdown, kvp.Value);
            }

            if (!string.IsNullOrEmpty(selection))
            {
                for (int i = 0; i < dropdown.DropdownBox.Items.Count; i++)
                {
                    if ((dropdown.DropdownBox.Items[i] as ComboBoxItem)?.Content?.ToString() == selection)
                    {
                        dropdown.DropdownBox.SelectedIndex = i;
                        return;
                    }
                }
            }

            dropdown.DropdownBox.SelectedIndex = 0;
        }

        public void Dispose()
        {
            DisplayManager.DisplayChanged -= OnDisplayChanged;
            AIManager.ClassesUpdated -= OnClassesChanged;
            AIManager.DynamicModelStatusChanged -= OnDynamicModelStatusChanged;
            _mainWindow?.uiManager.DisplaySelector?.Dispose();

            SaveMinimizeStatesToGlobal();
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

        #endregion

        #region Section Builder

        private class SectionBuilder
        {
            private readonly SettingsMenuControl _parent;
            private readonly StackPanel _panel;

            public SectionBuilder(SettingsMenuControl parent, StackPanel panel)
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

            public SectionBuilder AddButton(string title, Action<APButton>? configure = null, string? tooltip = null)
            {
                string icon = title == "Run Performance Helper" ? "\uE768" : "\uE8B0";
                var button = new APButton(UILabels.T(title), UILabels.T(tooltip), icon);
                configure?.Invoke(button);
                _panel.Children.Add(button);
                return this;
            }

            public SectionBuilder AddSeparator()
            {
                _panel.Children.Add(new ARectangleBottom());
                _panel.Children.Add(new ASpacer());
                return this;
            }
        }

        #endregion
    }
}
