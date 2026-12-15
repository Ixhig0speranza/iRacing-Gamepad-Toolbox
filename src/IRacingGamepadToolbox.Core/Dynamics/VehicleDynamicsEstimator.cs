using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Dynamics;

/// <summary>
/// Clean-room first-principles 4-wheel vehicle dynamics estimator modeled after proven dual-motor
/// motorsport haptics architecture (low-frequency mass layer + high-frequency tire detail layer):
///   - 4-wheel dynamic load transfer (static + pitch + roll + shock deflection) & friction circle
///   - Real-kerb surface detection (ZERO false asphalt ShockVel buzz)
///   - Pre-filtered discrete Schmitt-trigger suspension impact detector (crisp "thump", zero rapid road chatter)
///   - Corrected iRacing Clutch convention (1.0 = engaged, 0.0 = pressed) & gamepad-friendly steer/slip scaling
///   - Native 60 Hz tick deduplication for glitch-free derivatives.
/// </summary>
public sealed class VehicleDynamicsEstimator
{
    private const float Gravity = 9.81f;
    private const float BaseMuReference = 1.15f;

    // Stays at golden 1.15G reference for GT/MX-5/Cup/NASCAR; gently raises only for high-aero >1.95G cars.
    private float _muReference = BaseMuReference;

    // 4-corner stateful baselines: 0=LF, 1=RF, 2=LR, 3=RR
    private readonly float[] _loadBaseline = new float[4];
    private readonly float[] _deflBaseline = new float[4];
    private readonly float[] _smoothedUtil = new float[4];
    private readonly float[] _cornerShockBase = new float[4];
    private readonly float[] _prevCornerPeak = new float[4];
    private readonly float[] _cornerOscEnv = new float[4];

    // Discrete Schmitt-trigger impact detector state (0=Left, 1=Right)
    private float _vertBaseline = Gravity;
    private float _rollRateBase;
    private float _pitchRateBase;
    private float _steerTorqueBase;
    private float _steerTorqueScale = 10.0f;
    private float _prevVertHp;
    private float _prevRollHp;
    private float _prevPitchHp;
    private float _prevTorqueHp;
    private float _vertOscEnv;
    private float _rollOscEnv;
    private float _torqueOscEnv;
    private float _latchedChassisKerbSide;
    private bool _sessionHasLiveShock;
    private readonly float[] _impactCooldown = new float[2];
    private readonly bool[] _impactArmed = [true, true];
    private readonly float[] _impactHeld = new float[2];
    private bool _prevOffTrack;
    private bool _prevOnKerbL;
    private bool _prevOnKerbR;
    private TrackSurfaceKind _prevTrackSurface = TrackSurfaceKind.NotInWorld;

    // Duplicate 60 Hz tick protection
    private int _lastTickCount = int.MinValue;
    private float _accumulatedTickDt;
    private float _prevSpeed;
    private float _prevRpm;
    private float _prevLonAccel;
    private float _prevLatAccel;
    private float _prevSteerAngle;
    private float _prevYawRate;
    private int _prevGear;
    private bool _initialized;

    // Cached per-tick derivatives
    private float _cachedSpeedAccel;
    private float _cachedRpmRate;
    private float _cachedSteerRate;
    private float _cachedYawAccel;
    private float _cachedLatAccelRate;
    private float _cachedLonRebound;

    // Smoothed slip & trigger hold envelopes
    private float _spinSignal;
    private float _absHoldEnv;
    private float _lockupHoldEnv;
    private float _tcHoldEnv;
    private float _prevBrake;
    private float _brakePeakDecelG;
    private float _prevLongAccelForTc;

    // Physical steering-rack pneumatic-trail / front-understeer state
    private bool _sessionHasSteerTorque;
    private float _smoothedSteerTorqueAbs;
    private float _linearSteerStiffnessNm = 18.0f;
    private float _cornerPeakSteerTorqueNm;
    private float _cornerSteerAtPeakTorque;
    private int _cornerSteerSign;

    // Shift-kick pulse timer
    private float _shiftPulseRemainingSec;
    private float _shiftPulseDurationSec = 0.090f;
    private float _shiftPulseIntensity;

    private string _lastCarPath = string.Empty;

    public void Reset()
    {
        _muReference = BaseMuReference;
        Array.Clear(_loadBaseline);
        Array.Clear(_deflBaseline);
        Array.Clear(_smoothedUtil);
        Array.Clear(_cornerShockBase);
        Array.Clear(_prevCornerPeak);
        Array.Clear(_cornerOscEnv);

        _vertBaseline = Gravity;
        _rollRateBase = 0f;
        _pitchRateBase = 0f;
        _steerTorqueBase = 0f;
        _steerTorqueScale = 10.0f;
        _prevVertHp = 0f;
        _prevRollHp = 0f;
        _prevPitchHp = 0f;
        _prevTorqueHp = 0f;
        _vertOscEnv = 0f;
        _rollOscEnv = 0f;
        _torqueOscEnv = 0f;
        _latchedChassisKerbSide = 0f;
        _sessionHasLiveShock = false;
        Array.Clear(_impactCooldown);
        _impactArmed[0] = true;
        _impactArmed[1] = true;
        Array.Clear(_impactHeld);
        _prevOffTrack = false;
        _prevOnKerbL = false;
        _prevOnKerbR = false;
        _prevTrackSurface = TrackSurfaceKind.NotInWorld;

        _lastTickCount = int.MinValue;
        _accumulatedTickDt = 0f;
        _initialized = false;
        _cachedSpeedAccel = 0f;
        _cachedRpmRate = 0f;
        _cachedSteerRate = 0f;
        _cachedYawAccel = 0f;
        _cachedLatAccelRate = 0f;
        _cachedLonRebound = 0f;

        _spinSignal = 0f;
        _absHoldEnv = 0f;
        _lockupHoldEnv = 0f;
        _tcHoldEnv = 0f;
        _prevBrake = 0f;
        _brakePeakDecelG = 0f;
        _prevLongAccelForTc = 0f;
        _sessionHasSteerTorque = false;
        _smoothedSteerTorqueAbs = 0f;
        _linearSteerStiffnessNm = 18.0f;
        _cornerPeakSteerTorqueNm = 0f;
        _cornerSteerAtPeakTorque = 0f;
        _cornerSteerSign = 0;
        _shiftPulseRemainingSec = 0f;
        _shiftPulseIntensity = 0f;
    }

