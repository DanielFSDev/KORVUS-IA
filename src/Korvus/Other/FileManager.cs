using Korvus.AILogic;
using Korvus.Class;
using Korvus.Other;
using Class;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Other
{
    internal class FileManager
    {
        public FileSystemWatcher? ModelFileWatcher;
        public FileSystemWatcher? ConfigFileWatcher;

        private ListBox ModelListBox;
        private Label SelectedModelNotifier;

        private ListBox ConfigListBox;
        private Label SelectedConfigNotifier;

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

        private async void ModelListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ModelListBox.SelectedItem == null) return;

            string selectedModel = ModelListBox.SelectedItem.ToString()!;

            string modelsDir = "bin/models";
            string korvusModelPath = Path.Combine(modelsDir, selectedModel + ".korvusmodel");
            string onnxModelPath = Path.Combine(modelsDir, selectedModel + ".onnx");
            string zyrexModelPath = Path.Combine(modelsDir, selectedModel + ".zyrexmodel");
            string onnxWithExtPath = Path.Combine(modelsDir, selectedModel);

            string modelPath;
            if (File.Exists(korvusModelPath))
                modelPath = korvusModelPath;
            else if (File.Exists(onnxModelPath))
                modelPath = onnxModelPath;
            else if (File.Exists(zyrexModelPath))
                modelPath = zyrexModelPath;
            else if (File.Exists(onnxWithExtPath))
                modelPath = onnxWithExtPath;
            else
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

            var toggleKeys = new[] { "Aim Assist", "Constant AI Tracking", "Auto Trigger", "Show Detected Player", "Show AI Confidence", "Show Tracers" };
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
            if (previousModel == "N/A")
                return false;

            string baseModel = System.IO.Path.GetFileNameWithoutExtension(previousModel);
            string modelsDir = "bin/models";
            string korvusPath = Path.Combine(modelsDir, baseModel + ".korvusmodel");
            string onnxPath = Path.Combine(modelsDir, baseModel + ".onnx");
            string zyrexPath = Path.Combine(modelsDir, baseModel + ".zyrexmodel");
            string fallback = Path.Combine(modelsDir, previousModel);

            string previousModelPath;
            if (File.Exists(korvusPath)) previousModelPath = korvusPath;
            else if (File.Exists(onnxPath)) previousModelPath = onnxPath;
            else if (File.Exists(zyrexPath)) previousModelPath = zyrexPath;
            else if (File.Exists(fallback)) previousModelPath = fallback;
            else return false;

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
            if (ConfigListBox.SelectedItem == null) return;
            string selectedConfig = ConfigListBox.SelectedItem.ToString()!;

            string configPath = Path.Combine("bin/configs", selectedConfig);
            Dictionary.lastLoadedConfig = selectedConfig;

            Korvus.MainWindow.ApplyConfigLoadDefaults(Dictionary.sliderSettings);
            SaveDictionary.LoadJSON(Dictionary.sliderSettings, configPath);
            PropertyChanger.PostNewConfig(configPath, true);

            SelectedConfigNotifier.Content = "Config Carregada: " + selectedConfig;
        }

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

        public void LoadModelsIntoListBox(object? sender, FileSystemEventArgs? e)
        {
            if (!InQuittingState)
            {
                Application.Current.Dispatcher.Invoke(() =>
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
        }

        public void LoadConfigsIntoListBox(object? sender, FileSystemEventArgs? e)
        {
            if (!InQuittingState)
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    string[] configFiles = Directory.GetFiles("bin/configs", "*.cfg");
                    ConfigListBox.Items.Clear();

                    foreach (string filePath in configFiles)
                    {
                        ConfigListBox.Items.Add(Path.GetFileName(filePath));
                    }

                    if (ConfigListBox.Items.Count > 0)
                    {
                        string? lastLoadedConfig = Dictionary.lastLoadedConfig;
                        if (lastLoadedConfig != "N/A" && ConfigListBox.Items.Contains(lastLoadedConfig)) { ConfigListBox.SelectedItem = lastLoadedConfig; }

                        SelectedConfigNotifier.Content = "Config Carregada: " + lastLoadedConfig;
                    }
                });
            }
        }

    }
}
