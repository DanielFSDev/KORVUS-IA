using System.Drawing;
using System.IO;
using Korvus.AILogic;
using Korvus.Class;
using Korvus.Visuality;
using Xunit;

namespace Korvus.Tests;

public sealed class PvpUpgradesTests : IDisposable
{
    private readonly string _tempDir;

    public PvpUpgradesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "korvus_pvp_upgrades_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void WeaponProfileManager_ResolvesFinePerWeaponOverrides_AndCyclesRangePresets()
    {
        var defaults = WeaponProfileManager.CreateDefaultProfiles();

        var kl = WeaponProfileManager.ResolveForWeapon("kl545_m3", defaults);
        Assert.NotNull(kl);
        Assert.Equal("Auto", kl!.FireMode);
        Assert.True(kl.RcsStrengthMultiplier > 1.0);

        var dp9 = WeaponProfileManager.ResolveForWeapon("dp9_m2", defaults);
        Assert.NotNull(dp9);
        Assert.Equal("Semi", dp9!.FireMode);
        Assert.Equal(0.0, dp9.RcsStrengthMultiplier);
        Assert.Equal(18.0, dp9.YOffsetPercentOverride);

        Assert.Null(WeaponProfileManager.ResolveForWeapon("unknown_item_99", defaults));

        WeaponProfileManager.ActiveRangePreset = CombatRangePreset.Standard;
        Assert.Equal(CombatRangePreset.Cqb, WeaponProfileManager.CycleRangePreset());
        var cqb = WeaponProfileManager.GetRangeAdjustments(CombatRangePreset.Cqb);
        Assert.Equal("CQB", cqb.ShortTag);
        Assert.True(cqb.SensitivityMultiplier > 1.0);
        Assert.Equal(true, cqb.ForceWideCrop);

        Assert.Equal(CombatRangePreset.LongRange, WeaponProfileManager.CycleRangePreset());
        var lr = WeaponProfileManager.GetRangeAdjustments(CombatRangePreset.LongRange);
        Assert.Equal("LR", lr.ShortTag);
        Assert.True(lr.SensitivityMultiplier < 1.0);
        Assert.Equal(true, lr.ForceAutoBurst);

        Assert.Equal(CombatRangePreset.Standard, WeaponProfileManager.CycleRangePreset());
    }

    [Fact]
    public void DisplayScaleMath_HandlesUltrawideAndFractionalDpi()
    {
        Assert.True(DisplayScaleMath.IsUltrawideAspect(2560, 1080));
        Assert.True(DisplayScaleMath.IsUltrawideAspect(3440, 1440));
        Assert.True(DisplayScaleMath.IsUltrawideAspect(5120, 1440));
        Assert.False(DisplayScaleMath.IsUltrawideAspect(1920, 1080));
        Assert.False(DisplayScaleMath.IsUltrawideAspect(2560, 1440));

        var (leftDip, topDip, widthDip, heightDip) = DisplayScaleMath.PhysicalBoundsToDip(
            leftPx: 1920, topPx: 0, widthPx: 3440, heightPx: 1440, dpiScaleX: 1.25, dpiScaleY: 1.25);

        Assert.Equal(1536.0, leftDip, 2);
        Assert.Equal(0.0, topDip, 2);
        Assert.Equal(2752.0, widthDip, 2);
        Assert.Equal(1152.0, heightDip, 2);
    }

