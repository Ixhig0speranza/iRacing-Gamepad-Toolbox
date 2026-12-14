using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Hardware.DualSense;

/// <summary>
/// Zero-allocation 48 kHz real-time physical-modeling DSP synthesizer for DualSense / DualSense Edge
/// USB Audio voice-coil actuators (channels 3 &amp; 4). Combines:
///   1) Direct 360 Hz -&gt; 48 kHz interpolated replay of iRacing's real sub-tick road &amp; steering-rack FFB waveforms
///   2) Discrete damped physical impulses for kerb teeth, suspension impacts, and gear shifts (zero buzzy sine drone)
///   3) Early progressive cornering tire-load micro-grain (starting gently at ~0.38 grip utilization)
///   4) Organic band-limited rubber friction textures separating crisp front understeer from deep rear oversteer.
/// </summary>
public sealed class DualSenseHdSynthesizer
{
    private const int SubTickRingCapacity = 24;
    private const float SubTickSourceHz = 360f;

    private readonly int _sampleRate;
    private readonly float _invSampleRate;
    private readonly float _subTickStepPerSample;
    private readonly float _paramAlpha;
    private readonly float _impactAttackAlpha;
    private readonly float _roadLpAlpha;
    private readonly float _dcR;

    // 360 Hz -> 48 kHz ring buffer for real iRacing sub-tick road & steering-rack waveforms
    private readonly float[] _ringLeft = new float[SubTickRingCapacity];
    private readonly float[] _ringRight = new float[SubTickRingCapacity];
    private int _ringHead;
    private int _ringCount;
    private float _ringFrac;
    private float _ringPrevL;
    private float _ringPrevR;
    private float _ringCurL;
    private float _ringCurR;
    private float _roadLpL;
    private float _roadLpR;
    private int _lastTelemetryTick = int.MinValue;

    // Continuous oscillator / impulse states
    private double _phaseLowTest;
    private double _phaseHighTest;
    private double _phaseGrip;
    private double _phaseUndersteerMod;
    private double _phaseOversteer;
    private double _phaseScrub;
    private double _phaseKerbCadence;
    private float _kerbToothAgeSec = 1f;
    private float _kerbToothAmp;
    private float _impactPulseAgeSec = 1f;
    private float _impactPulseAmp;
    private float _shiftPulseAgeSec = 1f;
    private float _shiftPulseAmp;
    private double _phaseLockup;
    private double _phaseSpin;
    private double _phaseBrakeLoad;
    private double _phaseEngine;

    // Fast xorshift32 PRNG + multi-band 1-pole filters for organic rubber & gravel micro-texture
    private uint _rng = 0x6D2B79F5u;
    private float _noiseLpLow;   // ~95 Hz
    private float _noiseLpMid;   // ~240 Hz
    private float _noiseLpHigh;  // ~480 Hz
    private float _noiseGravelPrev;

    // Per-sample smoothed channel envelopes (eliminates 60 Hz stair-stepping & clicks)
    private float _envScalarLow;
    private float _envScalarHigh;
    private float _envRoadDetail = 1.0f;
    private bool _envRoadDetailInitialized;
    private float _envEarlyGrip;
    private float _envGrip;
    private float _envUndersteer;
    private float _envOversteer;
    private float _envScrub;
    private float _envKerb;
    private float _envOffTrack;
    private float _envImpact;
    private float _envLockup;
    private float _envSpin;
    private float _envBrakeLoad;
    private float _envEngine;

    // Rising-edge detectors for physical transients
    private float _prevImpactInput;
    private float _prevShiftInput;

    // DC blockers (prevent static coil offset / thermal drift)
    private float _dcPrevInL;
    private float _dcPrevOutL;
    private float _dcPrevInR;
    private float _dcPrevOutR;

    public int SampleRate => _sampleRate;

