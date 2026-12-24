using Korvus.Other;
using Newtonsoft.Json;
using System.IO;

namespace Korvus.Class
{
    public enum CombatRangePreset
    {
        Standard = 0,
        Cqb = 1,
        LongRange = 2
    }

    public readonly record struct RangePresetAdjustments(
        CombatRangePreset Preset,
        string ShortTag,
        string DisplayName,
        double SensitivityMultiplier,
        double DeadzoneMultiplier,
        float YRatioDelta,
        float MinYRatio,
        bool? ForceWideCrop,
        bool? ForceAutoBurst);

    public sealed class WeaponOverrideProfile
    {
        public string WeaponPrefix { get; set; } = "";
        public string DisplayName { get; set; } = "";
        /// <summary>"Auto", "Semi", or "Default"</summary>
        public string FireMode { get; set; } = "Default";
        public double RcsStrengthMultiplier { get; set; } = 1.0;
        public double SensitivityMultiplier { get; set; } = 1.0;
        public double? YOffsetPercentOverride { get; set; }
    }

    /// <summary>
    /// Manages fine per-weapon overrides (#32) and CQB / Long Range combat presets (#33)
    /// purely at runtime without mutating Default.cfg.
    /// </summary>
    internal static class WeaponProfileManager
    {
        private static readonly object LockObj = new();
        private static List<WeaponOverrideProfile>? _profiles;
        private static int _activeRangePresetRaw;
        private static string _activeWeaponKey = "";

        public static string ProfilesFilePath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "weapon_profiles.json");

        public static CombatRangePreset ActiveRangePreset
        {
            get => (CombatRangePreset)Volatile.Read(ref _activeRangePresetRaw);
            set => Volatile.Write(ref _activeRangePresetRaw, (int)value);
        }

        public static string ActiveWeaponKey
        {
            get => Volatile.Read(ref _activeWeaponKey);
            set => Volatile.Write(ref _activeWeaponKey, value ?? "");
        }

        public static CombatRangePreset CycleRangePreset()
        {
            CombatRangePreset next = ActiveRangePreset switch
            {
                CombatRangePreset.Standard => CombatRangePreset.Cqb,
                CombatRangePreset.Cqb => CombatRangePreset.LongRange,
                _ => CombatRangePreset.Standard
            };
            ActiveRangePreset = next;
            return next;
        }

        public static RangePresetAdjustments GetRangeAdjustments(CombatRangePreset preset) => preset switch
        {
            CombatRangePreset.Cqb => new RangePresetAdjustments(
                Preset: CombatRangePreset.Cqb,
                ShortTag: "CQB",
                DisplayName: "CQB (Perto)",
                SensitivityMultiplier: 1.18,
                DeadzoneMultiplier: 0.85,
                YRatioDelta: -0.04f,
                MinYRatio: 0.14f,
                ForceWideCrop: true,
                ForceAutoBurst: false),

            CombatRangePreset.LongRange => new RangePresetAdjustments(
                Preset: CombatRangePreset.LongRange,
                ShortTag: "LR",
                DisplayName: "Long Range (Longe)",
                SensitivityMultiplier: 0.78,
                DeadzoneMultiplier: 0.65,
                YRatioDelta: 0.06f,
                MinYRatio: 0.26f,
                ForceWideCrop: false,
                ForceAutoBurst: true),

            _ => new RangePresetAdjustments(
                Preset: CombatRangePreset.Standard,
                ShortTag: "",
                DisplayName: "Padrão",
                SensitivityMultiplier: 1.0,
                DeadzoneMultiplier: 1.0,
                YRatioDelta: 0.0f,
                MinYRatio: 0.0f,
                ForceWideCrop: null,
                ForceAutoBurst: null)
        };

