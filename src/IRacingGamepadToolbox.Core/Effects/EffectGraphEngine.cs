using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Effects;

public readonly record struct EffectEvaluationResult(
    HapticFrame Frame,
    IReadOnlyDictionary<string, float> NodeMeters);

internal enum OscillatorWaveShape
{
    Pulse = 0, // |sin(2πφ)|      — deep rhythmic throb (rear oversteer, ABS/lockup, scrub)
    Buzz = 1,  // |sin(2πφ)|^2.5  — crisp high-contrast chatter (front understeer, kerb, spin, engine)
    Soft = 2   // |sin(2πφ)|^1.5
}

/// <summary>
/// Phase-integrating tactile waveform oscillator (zero phase discontinuities when frequency varies).
/// Initialized at phase = 0.25 so newly triggered events attack cleanly at full peak.
/// </summary>
internal sealed class PhaseOscillator
{
    private float _phase = 0.25f;

    public float Sample(float dt, float freqHz, OscillatorWaveShape shape)
    {
        float s = MathF.Abs(MathF.Sin(_phase * MathF.Tau));
        _phase = (_phase + (dt * Math.Clamp(freqHz, 1f, 80f))) % 1.0f;

        return shape switch
        {
            OscillatorWaveShape.Buzz => MathF.Pow(s, 2.5f),
            OscillatorWaveShape.Soft => MathF.Pow(s, 1.5f),
            _ => s
        };
    }

    public void Reset() => _phase = 0.25f;
}

/// <summary>
/// Pluggable 20-node haptic Effect Graph engine (4 L2 + 6 R2 + 10 Body).
/// Uses phase-continuous oscillators, per-channel attack/release envelopes, clean deadzone + gamma
/// mastering, asymmetric motor smoothing, left/right spatial panning, and pure-vibration mode.
/// </summary>
public sealed class EffectGraphEngine
{
    private volatile TriggerHapticsConfig _triggerCfg;
    private volatile BodyRumbleConfig _bodyCfg;

    private readonly List<IEffectNode> _nodes = [];
    private readonly PhaseOscillator _oscFrontSlide = new();
    private readonly PhaseOscillator _oscRearSlide = new();
    private readonly PhaseOscillator _oscLockup = new();
    private readonly PhaseOscillator _oscSpin = new();
    private readonly PhaseOscillator _oscScrub = new();
    private readonly PhaseOscillator _oscKerb = new();
    private readonly PhaseOscillator _oscEngine = new();
    private readonly XboxOneTriggerShaper _xboxTriggerShaper = new();

    private float _smoothedBodyLow;
    private float _smoothedBodyHigh;
    private double _kerbToothPhase = 0.95;
    private float _kerbToothEnv;

    // One-shot GUI test pulse (per-node or direct hardware channel)
    private string? _activeTestNodeId;
    private float _testRemainingSec;
    private float _testAmplitude = 0.75f;

    public IReadOnlyList<IEffectNode> Nodes => _nodes;

    public EffectGraphEngine(TriggerHapticsConfig? triggerConfig = null, BodyRumbleConfig? bodyConfig = null)
    {
        _triggerCfg = triggerConfig ?? new TriggerHapticsConfig();
        _bodyCfg = bodyConfig ?? new BodyRumbleConfig();

        BuildDefaultGraph();
    }

    public void UpdateConfig(TriggerHapticsConfig triggerConfig, BodyRumbleConfig bodyConfig)
    {
        ArgumentNullException.ThrowIfNull(triggerConfig);
        ArgumentNullException.ThrowIfNull(bodyConfig);
        _triggerCfg = triggerConfig;
        _bodyCfg = bodyConfig;
    }

    public void TriggerNodeTest(string nodeId, float durationSeconds = 0.65f, float amplitude = 0.75f)
    {
        _activeTestNodeId = nodeId;
        _testRemainingSec = Math.Clamp(durationSeconds, 0.1f, 3.0f);
        _testAmplitude = Math.Clamp(amplitude, 0.1f, 1.0f);
    }

    public void Reset()
    {
        _smoothedBodyLow = 0f;
        _smoothedBodyHigh = 0f;
        _kerbToothPhase = 0.95;
        _kerbToothEnv = 0f;
        _activeTestNodeId = null;
        _testRemainingSec = 0f;

        _oscFrontSlide.Reset();
        _oscRearSlide.Reset();
        _oscLockup.Reset();
        _oscSpin.Reset();
        _oscScrub.Reset();
        _oscKerb.Reset();
        _oscEngine.Reset();
        _xboxTriggerShaper.Reset();

        foreach (var node in _nodes)
            node.Reset();
    }

