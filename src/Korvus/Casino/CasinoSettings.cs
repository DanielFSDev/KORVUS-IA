using Korvus.Other;
using Newtonsoft.Json;
using Other;
using System.IO;

namespace Korvus.Casino
{
    public enum CasinoEngineMode
    {
        NativeRouletteTemplate = 0,
        CasinoOnnxModel = 1,
        EnsembleNativePlusOnnx = 2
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
        public bool AntiAfkEnabled { get; set; } = false;
        public int AntiAfkIntervalSeconds { get; set; } = 90;         // 30..240s

        public string PinnedStrategyKey { get; set; } = string.Empty; // empty = Auto #1
        public string RankingMode { get; set; } = "estavel";          // estavel | roi | saldo
        public int MovingWindow { get; set; } = 50;                   // 0 | 30 | 50 | 100
        public int WarmupSpins { get; set; } = 15;                    // 0 | 10 | 15 | 20
        public bool RequireProfit { get; set; } = true;
        public int SimulationChipValue { get; set; } = 1_000;         // 1k | 5k | 25k | 50k | 100k

        // Auto-bet configuration (AutoBetEnabled itself is intentionally NEVER persisted as true)
        public double AutoBetDelaySeconds { get; set; } = 2.5;
        public int AutoBetClickIntervalMs { get; set; } = 120;
        public int AutoBetClicksPerTarget { get; set; } = 1;
        public int AutoBetMaxChipsPerSpin { get; set; } = 4;          // 0 = unlimited
        public int AutoBetMaxBetsPerSession { get; set; } = 25;       // 0 = unlimited
        public int AutoBetStopWinUnits { get; set; } = 20;            // 0 = disabled
        public int AutoBetStopLossUnits { get; set; } = 20;           // 0 = disabled
        public int AutoBetMaxConsecutiveLosses { get; set; } = 4;     // 0 = disabled
        public bool AutoBetUseParoliProgression { get; set; } = true;
        public bool AutoBetRequireForeground { get; set; } = true;
        public bool AutoBetPauseOnMouseMove { get; set; } = false;
        public string AutoBetStopKey { get; set; } = "F8";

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
            JsonReadStatus status = SafeJsonFile.TryRead<CasinoSettings>(SettingsFilePath, out var loaded, attempts: 4);
            switch (status)
            {
                case JsonReadStatus.Loaded when loaded != null:
                    loaded.Normalize();
                    return loaded;

                case JsonReadStatus.Missing:
                {
                    var defaults = new CasinoSettings();
                    defaults.Save();
                    return defaults;
                }

                default:
                    LogManager.Log(LogManager.LogLevel.Warning,
                        $"Configurações do Cassino indisponíveis ou corrompidas ({status}); usando padrões em memória sem sobrescrever imediatamente.");
                    return new CasinoSettings();
            }
        }

        public CasinoSettings Clone() => new()
        {
            GameProfile = GameProfile,
            TargetWindowTitle = TargetWindowTitle,
            TargetWindowClass = TargetWindowClass,
            EngineMode = EngineMode,
            SelectedOnnxModel = SelectedOnnxModel,
            OnnxMinConfidence = OnnxMinConfidence,
            OverlayEnabled = OverlayEnabled,
            ShowLivePreview = ShowLivePreview,
            AntiAfkEnabled = AntiAfkEnabled,
            AntiAfkIntervalSeconds = AntiAfkIntervalSeconds,
            PinnedStrategyKey = PinnedStrategyKey,
            RankingMode = RankingMode,
            MovingWindow = MovingWindow,
            WarmupSpins = WarmupSpins,
            RequireProfit = RequireProfit,
            SimulationChipValue = SimulationChipValue,
            AutoBetDelaySeconds = AutoBetDelaySeconds,
            AutoBetClickIntervalMs = AutoBetClickIntervalMs,
            AutoBetClicksPerTarget = AutoBetClicksPerTarget,
            AutoBetMaxChipsPerSpin = AutoBetMaxChipsPerSpin,
            AutoBetMaxBetsPerSession = AutoBetMaxBetsPerSession,
            AutoBetStopWinUnits = AutoBetStopWinUnits,
            AutoBetStopLossUnits = AutoBetStopLossUnits,
            AutoBetMaxConsecutiveLosses = AutoBetMaxConsecutiveLosses,
            AutoBetUseParoliProgression = AutoBetUseParoliProgression,
            AutoBetRequireForeground = AutoBetRequireForeground,
            AutoBetPauseOnMouseMove = AutoBetPauseOnMouseMove,
            AutoBetStopKey = AutoBetStopKey
        };

        public static readonly int[] SupportedSimulationChipValues = { 1_000, 5_000, 25_000, 50_000, 100_000 };

        public static int NormalizeSimulationChipValue(int value) =>
            value is 1_000 or 5_000 or 25_000 or 50_000 or 100_000 ? value : 1_000;

        public static bool IsValidFunctionKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return false;
            string k = key.Trim().ToUpperInvariant();
            if (k.Length < 2 || k.Length > 3 || k[0] != 'F')
                return false;
            return int.TryParse(k.AsSpan(1), out int n) && n is >= 1 and <= 12;
        }

        public void Normalize()
        {
            if (!Enum.IsDefined(typeof(CasinoEngineMode), EngineMode))
                EngineMode = CasinoEngineMode.CasinoOnnxModel;

            AutoBetStopKey = IsValidFunctionKey(AutoBetStopKey)
                ? AutoBetStopKey.Trim().ToUpperInvariant()
                : "F8";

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

            SimulationChipValue = NormalizeSimulationChipValue(SimulationChipValue);
            AntiAfkIntervalSeconds = Math.Clamp(AntiAfkIntervalSeconds, 30, 240);

            WarmupSpins = Math.Clamp(WarmupSpins, 0, 50);
            OnnxMinConfidence = Math.Clamp(OnnxMinConfidence, 0.15, 0.95);
            AutoBetDelaySeconds = Math.Clamp(AutoBetDelaySeconds, 0.5, 10.0);
            AutoBetClickIntervalMs = Math.Clamp(AutoBetClickIntervalMs, 50, 500);
            AutoBetClicksPerTarget = Math.Clamp(AutoBetClicksPerTarget, 1, 5);
            AutoBetMaxChipsPerSpin = Math.Clamp(AutoBetMaxChipsPerSpin, 0, 50);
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
                SafeJsonFile.WriteAtomic(SettingsFilePath, json);
            }
            catch (Exception ex)
            {
                LogManager.Log(LogManager.LogLevel.Warning, $"Falha ao salvar configurações do Cassino: {ex.Message}");
            }
        }
    }
}