    [Fact]
    public void DisplayScaleMath_DetectsStretchedResolutions_AndGeometryChanges()
    {
        // 1:1 (1080x1080), 5:4 (1280x1024), 4:3 (1440x1080, 1280x960) -> stretched
        Assert.True(DisplayScaleMath.IsStretchedAspect(1080, 1080));
        Assert.True(DisplayScaleMath.IsStretchedAspect(1280, 1024));
        Assert.True(DisplayScaleMath.IsStretchedAspect(1440, 1080));
        Assert.True(DisplayScaleMath.IsStretchedAspect(1280, 960));

        // 16:10, 16:9, 21:9 -> not stretched
        Assert.False(DisplayScaleMath.IsStretchedAspect(1920, 1200));
        Assert.False(DisplayScaleMath.IsStretchedAspect(1920, 1080));
        Assert.False(DisplayScaleMath.IsStretchedAspect(2560, 1080));

        Assert.InRange(DisplayScaleMath.ComputeHorizontalStretchFactor(1080, 1080), 1.77, 1.79);
        Assert.InRange(DisplayScaleMath.ComputeHorizontalStretchFactor(1440, 1080), 1.32, 1.34);
        Assert.Equal(1.0, DisplayScaleMath.ComputeHorizontalStretchFactor(1920, 1080), 3);

        var nativeDisplay = new DisplayInfo
        {
            Index = 0,
            IsPrimary = true,
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new System.Windows.Rect(0, 0, 1920, 1080),
            WorkingArea = new System.Windows.Rect(0, 0, 1920, 1040),
            DpiScaleX = 1.0,
            DpiScaleY = 1.0
        };
        var stretchedDisplay = new DisplayInfo
        {
            Index = 0,
            IsPrimary = true,
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new System.Windows.Rect(0, 0, 1080, 1080),
            WorkingArea = new System.Windows.Rect(0, 0, 1080, 1020),
            DpiScaleX = 1.25,
            DpiScaleY = 1.25
        };

        Assert.False(DisplayScaleMath.HasDisplayGeometryChanged(nativeDisplay, new DisplayInfo
        {
            Index = 0,
            IsPrimary = true,
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new System.Windows.Rect(0, 0, 1920, 1080),
            WorkingArea = new System.Windows.Rect(0, 0, 1920, 1040),
            DpiScaleX = 1.0,
            DpiScaleY = 1.0
        }));
        Assert.True(DisplayScaleMath.HasDisplayGeometryChanged(nativeDisplay, stretchedDisplay));
        Assert.True(stretchedDisplay.IsStretched);
        Assert.InRange(stretchedDisplay.HorizontalStretchFactor, 1.77, 1.79);

        // Capture box on 1080x1080 centered at (540, 540) with 640px crop -> (220, 220, 640, 640)
        var centerBox = CaptureTargetSelector.SelectDetectionBox(
            "Closest to Center Screen",
            imageSize: 640,
            new Rectangle(0, 0, 1080, 1080),
            default,
            mouseOnCurrentDisplay: false);
        Assert.Equal(new Rectangle(220, 220, 640, 640), centerBox);

        // Edge-clamped mouse capture stays inside 1080x1080 bounds
        var clampedMouseBox = CaptureTargetSelector.SelectDetectionBox(
            "Closest to Mouse",
            imageSize: 640,
            new Rectangle(0, 0, 1080, 1080),
            new Point(1050, 900),
            mouseOnCurrentDisplay: true);
        Assert.Equal(new Rectangle(440, 440, 640, 640), clampedMouseBox);
    }

    [Fact]
    public void EnemyReticleDetector_DetectsNarrowerNameplateOnStretchedResolution()
    {
        const int sz = 128;
        int plane = sz * sz;
        var box = new RectangleF(48f, 50f, 32f, 60f);

        var frame = new float[3 * plane];
        for (int i = 0; i < plane; i++)
        {
            frame[i] = 0.25f;
            frame[plane + i] = 0.25f;
            frame[plane * 2 + i] = 0.25f;
        }

        // Compact stretched nameplate (5 columns x 2 rows = 10px? Make 4 cols x 2 rows = 8px)
        for (int y = 38; y <= 39; y++)
        {
            for (int x = 58; x < 66; x += 2)
            {
                int idx = (y * sz) + x;
                frame[idx] = 0.26f;
                frame[plane + idx] = 0.50f;
                frame[plane * 2 + idx] = 0.78f;
            }
        }

        // Standard 16:9 threshold (10px / 7 cols) ignores tiny 8px/4col trace, stretched 1080x1080 detects it!
        Assert.Equal(NameplateState.None, EnemyReticleDetector.DetectAboveBoxNameplate(frame, sz, box, horizontalStretchFactor: 1.0f));
        Assert.Equal(NameplateState.AllyBlue, EnemyReticleDetector.DetectAboveBoxNameplate(frame, sz, box, horizontalStretchFactor: 1.778f));
    }