    public EffectEvaluationResult Evaluate(in DynamicsState dynamics, double deltaSeconds)
    {
        float dt = (float)Math.Clamp(deltaSeconds, 1.0 / 360.0, 0.1);
        var tCfg = _triggerCfg;
        var bCfg = _bodyCfg;

        var meters = new Dictionary<string, float>(_nodes.Count, StringComparer.Ordinal);

        // Handle active single-channel test pulse cleanly
        string? testNodeId = null;
        if (_testRemainingSec > 0f && _activeTestNodeId is not null)
        {
            testNodeId = _activeTestNodeId;
            _testRemainingSec = Math.Max(0f, _testRemainingSec - dt);
            if (_testRemainingSec <= 0f)
                _activeTestNodeId = null;
        }

        // Accumulators (linear additive body mixing preserves full dynamic headroom for impacts & slip!)
        float bodyLowSum = 0f;
        float bodyHighSum = 0f;

        TriggerResistanceCommand l2Res = new(TriggerResistanceMode.Off, 0f, 0f, 0f);
        TriggerVibrationCommand l2Vib = new(0f, 0f, 0.08f, 0.55f);
        int l2VibPriority = -1;

        TriggerResistanceCommand r2Res = new(TriggerResistanceMode.Off, 0f, 0f, 0f);
        TriggerVibrationCommand r2Vib = new(0f, 0f, 0.08f, 0.55f);
        int r2VibPriority = -1;

        bool lowSpeedMuted = dynamics.IsActive && bCfg.LowSpeedMuteKph > 0.1f && dynamics.SpeedKph < bCfg.LowSpeedMuteKph;

        foreach (var node in _nodes)
        {
            EffectOutput output;
            if (testNodeId is not null && string.Equals(node.Id, testNodeId, StringComparison.Ordinal))
            {
                output = CreateSyntheticTestOutput(node, _testAmplitude);
            }
            else if (lowSpeedMuted && node.Target == EffectTarget.BodyRumble && node.Id != EffectIds.BodyEngineRpm)
            {
                output = EffectOutput.Zero;
            }
            else
            {
                output = node.Evaluate(in dynamics, dt);
            }

            meters[node.Id] = output.MeterLevel;

            if (node.Target == EffectTarget.BodyRumble)
            {
                bodyLowSum = Math.Clamp(bodyLowSum + output.BodyLow, 0f, 1f);
                bodyHighSum = Math.Clamp(bodyHighSum + output.BodyHigh, 0f, 1f);
            }
            else if (node.Target == EffectTarget.LeftTrigger)
            {
                AccumulateTrigger(output, ref l2Res, ref l2Vib, ref l2VibPriority);
            }
            else if (node.Target == EffectTarget.RightTrigger)
            {
                AccumulateTrigger(output, ref r2Res, ref r2Vib, ref r2VibPriority);
            }
        }

        // Body mastering: post-mix spatial contrast gate prevents stacked cornering channels or
        // non-directional cues (brake pitch / engine) from muddying Left vs Right tire-slip isolation,
        // followed by master gain, L/R motor gain, clean deadzone, gamma shaping, and asymmetric smoothing.
        float finalLow = 0f;
        float finalHigh = 0f;
        if (bCfg.MasterEnabled || testNodeId?.StartsWith("body.", StringComparison.Ordinal) == true)
        {
            if (testNodeId is null && bCfg.EnableLeftRightSpatialPan && dynamics.IsActive)
            {
                float activeBias = 0f;
                float activePanStrength = 0f;

                bool kerbDominant = (dynamics.KerbEnergy > 0.15f && Math.Abs(dynamics.KerbSideBias) > 0.18f)
                                    || (dynamics.SuspensionImpact > 0.15f && Math.Abs(dynamics.ImpactSideBias) > 0.18f);
                if (kerbDominant)
                {
                    activeBias = Math.Abs(dynamics.KerbSideBias) >= Math.Abs(dynamics.ImpactSideBias)
                        ? dynamics.KerbSideBias
                        : dynamics.ImpactSideBias;
                    activePanStrength = Math.Clamp(bCfg.KerbImpactPanStrength, 0f, 1f);
                }
                else
                {
                    float slipActivity = Math.Max(
                        Math.Max(dynamics.Understeer, dynamics.Oversteer),
                        Math.Max(Math.Max(dynamics.TireTension, dynamics.TireScrub), dynamics.DrivenWheelspin));
                    float lockActivity = Math.Max(dynamics.AbsPulse, dynamics.NonAbsLockup);
                    if (slipActivity > 0.08f && Math.Abs(dynamics.TireSlipSideBias) > 0.14f)
                    {
                        activeBias = dynamics.TireSlipSideBias;
                        activePanStrength = Math.Clamp(bCfg.TireSlipPanStrength, 0f, 1f);
                    }
                    else if (lockActivity > 0.08f && Math.Abs(dynamics.LockupSideBias) > 0.18f)
                    {
                        activeBias = dynamics.LockupSideBias;
                        activePanStrength = Math.Clamp(bCfg.TireSlipPanStrength, 0f, 1f);
                    }
                }

                float absBias = Math.Abs(activeBias);
                if (activePanStrength > 0.05f && absBias > 0.14f)
                {
                    float suppress = Math.Clamp(activePanStrength * SmoothStep(0.14f, 0.78f, absBias) * 0.88f, 0f, 0.88f);
                    float oppositeKeep = 1f - suppress;
                    if (activeBias < 0f)
                        bodyHighSum *= oppositeKeep;
                    else
                        bodyLowSum *= oppositeKeep;
                }
            }

            float master = Math.Clamp(bCfg.MasterGain, 0f, 2f);
            float gamma = Math.Clamp(bCfg.ResponseGamma, 0.25f, 3.0f);
            float asymComp = bCfg.EnableLeftRightSpatialPan ? Math.Clamp(bCfg.AsymmetricMotorCompensation, 0.5f, 1.5f) : 1.0f;

            float shapedLow = ShapeMotorOutput(bodyLowSum * master * Math.Clamp(bCfg.LeftLowMotorGain, 0f, 2f), gamma);
            float shapedHigh = ShapeMotorOutput(bodyHighSum * master * Math.Clamp(bCfg.RightHighMotorGain, 0f, 2f) * asymComp, gamma);

            float smoothTau = Math.Clamp(bCfg.SmoothingTimeMs / 1000f, 0f, 0.25f);
            if (smoothTau <= 0.002f)
            {
                _smoothedBodyLow = shapedLow;
                _smoothedBodyHigh = shapedHigh;
            }
            else
            {
                float lowAttack = Math.Min(0.012f, smoothTau * 0.5f);
                float highAttack = Math.Min(0.010f, smoothTau * 0.4f);

                _smoothedBodyLow = UpdateAsymmetricEnvelope(_smoothedBodyLow, shapedLow, dt, lowAttack, smoothTau);
                _smoothedBodyHigh = UpdateAsymmetricEnvelope(_smoothedBodyHigh, shapedHigh, dt, highAttack, smoothTau);
            }

            finalLow = Math.Clamp(_smoothedBodyLow, 0f, 1f);
            finalHigh = Math.Clamp(_smoothedBodyHigh, 0f, 1f);
        }
        else
        {
            _smoothedBodyLow = 0f;
            _smoothedBodyHigh = 0f;
        }

        // Trigger mastering (DS5 adaptive trigger command + independent Xbox One impulse motor shaper)
        TriggerCommand leftTrigger = TriggerCommand.Released;
        TriggerCommand rightTrigger = TriggerCommand.Released;
        float leftXboxImpulse = 0f;
        float rightXboxImpulse = 0f;
        bool triggerActive = tCfg.MasterEnabled || testNodeId?.StartsWith("l2.", StringComparison.Ordinal) == true || testNodeId?.StartsWith("r2.", StringComparison.Ordinal) == true;
        if (triggerActive)
        {
            // Threshold-braking & pure-vibration brake-load cue for DS5 L2 (matches Xbox LT feel so L2 never stays silent
            // under hard braking right below ABS activation or when DS5 physical resistance is disabled!)
            if (testNodeId is null && dynamics.IsActive && l2Vib.Amplitude < 0.05f && dynamics.SpeedKph > 10f)
            {
                float edgeGain = Math.Max(
                    tCfg.LeftTrigger.AbsPulse.Enabled && tCfg.LeftTrigger.AbsPulse.Gain > 0.001f ? tCfg.LeftTrigger.AbsPulse.Gain : 0f,
                    tCfg.LeftTrigger.NonAbsLockup.Enabled && tCfg.LeftTrigger.NonAbsLockup.Gain > 0.001f ? tCfg.LeftTrigger.NonAbsLockup.Gain : 0f);
                if (edgeGain > 0.001f && dynamics.Brake > 0.65f && dynamics.GripUtilization > 0.89f)
                {
                    float edge = SmoothStep(0.89f, 0.99f, dynamics.GripUtilization);
                    float amp = Math.Clamp((0.36f + (0.48f * edge)) * Math.Clamp(edgeGain, 0f, 2f), 0f, 0.88f);
                    float hz = 12f + (8f * edge); // DualSense mechanical sweet spot (12-20 Hz)
                    l2Vib = new TriggerVibrationCommand(amp, hz, 0.0f, 0.55f);
                }
                else if (edgeGain > 0.001f && tCfg.PureVibrationMode && dynamics.Brake > 0.22f)
                {
                    float brakeRamp = SmoothStep(0.22f, 0.95f, dynamics.Brake);
                    float amp = Math.Clamp((0.24f + (0.42f * brakeRamp * Math.Max(0.45f, dynamics.BrakePitchLoad))) * Math.Clamp(edgeGain, 0f, 2f), 0f, 0.65f);
                    float hz = 12f + (10f * brakeRamp);
                    l2Vib = new TriggerVibrationCommand(amp, hz, 0.0f, 0.55f);
                }
            }

            float tGain = Math.Clamp(tCfg.MasterGain, 0f, 2.5f);
            leftTrigger = FinalizeTrigger(l2Res, l2Vib, tGain, tCfg.PureVibrationMode);
            rightTrigger = FinalizeTrigger(r2Res, r2Vib, tGain, tCfg.PureVibrationMode);

            bool isTriggerNodeTest = testNodeId?.StartsWith("l2.", StringComparison.Ordinal) == true
                                     || testNodeId?.StartsWith("r2.", StringComparison.Ordinal) == true;
            var leftFinalVib = leftTrigger.Vibration;
            var rightFinalVib = rightTrigger.Vibration;
            (leftXboxImpulse, rightXboxImpulse) = _xboxTriggerShaper.Evaluate(
                in dynamics,
                in leftFinalVib,
                in rightFinalVib,
                tCfg,
                dt,
                allowWhenIdle: isTriggerNodeTest);
        }
        else
        {
            _xboxTriggerShaper.Reset();
        }

        HdHapticsSnapshot hdSnapshot = BuildHdHapticsSnapshot(in dynamics, bCfg, lowSpeedMuted, testNodeId, _testAmplitude);

        return new EffectEvaluationResult(
            new HapticFrame(finalLow, finalHigh, leftTrigger, rightTrigger, leftXboxImpulse, rightXboxImpulse, hdSnapshot),
            meters);
    }