    public DualSenseHdSynthesizer(int sampleRate = 48000)
    {
        _sampleRate = Math.Clamp(sampleRate, 16000, 192000);
        _invSampleRate = 1f / _sampleRate;
        _subTickStepPerSample = SubTickSourceHz * _invSampleRate;

        // ~6 ms smooth envelope interpolation eliminates 60 Hz steps without dulling feel
        _paramAlpha = 1f - MathF.Exp(-1f / (_sampleRate * 0.006f));
        _impactAttackAlpha = 1f - MathF.Exp(-1f / (_sampleRate * 0.0015f));

        // 165 Hz gentle smoothing on 360 Hz interpolated road waves so steps feel silky and organic
        _roadLpAlpha = 1f - MathF.Exp(-2f * MathF.PI * 165f * _invSampleRate);

        // 20 Hz DC-blocking high-pass pole
        _dcR = MathF.Exp(-2f * MathF.PI * 20f * _invSampleRate);
    }

    public void Reset()
    {
        Array.Clear(_ringLeft);
        Array.Clear(_ringRight);
        _ringHead = 0;
        _ringCount = 0;
        _ringFrac = 0f;
        _ringPrevL = 0f;
        _ringPrevR = 0f;
        _ringCurL = 0f;
        _ringCurR = 0f;
        _roadLpL = 0f;
        _roadLpR = 0f;
        _lastTelemetryTick = int.MinValue;

        _envScalarLow = 0f;
        _envScalarHigh = 0f;
        _envRoadDetail = 1.0f;
        _envRoadDetailInitialized = false;
        _envEarlyGrip = 0f;
        _envGrip = 0f;
        _envUndersteer = 0f;
        _envOversteer = 0f;
        _envScrub = 0f;
        _envKerb = 0f;
        _envOffTrack = 0f;
        _envImpact = 0f;
        _envLockup = 0f;
        _envSpin = 0f;
        _envBrakeLoad = 0f;
        _envEngine = 0f;
        _kerbToothAgeSec = 1f;
        _kerbToothAmp = 0f;
        _impactPulseAgeSec = 1f;
        _impactPulseAmp = 0f;
        _shiftPulseAgeSec = 1f;
        _shiftPulseAmp = 0f;
        _prevImpactInput = 0f;
        _prevShiftInput = 0f;
        _dcPrevInL = 0f;
        _dcPrevOutL = 0f;
        _dcPrevInR = 0f;
        _dcPrevOutR = 0f;
    }

