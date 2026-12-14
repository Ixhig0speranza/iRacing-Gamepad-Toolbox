using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Effects;

/// <summary>
/// Independent Xbox One / Series X|S &amp; compatible GIP Impulse Trigger eccentric-motor synthesizer.
/// Strictly decoupled from DS5 mechanical-gear resistance (PureVibrationMode ONLY disables DS5 gears).
///
/// Modeled after proven Forza / motorsport impulse-trigger design for small ERM trigger micro-motors:
///   - Strict priority state machine so rhythmic ABS / Lockup / TC / Wheelspin pulses OVERRIDE flat
///     base hum and slam cleanly between full rail (100%) and hard trough (0%) without smoothing away
///     the pulse valleys!
///   - LT (Brake):
///       1. ABS Active (7.5 Hz hard 100%&lt;-&gt;0% jackhammer) / Non-ABS Lockup (5.5 Hz heavy slam)
///       2. Braking on Kerb (11 Hz high-contrast chatter)
///       3. Normal Brake Load (restrained 24%..48% smooth hum so ABS breakthrough feels unmistakable!)
///   - RT (Throttle):
///       1. Gear Shift Kick (full-rail 100% solid unchopped mechanical punch)
///       2. TC / Wheelspin / Power Oversteer (9.5..11.5 Hz hard 100%&lt;-&gt;0% stutter)
///       3. Redline Shift Light (85%..100% steady high-RPM buzz)
///       4. Cornering Throttle Grip Limit (restrained 24%..52% smooth warning hum; 0% on straightaways)
/// </summary>
public sealed class XboxOneTriggerShaper
{
    private float _ltPulsePhase;
    private float _rtPulsePhase;
    private bool _ltPulseWasActive;
    private bool _rtPulseWasActive;

    public (float LeftTriggerImpulse, float RightTriggerImpulse) Evaluate(
        in DynamicsState dynamics,
        in TriggerVibrationCommand leftVib,
        in TriggerVibrationCommand rightVib,
        TriggerHapticsConfig rootConfig,
        float dt,
        bool allowWhenIdle = false)
    {
        if (!rootConfig.MasterEnabled && !allowWhenIdle)
        {
            Reset();
            return (0f, 0f);
        }

        var cfg = rootConfig.XboxOne ?? new XboxOneTriggerConfig();
        float master = Math.Clamp(rootConfig.MasterGain, 0f, 2.5f);
        float ltGain = Math.Clamp(cfg.LeftTriggerGain, 0f, 3f);
        float rtGain = Math.Clamp(cfg.RightTriggerGain, 0f, 3f);
        float startupFloor = Math.Clamp(cfg.MotorStartupFloor, 0f, 0.45f);
        float gamma = Math.Clamp(cfg.ResponseGamma, 0.4f, 2.0f);
        float contrast = Math.Clamp(cfg.PulseContrast, 0f, 1f);

        float ltFinal = EvaluateLeftTrigger(in dynamics, in leftVib, rootConfig, cfg, master, ltGain, startupFloor, gamma, contrast, dt, allowWhenIdle);
        float rtFinal = EvaluateRightTrigger(in dynamics, in rightVib, rootConfig, cfg, master, rtGain, startupFloor, gamma, contrast, dt, allowWhenIdle);
        return (ltFinal, rtFinal);
    }