    private static HdHapticsSnapshot BuildHdHapticsSnapshot(
        in DynamicsState d,
        BodyRumbleConfig bCfg,
        bool lowSpeedMuted,
        string? testNodeId,
        float testAmplitude)
    {
        bool bodyAllowed = bCfg.MasterEnabled || testNodeId?.StartsWith("body.", StringComparison.Ordinal) == true;
        if (!bodyAllowed)
            return default;

        static float EvalChannel(BodyEffectConfig cfg, float rawSignal) =>
            cfg.Enabled && cfg.Gain > 0.001f ? Math.Clamp(rawSignal * Math.Clamp(cfg.Gain, 0f, 2f), 0f, 1f) : 0f;

        if (testNodeId is not null && testNodeId.StartsWith("body.", StringComparison.Ordinal))
        {
            float amp = Math.Clamp(testAmplitude, 0.15f, 1.0f);
            return new HdHapticsSnapshot(
                HasRichChannels: true,
                MasterGain: Math.Clamp(bCfg.MasterGain, 0.25f, 2f),
                LeftGripGain: Math.Clamp(bCfg.LeftLowMotorGain, 0.25f, 2f),
                RightGripGain: Math.Clamp(bCfg.RightHighMotorGain, 0.25f, 2f),
                SpeedKph: 140f,
                GripTension: testNodeId == EffectIds.BodyGripTension ? amp : 0f,
                Understeer: testNodeId == EffectIds.BodyUndersteer ? amp : 0f,
                Oversteer: testNodeId == EffectIds.BodyOversteer ? amp : 0f,
                TireScrub: testNodeId == EffectIds.BodyTireScrub ? amp : 0f,
                TireSlipBias: 0f,
                KerbEnergy: testNodeId == EffectIds.BodyKerbAndOffTrack ? amp : 0f,
                KerbPitchHz: 26f,
                KerbSideBias: 0f,
                OffTrackRoughness: 0f,
                SuspensionImpact: testNodeId == EffectIds.BodySuspensionImpact ? amp : 0f,
                ImpactSideBias: 0f,
                BrakeLockupAbs: testNodeId == EffectIds.BodyBrakeLockupAbs ? amp : 0f,
                AbsActive: true,
                LockupSideBias: 0f,
                Wheelspin: testNodeId == EffectIds.BodyWheelspin ? amp : 0f,
                ShiftKick: 0f,
                BrakePitchLoad: testNodeId == EffectIds.BodyBrakePitchLoad ? amp : 0f,
                EngineRpm: testNodeId == EffectIds.BodyEngineRpm ? amp : 0f,
                NormalizedRpm: 0.72f,
                EnableSpatialPan: false,
                TireSlipPanStrength: 0f,
                KerbImpactPanStrength: 0f);
        }

        if (!d.IsActive)
            return default;

        float gripRaw = d.TireTension > 0.001f ? d.TireTension : SmoothStep(0.70f, 0.98f, d.GripUtilization);
        float engineRaw = d.NormalizedRpm > 0.001f
            ? (0.15f + (0.85f * d.NormalizedRpm)) * (0.30f + (0.70f * d.Throttle))
            : 0f;

        if (lowSpeedMuted)
        {
            return new HdHapticsSnapshot(
                HasRichChannels: true,
                MasterGain: Math.Clamp(bCfg.MasterGain, 0f, 2f),
                LeftGripGain: Math.Clamp(bCfg.LeftLowMotorGain, 0f, 2f),
                RightGripGain: Math.Clamp(bCfg.RightHighMotorGain, 0f, 2f),
                SpeedKph: d.SpeedKph,
                GripTension: 0f,
                Understeer: 0f,
                Oversteer: 0f,
                TireScrub: 0f,
                TireSlipBias: 0f,
                KerbEnergy: 0f,
                KerbPitchHz: 0f,
                KerbSideBias: 0f,
                OffTrackRoughness: 0f,
                SuspensionImpact: 0f,
                ImpactSideBias: 0f,
                BrakeLockupAbs: 0f,
                AbsActive: false,
                LockupSideBias: 0f,
                Wheelspin: 0f,
                ShiftKick: 0f,
                BrakePitchLoad: 0f,
                EngineRpm: EvalChannel(bCfg.EngineRpm, engineRaw),
                NormalizedRpm: d.NormalizedRpm,
                EnableSpatialPan: bCfg.EnableLeftRightSpatialPan,
                TireSlipPanStrength: Math.Clamp(bCfg.TireSlipPanStrength, 0f, 1f),
                KerbImpactPanStrength: Math.Clamp(bCfg.KerbImpactPanStrength, 0f, 1f));
        }

        return new HdHapticsSnapshot(
            HasRichChannels: true,
            MasterGain: Math.Clamp(bCfg.MasterGain, 0f, 2f),
            LeftGripGain: Math.Clamp(bCfg.LeftLowMotorGain, 0f, 2f),
            RightGripGain: Math.Clamp(bCfg.RightHighMotorGain, 0f, 2f),
            SpeedKph: d.SpeedKph,
            GripTension: EvalChannel(bCfg.GripTension, gripRaw),
            Understeer: EvalChannel(bCfg.Understeer, d.Understeer),
            Oversteer: EvalChannel(bCfg.Oversteer, d.Oversteer),
            TireScrub: EvalChannel(bCfg.TireScrub, d.TireScrub),
            TireSlipBias: d.TireSlipSideBias,
            KerbEnergy: EvalChannel(bCfg.KerbAndOffTrack, d.KerbEnergy),
            KerbPitchHz: d.KerbPitchHintHz,
            KerbSideBias: d.KerbSideBias,
            OffTrackRoughness: EvalChannel(bCfg.KerbAndOffTrack, d.OffTrackRoughness),
            SuspensionImpact: EvalChannel(bCfg.SuspensionImpact, d.SuspensionImpact),
            ImpactSideBias: d.ImpactSideBias,
            BrakeLockupAbs: EvalChannel(bCfg.BrakeLockupAbs, Math.Max(d.AbsPulse, d.NonAbsLockup)),
            AbsActive: d.AbsActiveFlag || d.AbsPulse >= d.NonAbsLockup,
            LockupSideBias: d.LockupSideBias,
            Wheelspin: EvalChannel(bCfg.Wheelspin, d.DrivenWheelspin),
            ShiftKick: Math.Clamp(d.ShiftKick, 0f, 1f),
            BrakePitchLoad: EvalChannel(bCfg.BrakePitchLoad, d.BrakePitchLoad),
            EngineRpm: EvalChannel(bCfg.EngineRpm, engineRaw),
            NormalizedRpm: d.NormalizedRpm,
            EnableSpatialPan: bCfg.EnableLeftRightSpatialPan,
            TireSlipPanStrength: Math.Clamp(bCfg.TireSlipPanStrength, 0f, 1f),
            KerbImpactPanStrength: Math.Clamp(bCfg.KerbImpactPanStrength, 0f, 1f),
            TelemetryTick: d.TelemetryTick,
            GripUtilization: d.GripUtilization,
            RoadWaveLeft360: d.RoadWaveLeft360,
            RoadWaveRight360: d.RoadWaveRight360,
            SteerFfbWave360: d.SteerFfbWave360,
            RoadDetailGain: Math.Clamp(bCfg.RoadDetailGain, 0f, 2f));
    }

