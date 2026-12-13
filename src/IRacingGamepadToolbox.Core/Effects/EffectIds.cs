namespace IRacingGamepadToolbox.Core.Effects;

/// <summary>
/// Stable identifiers for all 20 pluggable Effect Graph nodes (4 L2 + 6 R2 + 10 Body).
/// </summary>
public static class EffectIds
{
    // Left Trigger (L2 / LT) — 4 nodes
    public const string L2Abs = "l2.abs";
    public const string L2NonAbsLockup = "l2.lockup";
    public const string L2BrakeOnKerb = "l2.kerb";
    public const string L2ProgressiveDamping = "l2.damping";

    // Right Trigger (R2 / RT) — 6 nodes
    public const string R2TractionControl = "r2.tc";
    public const string R2Wheelspin = "r2.wheelspin";
    public const string R2PowerOversteer = "r2.oversteer";
    public const string R2GearShiftKick = "r2.shift";
    public const string R2RedlineCue = "r2.redline";
    public const string R2ThrottleDamping = "r2.damping";

    // Body Rumble Mixer — 10 nodes
    public const string BodyGripTension = "body.grip";
    public const string BodyUndersteer = "body.understeer";
    public const string BodyOversteer = "body.oversteer";
    public const string BodyBrakeLockupAbs = "body.brake_abs";
    public const string BodyWheelspin = "body.wheelspin";
    public const string BodyTireScrub = "body.scrub";
    public const string BodyKerbAndOffTrack = "body.kerb";
    public const string BodySuspensionImpact = "body.suspension";
    public const string BodyEngineRpm = "body.rpm";
    public const string BodyBrakePitchLoad = "body.brake_load";
}