    [Fact]
    public void TemporalDetectionFilter_RejectsAbruptSingleFrameProportionGlitch()
    {
        var filter = new TemporalDetectionFilter();

        Prediction MakeBox(float w, float h, float conf = 0.65f) => new()
        {
            Rectangle = new RectangleF(160f - w / 2f, 160f - h / 2f, w, h),
            Confidence = conf,
            ClassId = 0,
            ClassName = "player",
            CenterXTranslated = 0.5f,
            CenterYTranslated = 0.5f,
            ScreenCenterX = 960f,
            ScreenCenterY = 540f
        };

        // Establish steady track (2 frames of 40x90)
        Assert.Empty(filter.Filter(new[] { MakeBox(40f, 90f) }, minHitsRequired: 2, enableProportionStabilityFilter: true));
        Assert.Single(filter.Filter(new[] { MakeBox(42f, 92f) }, minHitsRequired: 2, enableProportionStabilityFilter: true));

        // Abrupt 1-frame flash/smoke glitch (140x40, massive aspect ratio jump, medium confidence) -> rejected!
        var glitchResult = filter.Filter(new[] { MakeBox(140f, 40f, conf: 0.65f) }, minHitsRequired: 2, enableProportionStabilityFilter: true);
        Assert.Empty(glitchResult);

        // Next clean frame (41x91) -> accepted immediately because baseline track was preserved!
        var recovered = filter.Filter(new[] { MakeBox(41f, 91f, conf: 0.65f) }, minHitsRequired: 2, enableProportionStabilityFilter: true);
        Assert.Single(recovered);
    }

    [Fact]
    public void YoloLabelIo_RoundTripsAndClassifiesExportBuckets()
    {
        var boxes = new List<YoloBox>
        {
            new(0, 0.5, 0.45, 0.2, 0.5),
            new(1, 0.3, 0.6, 0.15, 0.2)
        };

        string formatted = YoloLabelIo.FormatLines(boxes);
        var parsed = YoloLabelIo.ParseLines(formatted);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(0, parsed[0].ClassId);
        Assert.Equal(1, parsed[1].ClassId);
        Assert.Equal("positivos_carro", YoloLabelIo.ClassifyExportBucket(parsed));
        Assert.Equal("positivos_pe", YoloLabelIo.ClassifyExportBucket(new[] { boxes[0] }));
        Assert.Equal("negativos", YoloLabelIo.ClassifyExportBucket(Array.Empty<YoloBox>()));

        string diagLabel = YoloLabelIo.ResolveLabelPath(Path.Combine(_tempDir, "bin", "diagnostics", "miss_1.png"), _tempDir);
        Assert.EndsWith(Path.Combine("diagnostics", "labels", "miss_1.txt"), diagLabel);

        string imgLabel = YoloLabelIo.ResolveLabelPath(Path.Combine(_tempDir, "bin", "images", "abc.jpg"), _tempDir);
        Assert.EndsWith(Path.Combine("bin", "labels", "abc.txt"), imgLabel);
    }

    [Fact]
    public void RedReticleMissTracker_PersistsPerModelMissRates()
    {
        string statsPath = Path.Combine(_tempDir, "miss_stats.json");
        var tracker = new RedReticleMissTracker(statsPath);

        tracker.RecordRedReticleFrame("KORVUS-V3.onnx", hadYoloDetection: true);
        tracker.RecordRedReticleFrame("KORVUS-V3.onnx", hadYoloDetection: true);
        tracker.RecordRedReticleFrame("KORVUS-V3.onnx", hadYoloDetection: false);
        tracker.RecordRedReticleFrame("KORVUS-ROBRUN.onnx", hadYoloDetection: true);
        tracker.Flush();

        var reloaded = new RedReticleMissTracker(statsPath);
        var v3 = reloaded.GetStats("KORVUS-V3.onnx");
        Assert.NotNull(v3);
        Assert.Equal(3, v3!.RedReticleFrames);
        Assert.Equal(1, v3.RedReticleMissFrames);
        Assert.InRange(v3.MissRatePercent, 33.0, 34.0);

        string report = reloaded.FormatReport();
        Assert.Contains("KORVUS-V3.onnx", report);
        Assert.Contains("KORVUS-ROBRUN.onnx", report);
    }