    private void BuildDefaultGraph()
    {
        // L2 / LT Brake Nodes (4) — startPos 0.0f so vibration engages immediately on finger touch
        AddTriggerVib(EffectIds.L2Abs, "原生 ABS 弹脚", EffectTarget.LeftTrigger, 100, d => d.AbsPulse, c => c.LeftTrigger.AbsPulse, 0.0f);
        AddTriggerVib(EffectIds.L2NonAbsLockup, "非 ABS 轮胎抱死抖动", EffectTarget.LeftTrigger, 90, d => d.NonAbsLockup, c => c.LeftTrigger.NonAbsLockup, 0.0f);
        AddTriggerVib(EffectIds.L2BrakeOnKerb, "制动压路肩抖动", EffectTarget.LeftTrigger, 60, d => d.BrakeOnKerb, c => c.LeftTrigger.BrakeOnKerb, 0.0f);
        AddTriggerDamp(EffectIds.L2ProgressiveDamping, "渐进式刹车基础阻尼（仅DS5）", EffectTarget.LeftTrigger, d => Math.Max(d.Brake * 0.80f, d.BrakePitchLoad), c => c.LeftTrigger.ProgressiveDamping);

        // R2 / RT Throttle Nodes (6)
        AddTriggerVib(EffectIds.R2GearShiftKick, "换挡机械顿挫脉冲", EffectTarget.RightTrigger, 110, d => d.ShiftKick, c => c.RightTrigger.GearShiftKick, 0.0f);
        AddTriggerVib(EffectIds.R2TractionControl, "TC 牵引力控制介入", EffectTarget.RightTrigger, 95, d => d.TractionControlCut, c => c.RightTrigger.TractionControl, 0.0f);
        AddTriggerVib(EffectIds.R2PowerOversteer, "出弯动力甩尾警示", EffectTarget.RightTrigger, 85, d => d.PowerOversteer, c => c.RightTrigger.PowerOversteer, 0.0f);
        AddTriggerVib(EffectIds.R2Wheelspin, "驱动轮空转打滑", EffectTarget.RightTrigger, 75, d => d.DrivenWheelspin, c => c.RightTrigger.Wheelspin, 0.0f);
        AddTriggerVib(EffectIds.R2RedlineCue, "红线换挡提示灯高频提醒", EffectTarget.RightTrigger, 50, d => d.RedlineCue, c => c.RightTrigger.RedlineCue, 0.0f);
        AddTriggerDamp(EffectIds.R2ThrottleDamping, "油门基础阻尼与抓地极限变重（仅DS5）", EffectTarget.RightTrigger, d => d.TireTension > 0.001f ? d.TireTension : Math.Max(0f, (d.GripUtilization - 0.65f) / 0.35f), c => c.RightTrigger.ThrottleDamping);

        // Body Rumble Nodes (10) — cleanly separated physical textures with phase-continuous waveforms
        AddBody(
            EffectIds.BodyGripTension,
            "轮胎抓地极限张力",
            (d, _) => d.TireTension > 0.001f ? d.TireTension : SmoothStep(0.70f, 0.98f, d.GripUtilization),
            c => c.GripTension,
            SpatialBiasSource.TireSlip);

        AddBody(
            EffectIds.BodyUndersteer,
            "前轮转向不足 / 推头",
            (d, dt) => d.Understeer > 0.005f
                ? d.Understeer * _oscFrontSlide.Sample(dt, Math.Clamp(11f + (4f * d.Understeer), 10f, 15f), OscillatorWaveShape.Buzz)
                : 0f,
            c => c.Understeer,
            SpatialBiasSource.TireSlip);

        AddBody(
            EffectIds.BodyOversteer,
            "后轮转向过度 / 甩尾",
            (d, dt) => d.Oversteer > 0.005f
                ? d.Oversteer * _oscRearSlide.Sample(dt, Math.Clamp(6f + (3.5f * d.Oversteer), 5f, 11f), OscillatorWaveShape.Pulse)
                : 0f,
            c => c.Oversteer,
            SpatialBiasSource.TireSlip);

        AddBody(
            EffectIds.BodyBrakeLockupAbs,
            "刹车抱死 / ABS 联动",
            (d, dt) =>
            {
                float lk = Math.Max(d.AbsPulse, d.NonAbsLockup);
                if (lk <= 0.01f) return 0f;
                float freq = d.AbsActiveFlag || d.AbsPulse >= d.NonAbsLockup ? 11.0f : 7.5f;
                float wave = _oscLockup.Sample(dt, freq, OscillatorWaveShape.Pulse);
                return lk * (0.45f + (0.55f * wave));
            },
            c => c.BrakeLockupAbs,
            SpatialBiasSource.Lockup);

        AddBody(
            EffectIds.BodyWheelspin,
            "驱动轮加速空转",
            (d, dt) =>
            {
                // Keep pure physical wheelspin in body grips; electronic TC cut stays crisp on RT trigger!
                float sp = d.DrivenWheelspin;
                if (sp <= 0.01f) return 0f;
                float wave = _oscSpin.Sample(dt, Math.Clamp(10f + (4f * sp), 9f, 15f), OscillatorWaveShape.Buzz);
                return sp * (0.50f + (0.50f * wave));
            },
            c => c.Wheelspin,
            SpatialBiasSource.TireSlip);

        AddBody(
            EffectIds.BodyTireScrub,
            "轮胎偏航拖拽 / 磨胎",
            (d, dt) =>
            {
                if (d.TireScrub <= 0.005f) return 0f;
                float wave = _oscScrub.Sample(dt, 8f + (3f * d.TireScrub), OscillatorWaveShape.Pulse);
                return d.TireScrub * (0.35f + (0.65f * wave));
            },
            c => c.TireScrub,
            SpatialBiasSource.TireSlip);

        AddBody(
            EffectIds.BodyKerbAndOffTrack,
            "路肩波纹与压草/砂石",
            (d, dt) =>
            {
                float k = Math.Max(d.KerbEnergy, d.OffTrackRoughness);
                float wavePeak360 = PeakWave360(d.RoadWaveLeft360, d.RoadWaveRight360);
                if (wavePeak360 > 0.24f)
                {
                    float transientBoost = Math.Clamp((wavePeak360 - 0.24f) / 0.55f, 0f, 0.70f);
                    k = Math.Max(k, transientBoost);
                }

                if (k <= 0.005f)
                {
                    _kerbToothPhase = 0.95;
                    _kerbToothEnv = 0f;
                    return 0f;
                }

                // Discrete kerb-tooth impact pulses for eccentric motors (Xbox / XInput) + crisp 360Hz peak assist
                float freq = d.KerbPitchHintHz > 1f
                    ? Math.Clamp(d.KerbPitchHintHz * 0.45f, 8f, 16f)
                    : Math.Clamp(8f + (0.045f * Math.Max(0f, d.SpeedKph - 20f)), 8f, 16f);
                _kerbToothPhase += dt * freq;
                if (_kerbToothPhase >= 1.0)
                {
                    _kerbToothPhase %= 1.0;
                    _kerbToothEnv = 1.0f;
                }
                else
                {
                    _kerbToothEnv *= MathF.Exp(-dt / 0.028f);
                }

                float wave = _oscKerb.Sample(dt, freq, OscillatorWaveShape.Buzz);
                float pulse = Math.Max(_kerbToothEnv, wave * 0.75f);
                return Math.Clamp(k * (0.35f + (0.65f * pulse)), 0f, 1f);
            },
            c => c.KerbAndOffTrack,
            SpatialBiasSource.Kerb,
            attackTauSec: 0.004f,
            releaseTauSec: 0.060f);

        AddBody(
            EffectIds.BodySuspensionImpact,
            "悬架垂向冲击与颠簸",
            (d, _) => d.SuspensionImpact,
            c => c.SuspensionImpact,
            SpatialBiasSource.Impact,
            attackTauSec: 0.003f,
            releaseTauSec: 0.065f);

        AddBody(
            EffectIds.BodyEngineRpm,
            "引擎转速质感",
            (d, dt) =>
            {
                if (d.NormalizedRpm <= 0.001f) return 0f;
                float freq = Math.Clamp(6f + (d.NormalizedRpm * 9f), 6f, 15f);
                float wave = _oscEngine.Sample(dt, freq, OscillatorWaveShape.Buzz);
                return (0.15f + (0.85f * d.NormalizedRpm)) * (0.30f + (0.70f * d.Throttle)) * (0.35f + (0.65f * wave));
            },
            c => c.EngineRpm,
            SpatialBiasSource.None);

        AddBody(
            EffectIds.BodyBrakePitchLoad,
            "重刹车身俯仰载荷",
            (d, _) => d.BrakePitchLoad,
            c => c.BrakePitchLoad,
            SpatialBiasSource.None);
    }

