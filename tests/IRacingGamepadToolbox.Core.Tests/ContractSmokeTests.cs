using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class ContractSmokeTests
{
    [Fact]
    public void HapticFrame_Zero_HasReleasedTriggersAndZeroMotors()
    {
        var frame = HapticFrame.Zero;

        Assert.Equal(0f, frame.BodyLowMotor);
        Assert.Equal(0f, frame.BodyHighMotor);
        Assert.Equal(TriggerResistanceMode.Off, frame.LeftTrigger.Resistance.Mode);
        Assert.Equal(0f, frame.LeftTrigger.Vibration.Amplitude);
        Assert.Equal(TriggerResistanceMode.Off, frame.RightTrigger.Resistance.Mode);
        Assert.Equal(0f, frame.RightTrigger.Vibration.Amplitude);
    }

    [Fact]
    public void DefaultProfile_HasSafeNonZeroDefaultsAndHapticsOnlyRemapperByDefault()
    {
        var profile = new AppProfile();

        Assert.False(profile.Input.EnableVirtualRemapper);
        Assert.True(profile.Input.TargetPollRateHz >= 250);
        Assert.True(profile.Triggers.MasterEnabled);
        Assert.True(profile.Body.MasterEnabled);
        Assert.Equal(5, profile.Input.LeftStick.Curve.ControlPoints.Count);
    }

    [Fact]
    public void TelemetryFrame_ComputesSpeedKphAccurately()
    {
        var frame = new TelemetryFrame { SpeedMetersPerSecond = 50f };
        Assert.Equal(180f, frame.SpeedKph, tolerance: 1e-3f);
    }
}
