namespace IRacingGamepadToolbox.Core.Models;

/// <summary>
/// First-principles derived vehicle dynamics state consumed by all Effect Graph nodes.
/// All normalized intensities are clamped to [0, 1].
/// </summary>
public readonly record struct DynamicsState
{
    public bool IsActive { get; init; }
    public float SpeedKph { get; init; }
    public float NormalizedRpm { get; init; }
    public float Throttle { get; init; }
    public float Brake { get; init; }
    public int Gear { get; init; }

    // Grip & handling balance
    public float GripUtilization { get; init; }
    public float TireTension { get; init; }
    public float Understeer { get; init; }
    public float Oversteer { get; init; }
    public float TireScrub { get; init; }

    // Braking & locking
    public float AbsPulse { get; init; }
    public float NonAbsLockup { get; init; }
    public float BrakePitchLoad { get; init; }
    public float BrakeOnKerb { get; init; }

    // Traction, shifts & powertrain
    public float TractionControlCut { get; init; }
    public float DrivenWheelspin { get; init; }
    public float PowerOversteer { get; init; }
    public float ShiftKick { get; init; }
    public float RedlineCue { get; init; }

    // Road surface & chassis
    public float KerbEnergy { get; init; }
    public float OffTrackRoughness { get; init; }
    public float SuspensionImpact { get; init; }

    // Left/Right spatial bias in [-1, +1] (-1 = strongly left tires, 0 = centered, +1 = strongly right tires)
    public float KerbSideBias { get; init; }
    public float ImpactSideBias { get; init; }
    public float TireSlipSideBias { get; init; }
    public float LockupSideBias { get; init; }

    // Raw flags used by waveform pitch/cadence selection
    public bool AbsActiveFlag { get; init; }
    public float KerbPitchHintHz { get; init; }

    // Real 360 Hz telemetry sub-tick waveforms for direct 48 kHz HD voice-coil replay
    public int TelemetryTick { get; init; }
    public SubTickWave6 RoadWaveLeft360 { get; init; }
    public SubTickWave6 RoadWaveRight360 { get; init; }
    public SubTickWave6 SteerFfbWave360 { get; init; }
}