    private void AddTriggerVib(string id, string title, EffectTarget target, int prio, Func<DynamicsState, float> sig, Func<TriggerHapticsConfig, TriggerVibrationEffectConfig> cfg, float startPos)
    {
        var node = new TriggerVibrationNode(id, title, target, prio, sig, cfg, startPos);
        node.BindConfigProvider(() => _triggerCfg);
        _nodes.Add(node);
    }

    private void AddTriggerDamp(string id, string title, EffectTarget target, Func<DynamicsState, float> load, Func<TriggerHapticsConfig, TriggerDampingConfig> cfg)
    {
        var node = new TriggerDampingNode(id, title, target, load, cfg);
        node.BindConfigProvider(() => _triggerCfg);
        _nodes.Add(node);
    }

    private void AddBody(
        string id,
        string title,
        Func<DynamicsState, float, float> sig,
        Func<BodyRumbleConfig, BodyEffectConfig> cfg,
        SpatialBiasSource bias,
        float attackTauSec = 0.010f,
        float releaseTauSec = 0.045f)
    {
        var node = new BodyEffectNode(id, title, sig, cfg, bias, attackTauSec, releaseTauSec);
        node.BindConfigProvider(() => _bodyCfg);
        _nodes.Add(node);
    }

    private static float ShapeMotorOutput(float raw, float gamma)
    {
        float v = Math.Clamp(raw, 0f, 1f);
        const float deadzone = 0.02f;
        if (v <= deadzone)
            return 0f;

        v = (v - deadzone) / (1f - deadzone);
        return Math.Clamp(MathF.Pow(v, gamma), 0f, 1f);
    }

