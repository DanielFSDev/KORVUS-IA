using Newtonsoft.Json;
using Other;
using System.IO;

namespace Korvus.Casino
{
    public enum CasinoEngineMode
    {
        NativeRouletteTemplate = 0,
        CasinoOnnxModel = 1
    }

    public sealed class CasinoSettings
    {
        public string GameProfile { get; set; } = "Roleta Europeia (ROB RUN)";
        public string TargetWindowTitle { get; set; } = "ROB RUN";
        public string TargetWindowClass { get; set; } = "UnityWndClass";
        public CasinoEngineMode EngineMode { get; set; } = CasinoEngineMode.CasinoOnnxModel;
        public string SelectedOnnxModel { get; set; } = "KORVUS-CASINO-ROLETA.onnx";
        public double OnnxMinConfidence { get; set; } = 0.65;

        public bool OverlayEnabled { get; set; } = true;
        public bool ShowLivePreview { get; set; } = true;

        public string PinnedStrategyKey { get; set; } = string.Empty; // empty = Auto #1
        public string RankingMode { get; set; } = "estavel";          // estavel | roi | saldo
        public int MovingWindow { get; set; } = 50;                   // 0 | 30 | 50 | 100
        public int WarmupSpins { get; set; } = 15;                    // 0 | 10 | 15 | 20
        public bool RequireProfit { get; set; } = true;

        // Auto-bet configuration (AutoBetEnabled itself is intentionally NEVER persisted as true)
        public double AutoBetDelaySeconds { get; set; } = 2.5;
        public int AutoBetClickIntervalMs { get; set; } = 120;
        public int AutoBetClicksPerTarget { get; set; } = 1;
        public int AutoBetMaxBetsPerSession { get; set; } = 0;        // 0 = unlimited
        public int AutoBetStopWinUnits { get; set; } = 0;             // 0 = disabled
        public int AutoBetStopLossUnits { get; set; } = 0;            // 0 = disabled
        public int AutoBetMaxConsecutiveLosses { get; set; } = 0;     // 0 = disabled
        public bool AutoBetUseParoliProgression { get; set; } = false;
        public bool AutoBetRequireForeground { get; set; } = true;
        public bool AutoBetPauseOnMouseMove { get; set; } = true;

        public static string SettingsFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "casino", "settings.cfg");

        public static string ModelsDirectory =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "models", "casino");

        public static string HistoryCsvPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "casino", "historico_cassino.csv");

        public static void EnsureDirectories()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFilePath)!);
            Directory.CreateDirectory(ModelsDirectory);
        }

        public static CasinoSettings Load()
        {
            EnsureDirectories();
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    var defaults = new CasinoSettings();
                    defaults.Save();
                    return defaults;
                }

                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonConvert.DeserializeObject<CasinoSettings>(json) ?? new CasinoSettings();
                loaded.Normalize();
                return loaded;
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Falha ao carregar configurações do Cassino: {ex.Message}");
                return new CasinoSettings();
            }
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(TargetWindowTitle))
                TargetWindowTitle = "ROB RUN";

            if (string.IsNullOrWhiteSpace(SelectedOnnxModel) &&
                File.Exists(Path.Combine(ModelsDirectory, "KORVUS-CASINO-ROLETA.onnx")))
            {
                SelectedOnnxModel = "KORVUS-CASINO-ROLETA.onnx";
            }

            if (RankingMode is not ("estavel" or "roi" or "saldo"))
                RankingMode = "estavel";

            if (MovingWindow is not (0 or 30 or 50 or 100))
                MovingWindow = 50;

            WarmupSpins = Math.Clamp(WarmupSpins, 0, 50);
            OnnxMinConfidence = Math.Clamp(OnnxMinConfidence, 0.15, 0.95);
            AutoBetDelaySeconds = Math.Clamp(AutoBetDelaySeconds, 0.5, 10.0);
            AutoBetClickIntervalMs = Math.Clamp(AutoBetClickIntervalMs, 50, 500);
            AutoBetClicksPerTarget = Math.Clamp(AutoBetClicksPerTarget, 1, 5);
            AutoBetMaxBetsPerSession = Math.Clamp(AutoBetMaxBetsPerSession, 0, 500);
            AutoBetStopWinUnits = Math.Clamp(AutoBetStopWinUnits, 0, 500);
            AutoBetStopLossUnits = Math.Clamp(AutoBetStopLossUnits, 0, 500);
            AutoBetMaxConsecutiveLosses = Math.Clamp(AutoBetMaxConsecutiveLosses, 0, 20);
        }

        public void Save()
        {
            try
            {
                EnsureDirectories();
                Normalize();
                string json = JsonConvert.SerializeObject(this, Formatting.Indented);
                string tmp = SettingsFilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, SettingsFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Falha ao salvar configurações do Cassino: {ex.Message}");
            }
        }
    }
}
