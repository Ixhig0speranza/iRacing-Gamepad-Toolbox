using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Profiles;

/// <summary>
/// Clean-room original preset library including the 3 flagship feel profiles
/// (iRacing Native, LMU Style, Forza Motorsport 8 Style) plus 4 race-class presets.
/// All presets use strictly manual input conditioning (zero automated countersteer).
/// </summary>
public static class BuiltInProfiles
{
    public static IReadOnlyList<AppProfile> CreateAll() =>
    [
        CreateIRacingNative(),
        CreateSoftLinear(),
        CreateForwardRimSteering(),
        CreateLmuStyle(),
        CreateForza8Style(),
        CreateGt3Abs(),
        CreateFormulaNoAbs(),
        CreateOvalNascar()
    ];

    public const string DefaultProfileId = "iracing-native";
    public const float DefaultSteeringMaxOutputX = 0.72f;

    public static bool IsBuiltInId(string profileId) =>
        !string.IsNullOrWhiteSpace(profileId) &&
        CreateAll().Any(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));

    public static bool IsProtectedDefaultId(string? profileId) =>
        !string.IsNullOrWhiteSpace(profileId) &&
        string.Equals(profileId, DefaultProfileId, StringComparison.OrdinalIgnoreCase);

    public static StickTuningConfig CreateForwardRimLeftStickTuning() => new()
    {
        InnerDeadzone = 0.02f,
        OuterSaturation = 0.98f,
        DeadzoneMode = DeadzoneMode.Axial,
        AntiDeadzone = 0f,
        Smoothing = 0.14f,
        SensitivityScaleX = 1.0f,
        SensitivityScaleY = 1.0f,
        MaxOutputX = DefaultSteeringMaxOutputX,
        SpeedSensitivity = 0.42f,
        SpeedSensitivityReferenceKph = 240f,
        SteeringRateLimit = 4.2f,
        SteeringReturnRateMultiplier = 0.78f,
        Curve = new AxisCurveSettings
        {
            Mode = CurveMode.CustomPchip,
            Gamma = 1.0,
            SCurveStrength = 0.35,
            ControlPoints =
            [
                new CurvePoint(0.000, 0.000),
                new CurvePoint(0.102, 0.015),
                new CurvePoint(0.294, 0.049),
                new CurvePoint(0.544, 0.154),
                new CurvePoint(0.717, 0.342),
                new CurvePoint(0.887, 0.688),
                new CurvePoint(1.000, 1.000)
            ]
        }
    };

    public static AppProfile CreateForwardRimSteering() => new()
    {
        Id = "forward-rim-steer",
        Name = "前顶摇杆设置",
        Description = "专为左摇杆前顶贴边推转向调校：前中段超细腻 7 点 PCHIP 曲线（0~55% 极精密控角，70~100% 顺滑衔接满舵）+ 车速敏感转向衰减与完整四马达力反馈。",
        CarMatchKeywords = [],
        Input = CreateLmuStyle().Input with
        {
            EnableVirtualRemapper = false,
            LeftStick = CreateForwardRimLeftStickTuning()
        },
        Triggers = CreateGt3Abs().Triggers,
        Body = new BodyRumbleConfig()
    };

    public static StickTuningConfig CreateLmuLeftStickTuning() => new()
    {
        InnerDeadzone = 0.035f,
        OuterSaturation = 0.98f,
        DeadzoneMode = DeadzoneMode.Axial,
        AntiDeadzone = 0f,
        Smoothing = 0.14f,
        SensitivityScaleX = 1.0f,
        SensitivityScaleY = 1.0f,
        MaxOutputX = DefaultSteeringMaxOutputX,
        SpeedSensitivity = 0.42f,
        SpeedSensitivityReferenceKph = 240f,
        SteeringRateLimit = 4.2f,
        SteeringReturnRateMultiplier = 0.78f,
        Curve = new AxisCurveSettings
        {
            Mode = CurveMode.CustomPchip,
            Gamma = 1.0,
            SCurveStrength = 0.35,
            ControlPoints =
            [
                new CurvePoint(0.000, 0.000),
                new CurvePoint(0.253, 0.116),
                new CurvePoint(0.562, 0.346),
                new CurvePoint(0.804, 0.696),
                new CurvePoint(1.000, 1.000)
            ]
        }
    };

    public static AppProfile CreateSoftLinear() => new()
    {
        Id = "dse-soft-linear",
        Name = "柔和线性设置",
        Description = "柔和耐跑、极轻扳机阻尼：L2/R2 前段零阻尼且动态变重极微，不干扰循迹刹车与出弯半油门线性控制；机身采用对称柔和增益，保留细腻清晰的推头/甩尾与路肩纹理。",
        CarMatchKeywords = [],
        Input = new InputRemapperConfig
        {
            EnableVirtualRemapper = false,
            TargetPollRateHz = 250,
            LeftStick = new StickTuningConfig
            {
                InnerDeadzone = 0.02f,
                OuterSaturation = 0.99f,
                DeadzoneMode = DeadzoneMode.Radial,
                MaxOutputX = DefaultSteeringMaxOutputX,
                SpeedSensitivity = 0.0f,
                SteeringRateLimit = 0.0f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.Linear,
                    ControlPoints =
                    [
                        new CurvePoint(0.0, 0.0),
                        new CurvePoint(0.25, 0.25),
                        new CurvePoint(0.50, 0.50),
                        new CurvePoint(0.75, 0.75),
                        new CurvePoint(1.0, 1.0)
                    ]
                }
            },
            RightStick = new StickTuningConfig { InnerDeadzone = 0.05f, OuterSaturation = 0.98f },
            LeftTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.99f },
            RightTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.99f }
        },
        Triggers = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 0.72f,
            PureVibrationMode = false,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Gain = 0.75f, Threshold = 0.06f, MinFrequencyHz = 14f, MaxFrequencyHz = 22f },
                NonAbsLockup = new TriggerVibrationEffectConfig { Gain = 0.78f, Threshold = 0.12f, MinFrequencyHz = 12f, MaxFrequencyHz = 20f },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Gain = 0.55f, Threshold = 0.16f, MinFrequencyHz = 14f, MaxFrequencyHz = 24f },
                ProgressiveDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.08f, StartPosition = 0.22f, DynamicStiffening = 0.16f }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                TractionControl = new TriggerVibrationEffectConfig { Gain = 0.72f, Threshold = 0.06f, MinFrequencyHz = 18f, MaxFrequencyHz = 30f },
                Wheelspin = new TriggerVibrationEffectConfig { Gain = 0.70f, Threshold = 0.14f, MinFrequencyHz = 16f, MaxFrequencyHz = 28f },
                PowerOversteer = new TriggerVibrationEffectConfig { Gain = 0.75f, Threshold = 0.18f, MinFrequencyHz = 18f, MaxFrequencyHz = 30f },
                GearShiftKick = new TriggerVibrationEffectConfig { Gain = 0.65f, PulseDurationMs = 65f, MinFrequencyHz = 22f, MaxFrequencyHz = 22f },
                RedlineCue = new TriggerVibrationEffectConfig { Gain = 0.45f, Threshold = 0.88f, MinFrequencyHz = 28f, MaxFrequencyHz = 36f },
                ThrottleDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.05f, StartPosition = 0.30f, DynamicStiffening = 0.12f }
            }
        },
        Body = new BodyRumbleConfig
        {
            MasterEnabled = true,
            MasterGain = 0.82f,
            LeftLowMotorGain = 1.00f,
            RightHighMotorGain = 1.00f,
            ResponseGamma = 1.05f,
            SmoothingTimeMs = 22f,
            LowSpeedMuteKph = 4.0f,
            RoadDetailGain = 0.85f,
            EnableLeftRightSpatialPan = true,
            TireSlipPanStrength = 0.90f,
            KerbImpactPanStrength = 0.90f,
            AsymmetricMotorCompensation = 1.00f,
            GripTension = new BodyEffectConfig { Gain = 0.85f, HighLowBalance = 0.30f },
            Understeer = new BodyEffectConfig { Gain = 1.10f, HighLowBalance = 0.75f },
            Oversteer = new BodyEffectConfig { Gain = 1.15f, HighLowBalance = 0.45f },
            BrakeLockupAbs = new BodyEffectConfig { Gain = 0.35f, HighLowBalance = 0.50f },
            Wheelspin = new BodyEffectConfig { Gain = 0.75f, HighLowBalance = 0.75f },
            TireScrub = new BodyEffectConfig { Gain = 0.62f, HighLowBalance = 0.38f },
            KerbAndOffTrack = new BodyEffectConfig { Gain = 1.40f, HighLowBalance = 0.52f },
            SuspensionImpact = new BodyEffectConfig { Gain = 1.45f, HighLowBalance = 0.20f },
            EngineRpm = new BodyEffectConfig { Enabled = false, Gain = 0.18f, HighLowBalance = 0.45f },
            BrakePitchLoad = new BodyEffectConfig { Gain = 0.48f, HighLowBalance = 0.25f }
        }
    };

    public static AppProfile CreateIRacingNative() => new()
    {
        Id = "iracing-native",
        Name = "默认设置",
        Description = "1:1 纯线性摇杆、零速度衰减、均衡 100% 原味力反馈，适合校准转向与从零自由微调。",
        CarMatchKeywords = [],
        Input = new InputRemapperConfig
        {
            EnableVirtualRemapper = false,
            TargetPollRateHz = 250,
            LeftStick = new StickTuningConfig
            {
                InnerDeadzone = 0.02f,
                OuterSaturation = 0.99f,
                DeadzoneMode = DeadzoneMode.Radial,
                MaxOutputX = DefaultSteeringMaxOutputX,
                SpeedSensitivity = 0.0f,
                SteeringRateLimit = 0.0f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.Linear,
                    ControlPoints =
                    [
                        new CurvePoint(0.0, 0.0),
                        new CurvePoint(0.25, 0.25),
                        new CurvePoint(0.50, 0.50),
                        new CurvePoint(0.75, 0.75),
                        new CurvePoint(1.0, 1.0)
                    ]
                }
            },
            RightStick = new StickTuningConfig { InnerDeadzone = 0.05f, OuterSaturation = 0.98f },
            LeftTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.99f },
            RightTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.99f }
        },
        Triggers = new TriggerHapticsConfig(),
        Body = new BodyRumbleConfig()
    };

    public static AppProfile CreateLmuStyle() => new()
    {
        Id = "lmu-style",
        Name = "LMU设置",
        Description = "耐力赛轴向独立死区 + 5 点顺滑控角 PCHIP 曲线 + 72% 最大转向上限与车速衰减，零自动反打，突出路肩、推头/甩尾与清晰刹车反馈。",
        CarMatchKeywords = ["lmdh", "lmh", "lmp2", "lmp3", "gte", "499p", "cadillacvseries", "porsche963", "acuraarx", "bmw m hybrid"],
        Input = new InputRemapperConfig
        {
            EnableVirtualRemapper = false,
            TargetPollRateHz = 250,
            LeftStick = CreateLmuLeftStickTuning(),
            RightStick = new StickTuningConfig { InnerDeadzone = 0.05f, OuterSaturation = 0.98f },
            LeftTrigger = new TriggerAxisTuningConfig
            {
                InnerDeadzone = 0.01f,
                OuterSaturation = 0.98f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.CustomPchip,
                    ControlPoints =
                    [
                        new CurvePoint(0.00, 0.00),
                        new CurvePoint(0.30, 0.22),
                        new CurvePoint(0.65, 0.62),
                        new CurvePoint(1.00, 1.00)
                    ]
                }
            },
            RightTrigger = new TriggerAxisTuningConfig
            {
                InnerDeadzone = 0.01f,
                OuterSaturation = 0.98f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.CustomPchip,
                    ControlPoints =
                    [
                        new CurvePoint(0.00, 0.00),
                        new CurvePoint(0.35, 0.26),
                        new CurvePoint(0.70, 0.66),
                        new CurvePoint(1.00, 1.00)
                    ]
                }
            }
        },
        Triggers = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 1.08f,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Gain = 1.15f, Threshold = 0.05f, MinFrequencyHz = 12f, MaxFrequencyHz = 22f },
                NonAbsLockup = new TriggerVibrationEffectConfig { Gain = 1.30f, Threshold = 0.10f, MinFrequencyHz = 10f, MaxFrequencyHz = 20f },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Gain = 0.95f, Threshold = 0.10f, MinFrequencyHz = 14f, MaxFrequencyHz = 26f },
                ProgressiveDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.34f, StartPosition = 0.07f, DynamicStiffening = 0.78f }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                TractionControl = new TriggerVibrationEffectConfig { Gain = 1.15f, Threshold = 0.04f, MinFrequencyHz = 18f, MaxFrequencyHz = 34f },
                Wheelspin = new TriggerVibrationEffectConfig { Gain = 1.10f, Threshold = 0.10f, MinFrequencyHz = 14f, MaxFrequencyHz = 30f },
                PowerOversteer = new TriggerVibrationEffectConfig { Gain = 1.20f, Threshold = 0.15f, MinFrequencyHz = 20f, MaxFrequencyHz = 36f },
                GearShiftKick = new TriggerVibrationEffectConfig { Gain = 1.05f, PulseDurationMs = 90f, MinFrequencyHz = 24f, MaxFrequencyHz = 24f },
                RedlineCue = new TriggerVibrationEffectConfig { Gain = 0.70f, Threshold = 0.88f, MinFrequencyHz = 32f, MaxFrequencyHz = 40f },
                ThrottleDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.18f, StartPosition = 0.12f, DynamicStiffening = 0.55f }
            }
        },
        Body = new BodyRumbleConfig
        {
            MasterEnabled = true,
            MasterGain = 0.96f,
            LeftLowMotorGain = 1.0f,
            RightHighMotorGain = 1.25f,
            ResponseGamma = 1.0f,
            SmoothingTimeMs = 22f,
            EnableLeftRightSpatialPan = true,
            TireSlipPanStrength = 0.95f,
            KerbImpactPanStrength = 0.92f,
            AsymmetricMotorCompensation = 1.15f,
            GripTension = new BodyEffectConfig { Gain = 0.85f, HighLowBalance = 0.25f },
            Understeer = new BodyEffectConfig { Gain = 1.30f, HighLowBalance = 0.80f },
            Oversteer = new BodyEffectConfig { Gain = 1.40f, HighLowBalance = 0.45f },
            BrakeLockupAbs = new BodyEffectConfig { Gain = 0.35f, HighLowBalance = 0.50f },
            Wheelspin = new BodyEffectConfig { Gain = 0.75f, HighLowBalance = 0.80f },
            TireScrub = new BodyEffectConfig { Gain = 0.58f, HighLowBalance = 0.35f },
            KerbAndOffTrack = new BodyEffectConfig { Gain = 1.90f, HighLowBalance = 0.55f },
            SuspensionImpact = new BodyEffectConfig { Gain = 2.00f, HighLowBalance = 0.15f },
            EngineRpm = new BodyEffectConfig { Enabled = false, Gain = 0.20f, HighLowBalance = 0.45f },
            BrakePitchLoad = new BodyEffectConfig { Gain = 0.60f, HighLowBalance = 0.20f }
        }
    };

    public static AppProfile CreateForza8Style() => new()
    {
        Id = "forza8-style",
        Name = "极限竞速8设置",
        Description = "极低死区 + 饱满跟手微 S 曲线 + 温和转向速率过渡，无自动反打，力反馈主打 Forza 标志性低阈值渐进扳机脉冲与顺滑左右路肩体感。",
        CarMatchKeywords = [],
        Input = new InputRemapperConfig
        {
            EnableVirtualRemapper = false,
            TargetPollRateHz = 250,
            LeftStick = new StickTuningConfig
            {
                InnerDeadzone = 0.015f,
                OuterSaturation = 0.98f,
                DeadzoneMode = DeadzoneMode.Radial,
                Smoothing = 0.10f,
                MaxOutputX = DefaultSteeringMaxOutputX,
                SpeedSensitivity = 0.26f,
                SpeedSensitivityReferenceKph = 230f,
                SteeringRateLimit = 5.5f,
                SteeringReturnRateMultiplier = 1.05f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.CustomPchip,
                    Gamma = 1.18,
                    SCurveStrength = 0.30,
                    ControlPoints =
                    [
                        new CurvePoint(0.00, 0.00),
                        new CurvePoint(0.20, 0.15),
                        new CurvePoint(0.50, 0.46),
                        new CurvePoint(0.80, 0.79),
                        new CurvePoint(1.00, 1.00)
                    ]
                }
            },
            RightStick = new StickTuningConfig { InnerDeadzone = 0.04f, OuterSaturation = 0.98f },
            LeftTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.96f },
            RightTrigger = new TriggerAxisTuningConfig { InnerDeadzone = 0.01f, OuterSaturation = 0.98f }
        },
        Triggers = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 1.15f,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Gain = 1.25f, Threshold = 0.03f, MinFrequencyHz = 12f, MaxFrequencyHz = 22f },
                NonAbsLockup = new TriggerVibrationEffectConfig { Gain = 1.25f, Threshold = 0.09f, MinFrequencyHz = 10f, MaxFrequencyHz = 20f },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Gain = 0.75f, Threshold = 0.14f, MinFrequencyHz = 14f, MaxFrequencyHz = 26f },
                ProgressiveDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.20f, StartPosition = 0.10f, DynamicStiffening = 0.50f }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                TractionControl = new TriggerVibrationEffectConfig { Gain = 1.20f, Threshold = 0.03f, MinFrequencyHz = 16f, MaxFrequencyHz = 34f },
                Wheelspin = new TriggerVibrationEffectConfig { Gain = 1.25f, Threshold = 0.07f, MinFrequencyHz = 15f, MaxFrequencyHz = 34f },
                PowerOversteer = new TriggerVibrationEffectConfig { Gain = 1.18f, Threshold = 0.12f, MinFrequencyHz = 18f, MaxFrequencyHz = 35f },
                GearShiftKick = new TriggerVibrationEffectConfig { Gain = 0.80f, PulseDurationMs = 70f, MinFrequencyHz = 22f, MaxFrequencyHz = 22f },
                RedlineCue = new TriggerVibrationEffectConfig { Gain = 0.55f, Threshold = 0.85f, MinFrequencyHz = 28f, MaxFrequencyHz = 38f },
                ThrottleDamping = new TriggerDampingConfig { Enabled = true, BaseStrength = 0.12f, StartPosition = 0.15f, DynamicStiffening = 0.35f }
            }
        },
        Body = new BodyRumbleConfig
        {
            MasterEnabled = true,
            MasterGain = 0.88f,
            LeftLowMotorGain = 1.0f,
            RightHighMotorGain = 1.25f,
            ResponseGamma = 1.0f,
            SmoothingTimeMs = 24f,
            EnableLeftRightSpatialPan = true,
            TireSlipPanStrength = 0.95f,
            KerbImpactPanStrength = 0.92f,
            AsymmetricMotorCompensation = 1.15f,
            GripTension = new BodyEffectConfig { Gain = 0.80f, HighLowBalance = 0.25f },
            Understeer = new BodyEffectConfig { Gain = 1.25f, HighLowBalance = 0.80f },
            Oversteer = new BodyEffectConfig { Gain = 1.35f, HighLowBalance = 0.45f },
            BrakeLockupAbs = new BodyEffectConfig { Gain = 0.35f, HighLowBalance = 0.50f },
            Wheelspin = new BodyEffectConfig { Gain = 0.75f, HighLowBalance = 0.80f },
            TireScrub = new BodyEffectConfig { Gain = 0.52f, HighLowBalance = 0.35f },
            KerbAndOffTrack = new BodyEffectConfig { Gain = 1.80f, HighLowBalance = 0.55f },
            SuspensionImpact = new BodyEffectConfig { Gain = 1.95f, HighLowBalance = 0.15f },
            EngineRpm = new BodyEffectConfig { Enabled = false, Gain = 0.18f, HighLowBalance = 0.45f },
            BrakePitchLoad = new BodyEffectConfig { Gain = 0.55f, HighLowBalance = 0.20f }
        }
    };

    public static AppProfile CreateGt3Abs() => new()
    {
        Id = "gt3-abs",
        Name = "GT3设置",
        Description = "针对 GT3/GT4/MX-5 调校：强 ABS 与 TC 反馈，扎实刹车渐进阻尼与清晰入弯极限。",
        CarMatchKeywords = ["gt3", "gt4", "mx5", "gr86", "ferrari296", "bmwm4", "porsche992r", "mercedesamg", "audir8", "mclaren", "lamborghini", "mustanggt3", "corvettez06gt3"],
        Input = CreateLmuStyle().Input with { EnableVirtualRemapper = false },
        Triggers = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 1.05f,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Gain = 1.20f, Threshold = 0.04f, MinFrequencyHz = 12f, MaxFrequencyHz = 22f },
                NonAbsLockup = new TriggerVibrationEffectConfig { Enabled = false },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Gain = 0.85f, MinFrequencyHz = 14f, MaxFrequencyHz = 26f },
                ProgressiveDamping = new TriggerDampingConfig { BaseStrength = 0.30f, StartPosition = 0.08f, DynamicStiffening = 0.68f }
            }
        },
        Body = new BodyRumbleConfig()
    };

    public static AppProfile CreateFormulaNoAbs() => new()
    {
        Id = "formula-noabs",
        Name = "方程式设置",
        Description = "针对 F4/F3/SF23/保时捷杯调校：强化非 ABS 刹车抱死抖动与高抓地高速稳定性。",
        CarMatchKeywords = ["formula", "f4", "f3", "sf23", "sfl", "dallara", "ir04", "ir18", "skipbarber", "vee", "ff1600", "porsche992cup", "911cup", "porsche cup"],
        Input = CreateLmuStyle().Input with { EnableVirtualRemapper = false },
        Triggers = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            MasterGain = 1.12f,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Enabled = false },
                NonAbsLockup = new TriggerVibrationEffectConfig { Gain = 1.45f, Threshold = 0.10f, MinFrequencyHz = 10f, MaxFrequencyHz = 20f },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Gain = 0.90f, MinFrequencyHz = 14f, MaxFrequencyHz = 26f },
                ProgressiveDamping = new TriggerDampingConfig { BaseStrength = 0.36f, StartPosition = 0.06f, DynamicStiffening = 0.85f }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                TractionControl = new TriggerVibrationEffectConfig { Enabled = false },
                Wheelspin = new TriggerVibrationEffectConfig { Gain = 1.35f, Threshold = 0.08f, MinFrequencyHz = 16f, MaxFrequencyHz = 34f },
                PowerOversteer = new TriggerVibrationEffectConfig { Gain = 1.30f, Threshold = 0.14f, MinFrequencyHz = 20f, MaxFrequencyHz = 36f },
                GearShiftKick = new TriggerVibrationEffectConfig { Gain = 1.10f, PulseDurationMs = 75f },
                RedlineCue = new TriggerVibrationEffectConfig { Gain = 0.85f, Threshold = 0.85f, MinFrequencyHz = 32f, MaxFrequencyHz = 40f },
                ThrottleDamping = new TriggerDampingConfig { BaseStrength = 0.15f, StartPosition = 0.12f, DynamicStiffening = 0.50f }
            }
        },
        Body = new BodyRumbleConfig
        {
            MasterGain = 0.95f,
            TireSlipPanStrength = 0.90f,
            KerbImpactPanStrength = 0.85f,
            BrakeLockupAbs = new BodyEffectConfig { Gain = 0.85f, HighLowBalance = 0.50f },
            Oversteer = new BodyEffectConfig { Gain = 1.45f, HighLowBalance = 0.40f }
        }
    };

    public static AppProfile CreateOvalNascar() => new()
    {
        Id = "oval-nascar",
        Name = "纳斯卡设置",
        Description = "针对椭圆赛道高速长弯调校：极细腻中心微调转向 + 强化前轮推头磨胎与持续侧向抓地张力。",
        CarMatchKeywords = ["stockcar", "nascar", "arca", "truck", "xfinity", "nextgen", "latemodel", "streetstock", "legends"],
        Input = new InputRemapperConfig
        {
            EnableVirtualRemapper = false,
            LeftStick = new StickTuningConfig
            {
                InnerDeadzone = 0.015f,
                OuterSaturation = 0.99f,
                MaxOutputX = DefaultSteeringMaxOutputX,
                SpeedSensitivity = 0.50f,
                SpeedSensitivityReferenceKph = 290f,
                SteeringRateLimit = 3.6f,
                Curve = new AxisCurveSettings
                {
                    Mode = CurveMode.CustomPchip,
                    ControlPoints =
                    [
                        new CurvePoint(0.00, 0.00),
                        new CurvePoint(0.30, 0.14),
                        new CurvePoint(0.60, 0.40),
                        new CurvePoint(0.85, 0.74),
                        new CurvePoint(1.00, 1.00)
                    ]
                }
            }
        },
        Triggers = new TriggerHapticsConfig
        {
            MasterGain = 0.95f,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                ProgressiveDamping = new TriggerDampingConfig { BaseStrength = 0.22f, DynamicStiffening = 0.50f }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                Wheelspin = new TriggerVibrationEffectConfig { Gain = 1.25f, Threshold = 0.09f },
                ThrottleDamping = new TriggerDampingConfig { BaseStrength = 0.20f, DynamicStiffening = 0.65f }
            }
        },
        Body = new BodyRumbleConfig
        {
            MasterGain = 0.92f,
            TireSlipPanStrength = 0.90f,
            KerbImpactPanStrength = 0.85f,
            GripTension = new BodyEffectConfig { Gain = 1.15f, HighLowBalance = 0.20f },
            TireScrub = new BodyEffectConfig { Gain = 0.90f, HighLowBalance = 0.30f },
            Understeer = new BodyEffectConfig { Gain = 1.40f, HighLowBalance = 0.80f },
            Oversteer = new BodyEffectConfig { Gain = 1.35f, HighLowBalance = 0.40f }
        }
    };
}