    private static float UpdateAsymmetricEnvelope(float current, float target, float dt, float attackTau, float releaseTau)
    {
        float tau = target >= current ? attackTau : releaseTau;
        if (tau <= 1e-4f)
            return target;
        return current + ((target - current) * (1f - MathF.Exp(-dt / tau)));
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / Math.Max(1e-6f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static void AccumulateTrigger(
        in EffectOutput output,
        ref TriggerResistanceCommand res,
        ref TriggerVibrationCommand vib,
        ref int vibPriority)
    {
        if (output.TriggerResistanceEndStrength > res.EndStrength)
        {
            res = new TriggerResistanceCommand(
                output.TriggerResistanceEndStrength > output.TriggerResistanceStrength + 0.04f
                    ? TriggerResistanceMode.Progressive
                    : TriggerResistanceMode.Continuous,
                output.TriggerStartPosition,
                output.TriggerResistanceStrength,
                output.TriggerResistanceEndStrength);
        }

        if (output.TriggerVibrationAmplitude > 0.01f)
        {
            if (output.Priority > vibPriority || (output.Priority == vibPriority && output.TriggerVibrationAmplitude > vib.Amplitude))
            {
                vibPriority = output.Priority;
                vib = new TriggerVibrationCommand(
                    Math.Max(output.TriggerVibrationAmplitude, vib.Amplitude * 0.85f),
                    output.TriggerVibrationFrequencyHz,
                    output.TriggerStartPosition,
                    DutyCycle: 0.55f);
            }
            else
            {
                vib = vib with { Amplitude = SoftCombine(vib.Amplitude, output.TriggerVibrationAmplitude * 0.5f) };
            }
        }
    }

    private static TriggerCommand FinalizeTrigger(TriggerResistanceCommand res, TriggerVibrationCommand vib, float masterGain, bool pureVibrationMode)
    {
        var finalRes = pureVibrationMode || res.Mode == TriggerResistanceMode.Off
            ? new TriggerResistanceCommand(TriggerResistanceMode.Off, 0f, 0f, 0f)
            : res with
            {
                Strength = Math.Clamp(res.Strength * masterGain, 0f, 1f),
                EndStrength = Math.Clamp(res.EndStrength * masterGain, 0f, 1f)
            };

        var finalVib = vib.Amplitude > 0.01f
            ? vib with { Amplitude = Math.Clamp(vib.Amplitude * masterGain, 0f, 1f) }
            : new TriggerVibrationCommand(0f, 0f, 0f, 0f);

        return new TriggerCommand(finalRes, finalVib);
    }

    private EffectOutput CreateSyntheticTestOutput(IEffectNode node, float amp)
    {
        if (node.Target == EffectTarget.BodyRumble)
        {
            var bCfg = _bodyCfg;
            var channelCfg = node.Id switch
            {
                EffectIds.BodyGripTension => bCfg.GripTension,
                EffectIds.BodyUndersteer => bCfg.Understeer,
                EffectIds.BodyOversteer => bCfg.Oversteer,
                EffectIds.BodyBrakeLockupAbs => bCfg.BrakeLockupAbs,
                EffectIds.BodyWheelspin => bCfg.Wheelspin,
                EffectIds.BodyTireScrub => bCfg.TireScrub,
                EffectIds.BodyKerbAndOffTrack => bCfg.KerbAndOffTrack,
                EffectIds.BodySuspensionImpact => bCfg.SuspensionImpact,
                EffectIds.BodyEngineRpm => bCfg.EngineRpm,
                EffectIds.BodyBrakePitchLoad => bCfg.BrakePitchLoad,
                _ => new BodyEffectConfig()
            };
            float scaledAmp = Math.Clamp(amp * Math.Clamp(channelCfg.Gain, 0.25f, 1.5f), 0.15f, 1.0f);
            float right = Math.Clamp(channelCfg.HighLowBalance, 0f, 1f);
            float left = 1f - right;
            return new EffectOutput
            {
                MeterLevel = scaledAmp,
                BodyLow = Math.Clamp(scaledAmp * left, 0f, 1f),
                BodyHigh = Math.Clamp(scaledAmp * right, 0f, 1f)
            };
        }

        var tCfg = _triggerCfg;
        if (node.Id is EffectIds.L2ProgressiveDamping or EffectIds.R2ThrottleDamping)
        {
            var dCfg = node.Id == EffectIds.L2ProgressiveDamping
                ? tCfg.LeftTrigger.ProgressiveDamping
                : tCfg.RightTrigger.ThrottleDamping;
            float master = Math.Clamp(tCfg.MasterGain, 0f, 2f);
            float baseStr = Math.Clamp(dCfg.BaseStrength * master, 0f, 1f);
            float endStr = Math.Clamp((dCfg.BaseStrength + (Math.Clamp(dCfg.DynamicStiffening, 0f, 1.5f) * 0.45f)) * master, baseStr, 1f);
            return new EffectOutput
            {
                MeterLevel = endStr,
                TriggerStartPosition = Math.Clamp(dCfg.StartPosition, 0f, 0.80f),
                TriggerResistanceStrength = baseStr,
                TriggerResistanceEndStrength = endStr
            };
        }

        var vCfg = node.Id switch
        {
            EffectIds.L2Abs => tCfg.LeftTrigger.AbsPulse,
            EffectIds.L2NonAbsLockup => tCfg.LeftTrigger.NonAbsLockup,
            EffectIds.L2BrakeOnKerb => tCfg.LeftTrigger.BrakeOnKerb,
            EffectIds.R2TractionControl => tCfg.RightTrigger.TractionControl,
            EffectIds.R2Wheelspin => tCfg.RightTrigger.Wheelspin,
            EffectIds.R2PowerOversteer => tCfg.RightTrigger.PowerOversteer,
            EffectIds.R2GearShiftKick => tCfg.RightTrigger.GearShiftKick,
            EffectIds.R2RedlineCue => tCfg.RightTrigger.RedlineCue,
            _ => new TriggerVibrationEffectConfig()
        };
        float testVibAmp = Math.Clamp(amp * Math.Clamp(vCfg.Gain, 0.35f, 1.5f), 0.20f, 1.0f);
        float testHz = Math.Clamp(vCfg.MaxFrequencyHz, 8f, 40f);
        return new EffectOutput
        {
            MeterLevel = testVibAmp,
            TriggerVibrationAmplitude = testVibAmp,
            TriggerVibrationFrequencyHz = testHz,
            TriggerStartPosition = 0.0f,
            Priority = 200
        };
    }

    private static float PeakWave360(SubTickWave6 left, SubTickWave6 right)
    {
        float peak = 0f;
        if (left.IsValid)
        {
            for (int k = 0; k < 6; k++)
                peak = Math.Max(peak, Math.Abs(left.Sample(k)));
        }
        if (right.IsValid)
        {
            for (int k = 0; k < 6; k++)
                peak = Math.Max(peak, Math.Abs(right.Sample(k)));
        }
        return peak;
    }

    private static float SoftCombine(float a, float b) => 1f - ((1f - Math.Clamp(a, 0f, 1f)) * (1f - Math.Clamp(b, 0f, 1f)));
}
