using System.Globalization;
using Korvus.AILogic;

namespace Korvus.Class
{
    internal static class AimSettings
    {
        public const string DefaultMouseMovementMethod = "Redragon (SendInput)";
        private static readonly HashSet<string> SupportedMouseMovementMethods = new(StringComparer.Ordinal)
        {
            DefaultMouseMovementMethod,
            "Arduino",
            "Interception"
        };

        public static string NormalizeMouseMovementMethod(string? method)
        {
            return !string.IsNullOrWhiteSpace(method) && SupportedMouseMovementMethods.Contains(method)
                ? method
                : DefaultMouseMovementMethod;
        }

        public static AIEngine SelectedEngine
        {
            get
            {
                var value = GetDropdown("AI Engine");
                if (Enum.TryParse<AIEngine>(value, true, out var result))
                {
                    return result;
                }
                return OnnxModelSessionFactory.BuildEngine;
            }
        }

        public static int ImageSize
        {
            get => int.Parse(GetDropdown("Image Size"), CultureInfo.InvariantCulture);
            set => SetDropdown("Image Size", value.ToString(CultureInfo.InvariantCulture));
        }

        public static string ScreenCaptureMethod
        {
            get => GetDropdown("Screen Capture Method");
            set => SetDropdown("Screen Capture Method", value);
        }

        public static string DetectionAreaType => "Closest to Center Screen";
        public static string TargetClass => GetDropdown("Target Class");
        public static string PredictionMethod => GetDropdown("Prediction Method");
        public static string AimingBoundariesAlignment => GetDropdown("Aiming Boundaries Alignment");
        public static string TracerPosition => GetDropdown("Tracer Position");
        public static string MovementPath => "Linear";
        public static string MouseMovementMethod => NormalizeMouseMovementMethod(GetDropdown("Mouse Movement Method"));
        public static string ArduinoComPort => GetDropdown("Arduino COM Port");

        public static double FovSize => GetSlider("FOV Size");
        public static float MinimumConfidence => (float)(GetSlider("AI Minimum Confidence") / 100.0);
        public static double StickyAimThreshold => GetSlider("Sticky Aim Threshold");
        public static double OverlayOpacity => GetSlider("Opacity");
        public static double YOffset => GetSlider("Y Offset (Up/Down)");
        public static double YOffsetPercent => Math.Clamp(GetSlider("Y Offset (%)"), 0.0, 100.0);
        public static double XOffset => GetSlider("X Offset (Left/Right)");
        public static int AutoTriggerDelayMilliseconds => (int)(GetSlider("Auto Trigger Delay") * 1000);
        public static int SprayClickDelayMilliseconds => (int)(GetSlider("Spray Click Delay") * 1000);
        public static double SprayHoldGraceMs => Math.Clamp(GetSliderOrDefault("Spray Hold Grace", 110.0), 0.0, 400.0);
        public static double SprayGateTolerance => Math.Clamp(GetSliderOrDefault("Spray Gate Tolerance", 0.75), 0.20, 2.50);
        public static double RecoilStrengthPercent => Math.Clamp(GetSliderOrDefault("RCS Strength", 100.0), 0.0, 250.0);
        public static double AimDeadzonePx => Math.Clamp(GetSliderOrDefault("Aim Deadzone", 4.0), 0.0, 20.0);
        public static double MicroSlowdownRadiusPx => Math.Clamp(GetSliderOrDefault("Micro Slowdown Radius", 18.0), 0.0, 60.0);
        public static double ManualYieldDurationMs => Math.Clamp(GetSliderOrDefault("Manual Yield Duration", 150.0), 50.0, 400.0);
        public static double StrafeLeadMs => Math.Clamp(GetSliderOrDefault("Strafe Lead (ms)", 0.0), 0.0, 200.0);
        public static double CaptureDiskQuotaMb => Math.Clamp(GetSliderOrDefault("Capture Disk Quota (MB)", 250.0), 0.0, 4096.0);
        public static int MouseJitter => (int)GetSlider("Mouse Jitter");
        public static double MouseSensitivity => GetSlider("Mouse Sensitivity (+/-)");
        public static double KalmanLeadTime => GetSlider("Kalman Lead Time");
        public static double WiseTheFoxLeadTime => GetSlider("WiseTheFox Lead Time");
        public static double ShalloeLeadMultiplier => GetSlider("Shalloe Lead Multiplier");
        public static int AiFpsLimit => Math.Max(0, (int)Math.Round(GetSlider("AI FPS Limit")));