    /// <summary>
    /// Renders interleaved float32 samples into a multi-channel buffer (channels >= 4).
    /// Channels 0 &amp; 1 (headphone/speaker) are strictly zeroed; channels 2 &amp; 3 drive Left/Right voice coils.
    /// </summary>
    public void RenderInterleaved(Span<float> interleaved, int channels, int frameCount, in HapticFrame targetFrame)
    {
        if (channels < 4 || frameCount <= 0)
            return;

        int required = checked(frameCount * channels);
        if (interleaved.Length < required)
            return;

        var hd = targetFrame.HdHaptics;
        bool useRich = hd.HasRichChannels;

        if (useRich)
        {
            // Enqueue fresh 360 Hz sub-tick road & steering-rack waveforms whenever a new iRacing tick arrives
            bool hasWaves = hd.RoadWaveLeft360.IsValid || hd.RoadWaveRight360.IsValid || hd.SteerFfbWave360.IsValid;
            if (hasWaves && (hd.TelemetryTick == 0 || hd.TelemetryTick != _lastTelemetryTick))
            {
                _lastTelemetryTick = hd.TelemetryTick;
                EnqueueSubTickSlice(in hd);
            }

            // Detect crisp rising edges for damped physical suspension impacts & gear shifts
            float impIn = Math.Clamp(hd.SuspensionImpact, 0f, 1f);
            if (impIn > _prevImpactInput + 0.08f)
            {
                _impactPulseAgeSec = 0f;
                _impactPulseAmp = Math.Clamp(Math.Max(_impactPulseAmp * 0.5f, impIn), 0f, 1f);
            }
            _prevImpactInput = impIn;

            float shIn = Math.Clamp(hd.ShiftKick, 0f, 1f);
            if (shIn > _prevShiftInput + 0.15f)
            {
                _shiftPulseAgeSec = 0f;
                _shiftPulseAmp = Math.Clamp(shIn, 0f, 1f);
            }
            _prevShiftInput = shIn;
        }
        else
        {
            _prevImpactInput = 0f;
            _prevShiftInput = 0f;
            _ringCount = 0;
        }

        float master = useRich ? Math.Clamp(hd.MasterGain, 0f, 2f) : 1.0f;
        float leftGain = useRich ? Math.Clamp(hd.LeftGripGain, 0f, 2f) : 1.0f;
        float rightGain = useRich ? Math.Clamp(hd.RightGripGain, 0f, 2f) : 1.0f;

        ComputePanWeights(hd.EnableSpatialPan, hd.TireSlipPanStrength, hd.TireSlipBias, 0.50f, out float slipL, out float slipR);
        ComputePanWeights(hd.EnableSpatialPan, hd.KerbImpactPanStrength, hd.KerbSideBias, 0.50f, out float kerbL, out float kerbR);
        ComputePanWeights(hd.EnableSpatialPan, hd.KerbImpactPanStrength, hd.ImpactSideBias, 0.50f, out float impL, out float impR);
        ComputePanWeights(hd.EnableSpatialPan, hd.TireSlipPanStrength, hd.LockupSideBias, 0.50f, out float lockL, out float lockR);

        float speedNorm = Math.Clamp(hd.SpeedKph / 240f, 0f, 1f);
        // True physical kerb-rib cadence (11-28 distinct ribs/sec) rather than a high continuous hum
        float kerbCadenceHz = hd.KerbPitchHz > 1f
            ? Math.Clamp(hd.KerbPitchHz * 0.72f, 11f, 30f)
            : Math.Clamp(11f + (speedNorm * 17f), 11f, 28f);

        // Early progressive cornering tire load (starts gently at 38% grip so turn-in builds naturally)
        float earlyGripTarget = useRich && hd.SpeedKph > 12f
            ? SmoothStep(0.38f, 0.92f, Math.Clamp(hd.GripUtilization, 0f, 1f))
            : 0f;
        float targetRoadDetail = Math.Clamp(hd.RoadDetailGain, 0f, 2f);
        if (useRich && !_envRoadDetailInitialized)
        {
            _envRoadDetail = targetRoadDetail;
            _envRoadDetailInitialized = true;
        }

        for (int i = 0; i < frameCount; i++)
        {
            float leftOut = 0f;
            float rightOut = 0f;

            // Multi-band filtered organic white noise with proper bandwidth makeup gain
            // (band-limiting 24 kHz white noise to ~150 Hz attenuates RMS ~10x; makeup restores ~0.45 RMS).
            float white = NextWhiteNoise();
            _noiseLpLow += (white - _noiseLpLow) * 0.012f;    // ~92 Hz
            _noiseLpMid += (white - _noiseLpMid) * 0.032f;    // ~245 Hz
            _noiseLpHigh += (white - _noiseLpHigh) * 0.068f;  // ~520 Hz
            float warmGrain = Math.Clamp((_noiseLpMid - _noiseLpLow) * 9.5f, -1.2f, 1.2f);   // ~92-245 Hz velvety rubber micro-grain
            float crispGrain = Math.Clamp((_noiseLpHigh - _noiseLpMid) * 7.2f, -1.2f, 1.2f); // ~245-520 Hz crisp front-tire scrub
            float gravelGrain = Math.Clamp((_noiseLpLow - (_noiseGravelPrev * 0.68f)) * 12.5f, -1.2f, 1.2f);
            _noiseGravelPrev = _noiseLpLow;

            if (useRich)
            {
                _envScalarLow += (0f - _envScalarLow) * _paramAlpha;
                _envScalarHigh += (0f - _envScalarHigh) * _paramAlpha;

                _envEarlyGrip += (earlyGripTarget - _envEarlyGrip) * _paramAlpha;
                _envGrip += (Math.Clamp(hd.GripTension, 0f, 1f) - _envGrip) * _paramAlpha;
                _envUndersteer += (Math.Clamp(hd.Understeer, 0f, 1f) - _envUndersteer) * _paramAlpha;
                _envOversteer += (Math.Clamp(hd.Oversteer, 0f, 1f) - _envOversteer) * _paramAlpha;
                _envScrub += (Math.Clamp(hd.TireScrub, 0f, 1f) - _envScrub) * _paramAlpha;
                _envKerb += (Math.Clamp(hd.KerbEnergy, 0f, 1f) - _envKerb) * _paramAlpha;
                _envOffTrack += (Math.Clamp(hd.OffTrackRoughness, 0f, 1f) - _envOffTrack) * _paramAlpha;
                _envImpact += (Math.Clamp(hd.SuspensionImpact, 0f, 1f) - _envImpact) * _impactAttackAlpha;
                _envLockup += (Math.Clamp(hd.BrakeLockupAbs, 0f, 1f) - _envLockup) * _paramAlpha;
                _envSpin += (Math.Clamp(hd.Wheelspin, 0f, 1f) - _envSpin) * _paramAlpha;
                _envBrakeLoad += (Math.Clamp(hd.BrakePitchLoad, 0f, 1f) - _envBrakeLoad) * _paramAlpha;
                _envEngine += (Math.Clamp(hd.EngineRpm, 0f, 1f) - _envEngine) * _paramAlpha;

                // 0. Direct 360 Hz iRacing Physical Road & Steering-Rack FFB Micro-Detail Layer
                //    Plays real track undulations, expansion joints, concrete seams & kerb lips 1:1!
                _envRoadDetail += (targetRoadDetail - _envRoadDetail) * _paramAlpha;
                Sample360HzRoadWaves(out float roadL, out float roadR);
                float roadScale = 0.62f * _envRoadDetail;
                leftOut += ShapeSubtleRoad(roadL) * roadScale;
                rightOut += ShapeSubtleRoad(roadR) * roadScale;

                // 1. Progressive Cornering Tire Load (0.38G -> limit): silky velvety rubber grain on outer grip
                float combinedGrip = Math.Max(_envGrip, _envEarlyGrip * 0.62f);
                if (combinedGrip > 0.004f)
                {
                    float freq = 64f + (combinedGrip * 38f) + (speedNorm * 16f);
                    float subtleCarrier = AdvanceSin(ref _phaseGrip, freq);
                    // Organic filtered rubber grain + warm physical undertone (clearly felt, zero harsh hum)
                    float sig = (warmGrain * 0.72f) + (subtleCarrier * 0.36f);
                    float amp = combinedGrip * 0.56f;
                    leftOut += sig * amp * slipL;
                    rightOut += sig * amp * slipR;
                }

                // 2. Front Understeer (Push): airy crisp rubber scrub shimmer on outside grip
                if (_envUndersteer > 0.004f)
                {
                    float mod = 0.62f + (0.38f * AdvanceSin(ref _phaseUndersteerMod, 18f + (_envUndersteer * 12f)));
                    float sig = ((warmGrain * 0.65f) + (crispGrain * 0.75f)) * mod;
                    float amp = _envUndersteer * 0.78f;
                    leftOut += sig * amp * slipL;
                    rightOut += sig * amp * slipR;
                }

                // 3. Rear Oversteer (Tail Slide): warm, deep 36-56 Hz rear-axle roll
                if (_envOversteer > 0.004f)
                {
                    float freq = 36f + (_envOversteer * 20f);
                    float fundamental = AdvanceSin(ref _phaseOversteer, freq);
                    float harmonic = MathF.Sin((float)(_phaseOversteer * 2.0 * Math.PI * 2.0)) * 0.24f;
                    float sig = ((fundamental + harmonic) * 0.72f) + (gravelGrain * 0.42f);
                    float amp = _envOversteer * 0.72f;
                    leftOut += sig * amp * slipL;
                    rightOut += sig * amp * slipR;
                }

                // 4. Lateral Tire Scrub: textured rubber drag
                if (_envScrub > 0.004f)
                {
                    float mod = 0.58f + (0.42f * AdvanceSin(ref _phaseScrub, 12f + (_envScrub * 8f)));
                    float sig = ((warmGrain * 0.72f) + (gravelGrain * 0.48f)) * mod;
                    float amp = _envScrub * 0.58f;
                    leftOut += sig * amp * slipL;
                    rightOut += sig * amp * slipR;
                }

                // 5. Discrete Physical Kerb Teeth: crisp damped rib impacts spaced at speed-locked cadence
                if (_envKerb > 0.01f)
                {
                    double nextPhase = _phaseKerbCadence + (kerbCadenceHz * _invSampleRate);
                    if (nextPhase >= 1.0)
                    {
                        nextPhase -= 1.0;
                        _kerbToothAgeSec = 0f;
                        _kerbToothAmp = _envKerb;
                    }
                    _phaseKerbCadence = nextPhase;
                }
                else
                {
                    _phaseKerbCadence = 0.95; // Prime so next kerb entry strikes instantaneously
                }

                if (_kerbToothAgeSec < 0.048f && _kerbToothAmp > 0.005f)
                {
                    float t = _kerbToothAgeSec;
                    _kerbToothAgeSec += _invSampleRate;
                    // Sharp damped tooth impact (88 Hz body + 180 Hz edge click)
                    float body = MathF.Sin(2f * MathF.PI * 88f * t) * MathF.Exp(-t / 0.011f);
                    float click = MathF.Sin(2f * MathF.PI * 180f * t) * MathF.Exp(-t / 0.005f) * 0.42f;
                    float rib = (body + click) * _kerbToothAmp * 0.88f;
                    leftOut += rib * kerbL;
                    rightOut += rib * kerbR;
                }

                // 6. Off-track Grass / Gravel: organic multi-grain rumble
                if (_envOffTrack > 0.004f)
                {
                    float sig = (gravelGrain * 0.78f) + (warmGrain * 0.48f);
                    float amp = _envOffTrack * 0.68f;
                    leftOut += sig * amp * kerbL;
                    rightOut += sig * amp * kerbR;
                }

                // 7. Suspension Impact: crisp damped 52 Hz physical thump (no muddy drone)
                if (_impactPulseAgeSec < 0.075f && _impactPulseAmp > 0.005f)
                {
                    float t = _impactPulseAgeSec;
                    _impactPulseAgeSec += _invSampleRate;
                    float thump = MathF.Sin(2f * MathF.PI * 52f * t) * MathF.Exp(-t / 0.020f);
                    float snap = gravelGrain * MathF.Exp(-t / 0.009f) * 0.42f;
                    float impSig = (thump + snap) * _impactPulseAmp * 0.90f;
                    leftOut += impSig * impL;
                    rightOut += impSig * impR;
                }
                else if (_envImpact > 0.12f)
                {
                    float tail = gravelGrain * _envImpact * 0.38f;
                    leftOut += tail * impL;
                    rightOut += tail * impR;
                }

                // 8. Brake Lockup / ABS: sharp pulsed mechanical chatter
                if (_envLockup > 0.004f)
                {
                    float carrierHz = hd.AbsActive ? 86f : 58f;
                    float pulseHz = hd.AbsActive ? 16f : 10f;
                    float carrier = AdvanceSin(ref _phaseLockup, carrierHz);
                    float gate = 0.25f + (0.75f * MathF.Abs(MathF.Sin((float)(_phaseLockup * 2.0 * Math.PI * (pulseHz / carrierHz)))));
                    float sig = ((carrier * 0.62f) + (warmGrain * 0.55f)) * gate;
                    float amp = _envLockup * 0.68f;
                    leftOut += sig * amp * lockL;
                    rightOut += sig * amp * lockR;
                }

                // 9. Driven Wheelspin: snappy rear rubber chatter
                if (_envSpin > 0.004f)
                {
                    float mod = 0.55f + (0.45f * AdvanceSin(ref _phaseSpin, 22f + (_envSpin * 12f)));
                    float sig = ((warmGrain * 0.68f) + (crispGrain * 0.55f)) * mod;
                    float amp = _envSpin * 0.68f;
                    leftOut += sig * amp * slipL;
                    rightOut += sig * amp * slipR;
                }

                // 10. Gear Shift Kick: tight 52 Hz mechanical driveline pulse
                if (_shiftPulseAgeSec < 0.060f && _shiftPulseAmp > 0.005f)
                {
                    float t = _shiftPulseAgeSec;
                    _shiftPulseAgeSec += _invSampleRate;
                    float kick = MathF.Sin(2f * MathF.PI * 52f * t) * MathF.Exp(-t / 0.016f) * _shiftPulseAmp * 0.78f;
                    leftOut += kick;
                    rightOut += kick;
                }

                // 11. Heavy Braking Pitch Load: subtle deep front-end compression undertone
                if (_envBrakeLoad > 0.004f)
                {
                    float sig = (AdvanceSin(ref _phaseBrakeLoad, 36f + (_envBrakeLoad * 10f)) * 0.55f) + (gravelGrain * 0.42f);
                    float amp = _envBrakeLoad * 0.34f;
                    leftOut += sig * amp;
                    rightOut += sig * amp;
                }

                // 12. Engine RPM texture (only when explicitly enabled by user)
                if (_envEngine > 0.004f)
                {
                    float rpmHz = 36f + (Math.Clamp(hd.NormalizedRpm, 0f, 1f) * 112f);
                    float fundamental = AdvanceSin(ref _phaseEngine, rpmHz);
                    float second = MathF.Sin((float)(_phaseEngine * 2.0 * Math.PI * 2.0)) * 0.28f;
                    float amp = _envEngine * 0.26f;
                    leftOut += (fundamental + second) * amp;
                    rightOut += (fundamental + second) * amp;
                }

                leftOut *= master * leftGain;
                rightOut *= master * rightGain;
            }
            else
            {
                // Direct scalar mode (Dashboard quick-test buttons & Probe --test-ds5-hid):
                float tgtL = Math.Clamp(targetFrame.BodyLowMotor, 0f, 1f);
                float tgtR = Math.Clamp(targetFrame.BodyHighMotor, 0f, 1f);
                _envScalarLow += (tgtL - _envScalarLow) * _paramAlpha;
                _envScalarHigh += (tgtR - _envScalarHigh) * _paramAlpha;

                if (_envScalarLow > 0.002f)
                {
                    float wL = (AdvanceSin(ref _phaseLowTest, 52f) * 0.80f) + (MathF.Sin((float)(_phaseLowTest * 2.0 * Math.PI * 2.0)) * 0.20f);
                    leftOut = wL * _envScalarLow * 0.88f;
                }

                if (_envScalarHigh > 0.002f)
                {
                    float wR = (AdvanceSin(ref _phaseHighTest, 132f) * 0.62f) + (warmGrain * 0.55f);
                    rightOut = wR * _envScalarHigh * 0.88f;
                }
            }

            // DC-block + smooth tanh soft-limiting (max peak ~0.92 keeps voice coils crisp and distortion-free)
            leftOut = SoftLimit(ApplyDcBlock(leftOut, ref _dcPrevInL, ref _dcPrevOutL));
            rightOut = SoftLimit(ApplyDcBlock(rightOut, ref _dcPrevInR, ref _dcPrevOutR));

            int baseIdx = i * channels;
            interleaved[baseIdx + 0] = 0f;       // Front-Left (Headphone / Speaker) — ALWAYS SILENT
            interleaved[baseIdx + 1] = 0f;       // Front-Right (Headphone / Speaker) — ALWAYS SILENT
            interleaved[baseIdx + 2] = leftOut;  // Rear-Left  -> DualSense Left Voice-Coil Actuator
            interleaved[baseIdx + 3] = rightOut; // Rear-Right -> DualSense Right Voice-Coil Actuator
            for (int c = 4; c < channels; c++)
                interleaved[baseIdx + c] = 0f;
        }
    }

