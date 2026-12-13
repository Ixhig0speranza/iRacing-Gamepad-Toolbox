using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Telemetry;

public enum TrackSimScenario
{
    Idle = 0,
    StraightUpshift = 1,
    HeavyAbsBraking = 2,
    NonAbsLockupLeft = 3,
    KerbLeftRightSweep = 4,
    CornerExitPowerOversteer = 5,
    FullLapShowcase = 6
}

/// <summary>
/// Built-in offline track scenario generator allowing users to feel and tune
/// every trigger, body rumble, and left/right spatial effect without launching iRacing.
/// </summary>
public sealed class OfflineTrackSimulator : ITelemetrySource
{
    private volatile int _scenario = (int)TrackSimScenario.Idle;
    private double _elapsed;
    private int _tick;
    private DateTime _lastWallUtc = DateTime.UtcNow;

    public string SourceName => $"离线赛道模拟器 ({Scenario})";
    public bool IsConnected => Scenario != TrackSimScenario.Idle;
    public TrackSimScenario Scenario
    {
        get => (TrackSimScenario)_scenario;
        set
        {
            _scenario = (int)value;
            _elapsed = 0.0;
            _lastWallUtc = DateTime.UtcNow;
        }
    }

    public SessionMetadata CurrentSession => new()
    {
        SessionInfoUpdate = 1,
        TrackDisplayName = "iRacing 手柄工具箱 离线测试场",
        TrackConfigName = "Offline Tuning Loop",
        PlayerCarIdx = 0,
        CarPath = Scenario == TrackSimScenario.NonAbsLockupLeft ? "porsche992cup" : "ferrari296gt3",
        CarScreenName = Scenario == TrackSimScenario.NonAbsLockupLeft ? "Simulated Formula/Cup (No ABS)" : "Simulated GT3",
        CarClassShortName = Scenario == TrackSimScenario.NonAbsLockupLeft ? "Cup" : "GT3",
        IdleRpm = 1400f,
        ShiftLightFirstRpm = 7200f,
        ShiftLightBlinkRpm = 7950f,
        RedlineRpm = 8200f,
        HasAbsEstimated = Scenario != TrackSimScenario.NonAbsLockupLeft
    };