    private float EvaluateLeftTrigger(
        in DynamicsState dynamics,
        in TriggerVibrationCommand leftVib,
        TriggerHapticsConfig rootConfig,
        XboxOneTriggerConfig cfg,
        float master,
        float ltGain,
        float startupFloor,
        float gamma,
        float contrast,
        float dt,
        bool allowWhenIdle)
    {
        // Priority 1: Single-node GUI test (allowWhenIdle) -> crisp 7.5 Hz full-rail test pulse
        if (allowWhenIdle && leftVib.Amplitude > 0.01f)
        {
            float peak = Math.Clamp(leftVib.Amplitude * ltGain, 0f, 1f);
            return SampleHardPulse(peak, hz: 7.5f, duty: 0.56f, contrast, startupFloor, ref _ltPulsePhase, ref _ltPulseWasActive, dt);
        }

        if (!dynamics.IsActive)
        {
            _ltPulseWasActive = false;
            _ltPulsePhase = 0f;
            return 0f;
        }

        // Priority 2: Native ABS Active -> UNMISTAKABLE full-rail 7.5 Hz hard jackhammer (100% <-> 0%)
        // Completely overrides smooth brake-load hum so the trough truly drops to 0% and kicks hard!
        var absCfg = rootConfig.LeftTrigger.AbsPulse;
        if (absCfg.Enabled && absCfg.Gain > 0.001f && dynamics.AbsPulse > Math.Clamp(absCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.AbsPulse, absCfg.Threshold);
            // Drive ABS aggressively to full hardware rail (0.82..1.00) so tiny Xbox ERM motors hit hard!
            float peak = Math.Clamp((0.82f + (0.18f * norm)) * Math.Clamp(absCfg.Gain, 0f, 2f) * master * ltGain, 0f, 1f);
            float absHz = 7.2f + (2.0f * norm); // 7.2..9.2 Hz: ~68ms ON full slam / ~50ms OFF full drop!
            return SampleHardPulse(peak, absHz, duty: 0.56f, contrast, startupFloor, ref _ltPulsePhase, ref _ltPulseWasActive, dt);
        }

        // Priority 3: Non-ABS Tire Lockup -> heavy 5.5 Hz mechanical thump (100% <-> 0%)
        var lockCfg = rootConfig.LeftTrigger.NonAbsLockup;
        if (lockCfg.Enabled && lockCfg.Gain > 0.001f && dynamics.NonAbsLockup > Math.Clamp(lockCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.NonAbsLockup, lockCfg.Threshold);
            float peak = Math.Clamp((0.75f + (0.25f * norm)) * Math.Clamp(lockCfg.Gain, 0f, 2f) * master * ltGain, 0f, 1f);
            float lockHz = 5.5f + (2.0f * norm);
            return SampleHardPulse(peak, lockHz, duty: 0.54f, contrast, startupFloor, ref _ltPulsePhase, ref _ltPulseWasActive, dt);
        }

        // Priority 4: Threshold-braking imminent lockup chatter (works for both ABS and non-ABS cars before lockup)
        // Gives a distinct 9.5 Hz warning tap when braking >55% at >88% tire grip utilization!
        float edgeBrakeGain = Math.Max(
            absCfg.Enabled && absCfg.Gain > 0.001f ? absCfg.Gain : 0f,
            lockCfg.Enabled && lockCfg.Gain > 0.001f ? lockCfg.Gain : 0f);
        if (edgeBrakeGain > 0.001f && dynamics.Brake > 0.55f && dynamics.GripUtilization > 0.88f && dynamics.SpeedKph > 20f)
        {
            float edge = SmoothStep(0.88f, 0.99f, dynamics.GripUtilization);
            if (edge > 0.08f)
            {
                float peak = Math.Clamp((0.62f + (0.38f * edge)) * Math.Clamp(edgeBrakeGain, 0f, 2f) * master * ltGain, 0f, 1f);
                return SampleHardPulse(peak, hz: 9.5f, duty: 0.52f, contrast * 0.90f, startupFloor, ref _ltPulsePhase, ref _ltPulseWasActive, dt);
            }
        }

        // Priority 5: Braking over Kerb -> crisp 11 Hz chatter
        var kerbCfg = rootConfig.LeftTrigger.BrakeOnKerb;
        if (kerbCfg.Enabled && kerbCfg.Gain > 0.001f && dynamics.BrakeOnKerb > Math.Clamp(kerbCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.BrakeOnKerb, kerbCfg.Threshold);
            float peak = Math.Clamp((0.55f + (0.45f * norm)) * Math.Clamp(kerbCfg.Gain, 0f, 2f) * master * ltGain, 0f, 1f);
            return SampleHardPulse(peak, hz: 11.0f, duty: 0.55f, contrast * 0.85f, startupFloor, ref _ltPulsePhase, ref _ltPulseWasActive, dt);
        }

        // Reset pulse phase when no rhythmic brake event is active so next ABS hit starts immediately at peak!
        _ltPulseWasActive = false;
        _ltPulsePhase = 0f;

        // Priority 6: Smooth Progressive Brake Pedal Load (deliberately capped below ABS peak so ABS feels explosive!)
        // Respects user toggles: if all 3 LT brake vibration effects are disabled or zeroed, keep LT completely silent.
        bool anyLtEffectActive = (absCfg.Enabled && absCfg.Gain > 0.001f)
                                 || (lockCfg.Enabled && lockCfg.Gain > 0.001f)
                                 || (kerbCfg.Enabled && kerbCfg.Gain > 0.001f);
        if (anyLtEffectActive && cfg.EnableBrakeLoadRumble && cfg.BrakeLoadGain > 0.001f && dynamics.Brake > 0.08f && dynamics.SpeedKph > 4f)
        {
            float brakeRamp = SmoothStep(0.08f, 0.94f, dynamics.Brake);
            float decelFactor = 0.45f + (0.55f * Math.Clamp(dynamics.BrakePitchLoad, 0f, 1f));
            float rawLoad = Math.Clamp(brakeRamp * decelFactor * 0.46f * Math.Clamp(cfg.BrakeLoadGain, 0f, 1.5f) * master * ltGain, 0f, 0.62f);
            return ShapeContinuousMotor(rawLoad, gamma, startupFloor);
        }

        return 0f;
    }