    private void EnqueueSubTickSlice(in HdHapticsSnapshot hd)
    {
        // Keep queue latency tight (at most 12 samples = 33 ms) so tactile cues stay 1:1 with visuals
        if (_ringCount > 12)
        {
            int drop = _ringCount - 6;
            _ringHead = (_ringHead + drop) % SubTickRingCapacity;
            _ringCount -= drop;
        }

        // Blend stereo 360 Hz road wave + 360 Hz steering-column FFB micro-detail
        float ffbGain = hd.SteerFfbWave360.IsValid ? 0.78f : 0f;
        float roadGain = (hd.RoadWaveLeft360.IsValid || hd.RoadWaveRight360.IsValid) ? 1.0f : 0f;
        float bias = Math.Clamp(hd.TireSlipBias, -1f, 1f);
        float ffbL = 0.5f - (0.35f * bias);
        float ffbR = 0.5f + (0.35f * bias);

        for (int k = 0; k < 6; k++)
        {
            float rl = hd.RoadWaveLeft360.IsValid ? hd.RoadWaveLeft360.Sample(k) * roadGain : 0f;
            float rr = hd.RoadWaveRight360.IsValid ? hd.RoadWaveRight360.Sample(k) * roadGain : 0f;
            float st = hd.SteerFfbWave360.IsValid ? hd.SteerFfbWave360.Sample(k) * ffbGain : 0f;

            int writeIdx = (_ringHead + _ringCount) % SubTickRingCapacity;
            if (_ringCount < SubTickRingCapacity)
            {
                _ringLeft[writeIdx] = Math.Clamp(rl + (st * ffbL), -1f, 1f);
                _ringRight[writeIdx] = Math.Clamp(rr + (st * ffbR), -1f, 1f);
                _ringCount++;
            }
        }
    }

