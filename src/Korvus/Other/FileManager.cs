using Korvus.AILogic;
using Korvus.Class;
using Korvus.Other;
using Class;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Other
{
    internal class FileManager : IDisposable
    {
        public FileSystemWatcher? ModelFileWatcher;
        public FileSystemWatcher? ConfigFileWatcher;
        private bool _disposed;

        private ListBox ModelListBox;
        private Label SelectedModelNotifier;

        private ListBox ConfigListBox;
        private Label SelectedConfigNotifier;
        private bool _refreshingConfigList;

        // O salvamento automático grava neste arquivo; ele nunca deve recarregar a si mesmo.
        private const string AutoSaveConfigName = "Default.cfg";

        public bool InQuittingState = false;

        public static AIManager? AIManager;
        public static event Action<AIManager>? ModelLoaded;
        internal static readonly SemaphoreSlim ModelOperationLock = new(1, 1);

        public FileManager(ListBox modelListBox, Label selectedModelNotifier, ListBox configListBox, Label selectedConfigNotifier)
        {
            ModelListBox = modelListBox;
            SelectedModelNotifier = selectedModelNotifier;

            ConfigListBox = configListBox;
            SelectedConfigNotifier = selectedConfigNotifier;

            ModelListBox.SelectionChanged += ModelListBox_SelectionChanged;
            ConfigListBox.SelectionChanged += ConfigListBox_SelectionChanged;

            CheckForRequiredFolders();
            MigrateLegacyZyrexModels();
            InitializeFileWatchers();
            LoadModelsIntoListBox(null, null);
            LoadConfigsIntoListBox(null, null);
        }

        private static void MigrateLegacyZyrexModels()
        {
            string modelsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "models");
            if (!Directory.Exists(modelsDir))
                return;

            try
            {
                foreach (string legacyPath in Directory.GetFiles(modelsDir, "*.zyrexmodel"))
                {
                    string baseName = Path.GetFileNameWithoutExtension(legacyPath);
                    string targetPath = Path.Combine(modelsDir, baseName + ".korvusmodel");
                    if (File.Exists(targetPath))
                        continue;

                    try
                    {
                        File.Move(legacyPath, targetPath);
                        LogManager.Log(
                            LogManager.LogLevel.Info,
                            $"Modelo legado migrado: {Path.GetFileName(legacyPath)} -> {Path.GetFileName(targetPath)}");
                    }
                    catch (Exception ex)
                    {
                        LogManager.Log(
                            LogManager.LogLevel.Warning,
                            $"Não foi possível migrar {Path.GetFileName(legacyPath)}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Falha ao verificar modelos legados: {ex.Message}");
            }
        }

        private void CheckForRequiredFolders()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string[] dirs = ["bin\\models", "bin\\images", "bin\\labels", "bin\\configs"];

            try
            {
                foreach (string dir in dirs)
                {
                    string fullPath = Path.Combine(baseDir, dir);
                    if (!Directory.Exists(fullPath))
                    {
                        Directory.CreateDirectory(fullPath);
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error creating a required directory: {ex}");
                Application.Current.Shutdown();
            }
        }

        public static bool CurrentlyLoadingModel = false;

        internal static string? ResolveModelPath(string? modelName, string? modelsDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(modelName))
                return null;

            string trimmed = modelName.Trim();
            if (string.Equals(trimmed, "N/A", StringComparison.OrdinalIgnoreCase))
                return null;

            if (Path.IsPathRooted(trimmed))
                return File.Exists(trimmed) ? trimmed : null;

            string safeFileName = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(safeFileName) || !string.Equals(safeFileName, trimmed, StringComparison.Ordinal))
                return null;

            string modelsDir = string.IsNullOrWhiteSpace(modelsDirectory)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "models")
                : modelsDirectory;

            string ext = Path.GetExtension(safeFileName);
            if (!string.IsNullOrEmpty(ext))
            {
                string exactPath = Path.Combine(modelsDir, safeFileName);
                if (File.Exists(exactPath))
                    return exactPath;
            }

            string baseName = Path.GetFileNameWithoutExtension(safeFileName);
            string[] candidates =
            {
                Path.Combine(modelsDir, baseName + ".korvusmodel"),
                Path.Combine(modelsDir, baseName + ".onnx"),
                Path.Combine(modelsDir, baseName + ".zyrexmodel"),
                Path.Combine(modelsDir, safeFileName)
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return candidate;
            }

            return null;
        }

        private async void ModelListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ModelListBox.SelectedItem == null) return;

            string selectedModel = ModelListBox.SelectedItem.ToString()!;

            string? modelPath = ResolveModelPath(selectedModel);
            if (modelPath == null)
            {
                LogManager.Log(LogManager.LogLevel.Error, $"Arquivo do modelo não encontrado: {selectedModel}", true, 5000);
                return;
            }

            if (Dictionary.lastLoadedModel == selectedModel || !ModelOperationLock.Wait(0))
                return;

            CurrentlyLoadingModel = true;
            string previousModel = Dictionary.lastLoadedModel;
            AIManager? previousManager = AIManager;
            AIManager? manager = null;
            AIManager? loadedManager = null;
            bool notifyModelLoaded = false;

            var toggleKeys = new[] { "Aim Assist", "Constant AI Tracking", "Auto Trigger", "Spray Mode", "Show Detected Player", "Show AI Confidence", "Show Tracers" };
            var originalToggleStates = new Dictionary<string, dynamic>();

            try
            {
                foreach (var key in toggleKeys)
                {
                    if (Dictionary.toggleState.TryGetValue(key, out dynamic? originalValue))
                    {
                        originalToggleStates[key] = originalValue;
                    }

                    Dictionary.toggleState[key] = false;
                }

                await Task.Delay(150);

                DisposeManager(previousManager, "Previous model session did not stop cleanly");
                AIManager = null;

                manager = await CreateLoadedManagerAsync(modelPath);
                if (manager == null)
                {
                    bool restored = await RestorePreviousModelAsync(previousModel);
                    if (!restored)
                    {
                        MarkNoModelLoaded();
                    }

                    LogManager.Log(LogManager.LogLevel.Error, $"Failed to load model: {selectedModel}", true, 5000);
                    return;
                }

                AIManager = manager;
                loadedManager = manager;
                manager = null;
                Dictionary.lastLoadedModel = selectedModel;
                Dictionary.filelocationState["LastModel"] = selectedModel;

                string content = "Modelo Carregado: " + selectedModel;
                SelectedModelNotifier.Content = content;
                LogManager.Log(LogManager.LogLevel.Info, content, true, 2000);
                notifyModelLoaded = true;
            }
            catch (Exception ex)
            {
                DisposeManager(manager, "Failed model session did not stop cleanly");
                bool restored = await RestorePreviousModelAsync(previousModel);
                if (!restored)
                {
                    MarkNoModelLoaded();
                }

                LogManager.Log(LogManager.LogLevel.Error, $"Failed to load model: {selectedModel}. {ex.Message}", true, 5000);
            }
            finally
            {

                foreach (var keyValuePair in originalToggleStates)
                {
                    Dictionary.toggleState[keyValuePair.Key] = keyValuePair.Value;
                }

                CurrentlyLoadingModel = false;
                ModelOperationLock.Release();
            }

            if (notifyModelLoaded && loadedManager != null)
            {
                Korvus.MainWindow.RequestAutoSave();
                try
                {
                    ModelLoaded?.Invoke(loadedManager);
                }
                catch (Exception ex)
                {
                    LogManager.Log(LogManager.LogLevel.Warning, $"Model loaded, but a load notification failed: {ex.Message}", true, 5000);
                }
            }
        }

        private static async Task<AIManager?> CreateLoadedManagerAsync(string modelPath)
        {
            var manager = new AIManager(modelPath);
            if (await manager.InitializationTask)
            {
                return manager;
            }

            manager.Dispose();
            return null;
        }

        private async Task<bool> RestorePreviousModelAsync(string previousModel)
        {
            string? previousModelPath = ResolveModelPath(previousModel);
            if (previousModelPath == null)
                return false;

            string baseModel = Path.GetFileNameWithoutExtension(previousModelPath);

            AIManager? restoredManager = await CreateLoadedManagerAsync(previousModelPath);
            if (restoredManager == null)
                return false;

            AIManager = restoredManager;
            Dictionary.lastLoadedModel = baseModel;
            RestoreModelSelection(baseModel);
            SelectedModelNotifier.Content = $"Modelo Carregado: {baseModel}";
            return true;
        }

        private void MarkNoModelLoaded()
        {
            AIManager = null;
            Dictionary.lastLoadedModel = "N/A";
            RestoreModelSelection("N/A");
            SelectedModelNotifier.Content = "Modelo Carregado: N/A";
        }

        private static void DisposeManager(AIManager? manager, string warningPrefix)
        {
            try
            {
                manager?.Dispose();
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"{warningPrefix}: {ex.Message}");
            }
        }

        private void RestoreModelSelection(string previousModel)
        {
            if (previousModel != "N/A" && ModelListBox.Items.Contains(previousModel))
            {
                ModelListBox.SelectedItem = previousModel;
                return;
            }

            ModelListBox.SelectedItem = null;
        }

        private void ConfigListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingConfigList || ConfigListBox.SelectedItem == null) return;
            LoadSelectedConfig(ConfigListBox.SelectedItem.ToString()!);
        }

        private void LoadSelectedConfig(string selectedConfig)
        {
            string configPath = Path.Combine("bin/configs", selectedConfig);
            var previousSettings = new Dictionary<string, dynamic>(Dictionary.sliderSettings.ToArray());

            Korvus.MainWindow.ApplyConfigLoadDefaults(Dictionary.sliderSettings);
            if (!SaveDictionary.LoadJSON(Dictionary.sliderSettings, configPath))
            {
                foreach (var (key, value) in previousSettings)
                    Dictionary.sliderSettings[key] = value;

                SelectedConfigNotifier.Content = "Config com erro: " + selectedConfig;
                return;
            }

            Dictionary.lastLoadedConfig = selectedConfig;
            PropertyChanger.PostNewConfig(configPath, true);

            SelectedConfigNotifier.Content = "Config Carregada: " + selectedConfig;
        }

        /// <summary>
        /// Atualizar a lista não recarrega a config selecionada, a não ser que o próprio arquivo dela tenha mudado.
        /// </summary>
        internal static bool ShouldReloadSelectedConfig(string? selectedConfig, string? changedFile, WatcherChangeTypes change) =>
            !string.IsNullOrEmpty(selectedConfig) &&
            change != WatcherChangeTypes.Deleted &&
            string.Equals(selectedConfig, changedFile, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(selectedConfig, AutoSaveConfigName, StringComparison.OrdinalIgnoreCase);

        public void InitializeFileWatchers()
        {
            ModelFileWatcher = new FileSystemWatcher();
            ConfigFileWatcher = new FileSystemWatcher();

            InitializeWatcher(ref ModelFileWatcher, "bin/models", "*.*");
            InitializeWatcher(ref ConfigFileWatcher, "bin/configs", "*.cfg");
        }

        private void InitializeWatcher(ref FileSystemWatcher watcher, string path, string filter)
        {
            watcher.Path = path;
            watcher.Filter = filter;
            watcher.EnableRaisingEvents = true;

            if (filter == "*.*")
            {

                watcher.Changed += LoadModelsIntoListBox;
                watcher.Created += LoadModelsIntoListBox;
                watcher.Deleted += LoadModelsIntoListBox;
                watcher.Renamed += LoadModelsIntoListBox;
            }
            else if (filter == "*.cfg")
            {
                watcher.Changed += LoadConfigsIntoListBox;
                watcher.Created += LoadConfigsIntoListBox;
                watcher.Deleted += LoadConfigsIntoListBox;
                watcher.Renamed += LoadConfigsIntoListBox;
            }
        }

        public void TryAutoLoadLastModel()
        {
            if (InQuittingState || Dictionary.lastLoadedModel != "N/A")
                return;

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (InQuittingState || Dictionary.lastLoadedModel != "N/A" || ModelListBox.Items.Count == 0)
                    return;

                string? preferred = null;
                if (Dictionary.filelocationState.TryGetValue("LastModel", out var raw) && raw != null)
                {
                    string candidate = Convert.ToString(raw)?.Trim() ?? string.Empty;
                    if (!string.IsNullOrEmpty(candidate))
                    {
                        string baseName = Path.GetFileNameWithoutExtension(candidate);
                        foreach (var item in ModelListBox.Items)
                        {
                            if (string.Equals(item?.ToString(), baseName, StringComparison.OrdinalIgnoreCase))
                            {
                                preferred = item?.ToString();
                                break;
                            }
                        }
                    }
                }

                if (preferred == null)
                {
                    foreach (var item in ModelListBox.Items)
                    {
                        if (string.Equals(item?.ToString(), "KORVUS-V3", StringComparison.OrdinalIgnoreCase))
                        {
                            preferred = item?.ToString();
                            break;
                        }
                    }
                }

                preferred ??= ModelListBox.Items[0]?.ToString();

                if (!string.IsNullOrEmpty(preferred))
                {
                    ModelListBox.SelectedItem = preferred;
                }
            });
        }

        private void RunOnUiThread(Action action)
        {
            if (InQuittingState || _disposed)
                return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not { HasShutdownStarted: false, HasShutdownFinished: false })
                return;

            if (dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.BeginInvoke(() =>
                {
                    if (!InQuittingState && !_disposed)
                    {
                        action();
                    }
                });
            }
        }

        public void LoadModelsIntoListBox(object? sender, FileSystemEventArgs? e)
        {
            RunOnUiThread(() =>
            {
                var modelFiles = Directory.GetFiles("bin/models")
                    .Where(f => f.EndsWith(".korvusmodel", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)
                             || f.EndsWith(".zyrexmodel", StringComparison.OrdinalIgnoreCase))
                    .ToArray();

                ModelListBox.Items.Clear();

                var seenDisplayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string filePath in modelFiles)
                {
                    string displayName = Path.GetFileNameWithoutExtension(filePath);
                    if (seenDisplayNames.Add(displayName))
                    {
                        ModelListBox.Items.Add(displayName);
                    }
                }

                if (ModelListBox.Items.Count > 0)
                {
                    string? lastLoadedModel = Dictionary.lastLoadedModel;

                    string lastBase = Path.GetFileNameWithoutExtension(lastLoadedModel ?? string.Empty);
                    if (lastLoadedModel != "N/A" && ModelListBox.Items.Contains(lastBase))
                    {
                        ModelListBox.SelectedItem = lastBase;
                    }
                    SelectedModelNotifier.Content = $"Modelo Carregado: {lastLoadedModel}";
                }
            });
        }

        public void LoadConfigsIntoListBox(object? sender, FileSystemEventArgs? e)
        {
            RunOnUiThread(() =>
            {
                string[] configFiles = Directory.GetFiles("bin/configs", "*.cfg");
                string? lastLoadedConfig = Dictionary.lastLoadedConfig;

                _refreshingConfigList = true;
                try
                {
                    ConfigListBox.Items.Clear();

                    foreach (string filePath in configFiles)
                    {
                        ConfigListBox.Items.Add(Path.GetFileName(filePath));
                    }

                    if (ConfigListBox.Items.Count > 0)
                    {
                        if (lastLoadedConfig != "N/A" && ConfigListBox.Items.Contains(lastLoadedConfig)) { ConfigListBox.SelectedItem = lastLoadedConfig; }

                        SelectedConfigNotifier.Content = "Config Carregada: " + lastLoadedConfig;
                    }
                }
                finally
                {
                    _refreshingConfigList = false;
                }

                if (e != null && ConfigListBox.SelectedItem != null &&
                    ShouldReloadSelectedConfig(lastLoadedConfig, e.Name, e.ChangeType))
                {
                    LoadSelectedConfig(lastLoadedConfig!);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            InQuittingState = true;

            DisposeWatcher(ref ModelFileWatcher, LoadModelsIntoListBox, LoadModelsIntoListBox);
            DisposeWatcher(ref ConfigFileWatcher, LoadConfigsIntoListBox, LoadConfigsIntoListBox);

            ModelListBox.SelectionChanged -= ModelListBox_SelectionChanged;
            ConfigListBox.SelectionChanged -= ConfigListBox_SelectionChanged;
        }

        private static void DisposeWatcher(
            ref FileSystemWatcher? watcher,
            FileSystemEventHandler handler,
            RenamedEventHandler renamedHandler)
        {
            if (watcher == null)
                return;

            try
            {
                watcher.EnableRaisingEvents = false;
                watcher.Changed -= handler;
                watcher.Created -= handler;
                watcher.Deleted -= handler;
                watcher.Renamed -= renamedHandler;
                watcher.Dispose();
            }
            catch
            {
            }
            finally
            {
                watcher = null;
            }
        }

    }
}