    private float EvaluateRightTrigger(
        in DynamicsState dynamics,
        in TriggerVibrationCommand rightVib,
        TriggerHapticsConfig rootConfig,
        XboxOneTriggerConfig cfg,
        float master,
        float rtGain,
        float startupFloor,
        float gamma,
        float contrast,
        float dt,
        bool allowWhenIdle)
    {
        // Priority 1: Single-node GUI test (allowWhenIdle) -> crisp 9 Hz full-rail test pulse
        if (allowWhenIdle && rightVib.Amplitude > 0.01f)
        {
            float peak = Math.Clamp(rightVib.Amplitude * rtGain, 0f, 1f);
            return SampleHardPulse(peak, hz: 9.0f, duty: 0.56f, contrast, startupFloor, ref _rtPulsePhase, ref _rtPulseWasActive, dt);
        }

        if (!dynamics.IsActive)
        {
            _rtPulseWasActive = false;
            _rtPulsePhase = 0f;
            return 0f;
        }

        // Priority 2: Gear Shift Mechanical Kick -> FULL-RAIL solid unchopped punch (never chopped!)
        var shiftCfg = rootConfig.RightTrigger.GearShiftKick;
        float shiftThresh = Math.Max(0.02f, Math.Clamp(shiftCfg.Threshold, 0f, 0.90f));
        if (shiftCfg.Enabled && shiftCfg.Gain > 0.001f && dynamics.ShiftKick > shiftThresh)
        {
            _rtPulseWasActive = false;
            _rtPulsePhase = 0f;
            float norm = NormalizeOverThreshold(dynamics.ShiftKick, shiftCfg.Threshold);
            float punch = Math.Clamp(Math.Max(dynamics.ShiftKick, norm) * Math.Clamp(shiftCfg.Gain, 0f, 2f) * master * rtGain, 0f, 1f);
            return ShapeContinuousMotor(punch, Math.Min(gamma, 0.75f), Math.Max(startupFloor, 0.40f));
        }

        // Priority 3: TC Cut / Driven Wheelspin / Power Oversteer -> hard 9.5..11.5 Hz stutter (100% <-> 0%)
        float tractionCue = 0f;
        float tractionHz = 9.5f;

        var tcCfg = rootConfig.RightTrigger.TractionControl;
        if (tcCfg.Enabled && tcCfg.Gain > 0.001f && dynamics.TractionControlCut > Math.Clamp(tcCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.TractionControlCut, tcCfg.Threshold);
            tractionCue = Math.Max(tractionCue, (0.78f + (0.22f * norm)) * Math.Clamp(tcCfg.Gain, 0f, 2f));
            tractionHz = 9.2f + (2.0f * norm);
        }

        var overCfg = rootConfig.RightTrigger.PowerOversteer;
        if (overCfg.Enabled && overCfg.Gain > 0.001f && dynamics.PowerOversteer > Math.Clamp(overCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.PowerOversteer, overCfg.Threshold);
            tractionCue = Math.Max(tractionCue, (0.72f + (0.28f * norm)) * Math.Clamp(overCfg.Gain, 0f, 2f));
            tractionHz = Math.Max(tractionHz, 10.0f + (1.5f * norm));
        }

        var spinCfg = rootConfig.RightTrigger.Wheelspin;
        if (spinCfg.Enabled && spinCfg.Gain > 0.001f && dynamics.DrivenWheelspin > Math.Clamp(spinCfg.Threshold, 0f, 0.90f))
        {
            float norm = NormalizeOverThreshold(dynamics.DrivenWheelspin, spinCfg.Threshold);
            tractionCue = Math.Max(tractionCue, (0.68f + (0.32f * norm)) * Math.Clamp(spinCfg.Gain, 0f, 2f));
            tractionHz = Math.Max(tractionHz, 9.5f + (2.0f * norm));
        }

        if (tractionCue > 0.02f)
        {
            float peak = Math.Clamp(tractionCue * master * rtGain, 0f, 1f);
            return SampleHardPulse(peak, tractionHz, duty: 0.56f, contrast, startupFloor, ref _rtPulsePhase, ref _rtPulseWasActive, dt);
        }

        _rtPulseWasActive = false;
        _rtPulsePhase = 0f;

        // Priority 4: Redline / Shift Indicator -> strong steady high-RPM buzz
        float redlineOut = 0f;
        var redCfg = rootConfig.RightTrigger.RedlineCue;
        if (redCfg.Enabled && redCfg.Gain > 0.001f && dynamics.RedlineCue > Math.Clamp(redCfg.Threshold, 0f, 0.95f))
        {
            float norm = NormalizeOverThreshold(dynamics.RedlineCue, redCfg.Threshold);
            float rawRed = Math.Clamp((0.55f + (0.45f * norm)) * Math.Clamp(redCfg.Gain, 0f, 2f) * master * rtGain, 0f, 1f);
            redlineOut = ShapeContinuousMotor(rawRed, gamma, startupFloor);
        }

        // Priority 5: Smooth Progressive Cornering Throttle Grip Limit (stays 0% on straightaways!)
        // Respects user toggles: if all 5 RT throttle effects are disabled or zeroed, keep RT completely silent.
        bool anyRtEffectActive = (shiftCfg.Enabled && shiftCfg.Gain > 0.001f)
                                 || (tcCfg.Enabled && tcCfg.Gain > 0.001f)
                                 || (overCfg.Enabled && overCfg.Gain > 0.001f)
                                 || (spinCfg.Enabled && spinCfg.Gain > 0.001f)
                                 || (redCfg.Enabled && redCfg.Gain > 0.001f);
        float gripOut = 0f;
        if (anyRtEffectActive && cfg.EnableThrottleGripLimitRumble && cfg.ThrottleGripLimitGain > 0.001f && dynamics.Throttle > 0.15f && dynamics.SpeedKph > 8f)
        {
            float throttleRamp = SmoothStep(0.15f, 0.88f, dynamics.Throttle);
            float gripLimit = Math.Max(dynamics.TireTension, SmoothStep(0.62f, 0.96f, dynamics.GripUtilization));
            float rawGrip = Math.Clamp(gripLimit * throttleRamp * 0.48f * Math.Clamp(cfg.ThrottleGripLimitGain, 0f, 1.5f) * master * rtGain, 0f, 0.62f);
            gripOut = ShapeContinuousMotor(rawGrip, gamma, startupFloor);
        }

        return Math.Max(redlineOut, gripOut);
    }