    public bool TryReadFrame(out TelemetryFrame frame)
    {
        var sc = Scenario;
        if (sc == TrackSimScenario.Idle)
        {
            frame = default;
            return false;
        }

        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastWallUtc).TotalSeconds, 0.004, 0.05);
        _lastWallUtc = now;
        frame = Step(sc, dt);
        return true;
    }

    /// <summary>Deterministic simulation step used by both runtime and unit tests.</summary>
    public TelemetryFrame Step(TrackSimScenario sc, double dt)
    {
        _elapsed += dt;
        _tick++;
        double t = _elapsed;

        if (sc == TrackSimScenario.FullLapShowcase)
        {
            double phase = t % 15.0;
            sc = phase switch
            {
                < 3.0 => TrackSimScenario.StraightUpshift,
                < 6.0 => TrackSimScenario.HeavyAbsBraking,
                < 9.0 => TrackSimScenario.KerbLeftRightSweep,
                < 12.0 => TrackSimScenario.CornerExitPowerOversteer,
                _ => TrackSimScenario.NonAbsLockupLeft
            };
        }

        return sc switch
        {
            TrackSimScenario.StraightUpshift => BuildStraightUpshift(t),
            TrackSimScenario.HeavyAbsBraking => BuildHeavyAbs(t),
            TrackSimScenario.NonAbsLockupLeft => BuildNonAbsLockupLeft(t),
            TrackSimScenario.KerbLeftRightSweep => BuildKerbSweep(t),
            TrackSimScenario.CornerExitPowerOversteer => BuildPowerOversteer(t),
            _ => default
        };
    }

    private TelemetryFrame BuildStraightUpshift(double t)
    {
        double cycle = t % 4.5;
        int gear = cycle < 1.5 ? 2 : cycle < 3.0 ? 3 : 4;
        double gearFrac = (cycle % 1.5) / 1.5;
        float rpm = 4600f + (float)(gearFrac * 3550.0);
        float speedMs = 30f + (float)(cycle * 10.5);
        float shiftPct = Math.Clamp((rpm - 7200f) / 850f, 0f, 1f);

        return new TelemetryFrame
        {
            SessionTime = t,
            TickCount = _tick,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = speedMs,
            Rpm = rpm,
            ShiftIndicatorPct = shiftPct,
            Gear = gear,
            Throttle = 1.0f,
            ThrottleRaw = 1.0f,
            LongitudinalAccel = 6.2f,
            VerticalAccel = 9.81f + (float)(Math.Sin(t * 28.0) * 0.4),
            SteeringWheelAngleMaxRad = 4.5f
        };
    }

    private TelemetryFrame BuildHeavyAbs(double t)
    {
        double cycle = t % 3.2;
        bool braking = cycle < 2.3;
        float brake = braking ? 0.94f : 0.0f;
        float speedMs = braking ? 68f - (float)(cycle * 16.0) : 52f;
        float pulse = braking ? 0.5f + (0.5f * MathF.Sin((float)(t * 36.0))) : 0f;

        return new TelemetryFrame
        {
            SessionTime = t,
            TickCount = _tick,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = Math.Max(15f, speedMs),
            Rpm = 5400f,
            Gear = 3,
            Brake = brake,
            BrakeRaw = brake,
            BrakeAbsActive = braking,
            BrakeAbsCutPct = braking ? 0.55f + (0.4f * pulse) : 0f,
            LongitudinalAccel = braking ? -14.8f : 2.0f,
            PitchRateRadPerSec = braking ? 0.45f : 0f,
            VerticalAccel = 9.81f,
            SteeringWheelAngleMaxRad = 4.5f
        };
    }

    private TelemetryFrame BuildNonAbsLockupLeft(double t)
    {
        double cycle = t % 3.4;
        bool locking = cycle is >= 0.4 and <= 2.4;
        float chatterLF = locking ? MathF.Sin((float)(t * 95.0)) * 0.45f : 0f;
        // Turning slightly left (LatAccel > 0 -> left inside wheel unloaded & locking!)
        return new TelemetryFrame
        {
            SessionTime = t,
            TickCount = _tick,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = 44f,
            Rpm = 5200f,
            Gear = 3,
            Brake = locking ? 0.92f : 0.25f,
            BrakeRaw = locking ? 0.92f : 0.25f,
            BrakeAbsActive = false,
            LongitudinalAccel = locking ? -5.8f : -13.5f, // Grip fell off during lockup!
            LateralAccel = locking ? 7.5f : 2.0f,
            YawRateRadPerSec = 0.14f,
            SteeringWheelAngleRad = 0.45f,
            SteeringWheelAngleMaxRad = 4.5f,
            ShockVelLF = chatterLF,
            ShockVelRF = chatterLF * 0.10f,
            VerticalAccel = 9.81f
        };
    }

    private TelemetryFrame BuildKerbSweep(double t)
    {
        double cycle = t % 4.0;
        bool leftKerb = cycle < 2.0;
        float wave = MathF.Sin((float)(t * 82.0)) * 0.62f;

        return new TelemetryFrame
        {
            SessionTime = t,
            TickCount = _tick,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = 38f,
            Rpm = 5800f,
            Gear = 3,
            Throttle = 0.65f,
            ThrottleRaw = 0.65f,
            Brake = 0.20f,
            BrakeRaw = 0.20f,
            LateralAccel = leftKerb ? -8.0f : 8.0f,
            YawRateRadPerSec = leftKerb ? -0.21f : 0.21f,
            SteeringWheelAngleRad = leftKerb ? -0.55f : 0.55f,
            SteeringWheelAngleMaxRad = 4.5f,
            ShockVelLF = leftKerb ? wave : 0.01f,
            ShockVelLR = leftKerb ? wave * 0.9f : 0.01f,
            ShockVelRF = leftKerb ? 0.01f : wave,
            ShockVelRR = leftKerb ? 0.01f : wave * 0.9f,
            RumblePitchLF = leftKerb ? 34f : 0f,
            RumblePitchLR = leftKerb ? 30f : 0f,
            RumblePitchRF = leftKerb ? 0f : 34f,
            RumblePitchRR = leftKerb ? 0f : 30f,
            TrackSurfaceMaterial = 11,
            VerticalAccel = 9.81f + (wave * 6.0f)
        };
    }

    private TelemetryFrame BuildPowerOversteer(double t)
    {
        double cycle = t % 3.6;
        bool sliding = cycle < 2.6;
        float speedMs = 28f + (float)(cycle * 1.4);
        float rpm = sliding ? 5200f + (float)((cycle % 0.8) * 3200.0) : 5200f;

        return new TelemetryFrame
        {
            SessionTime = t,
            TickCount = _tick,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = speedMs,
            Rpm = rpm,
            Gear = 2,
            Throttle = sliding ? 0.68f : 0.35f,
            ThrottleRaw = sliding ? 0.98f : 0.35f, // TC intervening!
            LongitudinalAccel = 3.2f,
            LateralAccel = sliding ? -12.5f : -5.0f, // Right turn -> Left outside tires loaded
            YawRateRadPerSec = sliding ? -0.82f : -0.18f, // Large yaw excess -> oversteer!
            SteeringWheelAngleRad = sliding ? 0.35f : -0.50f, // Countersteering
            SteeringWheelAngleMaxRad = 4.5f,
            ShockVelLR = sliding ? MathF.Sin((float)(t * 75.0)) * 0.32f : 0f,
            ShockVelRR = sliding ? MathF.Sin((float)(t * 75.0)) * 0.14f : 0f,
            VerticalAccel = 9.81f
        };
    }

    public void Dispose()
    {
    }
}
