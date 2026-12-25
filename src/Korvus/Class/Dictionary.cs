using System.Collections.Concurrent;
using Visuality;

namespace Korvus.Class
{
    public static class Dictionary
    {
        public static string lastLoadedModel = "N/A";
        public static string lastLoadedConfig = "N/A";
        public static DetectedPlayerWindow? DetectedPlayerOverlay;
        public static FOV? FOVWindow;

        public static ConcurrentDictionary<string, dynamic> bindingSettings = new()
        {
            ["Aim Keybind"] = "Right",
            ["Second Aim Keybind"] = "LMenu",
            ["Dynamic FOV Keybind"] = "Left",
            ["Emergency Stop Keybind"] = "Delete",
            ["Model Switch Keybind"] = "OemPipe",
            ["Save Miss Keybind"] = "F11",
            ["Range Preset Keybind"] = "F9"
        };

        public static ConcurrentDictionary<string, dynamic> sliderSettings = new()
        {
            ["Suggested Model"] = "",
            ["AI FPS Limit"] = 0,
            ["FOV Size"] = 640,
            ["Dynamic FOV Size"] = 200,
            ["Mouse Sensitivity (+/-)"] = 50,
            ["ViGEm X Speed"] = 150,
            ["ViGEm Y Speed"] = 150,
            ["Mouse Jitter"] = 0,
            ["Sticky Aim Threshold"] = 50,
            ["Y Offset (Up/Down)"] = 0,
            ["Y Offset (%)"] = 18,
            ["X Offset (Left/Right)"] = 0,
            ["X Offset (%)"] = 50,
            ["EMA Smoothening"] = 0.5,
            ["Kalman Lead Time"] = 0.10,
            ["WiseTheFox Lead Time"] = 0.15,
            ["Shalloe Lead Multiplier"] = 3.0,
            ["Auto Trigger Delay"] = 0.1,
            ["Spray Click Delay"] = 0.05,
            ["Spray Hold Grace"] = 110.0,
            ["Spray Gate Tolerance"] = 0.75,
            ["RCS Strength"] = 100.0,
            ["Aim Deadzone"] = 4.0,
            ["Micro Slowdown Radius"] = 10.0,
            ["Manual Yield Duration"] = 150.0,
            ["Strafe Lead (ms)"] = 0.0,
            ["Capture Disk Quota (MB)"] = 250.0,
            ["AI Minimum Confidence"] = 45,
            ["AI Confidence Font Size"] = 13,
            ["Corner Radius"] = 2,
            ["Border Thickness"] = 1.5,
            ["Opacity"] = 0.9,
            ["RobRunHudX"] = -1.0,
            ["RobRunHudY"] = 148.0,
            ["RobRunHudOpacity"] = 0.45
        };

        public static ConcurrentDictionary<string, dynamic> toggleState = new()
        {
            ["Aim Assist"] = false,
            ["Sticky Aim"] = false,
            ["Constant AI Tracking"] = false,
            ["Predictions"] = false,
            ["EMA Smoothening"] = false,
            ["Enable Model Switch Keybind"] = true,
            ["Auto Trigger"] = false,
            ["FOV"] = false,
            ["Dynamic FOV"] = false,
            ["Third Person Support"] = false,
            ["Masking"] = true,
            ["Smart Target Filter"] = true,
            ["Show Detected Player"] = false,
            ["Cursor Check"] = false,
            ["Enemy Reticle Check"] = true,
            ["Ignore Green Ally Reticle"] = true,
            ["Red Reticle Only Aim"] = false,
            ["Strong Enemy Lock"] = false,
            ["Auto Quick-Scope (ADS)"] = false,
            ["Spray Mode"] = false,
            ["Spray On-Target Gate"] = true,
            ["Spray Head-to-Chest"] = false,
            ["Auto-Burst by Distance"] = true,
            ["Adaptive Combat Profile"] = true,
            ["Threat-Based Target Priority"] = true,
            ["Velocity Adaptive Smoothing"] = true,
            ["Close-Range Wide Crop"] = true,
            ["Auto-Capture Red Reticle Miss"] = false,
            ["Low Power When Unfocused"] = true,
            ["Auto Pause Non-Combat"] = true,
            ["Recoil Control (RCS)"] = false,
            ["Auto Weapon Mode"] = false,
            ["Per-Weapon Fine Overrides"] = true,
            ["Proportion Stability Filter"] = true,
            ["Dynamic Confidence Colors"] = false,
            ["Deduplicate Captured Frames"] = true,
            ["Show FOV"] = true,
            ["Show AI Confidence"] = false,
            ["Show Tracers"] = false,
            ["Collect Data While Playing"] = false,
            ["Auto Label Data"] = false,
            ["LG HUB Mouse Movement"] = false,
            ["Mouse Background Effect"] = true,
            ["Debug Mode"] = false,
            ["UI TopMost"] = false,
            ["StreamGuard"] = false,
            ["X Axis Percentage Adjustment"] = false,
            ["Y Axis Percentage Adjustment"] = false,
            ["X Axis Only"] = false,
            ["Yield to Manual Mouse"] = false,
            ["ROB RUN HUD Overlay"] = true
        };

        public static ConcurrentDictionary<string, dynamic> minimizeState = new()
        {
            ["Aim Assist"] = false,
            ["Aim Config"] = false,
            ["Visual Overlay"] = false,
            ["Predictions"] = false,
            ["FOV Config"] = false,
            ["Model Settings"] = false,
            ["Settings Menu"] = false,
            ["X/Y Percentage Adjustment"] = false,
            ["Theme Settings"] = false,
            ["Screen Settings"] = false
        };

        public static ConcurrentDictionary<string, dynamic> dropdownState = new()
        {
            ["Prediction Method"] = "Kalman Filter",
            ["Detection Area Type"] = "Closest to Center Screen",
            ["Aiming Boundaries Alignment"] = "Center",
            ["Mouse Movement Method"] = "Redragon (SendInput)",
            ["Arduino COM Port"] = "Auto",
            ["Screen Capture Method"] = "DirectX",
            ["Tracer Position"] = "Bottom",
            ["Movement Path"] = "Linear",
            ["Image Size"] = "640",
            ["Target Class"] = "Best Confidence",
            ["AI Engine"] = "DirectML"
        };

        public static ConcurrentDictionary<string, dynamic> colorState = new()
        {
            ["FOV Color"] = "#FF8080FF",
            ["Detected Player Color"] = "#FF00FFFF",
            ["Theme Color"] = "#FF000000"
        };

        public static ConcurrentDictionary<string, dynamic> filelocationState = new()
        {
            ["LastModel"] = ""
        };
    }
}