    public void Reset()
    {
        _ltPulsePhase = 0f;
        _rtPulsePhase = 0f;
        _ltPulseWasActive = false;
        _rtPulseWasActive = false;
    }

    /// <summary>
    /// True hard-gated ERM impulse pulse generator:
    /// Starts immediately at ON-peak when an event begins (phase = 0), holds full peak for <paramref name="duty"/>
    /// of the cycle (~60-80 ms so the micro-motor reaches peak kick!), then drops hard to trough (0% at high contrast)
    /// so every single ABS/TC cycle delivers an unmistakable physical tap!
    /// </summary>
    private static float SampleHardPulse(
        float peak,
        float hz,
        float duty,
        float contrast,
        float startupFloor,
        ref float phase,
        ref bool wasActive,
        float dt)
    {
        if (peak <= 0.015f)
        {
            wasActive = false;
            phase = 0f;
            return 0f;
        }

        if (!wasActive)
        {
            wasActive = true;
            phase = 0f; // Start immediately inside the ON-slam window!
        }

        bool isOn = phase < Math.Clamp(duty, 0.35f, 0.75f);
        phase = (phase + (dt * Math.Clamp(hz, 4f, 15f))) % 1.0f;

        float onLevel = Math.Clamp(startupFloor + ((1f - startupFloor) * peak), 0f, 1f);
        if (isOn)
            return onLevel;

        // At contrast >= 0.70, trough drops cleanly to true 0.0f for maximum physical ABS jackhammer contrast!
        if (contrast >= 0.70f)
            return 0f;

        float troughRatio = Math.Clamp(1f - (contrast / 0.70f), 0f, 1f) * 0.45f;
        return onLevel * troughRatio;
    }

    private static float ShapeContinuousMotor(float raw, float gamma, float startupFloor)
    {
        float v = Math.Clamp(raw, 0f, 1f);
        const float deadzone = 0.015f;
        if (v <= deadzone)
            return 0f;

        float norm = (v - deadzone) / (1f - deadzone);
        float curved = MathF.Pow(Math.Clamp(norm, 0f, 1f), gamma);
        return Math.Clamp(startupFloor + ((1f - startupFloor) * curved), 0f, 1f);
    }

    private static float NormalizeOverThreshold(float raw, float threshold)
    {
        float t = Math.Clamp(threshold, 0f, 0.95f);
        return Math.Clamp((raw - t) / Math.Max(0.05f, 1f - t), 0f, 1f);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / Math.Max(1e-6f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }
}