    public DynamicsState Update(in TelemetryFrame frame, SessionMetadata session, double deltaSeconds, float shiftPulseDurationMs = 90f)
    {
        if (!string.Equals(_lastCarPath, session.CarPath, StringComparison.OrdinalIgnoreCase))
        {
            _lastCarPath = session.CarPath;
            Reset();
        }

        if (!frame.IsOnTrack || frame.IsInGarage)
        {
            _initialized = false;
            _lastTickCount = int.MinValue;
            _shiftPulseRemainingSec = 0f;
            _absHoldEnv = 0f;
            _lockupHoldEnv = 0f;
            _tcHoldEnv = 0f;
            _spinSignal = 0f;
            _prevBrake = 0f;
            _brakePeakDecelG = 0f;
            _prevLongAccelForTc = 0f;
            _smoothedSteerTorqueAbs = 0f;
            _cornerPeakSteerTorqueNm = 0f;
            _cornerSteerAtPeakTorque = 0f;
            _cornerSteerSign = 0;
            _impactHeld[0] = 0f;
            _impactHeld[1] = 0f;
            return default;
        }

        float dt = (float)Math.Clamp(deltaSeconds, 1.0 / 360.0, 0.1);
        _shiftPulseDurationSec = Math.Clamp(shiftPulseDurationMs / 1000f, 0.035f, 0.30f);

        float speedMs = Math.Max(0f, frame.SpeedMetersPerSecond);
        float speedKph = speedMs * 3.6f;
        float speedScale = Clamp01((speedKph - 8f) / 120f);

        if (!_initialized)
        {
            _initialized = true;
            _lastTickCount = frame.TickCount;
            _accumulatedTickDt = 0f;
            _prevSpeed = speedMs;
            _prevRpm = frame.Rpm;
            _prevLonAccel = frame.LongitudinalAccel;
            _prevLatAccel = frame.LateralAccel;
            _prevSteerAngle = frame.SteeringWheelAngleRad;
            _prevYawRate = frame.YawRateRadPerSec;
            _prevGear = frame.Gear;
            // Initialize vertical baseline to physical 1G gravity unless the car spawns on steep banking (>3.5 m/s^2 offset),
            // preventing a transient frame-0 vertical jitter from creating a 2x tick-1 false impact delta.
            _vertBaseline = Math.Abs(frame.VerticalAccel - Gravity) > 3.5f && Math.Abs(frame.VerticalAccel) > 0.5f
                ? frame.VerticalAccel
                : Gravity;
            _rollRateBase = 0f;
            _pitchRateBase = 0f;
            _steerTorqueBase = frame.SteeringWheelTorqueNm;
            _prevVertHp = 0f;
            _prevRollHp = 0f;
            _prevPitchHp = 0f;
            _prevTorqueHp = 0f;
            _vertOscEnv = 0f;
            _rollOscEnv = 0f;
            _torqueOscEnv = 0f;
            _latchedChassisKerbSide = 0f;
            // Resting suspension velocity is physically 0 m/s; initializing to transient frame-0 velocity creates a false tick-1 delta.
            Array.Clear(_cornerShockBase);
            _prevCornerPeak[0] = frame.HasSubTickShock ? frame.ShockVelPeakLF : frame.ShockVelLF;
            _prevCornerPeak[1] = frame.HasSubTickShock ? frame.ShockVelPeakRF : frame.ShockVelRF;
            _prevCornerPeak[2] = frame.HasSubTickShock ? frame.ShockVelPeakLR : frame.ShockVelLR;
            _prevCornerPeak[3] = frame.HasSubTickShock ? frame.ShockVelPeakRR : frame.ShockVelRR;
            Array.Clear(_cornerOscEnv);
            _prevOffTrack = frame.TrackSurface == TrackSurfaceKind.OffTrack;
            _prevOnKerbL = false;
            _prevOnKerbR = false;
            _prevTrackSurface = frame.TrackSurface;
        }

        // 1. Update finite-difference derivatives ONLY when a fresh telemetry tick arrives
        _accumulatedTickDt += dt;
        bool isNewTick = frame.TickCount == 0 || frame.TickCount != _lastTickCount;
        if (isNewTick)
        {
            float tickDt = Math.Clamp(_accumulatedTickDt, 1.0f / 240.0f, 0.1f);
            _cachedSpeedAccel = (speedMs - _prevSpeed) / tickDt;
            _cachedRpmRate = (frame.Rpm - _prevRpm) / tickDt;
            _cachedSteerRate = (frame.SteeringWheelAngleRad - _prevSteerAngle) / tickDt;
            _cachedYawAccel = (frame.YawRateRadPerSec - _prevYawRate) / tickDt;
            _cachedLatAccelRate = (frame.LateralAccel - _prevLatAccel) / tickDt;
            _cachedLonRebound = Math.Max(0f, (frame.LongitudinalAccel - _prevLonAccel) / tickDt);

            if (frame.Gear != _prevGear && frame.Gear > 0 && _prevGear > 0 && speedKph > 12f)
            {
                _shiftPulseRemainingSec = _shiftPulseDurationSec;
                _shiftPulseIntensity = frame.Gear > _prevGear ? 1.0f : 0.85f;
            }

            _prevSpeed = speedMs;
            _prevRpm = frame.Rpm;
            _prevLonAccel = frame.LongitudinalAccel;
            _prevLatAccel = frame.LateralAccel;
            _prevSteerAngle = frame.SteeringWheelAngleRad;
            _prevYawRate = frame.YawRateRadPerSec;
            _prevGear = frame.Gear;
            _lastTickCount = frame.TickCount;
            _accumulatedTickDt = 0f;
        }

        // 2. Real-time peak-grip ceiling adaptation:
        //    Starts at golden 1.15G baseline (road/MX-5), and adapts smoothly upward on track whenever
        //    a higher-grip car (GT3 1.5-1.8G, LMP/Formula 2.0-3.2G) cleanly sustains higher G without ABS.
        float latG = Math.Abs(frame.LateralAccel) / Gravity;
        float longG = frame.LongitudinalAccel / Gravity;
        float totalG = MathF.Sqrt((latG * latG) + (longG * longG));
        if (speedKph > 70f && frame.TrackSurface == TrackSurfaceKind.OnTrack && !frame.BrakeAbsActive && totalG > _muReference * 1.04f)
        {
            float targetMu = Math.Clamp(totalG * 0.96f, BaseMuReference, 3.20f);
            if (targetMu > _muReference)
                _muReference = Ema(_muReference, targetMu, dt, 0.65f);
        }

        // 3. Normalized RPM & redline cue (suppressed while Pit Speed Limiter is active so pit rev-hold never buzzes RT)
        bool pitLimiterActive = frame.PitSpeedLimiterActive || (frame.EngineWarnings & 0x10) != 0;
        float idleRpm = Math.Max(500f, session.IdleRpm);
        float redlineRpm = Math.Max(idleRpm + 1000f, session.RedlineRpm);
        float normRpm = Clamp01((frame.Rpm - idleRpm) / (redlineRpm - idleRpm));
        float redlineCue = pitLimiterActive
            ? 0f
            : frame.ShiftIndicatorPct > 0.01f
                ? Clamp01(frame.ShiftIndicatorPct)
                : Clamp01((frame.Rpm - session.ShiftLightFirstRpm) / Math.Max(200f, session.ShiftLightBlinkRpm - session.ShiftLightFirstRpm));

        // 4. Reconstruct 4-wheel vertical loads, forces, friction-circle utilization & slip
        //    Corner order: 0=LF, 1=RF, 2=LR, 3=RR
        ReadOnlySpan<float> shockDefls = [frame.ShockDeflLF, frame.ShockDeflRF, frame.ShockDeflLR, frame.ShockDeflRR];
        ReadOnlySpan<float> shockVels = [frame.ShockVelLF, frame.ShockVelRF, frame.ShockVelLR, frame.ShockVelRR];
        ReadOnlySpan<float> brakePresses = [Math.Max(0f, frame.BrakePressLF), Math.Max(0f, frame.BrakePressRF), Math.Max(0f, frame.BrakePressLR), Math.Max(0f, frame.BrakePressRR)];
        ReadOnlySpan<float> nativeGrips = [frame.NativeGripLF, frame.NativeGripRF, frame.NativeGripLR, frame.NativeGripRR];
        ReadOnlySpan<float> nativeSlips = [frame.NativeSlipLF, frame.NativeSlipRF, frame.NativeSlipLR, frame.NativeSlipRR];
        ReadOnlySpan<float> wheelSpeeds = [frame.WheelSpeedLF, frame.WheelSpeedRF, frame.WheelSpeedLR, frame.WheelSpeedRR];

        float latSign = frame.LateralAccel >= 0f ? 1f : -1f;
        float pitchShift = Clamp01(Math.Abs(longG) / 1.2f) * 2400f * (longG < 0f ? 1f : -1f);
        float rollShift = Clamp01(latG / 1.2f) * 2200f;

        Span<float> fz = stackalloc float[4];
        Span<float> fzNorm = stackalloc float[4];
        Span<bool> isOuter = stackalloc bool[4];
        float totalFz = 0f;

        for (int i = 0; i < 4; i++)
        {
            bool isFront = i < 2;
            bool isLeft = (i & 1) == 0;
            bool outer = (isLeft && latSign < 0f) || (!isLeft && latSign > 0f);
            isOuter[i] = outer;

            float load = isFront ? 5600f : 5200f;
            load += pitchShift * (isFront ? 0.5f : -0.5f);
            load += rollShift * (outer ? 0.5f : -0.4f);

            float defl = shockDefls[i];
            if (Math.Abs(defl) > 1e-5f)
            {
                if (_deflBaseline[i] == 0f)
                    _deflBaseline[i] = defl;
                _deflBaseline[i] = Ema(_deflBaseline[i], defl, dt, 3.0f);
                float deltaDefl = defl - _deflBaseline[i];
                load *= 1f + Math.Clamp(deltaDefl * 6.0f, -0.25f, 0.35f);
            }

            load = Math.Max(300f, load);
            fz[i] = load;
            totalFz += load;

            if (_loadBaseline[i] <= 0f)
                _loadBaseline[i] = load;
            else
                _loadBaseline[i] = Ema(_loadBaseline[i], load, dt, 2.5f);

            fzNorm[i] = Math.Clamp(load / Math.Max(_loadBaseline[i], 500f), 0.15f, 2.0f);
        }

        float totalBrakePress = brakePresses[0] + brakePresses[1] + brakePresses[2] + brakePresses[3];
        bool braking = frame.Brake > 0.05f || longG < -0.03f;
        bool driving = frame.Throttle > 0.18f && frame.LongitudinalAccel > -0.5f;

        Span<float> util = stackalloc float[4];
        Span<float> tension = stackalloc float[4];
        Span<float> slide = stackalloc float[4];
        Span<float> lockup = stackalloc float[4];
        Span<float> wheelSpin = stackalloc float[4];

        for (int i = 0; i < 4; i++)
        {
            bool isFront = i < 2;
            float fx = 0f;
            if (braking)
            {
                float brakeU = Clamp01(Math.Abs(longG) / _muReference);
                float dist = totalBrakePress > 1.0f
                    ? brakePresses[i] / totalBrakePress
                    : (isFront ? 0.31f : 0.19f);
                fx = -brakeU * totalFz * dist;
            }
            else if (longG > 0.03f)
            {
                float driveU = Clamp01(longG / _muReference);
                float dist = isFront ? 0.175f : 0.325f;
                fx = driveU * totalFz * dist;
            }

            float fy = latG > 0.01f
                ? latG * totalFz * (isOuter[i] ? 0.30f : 0.20f) * latSign
                : 0f;

            float rawUtil = frame.HasNativeTireData
                ? Math.Max(0f, nativeGrips[i])
                : MathF.Sqrt((fx * fx) + (fy * fy)) / Math.Max(fz[i], 200f) / _muReference;

            _smoothedUtil[i] = Ema(_smoothedUtil[i], rawUtil, dt, 0.030f);
            util[i] = _smoothedUtil[i];

            // Conservative reconstructed longitudinal slip (or native TireXX_SLIP when exported)
            float slipVal;
            if (frame.HasNativeTireData)
            {
                slipVal = Math.Clamp(nativeSlips[i], -0.6f, 0.9f);
            }
            else if (braking && longG <= 0.03f)
            {
                if (frame.BrakeAbsActive)
                {
                    slipVal = 0.18f + (0.34f * frame.Brake);
                }
                else
                {
                    float decelG = Math.Max(0f, -longG);
                    // Realistic non-ABS lockup check: detect deceleration loss under firm-to-heavy braking
                    float expectedDecelG = frame.Brake * 0.86f * _muReference;
                    if (frame.Brake > 0.32f && decelG < expectedDecelG - 0.18f && decelG > 0.08f)
                        slipVal = Math.Clamp((expectedDecelG - decelG) * 1.25f, 0f, 0.55f);
                    else
                        slipVal = frame.Brake * 0.03f;
                }
            }
            else
            {
                slipVal = 0f;
            }

            // Tire tension: clearly builds from 68% -> 98% friction circle (classic weighty steering load-up!)
            tension[i] = SmoothStep(0.68f, 0.98f, util[i]);

            // Tire slide above friction circle peak (keep straight-line ABS separated from lateral slide)
            float uOver = Clamp01((util[i] - 0.96f) / 0.26f);
            float lateralSlipSlide = latG > 0.22f
                ? SmoothStep(0.10f, 0.30f, Math.Abs(slipVal)) * (0.25f + (0.75f * (0.35f + (0.65f * fzNorm[i]))))
                : 0f;
            slide[i] = Clamp01(Math.Max(uOver, lateralSlipSlide));

            // Per-wheel brake lockup
            float brakeSlip = Math.Max(0f, slipVal);
            float lockGate = (frame.Brake > 0.12f || frame.LongitudinalAccel < -1.2f)
                ? (0.30f + (0.70f * fzNorm[i])) * (isFront ? 1.15f : 1.0f)
                : 0f;
            float wLock = SmoothStep(0.15f, 0.45f, brakeSlip) * lockGate;
            if (frame.BrakeAbsActive)
                wLock = Math.Max(wLock, Clamp01(0.25f + (frame.BrakeAbsCutPct * 0.60f)) * lockGate);
            lockup[i] = Clamp01(wLock);

            // Per-wheel drive wheelspin (native wheel speed overshoot or negative slip)
            float driveSlip = Math.Max(0f, -slipVal);
            float wheelOver = wheelSpeeds[i] > 0.5f
                ? Clamp01((wheelSpeeds[i] - (Math.Max(1f, speedMs) * 1.04f)) / Math.Max(1f, speedMs * 0.5f))
                : 0f;
            float spinRaw = Math.Max(SmoothStep(0.08f, 0.25f, driveSlip), wheelOver);
            wheelSpin[i] = Clamp01(spinRaw * (0.35f + (0.65f * (driving ? 1f : 0f))) * (0.50f + (0.50f * fzNorm[i])));
        }

        // 5. Load-weighted grip tension, front slide (understeer) & rear slide (oversteer)
        float maxUtil = Math.Max(Math.Max(util[0], util[1]), Math.Max(util[2], util[3]));
        float gripUtil = Clamp01(maxUtil);

        float tireTension = 0f;
        for (int i = 0; i < 4; i++)
            tireTension = Math.Max(tireTension, tension[i] * (0.35f + (0.65f * fzNorm[i])));
        tireTension = Clamp01(tireTension);

        float latCornerGate = SmoothStep(0.18f, 0.45f, latG);
        float frontSlideTire = Math.Max(slide[0] * (0.40f + (0.60f * fzNorm[0])), slide[1] * (0.40f + (0.60f * fzNorm[1]))) * latCornerGate;
        float rearSlideTire = Math.Max(slide[2] * (0.40f + (0.60f * fzNorm[2])), slide[3] * (0.40f + (0.60f * fzNorm[3]))) * latCornerGate;

        // Gamepad-aware steering reference: at racing speeds, gamepad SteeringWheelAngle typically spans 0.2-1.8 rad
        // even on 900-deg cars (SteeringWheelAngleMax ~ 7.85 rad). Using realistic active-corner lock makes
        // both Understeer and TireScrub feel crisp and responsive on gamepads AND wheels!
        float drivingSteerRef = frame.SteeringWheelAngleMaxRad > 0.2f
            ? Math.Clamp(frame.SteeringWheelAngleMaxRad * 0.30f, 1.0f, 2.2f)
            : 1.8f;
        float absSteerRad = Math.Abs(frame.SteeringWheelAngleRad);
        float steerNormDriving = Clamp01(absSteerRad / drivingSteerRef);

        // Track self-aligning steering-rack torque envelope for physical pneumatic-trail understeer detection
        float rawSteerTqAbs = Math.Abs(frame.SteeringWheelTorqueNm);
        if (rawSteerTqAbs > 0.25f)
            _sessionHasSteerTorque = true;
        _smoothedSteerTorqueAbs = Ema(_smoothedSteerTorqueAbs, rawSteerTqAbs, dt, 0.025f);

        int curSteerSign = absSteerRad > 0.03f ? Math.Sign(frame.SteeringWheelAngleRad) : 0;
        if (latG < 0.20f || curSteerSign == 0 || (curSteerSign != _cornerSteerSign && _cornerSteerSign != 0))
        {
            _cornerPeakSteerTorqueNm = _smoothedSteerTorqueAbs;
            _cornerSteerAtPeakTorque = steerNormDriving;
            _cornerSteerSign = curSteerSign;
        }
        else
        {
            _cornerSteerSign = curSteerSign;
            if (_smoothedSteerTorqueAbs >= _cornerPeakSteerTorqueNm)
            {
                _cornerPeakSteerTorqueNm = _smoothedSteerTorqueAbs;
                _cornerSteerAtPeakTorque = steerNormDriving;
            }
            else if (steerNormDriving < _cornerSteerAtPeakTorque - 0.05f)
            {
                // Driver is unwinding steering cleanly on corner exit — track peak down with lock so exit doesn't false-flag
                _cornerPeakSteerTorqueNm = Ema(_cornerPeakSteerTorqueNm, _smoothedSteerTorqueAbs, dt, 0.060f);
                _cornerSteerAtPeakTorque = steerNormDriving;
            }
        }

        float kinUndersteer = 0f;
        float kinOversteer = 0f;
        if (speedMs > 5.0f)
        {
            float neutralYaw = frame.LateralAccel / speedMs;
            float absYaw = Math.Abs(frame.YawRateRadPerSec);
            float yawExcess = Math.Max(0f, absYaw - Math.Abs(neutralYaw) - 0.05f);
            float counterSteer = (Math.Sign(frame.SteeringWheelAngleRad) != 0 &&
                                  Math.Sign(frame.YawRateRadPerSec) != 0 &&
                                  Math.Sign(frame.SteeringWheelAngleRad) != Math.Sign(frame.YawRateRadPerSec))
                ? Clamp01(absYaw * 1.25f)
                : 0f;

            kinOversteer = Clamp01(
                (yawExcess * 2.2f)
                + (counterSteer * 0.85f)
                + (Clamp01(Math.Abs(_cachedYawAccel) / 3.5f) * Clamp01(gripUtil - 0.55f) * 0.45f));

            // Self-calibrate linear front-axle steering stiffness (Nm per normalized steer unit) in clean mid-load corners
            if (_sessionHasSteerTorque &&
                !frame.BrakeAbsActive &&
                frame.TrackSurface == TrackSurfaceKind.OnTrack &&
                kinOversteer < 0.12f &&
                latG > 0.25f &&
                latG < _muReference * 0.76f &&
                steerNormDriving is > 0.08f and < 0.36f &&
                _smoothedSteerTorqueAbs > 1.2f)
            {
                float observedStiffness = Math.Clamp(_smoothedSteerTorqueAbs / steerNormDriving, 5.0f, 80.0f);
                _linearSteerStiffnessNm = Ema(_linearSteerStiffnessNm, observedStiffness, dt, 0.55f);
            }

            if (latG > 0.38f)
            {
                float yawDeficit = Math.Max(0f, Math.Abs(neutralYaw) - absYaw - 0.025f);

                // Speed-adjusted Ackermann yaw demand: in a slow tight hairpin (e.g. 50 km/h), actual |YawRate| is large
                // and satisfies Ackermann curvature (zero deficit), whereas mid/high-speed push lags behind demanded turn rate!
                float ackermannExpectedYaw = (absSteerRad * speedMs) / (40.0f * (1.0f + (0.0008f * speedMs * speedMs)));
                float ackermannDeficit = Math.Max(0f, ackermannExpectedYaw - absYaw - 0.045f);
                float ackermannPush = Clamp01(ackermannDeficit * 2.15f) * Clamp01((latG - 0.42f) / 0.48f);

                bool addingSteer = Math.Sign(_cachedSteerRate) == Math.Sign(frame.SteeringWheelAngleRad) && Math.Abs(_cachedSteerRate) > 0.10f;
                float latDrop = (addingSteer && Math.Sign(_cachedLatAccelRate) != Math.Sign(frame.LateralAccel))
                    ? Clamp01(Math.Abs(_cachedLatAccelRate) / 8.5f)
                    : 0f;

                // Physical SteeringWheelTorque pneumatic-trail collapse (wheel goes light / plateaus while lock stays high or increases)
                float torqueUndersteer = 0f;
                float healthyTorqueGate = 1.0f;
                if (_sessionHasSteerTorque && steerNormDriving > 0.18f)
                {
                    float torqueDropCue = 0f;
                    if (_cornerPeakSteerTorqueNm > 2.2f && steerNormDriving >= _cornerSteerAtPeakTorque - 0.03f)
                    {
                        float dropRatio = (_cornerPeakSteerTorqueNm - _smoothedSteerTorqueAbs) / _cornerPeakSteerTorqueNm;
                        torqueDropCue = Clamp01((dropRatio - 0.10f) / 0.34f);
                    }

                    float expectedLinearTq = _linearSteerStiffnessNm * Math.Min(steerNormDriving, 0.62f);
                    float stiffnessRatio = expectedLinearTq > 1.5f ? (_smoothedSteerTorqueAbs / expectedLinearTq) : 1.0f;
                    float stiffnessCollapseCue = steerNormDriving > 0.24f && expectedLinearTq > 2.5f
                        ? Clamp01((0.68f - stiffnessRatio) / 0.38f) * Clamp01((latG - 0.42f) / 0.45f)
                        : 0f;

                    torqueUndersteer = Math.Max(torqueDropCue, stiffnessCollapseCue * 0.85f);

                    // When real steering torque is still climbing linearly with steering angle (no trail drop, high stiffness),
                    // suppress heuristic lock-angle push so slow tight hairpins never produce false understeer buzz!
                    if (torqueDropCue < 0.05f && stiffnessRatio > 0.76f)
                        healthyTorqueGate = 0.12f;
                    else if (torqueDropCue < 0.12f && stiffnessRatio > 0.62f)
                        healthyTorqueGate = 0.45f;
                }

                float kinematicPush = Math.Max(
                    ackermannPush,
                    Math.Max(0f, steerNormDriving - 0.26f) * Clamp01((latG - 0.48f) / 0.52f) * 1.15f * (ackermannDeficit > 0.01f ? 1.0f : 0.20f));
                kinematicPush *= healthyTorqueGate;

                kinUndersteer = Clamp01(Math.Max(torqueUndersteer * 0.95f, kinematicPush) + (yawDeficit * 2.8f) + (latDrop * 0.75f))
                                * (1f - (kinOversteer * 0.65f));
            }
        }

        float understeer = Clamp01(Math.Max(frontSlideTire, kinUndersteer));
        float oversteer = Clamp01(Math.Max(rearSlideTire, kinOversteer));

        // 6. Front steering tire scrub (crisp tactile steering bite when turning, 0% on straightaways!)
        float frontMaxFzNorm = Math.Max(fzNorm[0], fzNorm[1]);
        float steerBite = Math.Max(MathF.Pow(steerNormDriving, 0.85f), Clamp01((latG - 0.15f) / 0.95f) * 0.55f * (Math.Abs(frame.SteeringWheelAngleRad) > 0.04f ? 1f : 0f));
        float tireScrub = speedKph >= 5f
            ? Clamp01(steerBite * (0.25f + (0.75f * Clamp01(speedScale / 0.55f))) * (0.45f + (0.55f * frontMaxFzNorm)))
            : 0f;

        // 7. True Kerb & Off-Track Detection (Dual-Layer Sensor Fusion)
        //    Works 100% on ALL live iRacing cars — even when LFshockVel is disk-only (.ibt) & car CG stays on Asphalt!
        //    Layer A: SDK surface material (Rumble1-4, Paint1-2 with vibration confirmation, Grass/Gravel/OffTrack)
        //    Layer B: Per-wheel 360 Hz _ST / 60 Hz shock oscillation asymmetry (when shock channels are exported)
        //    Layer C: 100%-live chassis + 360 Hz steering-column FFB oscillation (RollRate_ST, VertAccel_ST, SteeringWheelTorque_ST)
        ReadOnlySpan<float> shockPeaks = frame.HasSubTickShock
            ? [frame.ShockVelPeakLF, frame.ShockVelPeakRF, frame.ShockVelPeakLR, frame.ShockVelPeakRR]
            : shockVels;
        ReadOnlySpan<float> shockSpans = frame.HasSubTickShock
            ? [frame.ShockVelSpanLF, frame.ShockVelSpanRF, frame.ShockVelSpanLR, frame.ShockVelSpanRR]
            : [0f, 0f, 0f, 0f];

        Span<float> cornerAbsDelta = stackalloc float[4];
        Span<float> cornerActivity = stackalloc float[4];
        bool anyShockSignal = false;
        for (int i = 0; i < 4; i++)
        {
            if (Math.Abs(shockVels[i]) > 0.002f || Math.Abs(shockPeaks[i]) > 0.002f || shockSpans[i] > 0.002f)
                anyShockSignal = true;

            _cornerShockBase[i] = Ema(_cornerShockBase[i], shockVels[i], dt, 0.35f);
            float peak = shockPeaks[i];
            cornerAbsDelta[i] = Math.Abs(peak - _cornerShockBase[i]);

            float tickSwing = Math.Abs(peak - _prevCornerPeak[i]) * 0.58f;
            bool reversedSign = (peak > 0.018f && _prevCornerPeak[i] < -0.018f) || (peak < -0.018f && _prevCornerPeak[i] > 0.018f);
            float subTickOsc = shockSpans[i] > 0.075f ? shockSpans[i] * 0.78f : 0f;
            float tickOsc = reversedSign ? tickSwing : (tickSwing * 0.25f);
            float rawOsc = Math.Max(subTickOsc, tickOsc);

            if (isNewTick)
                _prevCornerPeak[i] = peak;

            // Kerb rib envelope holds cleanly across rib troughs (160ms release) so riding a kerb stays solid
            float oscTau = rawOsc >= _cornerOscEnv[i] ? 0.028f : 0.160f;
            _cornerOscEnv[i] = Ema(_cornerOscEnv[i], rawOsc, dt, oscTau);
            cornerActivity[i] = Math.Max(_cornerOscEnv[i], cornerAbsDelta[i] * 0.85f);
        }

        if (anyShockSignal)
            _sessionHasLiveShock = true;
        bool useChassisFallback = !_sessionHasLiveShock;

        // Layer C: Chassis & 360 Hz FFB baselines (always tracked; used as PRIMARY detector ONLY when car lacks live ShockVel!)
        if (Math.Abs(frame.VerticalAccel) > 0.01f)
            _vertBaseline = Ema(_vertBaseline, frame.VerticalAccel, dt, 0.40f);
        _rollRateBase = Ema(_rollRateBase, frame.RollRateRadPerSec, dt, 0.25f);
        _pitchRateBase = Ema(_pitchRateBase, frame.PitchRateRadPerSec, dt, 0.25f);
        _steerTorqueBase = Ema(_steerTorqueBase, frame.SteeringWheelTorqueNm, dt, 0.065f);
        float absSteerTq = Math.Abs(frame.HasSubTickSteerTorque ? frame.SteerTorquePeakNm : frame.SteeringWheelTorqueNm);
        if (absSteerTq > _steerTorqueScale)
            _steerTorqueScale = Ema(_steerTorqueScale, Math.Min(absSteerTq, 35f), dt, 0.8f);

        float vertHp = frame.VerticalAccel - _vertBaseline;
        float vertDelta = frame.HasSubTickVertAccel
            ? Math.Max(Math.Abs(frame.VertAccelMax - _vertBaseline), Math.Abs(frame.VertAccelMin - _vertBaseline))
            : Math.Abs(vertHp);
        float vertSubSpan = frame.HasSubTickVertAccel ? Math.Max(0f, frame.VertAccelMax - frame.VertAccelMin) : 0f;
        bool vertReversed = (vertHp > 0.25f && _prevVertHp < -0.25f) || (vertHp < -0.25f && _prevVertHp > 0.25f);
        float rawVertOsc = Math.Max(vertSubSpan * 0.65f, vertReversed ? Math.Abs(vertHp - _prevVertHp) * 0.55f : 0f);
        _vertOscEnv = Ema(_vertOscEnv, rawVertOsc, dt, rawVertOsc >= _vertOscEnv ? 0.030f : 0.095f);

        float rollPeak = frame.HasSubTickRollRate ? frame.RollRatePeak : frame.RollRateRadPerSec;
        float rollHp = rollPeak - _rollRateBase;
        bool rollReversed = (rollHp > 0.02f && _prevRollHp < -0.02f) || (rollHp < -0.02f && _prevRollHp > 0.02f);
        float rawRollOsc = Math.Max(
            frame.HasSubTickRollRate ? frame.RollRateSpan * 0.75f : 0f,
            rollReversed ? Math.Abs(rollHp - _prevRollHp) * 0.60f : Math.Abs(rollHp - _prevRollHp) * 0.20f);
        _rollOscEnv = Ema(_rollOscEnv, rawRollOsc, dt, rawRollOsc >= _rollOscEnv ? 0.030f : 0.095f);

        float pitchPeak = frame.HasSubTickPitchRate ? frame.PitchRatePeak : frame.PitchRateRadPerSec;
        float pitchHp = pitchPeak - _pitchRateBase;

        float torquePeak = frame.HasSubTickSteerTorque ? frame.SteerTorquePeakNm : frame.SteeringWheelTorqueNm;
        float torqueHp = torquePeak - _steerTorqueBase;
        float torqueScale = Math.Max(8.0f, _steerTorqueScale);
        float torqueSubOsc = frame.HasSubTickSteerTorque ? (frame.SteerTorqueSpanNm / torqueScale) : 0f;
        float torqueTickOsc = Math.Abs(torqueHp - _prevTorqueHp) * 0.50f / torqueScale;
        float rawTorqueOsc = Math.Max(torqueSubOsc, torqueTickOsc);
        _torqueOscEnv = Ema(_torqueOscEnv, rawTorqueOsc, dt, rawTorqueOsc >= _torqueOscEnv ? 0.025f : 0.090f);

        float rollJerk = isNewTick ? Math.Abs(rollHp - _prevRollHp) / Math.Clamp(dt, 0.005f, 0.05f) : 0f;
        float pitchJerk = isNewTick ? Math.Abs(pitchHp - _prevPitchHp) / Math.Clamp(dt, 0.005f, 0.05f) : 0f;

        if (isNewTick)
        {
            _prevVertHp = vertHp;
            _prevRollHp = rollHp;
            _prevPitchHp = pitchHp;
            _prevTorqueHp = torqueHp;
        }

        // Per-wheel shock kerb signals (calibrated directly against live Nürburgring VLN GT3 telemetry!)
        // Driven by bidirectional oscillation (_cornerOscEnv: 360 Hz sub-tick span + sign reversals) so:
        //   - Normal asphalt 10-216 km/h: SV stays 0.01-0.10 m/s symmetric -> ZERO false kerb!
        //   - Single one-way pothole/bump: triggers PURE SuspensionImpact, NOT fake kerb chatter!
        //   - Red/white kerb ribs (360 Hz span or alternating ribs, or Mat=5/6/9-14): strong directional Kerb + Impact!
        float leftOsc = Math.Max(_cornerOscEnv[0], _cornerOscEnv[2]);
        float rightOsc = Math.Max(_cornerOscEnv[1], _cornerOscEnv[3]);
        float leftAct = Math.Max(cornerActivity[0], cornerActivity[2]);
        float rightAct = Math.Max(cornerActivity[1], cornerActivity[3]);

        float leftOscExcess = Math.Max(0f, leftOsc - Math.Max(0.068f, rightOsc * 1.38f));
        float rightOscExcess = Math.Max(0f, rightOsc - Math.Max(0.068f, leftOsc * 1.38f));
        float asymKerbLeft = Clamp01((leftOscExcess - 0.012f) / 0.11f);
        float asymKerbRight = Clamp01((rightOscExcess - 0.012f) / 0.11f);

        // Two-sided rumble strips / chicane kerbs (cleanly above bumpy asphalt noise floor)
        float symKerbBoth = SmoothStep(0.17f, 0.38f, Math.Min(leftOsc, rightOsc));

        // Secondary flat-kerb confirmation when live ShockVel is active: low/flat kerbs that excite both
        // suspension (>0.075 m/s) AND chassis roll/steering rack register reliably without flat-asphalt false buzz!
        float flatKerbAssist = 0f;
        if (!useChassisFallback && Math.Max(leftAct, rightAct) > 0.075f)
        {
            float rollCue = SmoothStep(0.085f, 0.24f, _rollOscEnv);
            float torqueCue = SmoothStep(0.14f, 0.34f, _torqueOscEnv);
            flatKerbAssist = Clamp01(Math.Min(rollCue, torqueCue) * 0.90f);
        }

        // Chassis/FFB fallback kerb ONLY activates on cars without live ShockVel (prevents flat-asphalt steering/hill false buzz!)
        float chassisKerb = 0f;
        if (useChassisFallback)
        {
            float rollKerb = SmoothStep(0.065f, 0.24f, _rollOscEnv);
            float vertKerb = SmoothStep(1.25f, 3.60f, _vertOscEnv);
            float torqueKerb = SmoothStep(0.085f, 0.28f, _torqueOscEnv);
            chassisKerb = Clamp01(Math.Max(rollKerb, Math.Max(vertKerb, torqueKerb)) + (0.25f * Math.Min(rollKerb, torqueKerb)));

            if (chassisKerb > 0.12f)
            {
                if (Math.Abs(_latchedChassisKerbSide) < 0.25f)
                {
                    if (Math.Abs(rollHp) > 0.05f)
                        _latchedChassisKerbSide = rollHp > 0f ? -1f : 1f;
                    else if (Math.Abs(torqueHp) / torqueScale > 0.10f)
                        _latchedChassisKerbSide = torqueHp > 0f ? -0.85f : 0.85f;
                }
            }
            else
            {
                _latchedChassisKerbSide *= MathF.Exp(-dt / 0.12f);
            }
        }
        else
        {
            _latchedChassisKerbSide = 0f;
        }

        // Track surface materials (iRacing irsdk_TrkSurf):
        //   11..14 = Rumble1..4 (rumble strips)
        //   9..10  = Paint1..2 (painted kerbs / apex paint)
        //   5..6   = Concrete1..2 (Nürburgring/European red-white concrete kerbs)
        //   26..28 = Grasscrete1..2 & Astroturf (FIA kerb-exit strips!)
        //   15..25 = Grass/Dirt/Sand/Gravel (off-track)
        bool onRumbleMaterial = frame.TrackSurfaceMaterial is >= 11 and <= 14;
        bool onAstroturfOrGrasscrete = frame.TrackSurfaceMaterial is >= 26 and <= 28;
        bool onPaintedKerb = (frame.TrackSurfaceMaterial is 9 or 10) && (Math.Max(leftAct, rightAct) > 0.045f || chassisKerb > 0.08f || flatKerbAssist > 0.08f);
        bool onConcreteKerb = (frame.TrackSurfaceMaterial is 5 or 6) && (Math.Max(leftAct, rightAct) > 0.065f || Math.Max(asymKerbLeft, asymKerbRight) > 0.10f);
        bool onLooseMaterial = frame.TrackSurfaceMaterial is >= 15 and <= 25;
        bool isOffTrack = frame.TrackSurface == TrackSurfaceKind.OffTrack || onLooseMaterial;

        bool perWheelKerbL = frame.SurfaceTypeLF == 6 || frame.SurfaceTypeLR == 6 || frame.RumblePitchLF > 0.05f || frame.RumblePitchLR > 0.05f;
        bool perWheelKerbR = frame.SurfaceTypeRF == 6 || frame.SurfaceTypeRR == 6 || frame.RumblePitchRF > 0.05f || frame.RumblePitchRR > 0.05f;
        float maxRumblePitch = Math.Max(Math.Max(frame.RumblePitchLF, frame.RumblePitchRF), Math.Max(frame.RumblePitchLR, frame.RumblePitchRR));

        bool surfaceKerbActive = isOffTrack || onRumbleMaterial || onAstroturfOrGrasscrete || onPaintedKerb || onConcreteKerb || perWheelKerbL || perWheelKerbR;
        float avgFzNorm = 0.25f * (fzNorm[0] + fzNorm[1] + fzNorm[2] + fzNorm[3]);
        float kerbEnergy = 0f;
        if (speedKph > 5f)
        {
            if (surfaceKerbActive)
            {
                float strength = (0.45f + (0.55f * speedScale)) * (0.55f + (0.45f * avgFzNorm));
                if (isOffTrack)
                    strength += 0.22f;
                if (maxRumblePitch > 0.05f)
                    strength += Clamp01(maxRumblePitch / 60f) * 0.45f;
                kerbEnergy = Clamp01(strength);
            }

            float shockKerb = Math.Max(Math.Max(asymKerbLeft, asymKerbRight), Math.Max(symKerbBoth, flatKerbAssist));
            float fusedKerb = Math.Max(shockKerb, chassisKerb);
            if (fusedKerb > 0.02f)
            {
                float scaled = Clamp01(fusedKerb * (0.50f + (0.50f * speedScale)) * (0.70f + (0.30f * avgFzNorm)));
                kerbEnergy = Math.Max(kerbEnergy, scaled);
            }
        }

        float offTrackRoughness = (isOffTrack && speedKph > 5f)
            ? Clamp01(0.45f + (0.55f * speedScale))
            : 0f;

        float kerbSideBias = 0f;
        if (kerbEnergy > 0.02f)
        {
            float leftCue = (perWheelKerbL ? 1.0f : 0f) + ((frame.RumblePitchLF + frame.RumblePitchLR) * 0.04f) + (asymKerbLeft * 1.4f) + (_sessionHasLiveShock ? leftAct : 0f);
            float rightCue = (perWheelKerbR ? 1.0f : 0f) + ((frame.RumblePitchRF + frame.RumblePitchRR) * 0.04f) + (asymKerbRight * 1.4f) + (_sessionHasLiveShock ? rightAct : 0f);
            if (leftCue + rightCue > 0.04f)
                kerbSideBias = Math.Clamp((rightCue - leftCue) / (rightCue + leftCue + 1e-4f) * 1.35f, -1f, 1f);
            else if (Math.Abs(_latchedChassisKerbSide) > 0.10f)
                kerbSideBias = Math.Clamp(_latchedChassisKerbSide, -1f, 1f);
        }

        // Crisp speed-scaled kerb rib frequency (16-38 Hz) for tactile red/white kerb rib chatter
        float kerbPitchHintHz = maxRumblePitch > 1.0f
            ? Math.Clamp(maxRumblePitch, 16f, 40f)
            : Math.Clamp(16f + (0.16f * Math.Max(0f, speedKph - 20f)), 16f, 38f);

        // 8. Discrete Schmitt-Trigger Suspension Impact Detector
        //    When live ShockVel_ST is present (real Ferrari 296 GT3 etc.):
        //      - Driven cleanly by 360 Hz ShockVel peaks (>0.15 m/s) + extreme bottom-out VertAccel (>4.5 m/s^2),
        //      - ZERO false saturation on normal 10-216 km/h hilly asphalt (SV <= 0.10 m/s)!
        //    When ShockVel is absent (disk-only fallback):
        //      - Driven by VertAccel + PitchRate + RollRate + SteeringTorque!
        Span<float> sideShockHit = stackalloc float[2];
        for (int side = 0; side < 2; side++)
        {
            int frontIdx = side;     // 0=LF, 1=RF
            int rearIdx = side + 2;  // 2=LR, 3=RR
            float hitF = Clamp01((cornerAbsDelta[frontIdx] - 0.15f) / 0.38f);
            float hitR = Clamp01((cornerAbsDelta[rearIdx] - 0.15f) / 0.38f);
            sideShockHit[side] = Math.Max(hitF, hitR);
        }

        float vertHit = useChassisFallback
            ? Clamp01((vertDelta - 1.05f) / 2.60f)
            : Clamp01((vertDelta - 4.50f) / 6.00f); // Live-shock mode: only massive jump landings / bottom-outs (>0.45G vert jolt!)
        float rollHit = useChassisFallback
            ? Math.Max(Clamp01((Math.Abs(rollHp) - 0.11f) / 0.34f), Clamp01((rollJerk - 3.2f) / 10.0f))
            : 0f;
        float pitchHit = useChassisFallback
            ? Math.Max(Clamp01((Math.Abs(pitchHp) - 0.10f) / 0.32f), Clamp01((pitchJerk - 3.0f) / 10.0f))
            : 0f;
        float torqueShockHit = useChassisFallback
            ? Clamp01(((Math.Abs(torqueHp) / torqueScale) - 0.16f) / 0.34f)
            : 0f;

        bool kerbActiveL = (kerbEnergy > 0.25f && kerbSideBias <= 0.20f) || perWheelKerbL || asymKerbLeft > 0.25f;
        bool kerbActiveR = (kerbEnergy > 0.25f && kerbSideBias >= -0.20f) || perWheelKerbR || asymKerbRight > 0.25f;
        bool offTrackEntry = (isOffTrack && !_prevOffTrack)
                             || (frame.TrackSurface != _prevTrackSurface &&
                                 frame.TrackSurface == TrackSurfaceKind.OffTrack);
        bool sideEntryL = offTrackEntry || (kerbActiveL && !_prevOnKerbL);
        bool sideEntryR = offTrackEntry || (kerbActiveR && !_prevOnKerbR);

        bool leftDominantHit = sideShockHit[0] > sideShockHit[1] + 0.12f;
        bool rightDominantHit = sideShockHit[1] > sideShockHit[0] + 0.12f;
        if (!leftDominantHit && !rightDominantHit && useChassisFallback && rollHit > 0.18f)
        {
            if (rollHp > 0.08f) leftDominantHit = true;
            else if (rollHp < -0.08f) rightDominantHit = true;
        }

        float symChassisHit = Math.Max(vertHit, Math.Max(pitchHit * 0.90f, torqueShockHit * 0.85f));
        for (int side = 0; side < 2; side++)
        {
            _impactCooldown[side] = Math.Max(0f, _impactCooldown[side] - dt);

            bool suppressedOpposite = (side == 0 && rightDominantHit) || (side == 1 && leftDominantHit);
            float sideChassisHit = suppressedOpposite ? 0f : Math.Max(symChassisHit, rollHit);
            float energy = Math.Max(sideShockHit[side], sideChassisHit);
            energy *= 0.60f + (0.40f * speedScale);

            float trigger = 0f;
            bool sideEntry = side == 0 ? sideEntryL : sideEntryR;
            if (sideEntry && speedKph > 8f)
                trigger = offTrackEntry ? 0.90f : 0.72f;

            if (energy < 0.10f)
                _impactArmed[side] = true;

            if (energy > 0.15f && _impactArmed[side] && _impactCooldown[side] <= 0f)
            {
                float punch = Clamp01(0.36f + (((energy - 0.15f) / 0.50f) * 0.64f));
                trigger = Math.Max(trigger, punch);
                _impactArmed[side] = false;
                _impactCooldown[side] = 0.065f;
            }
            else if (energy > 0.15f && !_impactArmed[side] && _impactCooldown[side] > 0.025f)
            {
                float punch = Clamp01(0.36f + (((energy - 0.15f) / 0.50f) * 0.64f));
                trigger = Math.Max(trigger, punch);
            }

            float decayed = _impactHeld[side] * MathF.Exp(-dt / 0.100f);
            _impactHeld[side] = Math.Max(decayed, trigger);
        }

        _prevOffTrack = isOffTrack;
        _prevOnKerbL = kerbActiveL;
        _prevOnKerbR = kerbActiveR;
        _prevTrackSurface = frame.TrackSurface;

        float suspensionImpact = Clamp01(Math.Max(_impactHeld[0], _impactHeld[1]));
        float impactSideBias = (_impactHeld[0] + _impactHeld[1]) > 0.03f
            ? Math.Clamp((_impactHeld[1] - _impactHeld[0]) / (_impactHeld[1] + _impactHeld[0] + 1e-4f) * 1.25f, -1f, 1f)
            : 0f;

        // 9. Braking: crisp zero-lag ABS (30 ms release, instant off on brake release),
        //    true physical Non-ABS Lockup (peak-decel drop while brake held + rebound + slip), and Brake Pitch Load.
        float absReleaseDecay = MathF.Exp(-dt / 0.030f);
        float lockReleaseDecay = MathF.Exp(-dt / 0.038f);
        float rawAbs = frame.BrakeAbsActive
            ? Clamp01(frame.BrakeAbsCutPct > 0.02f ? 0.45f + (0.55f * frame.BrakeAbsCutPct) : 0.85f)
            : 0f;
        _absHoldEnv = frame.Brake < 0.10f && !frame.BrakeAbsActive
            ? 0f
            : Math.Max(rawAbs, _absHoldEnv * absReleaseDecay);
        float absPulse = _absHoldEnv > 0.06f ? _absHoldEnv : 0f;

        float curDecelG = Math.Max(0f, -longG);
        if (frame.Brake > 0.25f && !frame.BrakeAbsActive && speedKph > 15f)
        {
            if (curDecelG > _brakePeakDecelG)
                _brakePeakDecelG = curDecelG;
            else
                _brakePeakDecelG = Ema(_brakePeakDecelG, curDecelG, dt, 0.45f);
        }
        else
        {
            _brakePeakDecelG = 0f;
        }

        // True physical lockup drop: brake pedal held steady/increasing while deceleration suddenly falls off peak
        float decelDropLock = (!frame.BrakeAbsActive &&
                               frame.Brake > 0.30f &&
                               frame.Brake >= _prevBrake - 0.025f &&
                               speedKph > 18f &&
                               _brakePeakDecelG > 0.45f &&
                               curDecelG < _brakePeakDecelG - 0.14f)
            ? Clamp01((_brakePeakDecelG - curDecelG - 0.14f) / 0.40f) * 0.85f
            : 0f;
        _prevBrake = frame.Brake;

        float maxWheelLockup = 0f;
        for (int i = 0; i < 4; i++)
            maxWheelLockup = Math.Max(maxWheelLockup, lockup[i] * (0.35f + (0.65f * fzNorm[i])));
        float reboundLock = (!frame.BrakeAbsActive && frame.Brake > 0.30f && speedKph > 16f)
            ? Clamp01((_cachedLonRebound - 4.5f) / 14.0f) * 0.55f
            : 0f;
        float rawNonAbsLock = !frame.BrakeAbsActive
            ? Clamp01(Math.Max(maxWheelLockup, Math.Max(reboundLock, decelDropLock)))
            : 0f;
        _lockupHoldEnv = frame.Brake < 0.10f
            ? 0f
            : Math.Max(rawNonAbsLock, _lockupHoldEnv * lockReleaseDecay);
        float nonAbsLockup = _lockupHoldEnv > 0.06f ? _lockupHoldEnv : 0f;

        float decelNorm = frame.LongitudinalAccel < 0f ? Clamp01(-frame.LongitudinalAccel / Gravity) : 0f;
        float brakePitchLoad = Clamp01((frame.Brake * 0.55f) + (decelNorm * 0.45f));
        float brakeOnKerb = Clamp01(kerbEnergy * Clamp01(frame.Brake * 1.5f));

        // 10. Traction: crisp TC cut (throttle-cut + ignition-cut hesitation, gated against downshifts),
        //     accurate corner-exit wheelspin (RPM flare + power-oversteer yaw break + calibrated rear traction sat),
        //     and power oversteer.
        //     CRITICAL iRacing SDK convention: Clutch == 1.0 means RELEASED (engaged/driving), 0.0 means PRESSED!
        bool clutchEngaged = frame.Clutch >= 0.45f || frame.Clutch == 0f;
        bool inGearShiftWindow = _shiftPulseRemainingSec > 0f;
        float tcReleaseDecay = MathF.Exp(-dt / 0.035f);
        float lonAccelDrop = Math.Max(0f, _prevLongAccelForTc - frame.LongitudinalAccel);
        if (isNewTick)
            _prevLongAccelForTc = frame.LongitudinalAccel;

        float tcCut;
        float drivenWheelspin;
        if (pitLimiterActive)
        {
            _tcHoldEnv = 0f;
            _spinSignal = 0f;
            tcCut = 0f;
            drivenWheelspin = 0f;
        }
        else
        {
            // Throttle-blade TC cut (gated off during braking so brake/blip overlap never false-fires TC,
            // while allowing real TC intervention immediately upon corner-exit upshift/pit-exit acceleration)
            float tcDiff = (frame.ThrottleRaw > 0.15f && frame.Brake < 0.10f)
                ? Math.Max(0f, frame.ThrottleRaw - frame.Throttle)
                : 0f;
            float rawTc = tcDiff > 0.03f ? Clamp01(0.18f + (tcDiff * 2.4f)) : 0f;

            // Ignition-cut TC hesitation (e.g. GT3 spark-cut TC where Throttle == ThrottleRaw while rear breaks loose on power)
            float rearMaxUtil = Math.Max(util[2], util[3]);
            if (frame.Throttle > 0.55f && frame.Brake < 0.05f && frame.Gear > 0 && speedKph > 25f &&
                clutchEngaged && !inGearShiftWindow && (rearMaxUtil > 0.88f || oversteer > 0.16f) && lonAccelDrop > 1.1f)
            {
                float sparkCut = Clamp01((lonAccelDrop - 1.1f) / 3.2f) * 0.72f;
                rawTc = Math.Max(rawTc, sparkCut);
            }

            _tcHoldEnv = frame.ThrottleRaw < 0.10f && frame.Throttle < 0.10f
                ? 0f
                : Math.Max(rawTc, _tcHoldEnv * tcReleaseDecay);
            tcCut = _tcHoldEnv > 0.05f ? _tcHoldEnv : 0f;

            float spinTarget = Math.Max(Math.Max(wheelSpin[0], wheelSpin[1]), Math.Max(wheelSpin[2], wheelSpin[3]));
            if (tcDiff > 0.03f)
                spinTarget = Math.Max(spinTarget, Clamp01(0.18f + (tcDiff * 1.8f)));

            // Relative RPM-vs-speed flare: in any fixed gear with traction, dRPM/RPM == dV/V (zero false spin on dry straights!).
            // Lowered to +0.15/s and gated against shifts so real corner-exit rear wheelspin registers crisply & on time.
            float relRpmRate = _cachedRpmRate / Math.Max(1500f, frame.Rpm);
            float relSpeedRate = Math.Max(0f, _cachedSpeedAccel) / Math.Max(3.5f, speedMs);
            if (frame.Throttle > 0.35f && frame.Gear > 0 && speedKph > 12f && clutchEngaged && !inGearShiftWindow && relRpmRate > relSpeedRate + 0.15f)
                spinTarget = Math.Max(spinTarget, Clamp01((relRpmRate - relSpeedRate - 0.15f) * 1.85f));

            // Low-gear launch/exit stall-spin check: requires RPM actually rising (relRpmRate > 0.05) so uphill bogging never false-triggers!
            if (frame.Throttle > 0.72f && frame.LongitudinalAccel < 1.1f && speedKph > 14f && speedKph < 85f &&
                frame.Gear is >= 1 and <= 2 && clutchEngaged && !inGearShiftWindow && relRpmRate > 0.05f)
            {
                float accelGap = Clamp01((1.1f - Math.Max(0f, frame.LongitudinalAccel)) / 3.5f);
                spinTarget = Math.Max(spinTarget, accelGap * 0.90f);
            }

            // Live iRacing corner-exit rear-axle traction break (calibrated rearMaxUtil + real power-oversteer yaw break)
            if (frame.Throttle > 0.38f && frame.Brake < 0.05f && frame.Gear > 0 && speedKph > 15f && clutchEngaged && !inGearShiftWindow)
            {
                float throttleWeight = SmoothStep(0.38f, 0.92f, frame.Throttle);
                float rearTractionSat = SmoothStep(0.90f, 1.12f, rearMaxUtil) * throttleWeight;
                float powerYawSlip = SmoothStep(0.12f, 0.55f, oversteer) * throttleWeight;
                spinTarget = Math.Max(spinTarget, Math.Max(rearTractionSat * 0.78f, Math.Max(powerYawSlip * 0.85f, rearSlideTire * frame.Throttle * 0.90f)));
            }

            float spinTau = spinTarget >= _spinSignal ? 0.020f : 0.038f;
            _spinSignal = frame.Throttle < 0.10f
                ? 0f
                : Ema(_spinSignal, Clamp01(spinTarget), dt, spinTau);
            drivenWheelspin = _spinSignal > 0.04f ? _spinSignal : 0f;
        }
        float powerOversteer = Clamp01(oversteer * Clamp01((frame.Throttle - 0.12f) / 0.88f) * 1.30f);

        // 11. Gear shift mechanical kick decay (flat-top spin-up plateau for first 50%, then crisp decay)
        float shiftKick = 0f;
        if (_shiftPulseRemainingSec > 0f)
        {
            float progress = 1f - (_shiftPulseRemainingSec / Math.Max(0.01f, _shiftPulseDurationSec));
            float env = progress < 0.50f ? 1.0f : MathF.Exp(-3.2f * (progress - 0.50f));
            shiftKick = Clamp01(_shiftPulseIntensity * env);
            _shiftPulseRemainingSec = Math.Max(0f, _shiftPulseRemainingSec - dt);
        }

        // 12. Left/Right Tire Slip & Lockup Spatial Bias (-1 = Left tires/grip, +1 = Right tires/grip)
        //     Uses native per-wheel slip differential when exported; otherwise load-weighted cornering stress
        //     (turning right -> Left outer tires loaded -> negative/Left grip; turning left -> Right outer tires -> positive/Right grip).
        float latTransferBias = Math.Clamp(frame.LateralAccel / (Gravity * 0.42f), -1f, 1f);
        float tireSlipSideBias;
        float leftNativeSlip = Math.Max(Math.Abs(nativeSlips[0]), Math.Abs(nativeSlips[2])) + Math.Max(wheelSpin[0], wheelSpin[2]);
        float rightNativeSlip = Math.Max(Math.Abs(nativeSlips[1]), Math.Abs(nativeSlips[3])) + Math.Max(wheelSpin[1], wheelSpin[3]);
        if ((frame.HasNativeTireData || wheelSpeeds[0] > 0.5f || wheelSpeeds[2] > 0.5f) &&
            (leftNativeSlip + rightNativeSlip) > 0.06f &&
            Math.Abs(rightNativeSlip - leftNativeSlip) > 0.025f)
        {
            tireSlipSideBias = Math.Clamp((rightNativeSlip - leftNativeSlip) / (rightNativeSlip + leftNativeSlip + 1e-4f) * 2.8f, -1f, 1f);
        }
        else
        {
            float leftLoadStress = (fz[0] * (util[0] + slide[0])) + (fz[2] * (util[2] + slide[2]));
            float rightLoadStress = (fz[1] * (util[1] + slide[1])) + (fz[3] * (util[3] + slide[3]));
            float loadStressBias = (leftLoadStress + rightLoadStress) > 100f
                ? Math.Clamp((rightLoadStress - leftLoadStress) / (rightLoadStress + leftLoadStress + 1e-4f) * 3.2f, -1f, 1f)
                : 0f;
            float rawBias = Math.Abs(latTransferBias) > 0.04f
                ? Math.Clamp((latTransferBias * 0.92f) + (loadStressBias * 0.35f), -1f, 1f)
                : loadStressBias;
            tireSlipSideBias = Math.Sign(rawBias) * MathF.Pow(Math.Abs(rawBias), 0.62f);
        }

        // Trail-braking lockup biases toward the unloaded inside front wheel (-latTransferBias) unless per-wheel lockup differs
        float lockupSideBias = (lockup[0] + lockup[1]) > 0.05f && Math.Abs(lockup[1] - lockup[0]) > 0.05f
            ? Math.Clamp((lockup[1] - lockup[0]) / (lockup[1] + lockup[0] + 1e-4f) * 2.4f, -1f, 1f)
            : (Math.Abs(latTransferBias) > 0.20f ? Math.Clamp(-latTransferBias, -1f, 1f) : 0f);

        return new DynamicsState
        {
            IsActive = true,
            SpeedKph = speedKph,
            NormalizedRpm = normRpm,
            Throttle = Clamp01(frame.Throttle),
            Brake = Clamp01(frame.Brake),
            Gear = frame.Gear,
            GripUtilization = gripUtil,
            TireTension = tireTension,
            Understeer = understeer,
            Oversteer = oversteer,
            TireScrub = tireScrub,
            AbsPulse = absPulse,
            NonAbsLockup = nonAbsLockup,
            BrakePitchLoad = brakePitchLoad,
            BrakeOnKerb = brakeOnKerb,
            TractionControlCut = tcCut,
            DrivenWheelspin = drivenWheelspin,
            PowerOversteer = powerOversteer,
            ShiftKick = shiftKick,
            RedlineCue = redlineCue,
            KerbEnergy = kerbEnergy,
            OffTrackRoughness = offTrackRoughness,
            SuspensionImpact = suspensionImpact,
            KerbSideBias = kerbSideBias,
            ImpactSideBias = impactSideBias,
            TireSlipSideBias = tireSlipSideBias,
            LockupSideBias = lockupSideBias,
            AbsActiveFlag = frame.BrakeAbsActive,
            KerbPitchHintHz = kerbPitchHintHz,
            TelemetryTick = frame.TickCount,
            RoadWaveLeft360 = frame.RoadWaveLeft360,
            RoadWaveRight360 = frame.RoadWaveRight360,
            SteerFfbWave360 = frame.SteerFfbWave360
        };
    }

    private static float Ema(float current, float target, float dt, float tauSec)
    {
        if (tauSec <= 1e-4f)
            return target;
        return current + ((target - current) * (1f - MathF.Exp(-dt / tauSec)));
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Clamp01((x - edge0) / Math.Max(1e-6f, edge1 - edge0));
        return t * t * (3f - (2f * t));
    }

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);
}