        public static List<WeaponOverrideProfile> CreateDefaultProfiles() => new()
        {
            new WeaponOverrideProfile { WeaponPrefix = "kl545", DisplayName = "KL545 (Rifle)", FireMode = "Auto", RcsStrengthMultiplier = 1.10, SensitivityMultiplier = 1.00, YOffsetPercentOverride = null },
            new WeaponOverrideProfile { WeaponPrefix = "rc556", DisplayName = "RC556 (Rifle)", FireMode = "Auto", RcsStrengthMultiplier = 1.05, SensitivityMultiplier = 1.00, YOffsetPercentOverride = null },
            new WeaponOverrideProfile { WeaponPrefix = "cb45", DisplayName = "CB45 (SMG)", FireMode = "Auto", RcsStrengthMultiplier = 0.85, SensitivityMultiplier = 1.08, YOffsetPercentOverride = null },
            new WeaponOverrideProfile { WeaponPrefix = "mp5", DisplayName = "MP5 (SMG)", FireMode = "Auto", RcsStrengthMultiplier = 0.80, SensitivityMultiplier = 1.08, YOffsetPercentOverride = null },
            new WeaponOverrideProfile { WeaponPrefix = "ak", DisplayName = "AK (Rifle Pesado)", FireMode = "Auto", RcsStrengthMultiplier = 1.20, SensitivityMultiplier = 0.96, YOffsetPercentOverride = null },
            new WeaponOverrideProfile { WeaponPrefix = "dp9", DisplayName = "DP9 (Pistola)", FireMode = "Semi", RcsStrengthMultiplier = 0.00, SensitivityMultiplier = 0.95, YOffsetPercentOverride = 18.0 },
            new WeaponOverrideProfile { WeaponPrefix = "lbr44", DisplayName = "LBR44 (Revolver/Semi)", FireMode = "Semi", RcsStrengthMultiplier = 0.00, SensitivityMultiplier = 0.92, YOffsetPercentOverride = 16.0 },
            new WeaponOverrideProfile { WeaponPrefix = "vulture50", DisplayName = "Vulture50 (Desert Eagle)", FireMode = "Semi", RcsStrengthMultiplier = 0.00, SensitivityMultiplier = 0.92, YOffsetPercentOverride = 16.0 },
            new WeaponOverrideProfile { WeaponPrefix = "srreaper", DisplayName = "SR Reaper (Sniper)", FireMode = "Semi", RcsStrengthMultiplier = 0.00, SensitivityMultiplier = 0.80, YOffsetPercentOverride = 16.0 },
            new WeaponOverrideProfile { WeaponPrefix = "harris500", DisplayName = "Harris500 (Shotgun)", FireMode = "Semi", RcsStrengthMultiplier = 0.00, SensitivityMultiplier = 1.12, YOffsetPercentOverride = 32.0 }
        };

        public static IReadOnlyList<WeaponOverrideProfile> GetProfiles(string? customPath = null)
        {
            string path = customPath ?? ProfilesFilePath;
            lock (LockObj)
            {
                if (_profiles != null && customPath == null)
                    return _profiles;

                var loaded = LoadOrCreate(path);
                if (customPath == null)
                    _profiles = loaded;
                return loaded;
            }
        }

        public static void ReloadProfiles()
        {
            lock (LockObj)
            {
                _profiles = LoadOrCreate(ProfilesFilePath);
            }
        }

        public static WeaponOverrideProfile? ResolveForWeapon(string? rawWeaponKey, IReadOnlyList<WeaponOverrideProfile>? customProfiles = null)
        {
            if (string.IsNullOrWhiteSpace(rawWeaponKey))
                return null;

            string low = rawWeaponKey.Trim().ToLowerInvariant();
            var list = customProfiles ?? GetProfiles();

            WeaponOverrideProfile? best = null;
            int bestLen = -1;
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (string.IsNullOrWhiteSpace(p.WeaponPrefix))
                    continue;

                string pref = p.WeaponPrefix.Trim().ToLowerInvariant();
                if (low.StartsWith(pref, StringComparison.Ordinal) && pref.Length > bestLen)
                {
                    best = p;
                    bestLen = pref.Length;
                }
            }

            return best;
        }

        private static List<WeaponOverrideProfile> LoadOrCreate(string path)
        {
            JsonReadStatus status = SafeJsonFile.TryRead(path, out List<WeaponOverrideProfile>? loaded);
            if (status == JsonReadStatus.Loaded && loaded != null && loaded.Count > 0)
                return loaded;

            var defaults = CreateDefaultProfiles();
            if (status == JsonReadStatus.Missing)
            {
                try
                {
                    SafeJsonFile.WriteAtomic(path, JsonConvert.SerializeObject(defaults, Formatting.Indented));
                }
                catch
                {
                }
            }
            return defaults;
        }
    }
}