    private void Sample360HzRoadWaves(out float left, out float right)
    {
        _ringFrac += _subTickStepPerSample;
        while (_ringFrac >= 1f)
        {
            _ringFrac -= 1f;
            _ringPrevL = _ringCurL;
            _ringPrevR = _ringCurR;
            if (_ringCount > 0)
            {
                _ringCurL = _ringLeft[_ringHead];
                _ringCurR = _ringRight[_ringHead];
                _ringHead = (_ringHead + 1) % SubTickRingCapacity;
                _ringCount--;
            }
            else
            {
                _ringCurL *= 0.80f;
                _ringCurR *= 0.80f;
            }
        }

        float interpL = _ringPrevL + ((_ringCurL - _ringPrevL) * _ringFrac);
        float interpR = _ringPrevR + ((_ringCurR - _ringPrevR) * _ringFrac);

        _roadLpL += (interpL - _roadLpL) * _roadLpAlpha;
        _roadLpR += (interpR - _roadLpR) * _roadLpAlpha;

        left = _roadLpL;
        right = _roadLpR;
    }

    private float AdvanceSin(ref double phaseCycles, float freqHz)
    {
        double p = phaseCycles;
        phaseCycles = (p + (freqHz * _invSampleRate)) % 1.0;
        return MathF.Sin((float)(p * 2.0 * Math.PI));
    }