        public static bool AutoTrigger => GetToggle("Auto Trigger");
        public static bool ConstantAiTracking => GetToggle("Constant AI Tracking");
        public static bool SprayMode => GetToggle("Spray Mode");
        public static bool SprayOnTargetGate => GetToggleOrDefault("Spray On-Target Gate", true);
        public static bool SprayHeadToChest => GetToggleOrDefault("Spray Head-to-Chest", false);
        public static bool AutoBurstByDistance => GetToggleOrDefault("Auto-Burst by Distance", true);
        public static bool AdaptiveCombatProfile => GetToggleOrDefault("Adaptive Combat Profile", true);
        public static bool ThreatTargetPriority => GetToggleOrDefault("Threat-Based Target Priority", true);
        public static bool VelocityAdaptiveSmoothing => GetToggleOrDefault("Velocity Adaptive Smoothing", true);
        public static bool CloseRangeWideCrop => GetToggleOrDefault("Close-Range Wide Crop", true);
        public static bool AutoCaptureRedMiss => GetToggleOrDefault("Auto-Capture Red Reticle Miss", false);
        public static bool LowPowerWhenUnfocused => GetToggleOrDefault("Low Power When Unfocused", true);
        public static bool AutoPauseNonCombat => GetToggleOrDefault("Auto Pause Non-Combat", true);
        public static bool RecoilControl => GetToggleOrDefault("Recoil Control (RCS)", false);
        public static bool AutoWeaponMode => GetToggleOrDefault("Auto Weapon Mode", false);
        public static bool PerWeaponOverrides => GetToggleOrDefault("Per-Weapon Fine Overrides", true);
        public static bool ProportionStabilityFilter => GetToggleOrDefault("Proportion Stability Filter", true);
        public static bool DynamicConfidenceColors => GetToggleOrDefault("Dynamic Confidence Colors", false);
        public static bool DeduplicateCapturedFrames => GetToggleOrDefault("Deduplicate Captured Frames", true);
        public static bool CursorCheck => GetToggle("Cursor Check");
        public static bool EnemyReticleCheck => GetToggleOrDefault("Enemy Reticle Check", true);
        public static bool IgnoreGreenAllyReticle => GetToggleOrDefault("Ignore Green Ally Reticle", true);
        public static bool RedReticleOnlyAim => GetToggleOrDefault("Red Reticle Only Aim", false);
        public static bool StrongEnemyLock => GetToggleOrDefault("Strong Enemy Lock", false);
        public static bool AutoQuickScope => GetToggleOrDefault("Auto Quick-Scope (ADS)", false);
        public static bool AimAssist => GetToggle("Aim Assist");
        public static bool ShowDetectedPlayer => GetToggle("Show Detected Player");
        public static bool ShowFov => GetToggle("FOV");
        public static bool ShowAiConfidence => GetToggle("Show AI Confidence");
        public static bool ShowTracers => GetToggle("Show Tracers");

        public static bool XAxisOnly => GetToggle("X Axis Only");
        public static bool YieldToManualMouse => GetToggleOrDefault("Yield to Manual Mouse", false);
        public static bool YAxisPercentageAdjustment => GetToggle("Y Axis Percentage Adjustment");
        public static bool SmartTargetFilter => GetToggle("Smart Target Filter");
        public static bool MaskWeaponZone => GetToggle("Masking");
        public static bool Predictions => GetToggle("Predictions");
        public static bool StickyAim => GetToggle("Sticky Aim");
        public static bool CollectDataWhilePlaying => GetToggle("Collect Data While Playing");
        public static bool AutoLabelData => GetToggle("Auto Label Data");
        public static bool ThirdPersonSupport => GetToggle("Third Person Support");

