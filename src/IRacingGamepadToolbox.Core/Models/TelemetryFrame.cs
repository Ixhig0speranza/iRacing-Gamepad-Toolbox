namespace IRacingGamepadToolbox.Core.Models;

/// <summary>
/// Track surface location matching public iRacing SDK track-location enumeration.
/// </summary>
public enum TrackSurfaceKind
{
    NotInWorld = -1,
    OffTrack = 0,
    InPitStall = 1,
    ApproachingPits = 2,
    OnTrack = 3
}

/// <summary>
/// Normalized telemetry sample emitted by any <see cref="Contracts.ITelemetrySource"/>.
/// Value type to keep the 60-120 Hz telemetry loop allocation-free.
/// </summary>
public readonly record struct TelemetryFrame
{
    public double SessionTime { get; init; }
    public int TickCount { get; init; }
    public bool IsOnTrack { get; init; }
    public bool IsInGarage { get; init; }
    public TrackSurfaceKind TrackSurface { get; init; }

    // Kinematics & power unit
    public float SpeedMetersPerSecond { get; init; }
    public float Rpm { get; init; }
    public float ShiftIndicatorPct { get; init; }
    public int Gear { get; init; }

    // Driver inputs & assists
    public float Throttle { get; init; }
    public float ThrottleRaw { get; init; }
    public float Brake { get; init; }
    public float BrakeRaw { get; init; }
    public float Clutch { get; init; }
    public float SteeringWheelAngleRad { get; init; }
    public float SteeringWheelAngleMaxRad { get; init; }
    public bool BrakeAbsActive { get; init; }
    public float BrakeAbsCutPct { get; init; }

    // Body accelerations (m/s^2) and angular velocities (rad/s)
    public float LongitudinalAccel { get; init; }
    public float LateralAccel { get; init; }
    public float VerticalAccel { get; init; }
    public float YawRateRadPerSec { get; init; }
    public float PitchRateRadPerSec { get; init; }
    public float RollRateRadPerSec { get; init; }

    // Corner suspension deflections (m) and velocities (m/s)
    public float ShockDeflLF { get; init; }
    public float ShockDeflRF { get; init; }
    public float ShockDeflLR { get; init; }
    public float ShockDeflRR { get; init; }
    public float ShockVelLF { get; init; }
    public float ShockVelRF { get; init; }
    public float ShockVelLR { get; init; }
    public float ShockVelRR { get; init; }

    // Optional 360 Hz sub-tick (_ST) shock peaks, peak-to-peak spans, and vertical accel bounds
    public bool HasLiveShockVel { get; init; }
    public bool HasSubTickShock { get; init; }
    public float ShockVelPeakLF { get; init; }
    public float ShockVelPeakRF { get; init; }
    public float ShockVelPeakLR { get; init; }
    public float ShockVelPeakRR { get; init; }
    public float ShockVelSpanLF { get; init; }
    public float ShockVelSpanRF { get; init; }
    public float ShockVelSpanLR { get; init; }
    public float ShockVelSpanRR { get; init; }
    public bool HasSubTickVertAccel { get; init; }
    public float VertAccelMin { get; init; }
    public float VertAccelMax { get; init; }

    // 100%-live chassis & steering-column FFB channels (available on ALL cars even when ShockVel is disk-only!)
    public float RollRad { get; init; }
    public float VelocityZ { get; init; }
    public float SteeringWheelTorqueNm { get; init; }
    public bool HasSubTickSteerTorque { get; init; }
    public float SteerTorquePeakNm { get; init; }
    public float SteerTorqueSpanNm { get; init; }
    public bool HasSubTickRollRate { get; init; }
    public float RollRatePeak { get; init; }
    public float RollRateSpan { get; init; }
    public bool HasSubTickPitchRate { get; init; }
    public float PitchRatePeak { get; init; }
    public float PitchRateSpan { get; init; }

    // Real 360 Hz 6-sample physical road / steering-rack FFB waveforms for 48 kHz HD voice-coil replay
    public SubTickWave6 RoadWaveLeft360 { get; init; }
    public SubTickWave6 RoadWaveRight360 { get; init; }
    public SubTickWave6 SteerFfbWave360 { get; init; }

    // Per-corner brake line pressures & kerb rumble pitch (public iRacing telemetry)
    public float BrakePressLF { get; init; }
    public float BrakePressRF { get; init; }
    public float BrakePressLR { get; init; }
    public float BrakePressRR { get; init; }
    public float RumblePitchLF { get; init; }
    public float RumblePitchRF { get; init; }
    public float RumblePitchLR { get; init; }
    public float RumblePitchRR { get; init; }

    // Per-corner surface types (-1 if unavailable)
    public int SurfaceTypeLF { get; init; }
    public int SurfaceTypeRF { get; init; }
    public int SurfaceTypeLR { get; init; }
    public int SurfaceTypeRR { get; init; }

    // Optional native per-wheel tire grip / slip / wheel speed (available on select sessions)
    public bool HasNativeTireData { get; init; }
    public float NativeGripLF { get; init; }
    public float NativeGripRF { get; init; }
    public float NativeGripLR { get; init; }
    public float NativeGripRR { get; init; }
    public float NativeSlipLF { get; init; }
    public float NativeSlipRF { get; init; }
    public float NativeSlipLR { get; init; }
    public float NativeSlipRR { get; init; }
    public float WheelSpeedLF { get; init; }
    public float WheelSpeedRF { get; init; }
    public float WheelSpeedLR { get; init; }
    public float WheelSpeedRR { get; init; }

    // Tire surface material flags & pit/torque state
    public int TrackSurfaceMaterial { get; init; }
    public bool OnPitRoad { get; init; }
    public int EngineWarnings { get; init; }
    public bool PitSpeedLimiterActive { get; init; }
    public float SteeringWheelPctTorque { get; init; }

    public float SpeedKph => SpeedMetersPerSecond * 3.6f;
}

/// <summary>
/// Session-level car and track metadata extracted from iRacing YAML or offline simulator.
/// </summary>
public sealed record SessionMetadata
{
    public static SessionMetadata Empty { get; } = new();

    public int SessionInfoUpdate { get; init; }
    public string TrackDisplayName { get; init; } = string.Empty;
    public string TrackConfigName { get; init; } = string.Empty;
    public int PlayerCarIdx { get; init; } = -1;
    public string CarPath { get; init; } = string.Empty;
    public string CarScreenName { get; init; } = string.Empty;
    public string CarClassShortName { get; init; } = string.Empty;
    public float IdleRpm { get; init; } = 1200f;
    public float ShiftLightFirstRpm { get; init; } = 6800f;
    public float ShiftLightBlinkRpm { get; init; } = 7800f;
    public float RedlineRpm { get; init; } = 8000f;
    public bool HasAbsEstimated { get; init; } = true;
}