    private float NextWhiteNoise()
    {
        uint x = _rng;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _rng = x;
        return ((x & 0x00FFFFFFu) / 8388607.5f) - 1f;
    }

    private float ApplyDcBlock(float x, ref float prevIn, ref float prevOut)
    {
        float y = x - prevIn + (_dcR * prevOut);
        prevIn = x;
        prevOut = y;
        return y;
    }

    private static float ShapeSubtleRoad(float x)
    {
        float ax = MathF.Abs(x);
        if (ax < 0.008f)
            return 0f;
        return MathF.Sign(x) * MathF.Pow(Math.Min(ax, 1f), 0.82f);
    }

    private static float SoftLimit(float x)
    {
        if (MathF.Abs(x) < 1e-5f)
            return 0f;
        return MathF.Tanh(x * 1.25f) * 0.96f;
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / Math.Max(1e-6f, edge1 - edge0), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static void ComputePanWeights(
        bool enableSpatialPan,
        float panStrength,
        float sideBias,
        float baseBalance,
        out float leftWeight,
        out float rightWeight)
    {
        float rightShare = Math.Clamp(baseBalance, 0f, 1f);
        float leftShare = 1f - rightShare;

        if (enableSpatialPan && panStrength > 0.01f)
        {
            float clampedBias = Math.Clamp(sideBias, -1f, 1f);
            float absBias = MathF.Abs(clampedBias);
            if (absBias > 0.02f)
            {
                float shaped = MathF.Sign(clampedBias) * Math.Clamp(MathF.Pow(absBias, 0.58f) * 1.15f, 0f, 1f);
                float spatialRight = 0.5f + (0.5f * shaped);
                float spatialLeft = 1f - spatialRight;
                float blend = Math.Clamp(panStrength * MathF.Pow(absBias, 0.50f) * 1.12f, 0f, 1f);
                leftShare = (leftShare * (1f - blend)) + (spatialLeft * blend);
                rightShare = (rightShare * (1f - blend)) + (spatialRight * blend);
            }
        }

        leftWeight = Math.Clamp(leftShare * 1.55f, 0.04f, 1.45f);
        rightWeight = Math.Clamp(rightShare * 1.55f, 0.04f, 1.45f);
    }
}
