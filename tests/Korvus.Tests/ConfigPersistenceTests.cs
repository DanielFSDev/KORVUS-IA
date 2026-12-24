using System.IO;
using Class;
using Korvus.Class;
using Other;
using Xunit;

namespace Korvus.Tests;

public sealed class ConfigPersistenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configPath;

    public ConfigPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "korvus_config_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _configPath = Path.Combine(_tempDir, "minha.cfg");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static Dictionary<string, dynamic> Defaults() => new() { { "Opacity", 0.9 }, { "Corner Radius", 2 } };

    [Fact]
    public void LoadJSON_WithInvalidFile_KeepsValuesAndFile_AndMakesOneBackup()
    {
        const string broken = "{ \"Opacity\": 0.5 \"Corner Radius\": 7 }";
        File.WriteAllText(_configPath, broken);
        var settings = Defaults();

        Assert.False(SaveDictionary.LoadJSON(settings, _configPath));
        Assert.False(SaveDictionary.LoadJSON(settings, _configPath));

        Assert.Equal(0.9, (double)settings["Opacity"]);
        Assert.Equal(broken, File.ReadAllText(_configPath));
        string backup = Assert.Single(Directory.GetFiles(_tempDir, "*.bak"));
        Assert.Equal(broken, File.ReadAllText(backup));

        // O salvamento automático pode substituir o arquivo, mas a cópia continua lá.
        Assert.True(SaveDictionary.WriteJSON(settings, _configPath));
        Assert.Equal(broken, File.ReadAllText(backup));
    }

    [Fact]
    public void LoadJSON_WithFileInUse_DoesNotLoseItOnTheNextSave()
    {
        const string original = "{ \"Opacity\": 0.5 }";
        File.WriteAllText(_configPath, original);
        var settings = Defaults();

        using (new FileStream(_configPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(SaveDictionary.LoadJSON(settings, _configPath));
            Assert.False(SaveDictionary.WriteJSON(settings, _configPath));
        }

        Assert.Equal(original, File.ReadAllText(_configPath));
        Assert.True(SaveDictionary.WriteJSON(settings, _configPath));
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(_tempDir, "*.bak"))));
    }

    [Fact]
    public void WriteAndLoadJSON_RoundTrip_LeavesNoTemporaryFiles()
    {
        var settings = Defaults();
        settings["Opacity"] = 0.4;
        Assert.True(SaveDictionary.WriteJSON(settings, _configPath));

        var loaded = Defaults();
        Assert.True(SaveDictionary.LoadJSON(loaded, _configPath));
        Assert.Equal(0.4, (double)loaded["Opacity"]);
        Assert.Equal(_configPath, Assert.Single(Directory.GetFiles(_tempDir)));
    }

    [Fact]
    public void WriteJSON_ReportsFailure()
    {
        Assert.False(SaveDictionary.WriteJSON(Defaults(), Path.Combine(_tempDir, "perto?.cfg")));
    }

    [Theory]
    [InlineData("perto", true)]
    [InlineData("Config 2 - AK", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("perto?", false)]
    [InlineData("a:b", false)]
    [InlineData("..\\fora", false)]
    [InlineData("pasta/nome", false)]
    [InlineData("nul", false)]
    [InlineData("COM1", false)]
    public void IsValidConfigName_RejectsNamesWindowsCannotSave(string name, bool expected)
    {
        Assert.Equal(expected, SaveDictionary.IsValidConfigName(name));
    }

    [Theory]
    [InlineData("perto.cfg", "Default.cfg", WatcherChangeTypes.Renamed, false)]
    [InlineData("perto.cfg", "outra.cfg", WatcherChangeTypes.Changed, false)]
    [InlineData("perto.cfg", "perto.cfg", WatcherChangeTypes.Changed, true)]
    [InlineData("perto.cfg", "PERTO.cfg", WatcherChangeTypes.Renamed, true)]
    [InlineData("perto.cfg", "perto.cfg", WatcherChangeTypes.Deleted, false)]
    [InlineData("Default.cfg", "Default.cfg", WatcherChangeTypes.Renamed, false)]
    [InlineData("N/A", "Default.cfg", WatcherChangeTypes.Changed, false)]
    public void AutoSaveDoesNotReloadSelectedConfig(string selected, string changed, WatcherChangeTypes change, bool expected)
    {
        Assert.Equal(expected, FileManager.ShouldReloadSelectedConfig(selected, changed, change));
    }

    [Fact]
    public void LoadJSON_AfterSuccessfulReload_DoesNotCreateUnnecessaryBackupOnNextSave()
    {
        const string original = "{ \"Opacity\": 0.5 }";
        File.WriteAllText(_configPath, original);
        var settings = Defaults();

        using (new FileStream(_configPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(SaveDictionary.LoadJSON(settings, _configPath));
        }

        // Now readable again -> reloads cleanly and clears UnreadPaths.
        Assert.True(SaveDictionary.LoadJSON(settings, _configPath));
        Assert.Equal(0.5, (double)settings["Opacity"]);

        settings["Opacity"] = 0.7;
        Assert.True(SaveDictionary.WriteJSON(settings, _configPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.bak"));
    }

    [Fact]
    public void SafeJsonFile_WriteAtomic_HandlesConcurrentWritersWithoutTempCollision()
    {
        string target = Path.Combine(_tempDir, "concurrent.json");

        Parallel.For(0, 16, i =>
        {
            for (int iter = 0; iter < 5; iter++)
            {
                Korvus.Other.SafeJsonFile.WriteAtomic(target, $"{{\"writer\":{i},\"iter\":{iter}}}");
            }
        });

        Assert.True(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.Equal(Korvus.Other.JsonReadStatus.Loaded,
            Korvus.Other.SafeJsonFile.TryRead<Dictionary<string, int>>(target, out var parsed));
        Assert.NotNull(parsed);
    }

    [Fact]
    public void LogManager_WritesEveryLineFromParallelThreads()
    {
        string marker = Guid.NewGuid().ToString("N");
        bool existedBefore = File.Exists("debug.txt");
        string? contentBefore = existedBefore ? File.ReadAllText("debug.txt") : null;
        dynamic previous = Dictionary.toggleState["Debug Mode"];
        Dictionary.toggleState["Debug Mode"] = true;
        try
        {
            Parallel.For(0, 8, _ =>
            {
                for (int i = 0; i < 50; i++)
                    LogManager.Log(LogManager.LogLevel.Info, marker);
            });

            Assert.Equal(400, File.ReadAllLines("debug.txt").Count(l => l.Contains(marker, StringComparison.Ordinal)));
        }
        finally
        {
            Dictionary.toggleState["Debug Mode"] = previous;
            try
            {
                if (existedBefore && contentBefore != null)
                    File.WriteAllText("debug.txt", contentBefore);
                else if (File.Exists("debug.txt"))
                    File.Delete("debug.txt");
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void ResolveModelPath_FindsExtensionlessModelWithExpectedPriority()
    {
        string modelsDir = Path.Combine(_tempDir, "models");
        Directory.CreateDirectory(modelsDir);

        string onnxPath = Path.Combine(modelsDir, "KORVUS-V4.onnx");
        File.WriteAllText(onnxPath, "onnx");
        Assert.Equal(onnxPath, FileManager.ResolveModelPath("KORVUS-V4", modelsDir));

        // .korvusmodel takes precedence over .onnx when resolving an extensionless name,
        // while an explicit filename with extension resolves to that exact file.
        string korvusPath = Path.Combine(modelsDir, "KORVUS-V4.korvusmodel");
        File.WriteAllText(korvusPath, "korvus");
        Assert.Equal(korvusPath, FileManager.ResolveModelPath("KORVUS-V4", modelsDir));
        Assert.Equal(onnxPath, FileManager.ResolveModelPath("KORVUS-V4.onnx", modelsDir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("N/A")]
    [InlineData("..\\fora.onnx")]
    [InlineData("sub/KORVUS-V4.onnx")]
    public void ResolveModelPath_RejectsInvalidOrTraversalNames(string? modelName)
    {
        string modelsDir = Path.Combine(_tempDir, "models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(_tempDir, "fora.onnx"), "outside");

        Assert.Null(FileManager.ResolveModelPath(modelName, modelsDir));
    }

    [Fact]
    public void ConcurrentGlobalSettings_SupportParallelReadsWritesAndJsonSave()
    {
        string savePath = Path.Combine(_tempDir, "concurrent_global.cfg");
        dynamic previousSens = Dictionary.sliderSettings["Mouse Sensitivity (+/-)"];
        dynamic previousSpray = Dictionary.toggleState["Spray Mode"];
        try
        {
            Parallel.For(0, 8, worker =>
            {
                for (int i = 0; i < 40; i++)
                {
                    Dictionary.sliderSettings["Mouse Sensitivity (+/-)"] = 20 + ((worker + i) % 50);
                    Dictionary.toggleState["Spray Mode"] = (i % 2) == 0;
                    _ = AimSettings.MouseSensitivity;
                    _ = AimSettings.SprayMode;

                    if (i % 10 == 0)
                    {
                        Assert.True(SaveDictionary.WriteJSON(Dictionary.sliderSettings, savePath));
                    }
                }
            });

            Assert.True(File.Exists(savePath));
        }
        finally
        {
            Dictionary.sliderSettings["Mouse Sensitivity (+/-)"] = previousSens;
            Dictionary.toggleState["Spray Mode"] = previousSpray;
        }
    }

    [Fact]
    public void SafeJsonFile_Preserve_StopsAfterMaxAttempts_WhenAllBackupSlotsAreOccupied()
    {
        string target = Path.Combine(_tempDir, "full.cfg");
        File.WriteAllText(target, "{ \"version\": 999 }");

        for (int i = 1; i <= Korvus.Other.SafeJsonFile.MaxPreserveAttempts; i++)
        {
            string slot = i == 1 ? target + ".bak" : $"{target}.{i}.bak";
            File.WriteAllText(slot, $"{{ \"other\": {i} }}");
        }

        Assert.Null(Korvus.Other.SafeJsonFile.Preserve(target));
    }

    [Fact]
    public void AimSettings_FastReaders_HandleCommonJsonAndNumericTypes()
    {
        const string sliderKey = "__test_slider_fast";
        const string toggleKey = "__test_toggle_fast";
        const string dropKey = "__test_drop_fast";
        try
        {
            Dictionary.sliderSettings[sliderKey] = 42L;
            Assert.Equal(42.0, AimSettings.GetSlider(sliderKey));

            Dictionary.sliderSettings[sliderKey] = 12.5;
            Assert.Equal(12.5, AimSettings.GetSlider(sliderKey));

            Dictionary.sliderSettings[sliderKey] = "7.25";
            Assert.Equal(7.25, AimSettings.GetSlider(sliderKey));

            Dictionary.toggleState[toggleKey] = true;
            Assert.True(AimSettings.GetToggle(toggleKey));

            Dictionary.toggleState[toggleKey] = "false";
            Assert.False(AimSettings.GetToggle(toggleKey));

            Dictionary.dropdownState[dropKey] = "DirectX (Rápido)";
            Assert.Equal("DirectX", AimSettings.GetDropdown(dropKey));
        }
        finally
        {
            Dictionary.sliderSettings.TryRemove(sliderKey, out _);
            Dictionary.toggleState.TryRemove(toggleKey, out _);
            Dictionary.dropdownState.TryRemove(dropKey, out _);
        }
    }
}