    [Fact]
    public void TrainingCaptureHelper_DeduplicatesSimilarBitmaps_AndEnforcesFifoDiskQuota()
    {
        using var bmpA = new Bitmap(64, 64);
        using var bmpB = new Bitmap(64, 64);
        using var bmpDifferent = new Bitmap(64, 64);

        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                int v = (x * 4) % 256;
                bmpA.SetPixel(x, y, Color.FromArgb(v, v, v));
                bmpB.SetPixel(x, y, Color.FromArgb(Math.Min(255, v + 3), Math.Min(255, v + 3), Math.Min(255, v + 3)));
                int inv = 255 - v;
                bmpDifferent.SetPixel(x, y, Color.FromArgb(inv, (y * 4) % 256, 20));
            }
        }

        ulong hA = TrainingCaptureHelper.ComputeDHash64(bmpA);
        ulong hB = TrainingCaptureHelper.ComputeDHash64(bmpB);
        ulong hDiff = TrainingCaptureHelper.ComputeDHash64(bmpDifferent);

        Assert.True(TrainingCaptureHelper.IsNearDuplicate(hB, new[] { hA }, maxHammingDistance: 6));
        Assert.False(TrainingCaptureHelper.IsNearDuplicate(hDiff, new[] { hA }, maxHammingDistance: 6));

        // FIFO disk quota test: create 3 files of ~40KB each (~120KB total) with quota = 0.08 MB (~81KB)
        string imgDir = Path.Combine(_tempDir, "images");
        string lblDir = Path.Combine(_tempDir, "labels");
        Directory.CreateDirectory(imgDir);
        Directory.CreateDirectory(lblDir);

        byte[] payload = new byte[40 * 1024];
        DateTime t = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 3; i++)
        {
            string img = Path.Combine(imgDir, $"f{i}.jpg");
            string lbl = Path.Combine(lblDir, $"f{i}.txt");
            File.WriteAllBytes(img, payload);
            File.WriteAllText(lbl, "0 0.5 0.5 0.2 0.4\n");
            File.SetLastWriteTimeUtc(img, t.AddMinutes(i));
        }

        int removed = TrainingCaptureHelper.EnforceDiskQuota(new (string, string?)[] { (imgDir, lblDir) }, maxMegabytes: 0.08);
        Assert.Equal(1, removed);
        Assert.False(File.Exists(Path.Combine(imgDir, "f0.jpg")));
        Assert.False(File.Exists(Path.Combine(lblDir, "f0.txt")));
        Assert.True(File.Exists(Path.Combine(imgDir, "f1.jpg")));
        Assert.True(File.Exists(Path.Combine(imgDir, "f2.jpg")));
    }

    [Fact]
    public void StrongEnemyLock_DeliversHigherAimGainThanStandardMode()
    {
        double normalGain = InputLogic.MouseManager.ComputeEffectiveAimGain(50.0, 0.0167, slowdownFactor: 0.85, strongLock: false);
        double strongGain = InputLogic.MouseManager.ComputeEffectiveAimGain(50.0, 0.0167, slowdownFactor: 0.85, strongLock: true);
        double strongExtreme = InputLogic.MouseManager.ComputeEffectiveAimGain(120.0, 0.025, slowdownFactor: 1.0, strongLock: true);
        double strongNearTarget = InputLogic.MouseManager.ComputeEffectiveAimGain(50.0, 0.0167, slowdownFactor: 0.78, strongLock: true);
        double strongFarTarget = InputLogic.MouseManager.ComputeEffectiveAimGain(50.0, 0.0167, slowdownFactor: 1.0, strongLock: true);

        Assert.True(strongGain > normalGain * 1.4, $"Expected strong lock gain ({strongGain:F3}) to significantly exceed normal gain ({normalGain:F3})");
        Assert.InRange(strongGain, 0.65, 0.78);
        Assert.InRange(strongExtreme, 0.65, 0.78);
        Assert.True(strongNearTarget < strongFarTarget, "Strong lock should taper slightly near deadzone to prevent micro-jitter.");
    }

    [Fact]
    public void WideCropFilter_RejectsOffFovAndSmallBystanders_AcceptsCloseOrCenterTargets()
    {
        // Outside 320px FOV (center at x=342 -> dx=+182 > 160 radius) -> MUST reject!
        var offFov = new Prediction { Rectangle = new RectangleF(312f, 110f, 60f, 120f), Confidence = 0.85f };
        Assert.False(AimProcessingDecisions.ShouldAcceptWideCropPrediction(offFov, 320, 320f, reticleRed: false, minConfidence: 0.65f));

        // Inside FOV but small/medium distant bystander away from center (Height=49px, dx=-80) -> MUST reject!
        var smallBystander = new Prediction { Rectangle = new RectangleF(65f, 130f, 30f, 49f), Confidence = 0.82f };
        Assert.False(AimProcessingDecisions.ShouldAcceptWideCropPrediction(smallBystander, 320, 320f, reticleRed: false, minConfidence: 0.65f));

        // Close-range enemy inside FOV (Height=165px >= 42% of 320, dx=+60) -> ACCEPT!
        var closeEnemy = new Prediction { Rectangle = new RectangleF(180f, 75f, 80f, 165f), Confidence = 0.78f };
        Assert.True(AimProcessingDecisions.ShouldAcceptWideCropPrediction(closeEnemy, 320, 320f, reticleRed: false, minConfidence: 0.65f));

        // 1st-person iron-sight partially occluded enemy right over center crosshair -> ACCEPT even at 0.58 conf!
        var ironSightCenter = new Prediction { Rectangle = new RectangleF(135f, 105f, 50f, 95f), Confidence = 0.58f };
        Assert.True(AimProcessingDecisions.ShouldAcceptWideCropPrediction(ironSightCenter, 320, 320f, reticleRed: false, minConfidence: 0.65f));
    }

    [Fact]
    public void ReversalDampFactor_ProgressivelyKillsFirstPersonPingPongAndResetsAfterCalm()
    {
        int streak = 0;
        long lastRev = 0;
        long t = System.Diagnostics.Stopwatch.Frequency * 10;
        long Ms(double ms) => (long)Math.Round(ms * System.Diagnostics.Stopwatch.Frequency / 1000.0);

        // No reversal -> full speed (1.0)
        Assert.Equal(1.0, InputLogic.MouseManager.ComputeReversalDampFactor(false, 15.0, 20.0, true, ref streak, ref lastRev, t));

        // 1st reversal at 110ms (70 FPS game latency) -> 0.55x
        double d1 = InputLogic.MouseManager.ComputeReversalDampFactor(true, 110.0, 20.0, true, ref streak, ref lastRev, t + Ms(110));
        Assert.Equal(0.55, d1, 3);

        // 2nd consecutive reversal 100ms later -> 0.38x
        double d2 = InputLogic.MouseManager.ComputeReversalDampFactor(true, 100.0, 15.0, true, ref streak, ref lastRev, t + Ms(210));
        Assert.Equal(0.38, d2, 3);

        // 3rd consecutive reversal -> 0.26x
        double d3 = InputLogic.MouseManager.ComputeReversalDampFactor(true, 90.0, 10.0, true, ref streak, ref lastRev, t + Ms(300));
        Assert.Equal(0.26, d3, 3);

        // After 300ms calm -> streak resets, 1st new reversal is back to 0.55x
        double dReset = InputLogic.MouseManager.ComputeReversalDampFactor(true, 50.0, 12.0, true, ref streak, ref lastRev, t + Ms(620));
        Assert.Equal(0.55, dReset, 3);
    }

    [Fact]
    public void RobRunFastCombatTracker_DetectsVehicleExitAndWeaponSwitchIncrementally()
    {
        string logPath = Path.Combine(_tempDir, "fast_player.log");
        File.WriteAllText(logPath,
            "[2026-12-22 00:02:27.000] [1]\n" +
            "[EOS] battle-abcd1234 - Successfully joined room.\n" +
            "[Info] Init state: 2\n" +
            "[Info] Item taken in hands: armor_plate_1\n");

        var tracker = new Korvus.Other.RobRunFastCombatTracker(logPath);
        var s1 = tracker.Poll(gameRunning: true);
        Assert.True(s1.InRoom);
        Assert.Equal(Korvus.Other.RobRunCharacterState.InVehicle, s1.CharacterState);
        Assert.True(s1.IsNonCombatState);
        Assert.Equal(Korvus.Other.RobRunHeldItemKind.Consumable, s1.CurrentItemKind);

        // Player jumps out of car and switches to CB45 SMG -> next 75ms poll must unpause immediately!
        File.AppendAllText(logPath,
            "[2026-12-22 00:02:28.050] [1]\n" +
            "[Info] Change state: 2 -> 0\n" +
            "[Info] Item switched: armor_plate_1 -> cb45_m3\n");

        var s2 = tracker.Poll(gameRunning: true);
        Assert.Equal(Korvus.Other.RobRunCharacterState.OnFoot, s2.CharacterState);
        Assert.False(s2.IsNonCombatState);
        Assert.Equal("cb45_m3", s2.CurrentItemInHands);
        Assert.Equal(Korvus.Other.RobRunHeldItemKind.AutomaticWeapon, s2.CurrentItemKind);
    }

    [Fact]
    public void EnemyReticleDetector_DetectsBlueAllyAndRedEnemyNameplates_AndRejectsBlueSky()
    {
        const int sz = 128;
        int plane = sz * sz;
        var box = new RectangleF(44f, 50f, 40f, 60f);

        float[] MakeFrame(float bgR, float bgG, float bgB)
        {
            var buf = new float[3 * plane];
            for (int i = 0; i < plane; i++)
            {
                buf[i] = bgR;
                buf[plane + i] = bgG;
                buf[plane * 2 + i] = bgB;
            }
            return buf;
        }

        void PaintTextStrip(float[] chw, float r, float g, float b)
        {
            // Simulated horizontal text glyphs (20px wide x 2px high) above box.Y = 50 -> y = 38..39
            for (int y = 38; y <= 39; y++)
            {
                for (int x = 52; x < 72; x += 2)
                {
                    int idx = (y * sz) + x;
                    chw[idx] = r;
                    chw[plane + idx] = g;
                    chw[plane * 2 + idx] = b;
                }
            }
        }

        // 1) Ally blue nameplate over dark indoor wall -> AllyBlue
        var allyFrame = MakeFrame(0.25f, 0.25f, 0.25f);
        PaintTextStrip(allyFrame, 0.26f, 0.50f, 0.78f);
        Assert.Equal(NameplateState.AllyBlue, EnemyReticleDetector.DetectAboveBoxNameplate(allyFrame, sz, box));

        // 2) Enemy red nameplate over bright ROB RUN blue sky (0.66, 0.79, 0.94) -> EnemyRed (sky must NOT trigger AllyBlue!)
        var enemySkyFrame = MakeFrame(0.66f, 0.79f, 0.94f);
        PaintTextStrip(enemySkyFrame, 0.81f, 0.29f, 0.34f);
        Assert.Equal(NameplateState.EnemyRed, EnemyReticleDetector.DetectAboveBoxNameplate(enemySkyFrame, sz, box));

        // 3) Plain ROB RUN blue sky with no text -> None
        var skyOnly = MakeFrame(0.66f, 0.79f, 0.94f);
        Assert.Equal(NameplateState.None, EnemyReticleDetector.DetectAboveBoxNameplate(skyOnly, sz, box));

        // 4) Solid deep-blue car/wall filling whole strip -> None (rejected by localized text density cap)
        var solidBlue = MakeFrame(0.15f, 0.45f, 0.80f);
        Assert.Equal(NameplateState.None, EnemyReticleDetector.DetectAboveBoxNameplate(solidBlue, sz, box));
    }

    [Fact]
    public void PhysicalLeftHold_IsNotSwallowedByInjectedSendInput_AndSuppressesSyntheticLeftUp()
    {
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_LBUTTONUP = 0x0202;
        const uint LLMHF_INJECTED = 0x00000001;

        try
        {
            InputLogic.InputBindingManager.ResetPhysicalMouseStateForTest();

            // Simulate a fallback injected token followed by an injected SendInput WM_LBUTTONDOWN.
            InputLogic.InputBindingManager.RegisterInjectedLeftClick(isDown: true);
            bool injectedHandledAsPhysical = InputLogic.InputBindingManager.ProcessMouseHookMessageForTest(WM_LBUTTONDOWN, LLMHF_INJECTED);
            Assert.False(injectedHandledAsPhysical);
            Assert.False(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);

            long seqAtAutoPress = InputLogic.InputBindingManager.PhysicalLeftEventSequence;
            Assert.False(InputLogic.MouseManager.ShouldSuppressSyntheticLeftUp(
                InputLogic.InputBindingManager.IsPhysicalLeftButtonDown,
                seqAtAutoPress,
                InputLogic.InputBindingManager.PhysicalLeftEventSequence));

            // User physically presses & holds LMB immediately after auto-fire engaged -> MUST NOT be swallowed!
            bool physicalDownHandled = InputLogic.InputBindingManager.ProcessMouseHookMessageForTest(WM_LBUTTONDOWN, 0);
            Assert.True(physicalDownHandled);
            Assert.True(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);

            // While user holds LMB, an injected WM_LBUTTONUP must never clear physical state,
            // and MouseManager must suppress synthetic LeftUp so the user's spray never freezes/stops.
            InputLogic.InputBindingManager.ProcessMouseHookMessageForTest(WM_LBUTTONUP, LLMHF_INJECTED);
            Assert.True(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);
            Assert.True(InputLogic.MouseManager.ShouldSuppressSyntheticLeftUp(
                InputLogic.InputBindingManager.IsPhysicalLeftButtonDown,
                seqAtAutoPress,
                InputLogic.InputBindingManager.PhysicalLeftEventSequence));

            // User physically releases LMB -> physical state clears cleanly, and stale auto-fire release is still suppressed.
            bool physicalUpHandled = InputLogic.InputBindingManager.ProcessMouseHookMessageForTest(WM_LBUTTONUP, 0);
            Assert.True(physicalUpHandled);
            Assert.False(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);
            Assert.True(InputLogic.MouseManager.ShouldSuppressSyntheticLeftUp(
                InputLogic.InputBindingManager.IsPhysicalLeftButtonDown,
                seqAtAutoPress,
                InputLogic.InputBindingManager.PhysicalLeftEventSequence));
        }
        finally
        {
            InputLogic.InputBindingManager.ResetPhysicalMouseStateForTest();
        }
    }

    [Fact]
    public void PhysicalLeftHold_SelfHealsIfHookMissesButtonUpOverElevatedWindow()
    {
        try
        {
            InputLogic.InputBindingManager.ResetPhysicalMouseStateForTest();
            InputLogic.InputBindingManager.SimulatePhysicalLeftButtonForTest(isDown: true);
            Assert.True(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);

            // While OS confirms LMB is still down, reconciliation preserves physical hold.
            Assert.True(InputLogic.InputBindingManager.ReconcilePhysicalLeftButton(osLeftCurrentlyDown: true, minAgeMs: 0.0));
            Assert.True(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);

            // When OS reports LMB is UP past the grace window, physical state self-heals to false.
            Assert.False(InputLogic.InputBindingManager.ReconcilePhysicalLeftButton(osLeftCurrentlyDown: false, minAgeMs: 0.0));
            Assert.False(InputLogic.InputBindingManager.IsPhysicalLeftButtonDown);
        }
        finally
        {
            InputLogic.InputBindingManager.ResetPhysicalMouseStateForTest();
        }
    }

    [Fact]
    public void TargetLockSelector_SwitchesImmediatelyToRedReticleEnemyWhenForced()
    {
        var selector = new TargetLockSelector();
        var distantEnemy = new Prediction
        {
            Rectangle = new RectangleF(20f, 100f, 30f, 60f),
            Confidence = 0.85f,
            ScreenCenterX = 535f,
            ScreenCenterY = 530f
        };
        var closeRedDotEnemy = new Prediction
        {
            Rectangle = new RectangleF(100f, 40f, 120f, 240f),
            Confidence = 0.78f,
            ScreenCenterX = 660f,
            ScreenCenterY = 560f
        };

        long t0 = 1_000_000L;
        var first = selector.SelectTargetAt(distantEnemy, new[] { distantEnemy }, t0);
        Assert.NotNull(first);
        Assert.Equal(535f, first!.Value.ScreenCenterX);

        // Next frame: close enemy appears directly under the red dot -> forcePreferBestCandidate must switch immediately!
        long t1 = t0 + (System.Diagnostics.Stopwatch.Frequency / 60);
        var switched = selector.SelectTargetAt(
            closeRedDotEnemy,
            new[] { distantEnemy, closeRedDotEnemy },
            t1,
            forcePreferBestCandidate: true);

        Assert.NotNull(switched);
        Assert.Equal(660f, switched!.Value.ScreenCenterX);
    }

    [Fact]
    public void AdjustYRatioForClippedCloseTarget_DoesNotAlterUnclippedWideCropBoxes()
    {
        // Unscaled Wide-Crop full body extending beyond 320px local bounds
        var wideRect = new RectangleF(60f, -30f, 160f, 380f);
        float normalClipped = AimProcessingDecisions.AdjustYRatioForClippedCloseTarget(0.18f, wideRect, 320, isWideCrop: false);
        float wideUnclipped = AimProcessingDecisions.AdjustYRatioForClippedCloseTarget(0.18f, wideRect, 320, isWideCrop: true);

        Assert.Equal(0.25f, normalClipped, 3);
        Assert.Equal(0.18f, wideUnclipped, 3);
    }

    [Fact]
    public void RobRunFastCombatTracker_HandlesMainMenuCurrent1AndReadyConfirmedCurrent3()
    {
        string logPath = Path.Combine(_tempDir, "menu_loading.log");
        File.WriteAllText(logPath,
            "[2026-12-22 00:02:00.000] [1]\n" +
            "[Loading] LoadingScreenUpdater StartLoading. Current = 1.\n" +
            "[Loading] LoadingScreenUpdater Done. Current = 1.\n");

        var tracker = new Korvus.Other.RobRunFastCombatTracker(logPath);
        var sMenu = tracker.Poll(gameRunning: true);
        Assert.Equal(Korvus.Other.RobRunGameState.InMenu, sMenu.GameState);
        Assert.True(sMenu.ShouldAutoPauseAim);

        File.AppendAllText(logPath,
            "[Loading] LoadingScreenUpdater StartLoading. Current = 3(12345).\n" +
            "[Network] ConnectUpdater.PeerAuthorize started id=battle destination=abcd1234\n" +
            "[Loading] LoadingScreenUpdater Ready Confirmed. Current = 3(12345).\n");

        var sMap = tracker.Poll(gameRunning: true);
        Assert.True(sMap.InRoom);
        Assert.Equal(Korvus.Other.RobRunGameState.InMap, sMap.GameState);
        Assert.False(sMap.ShouldAutoPauseAim);
    }
}
