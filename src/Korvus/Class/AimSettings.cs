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
            "Arduino"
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
        public static int MouseJitter => (int)GetSlider("Mouse Jitter");
        public static double MouseSensitivity => GetSlider("Mouse Sensitivity (+/-)");
        public static double KalmanLeadTime => GetSlider("Kalman Lead Time");
        public static double WiseTheFoxLeadTime => GetSlider("WiseTheFox Lead Time");
        public static double ShalloeLeadMultiplier => GetSlider("Shalloe Lead Multiplier");
        public static int AiFpsLimit => Math.Max(0, (int)Math.Round(GetSlider("AI FPS Limit")));

        public static bool AutoTrigger => GetToggle("Auto Trigger");
        public static bool ConstantAiTracking => GetToggle("Constant AI Tracking");
        public static bool SprayMode => GetToggle("Spray Mode");
        public static bool ThreatTargetPriority => GetToggleOrDefault("Threat-Based Target Priority", true);
        public static bool CloseRangeWideCrop => GetToggleOrDefault("Close-Range Wide Crop", true);
        public static bool CursorCheck => GetToggle("Cursor Check");
        public static bool EnemyReticleCheck => GetToggleOrDefault("Enemy Reticle Check", true);
        public static bool IgnoreGreenAllyReticle => GetToggleOrDefault("Ignore Green Ally Reticle", true);
        public static bool RedReticleOnlyAim => GetToggleOrDefault("Red Reticle Only Aim", false);
        public static bool AimAssist => GetToggle("Aim Assist");
        public static bool ShowDetectedPlayer => GetToggle("Show Detected Player");
        public static bool ShowFov => GetToggle("FOV");
        public static bool ShowAiConfidence => GetToggle("Show AI Confidence");
        public static bool ShowTracers => GetToggle("Show Tracers");

        public static bool XAxisOnly => GetToggle("X Axis Only");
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

        public static double GetSlider(string key) =>
            Convert.ToDouble((object)Dictionary.sliderSettings[key], CultureInfo.InvariantCulture);

        public static bool GetToggle(string key) =>
            Convert.ToBoolean((object)Dictionary.toggleState[key], CultureInfo.InvariantCulture);

        public static bool GetToggleOrDefault(string key, bool defaultValue) =>
            Dictionary.toggleState.TryGetValue(key, out dynamic? val) && val is not null
                ? Convert.ToBoolean((object)val, CultureInfo.InvariantCulture)
                : defaultValue;

        public static string GetDropdown(string key)
        {
            var value = Convert.ToString((object)Dictionary.dropdownState[key], CultureInfo.InvariantCulture) ?? string.Empty;

            return PtToEnglish.TryGetValue(value, out var english) ? english : value;
        }

        private static void SetDropdown(string key, string value)
        {
            Dictionary.dropdownState[key] = value;
        }
    }
}
