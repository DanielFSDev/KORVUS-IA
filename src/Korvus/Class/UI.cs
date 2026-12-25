using Korvus.UILibrary;
using System.Windows.Controls;
using UILibrary;

namespace Class
{

    public class UI
    {

        public ATitle? AT_Aim { get; set; }

        public AToggle? T_AimAligner { get; set; }

        public AKeyChanger? C_Keybind { get; set; }
        public AToggle? T_ConstantAITracking { get; set; }
        public AToggle? T_StickyAim { get; set; }
        public AToggle? T_Predictions { get; set; }
        public AToggle? T_EMASmoothing { get; set; }
        public AKeyChanger? C_EmergencyKeybind { get; set; }
        public AKeyChanger? C_RangePresetKeybind { get; set; }
        public AToggle? T_EnableModelSwitchKeybind { get; set; }
        public AKeyChanger? C_ModelSwitchKeybind { get; set; }

        public ATitle? AT_AimConfig { get; set; }

        public ATitle? AT_Predictions { get; set; }

        public ADropdown? D_PredictionMethod { get; set; }
        public ADropdown? D_MovementPath { get; set; }
        public ADropdown? D_DetectionAreaType { get; set; }
        public ComboBoxItem? DDI_ClosestToCenterScreen { get; set; }
        public ADropdown? D_AimingBoundariesAlignment { get; set; }
        public ADropdown? D_TargetClass { get; set; }
        public ASlider? S_MouseSensitivity { get; set; }
        public ASlider? S_MouseJitter { get; set; }
        public ASlider? S_StickyAimThreshold { get; set; }
        public ASlider? S_YOffset { get; set; }
        public ASlider? S_YOffsetPercent { get; set; }
        public ASlider? S_XOffset { get; set; }
        public ASlider? S_AimDeadzone { get; set; }
        public ASlider? S_MicroSlowdownRadius { get; set; }
        public AToggle? T_YieldToManualMouse { get; set; }
        public ASlider? S_ManualYieldDuration { get; set; }
        public ASlider? S_StrafeLeadMs { get; set; }
        public AToggle? T_YAxisPercentageAdjustment { get; set; }
        public AToggle? T_SmartTargetFilter { get; set; }
        public AToggle? T_AdaptiveCombatProfile { get; set; }
        public AToggle? T_ThreatTargetPriority { get; set; }
        public AToggle? T_VelocityAdaptiveSmoothing { get; set; }
        public AToggle? T_CloseRangeWideCrop { get; set; }
        public AToggle? T_ProportionStabilityFilter { get; set; }
        public AToggle? T_Masking { get; set; }
        public ASlider? S_EMASmoothing { get; set; }
        public ASlider? S_KalmanLeadTime { get; set; }
        public ASlider? S_WiseTheFoxLeadTime { get; set; }
        public ASlider? S_ShalloeLeadMultiplier { get; set; }

        public ATitle? AT_TriggerBot { get; set; }

        public AToggle? T_AutoTrigger { get; set; }
        public AToggle? T_SprayMode { get; set; }
        public AToggle? T_SprayOnTargetGate { get; set; }
        public AToggle? T_SprayHeadToChest { get; set; }
        public AToggle? T_AutoBurstByDistance { get; set; }
        public AToggle? T_RecoilControl { get; set; }
        public AToggle? T_AutoWeaponMode { get; set; }
        public AToggle? T_PerWeaponOverrides { get; set; }
        public APButton? B_EditWeaponProfiles { get; set; }
        public AToggle? T_AutoPauseNonCombat { get; set; }
        public AToggle? T_CursorCheck { get; set; }
        public AToggle? T_EnemyReticleCheck { get; set; }
        public AToggle? T_IgnoreGreenAllyReticle { get; set; }
        public AToggle? T_RedReticleOnlyAim { get; set; }
        public AToggle? T_StrongEnemyLock { get; set; }
        public AToggle? T_AutoQuickScope { get; set; }

        public ASlider? S_AutoTriggerDelay { get; set; }
        public ASlider? S_SprayClickDelay { get; set; }
        public ASlider? S_SprayHoldGrace { get; set; }
        public ASlider? S_SprayGateTolerance { get; set; }
        public ASlider? S_RecoilStrength { get; set; }

        public ATitle? AT_FOV { get; set; }
        public AToggle? T_FOV { get; set; }
        public AToggle? T_DynamicFOV { get; set; }
        public AToggle? T_ThirdPersonSupport { get; set; }
        public AKeyChanger? C_DynamicFOV { get; set; }
        public ADropdown? D_FOVSTYLE { get; set; }
        public AColorChanger? CC_FOVColor { get; set; }
        public ASlider? S_FOVSize { get; set; }
        public ASlider? S_DynamicFOVSize { get; set; }

        public ATitle? AT_DetectedPlayer { get; set; }

        public AToggle? T_ShowDetectedPlayer { get; set; }

        public AToggle? T_ShowAIConfidence { get; set; }
        public AToggle? T_DynamicConfidenceColors { get; set; }
        public AToggle? T_ShowTracers { get; set; }
        public ADropdown? D_TracerPosition { get; set; }
        public AColorChanger? CC_DetectedPlayerColor { get; set; }
        public ASlider? S_DPFontSize { get; set; }
        public ASlider? S_DPCornerRadius { get; set; }
        public ASlider? S_DPBorderThickness { get; set; }
        public ASlider? S_DPOpacity { get; set; }

        public ATitle? AT_ModelSettings { get; set; }
        public ASlider? S_AIFpsLimit { get; set; }
        public AToggle? T_AutoCaptureRedMiss { get; set; }
        public AToggle? T_DeduplicateCapturedFrames { get; set; }
        public ASlider? S_CaptureDiskQuotaMb { get; set; }
        public APButton? B_CompareModelsAb { get; set; }
        public APButton? B_RedReticleMissReport { get; set; }
        public APButton? B_OpenQuickLabeler { get; set; }

        public ATitle? AT_SettingsMenu { get; set; }
        public AToggle? T_LowPowerWhenUnfocused { get; set; }
        public AToggle? T_CollectDataWhilePlaying { get; set; }
        public AToggle? T_AutoLabelData { get; set; }
        public ADropdown? D_MouseMovementMethod { get; set; }
        public ADropdown? D_ArduinoComPort { get; set; }
        public ADropdown? D_ScreenCaptureMethod { get; set; }
        public ADropdown? D_ImageSize { get; set; }
        public ComboBoxItem? DDI_LGHUB { get; set; }
        public AToggle? T_DebugMode { get; set; }
        public ASlider? S_AIMinimumConfidence { get; set; }
        public AToggle? T_MouseBackgroundEffect { get; set; }
        public AToggle? T_UITopMost { get; set; }
        public APButton? B_SaveConfig { get; set; }
        public APButton? B_Debug { get; set; }
        public AToggle? T_StreamGuard { get; set; }

        public ATitle? AT_ThemeColorWheel { get; set; }
        public AColorWheel? ThemeColorWheel { get; set; }

        public ATitle? AT_DisplaySelector { get; set; }
        public ADisplaySelector? DisplaySelector { get; set; }

        public APButton? B_RepoManager { get; set; }
    }
}