        public static string DetectionEngine => GetDropdown("Detection Engine");
        public static double ColorDetectTolerance => GetSlider("Color Detect Tolerance");
        public static double ColorDetectMinArea => GetSlider("Color Detect Min Area");
        public static System.Drawing.Color ColorDetectTargetColor
        {
            get
            {
                try
                {
                    string activeGame = GetDropdown("Active Game");
                    string colorKey = activeGame == "Warzone"
                        ? "Color Detect Target Color Warzone"
                        : activeGame == "Valorant"
                            ? "Color Detect Target Color Valorant"
                            : "Color Detect Target Color";

                    return System.Drawing.ColorTranslator.FromHtml((string)Dictionary.colorState[colorKey]);
                }
                catch
                {
                    return System.Drawing.Color.Red;
                }
            }
        }
        public static string ActiveGame => GetDropdown("Active Game");
        public static string AutoPingKeybind
        {
            get
            {
                try
                {

                    return Convert.ToString((object)Dictionary.bindingSettings["Auto Ping Keybind"], CultureInfo.InvariantCulture) ?? "V";
                }
                catch
                {
                    return "V";
                }
            }
        }

        private static readonly Dictionary<string, string> PtToEnglish = new(StringComparer.Ordinal)
        {

            { "Modelo ONNX", "ONNX" },
            { "Baseado em Cor", "Color-Based" },

            { "DirectX (Rápido)", "DirectX" },
            { "GDI+ (Compatibilidade)", "GDI+" },

            { "Mais Próximo ao Centro da Tela", "Closest to Center Screen" },
            { "Mais Próximo ao Mouse", "Closest to Mouse" },

            { "Centro", "Center" },
            { "Topo / Cabeça", "Top" },
            { "Base / Corpo", "Bottom" },
            { "Peito", "Center" },
            { "Cabeça", "Top" },
            { "Pé / Perna", "Bottom" },

            { "Filtro de Kalman", "Kalman Filter" },
            { "Predição do Shall0e", "Shall0e's Prediction" },
            { "Predição EMA do wisethef0x", "wisethef0x's EMA Prediction" },

            { "Bézier Cúbica", "Cubic Bezier" },
            { "Exponencial", "Exponential" },
            { "Linear", "Linear" },
            { "Adaptativo", "Adaptive" },
            { "Ruído Perlin", "Perlin Noise" },

            { "Topo", "Top" },
            { "Meio", "Middle" },
            { "Base", "Bottom" },
        };

        private static double ToDoubleFast(object? raw, double fallback = 0.0) => raw switch
        {
            null => fallback,
            double d => d,
            int i => i,
            long l => l,
            float f => f,
            decimal m => (double)m,
            string s when double.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => Convert.ToDouble(raw, CultureInfo.InvariantCulture)
        };

        private static bool ToBoolFast(object? raw, bool fallback = false) => raw switch
        {
            null => fallback,
            bool b => b,
            int i => i != 0,
            long l => l != 0,
            string s when bool.TryParse(s, out bool parsed) => parsed,
            _ => Convert.ToBoolean(raw, CultureInfo.InvariantCulture)
        };

        private static string ToStringFast(object? raw) => raw switch
        {
            null => string.Empty,
            string s => s,
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty
        };

        public static double GetSlider(string key) =>
            Dictionary.sliderSettings.TryGetValue(key, out dynamic? val)
                ? ToDoubleFast((object?)val)
                : 0.0;

        public static double GetSliderOrDefault(string key, double defaultValue) =>
            Dictionary.sliderSettings.TryGetValue(key, out dynamic? val) && val is not null
                ? ToDoubleFast((object?)val, defaultValue)
                : defaultValue;

        public static bool GetToggle(string key) =>
            Dictionary.toggleState.TryGetValue(key, out dynamic? val) && ToBoolFast((object?)val);

        public static bool GetToggleOrDefault(string key, bool defaultValue) =>
            Dictionary.toggleState.TryGetValue(key, out dynamic? val) && val is not null
                ? ToBoolFast((object?)val, defaultValue)
                : defaultValue;

        public static string GetDropdown(string key)
        {
            if (!Dictionary.dropdownState.TryGetValue(key, out dynamic? val) || val is null)
                return string.Empty;

            var value = ToStringFast((object?)val);

            return PtToEnglish.TryGetValue(value, out var english) ? english : value;
        }

        private static void SetDropdown(string key, string value)
        {
            Dictionary.dropdownState[key] = value;
        }
    }
}
