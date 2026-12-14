using IRacingGamepadToolbox.Core.Input;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class PchipAndDeadzoneTests
{
    [Fact]
    public void PchipCurve_SteepStepControlPoints_RemainsStrictlyMonotonicWithoutOvershoot()
    {
        // Classic case where standard cubic splines badly overshoot above 1.0 or dip negative
        var pts = new[]
        {
            new CurvePoint(0.00, 0.00),
            new CurvePoint(0.20, 0.02),
            new CurvePoint(0.45, 0.05),
            new CurvePoint(0.55, 0.92),
            new CurvePoint(0.80, 0.98),
            new CurvePoint(1.00, 1.00)
        };

        var curve = new PchipCurve(pts);

        Assert.True(curve.IsMonotonic(1000), "PCHIP curve violated monotonicity over 1000 samples.");
        Assert.Equal(0.0, curve.Evaluate(0.0), 1e-9);
        Assert.Equal(1.0, curve.Evaluate(1.0), 1e-9);

        // Must interpolate control points exactly
        foreach (var pt in pts)
        {
            Assert.Equal(pt.Y, curve.Evaluate(pt.X), 1e-6);
        }
    }

    [Fact]
    public void PchipCurve_UnsortedAndNonMonotonicInput_IsSanitizedSafely()
    {
        var messy = new[]
        {
            new CurvePoint(0.8, 0.4),
            new CurvePoint(0.3, 0.7), // higher Y at smaller X
            new CurvePoint(-0.2, -1.0),
            new CurvePoint(1.4, 2.0)
        };

        var curve = new PchipCurve(messy);
        Assert.True(curve.IsMonotonic(512));
        Assert.Equal(0.0, curve.Evaluate(-0.5), 1e-9);
        Assert.Equal(1.0, curve.Evaluate(1.5), 1e-9);
    }

    [Fact]
    public void ParametricCurves_LinearPowerSCurve_AreMonotonicAndBounded()
    {
        var linear = new ParametricCurve(CurveMode.Linear);
        var power = new ParametricCurve(CurveMode.Power, gamma: 1.8);
        var sCurve = new ParametricCurve(CurveMode.SCurve, gamma: 1.2, sCurveStrength: 0.6);

        Assert.True(linear.IsMonotonic(512));
        Assert.True(power.IsMonotonic(512));
        Assert.True(sCurve.IsMonotonic(512));
        Assert.True(power.Evaluate(0.5) < linear.Evaluate(0.5));
    }

    [Fact]
    public void RadialDeadzone_AndOuterSaturation_RespectCircularBounds()
    {
        var cfg = new StickTuningConfig
        {
            InnerDeadzone = 0.10f,
            OuterSaturation = 0.90f,
            DeadzoneMode = DeadzoneMode.Radial,
            Curve = new AxisCurveSettings { Mode = CurveMode.Linear }
        };

        // Inside deadzone circle (sqrt(0.06^2 + 0.06^2) = 0.0848 < 0.10)
        var (z1, z2) = AxisRemapperPipeline.PreviewStick(0.06f, 0.06f, cfg);
        Assert.Equal(0f, z1);
        Assert.Equal(0f, z2);

        // At outer saturation on X axis -> reaches 1.0
        var (ox, oy) = AxisRemapperPipeline.PreviewStick(0.90f, 0f, cfg);
        Assert.Equal(1.0f, ox, 1e-4f);
        Assert.Equal(0f, oy, 1e-4f);

        // Midpoint 0.50 between 0.10 and 0.90 -> 0.50 output
        var (mx, _) = AxisRemapperPipeline.PreviewStick(0.50f, 0f, cfg);
        Assert.Equal(0.50f, mx, 1e-4f);
    }

    [Fact]
    public void AxialDeadzone_DecouplesXAndY_AndAppliesAntiDeadzone()
    {
        var cfg = new StickTuningConfig
        {
            InnerDeadzone = 0.10f,
            OuterSaturation = 1.0f,
            AntiDeadzone = 0.15f,
            DeadzoneMode = DeadzoneMode.Axial,
            SensitivityScaleX = 0.8f,
            SensitivityScaleY = 1.0f,
            Curve = new AxisCurveSettings { Mode = CurveMode.Linear }
        };

        var (ox, oy) = AxisRemapperPipeline.PreviewStick(0.11f, 0.05f, cfg);
        Assert.True(ox > 0.12f, "X just outside deadzone should receive anti-deadzone boost.");
        Assert.Equal(0f, oy, 1e-6f);
    }

    [Fact]
    public void SpeedSensitivity_AndSlewLimiter_NeverInjectAutoCountersteer()
    {
        var cfg = new InputRemapperConfig
        {
            EnableVirtualRemapper = true,
            LeftStick = new StickTuningConfig
            {
                InnerDeadzone = 0.02f,
                OuterSaturation = 1.0f,
                SpeedSensitivity = 0.50f,
                SpeedSensitivityReferenceKph = 200f,
                SteeringRateLimit = 4.0f,
                SteeringReturnRateMultiplier = 0.75f,
                Curve = new AxisCurveSettings { Mode = CurveMode.Linear }
            }
        };

        var pipe = new AxisRemapperPipeline(cfg);

        // Zero thumb input at 240 kph MUST stay strictly zero (zero automated steering!)
        var zeroOut = pipe.Process(new RawGamepadState(0f, 0f, 0f, 0f, 0f, 0f, GamepadButtons.None, 0), speedKph: 240f, deltaSeconds: 0.004);
        Assert.Equal(0f, zeroOut.LeftStickX, 1e-6f);

        // High speed scales manual input down compared to low speed, keeping identical sign
        var (lowSpd, _) = AxisRemapperPipeline.PreviewStick(0.8f, 0f, cfg.LeftStick, speedKph: 20f);
        var (highSpd, _) = AxisRemapperPipeline.PreviewStick(0.8f, 0f, cfg.LeftStick, speedKph: 220f);
        Assert.True(highSpd > 0f && highSpd < lowSpd, "High speed should attenuate manual steering gain without reversing sign.");

        // Step input with slew limiter progresses monotonically toward target without overshoot
        float prev = 0f;
        for (int i = 0; i < 60; i++)
        {
            var r = pipe.Process(new RawGamepadState(0.8f, 0f, 0f, 0f, 0f, 0f, GamepadButtons.None, i), speedKph: 200f, deltaSeconds: 0.004);
            Assert.True(r.LeftStickX >= prev - 1e-5f, "Slew limiter must never invert direction.");
            Assert.True(r.LeftStickX <= 0.8f + 1e-5f, "Slew limiter must never overshoot manual input.");
            prev = r.LeftStickX;
        }
    }

    [Fact]
    public void OneEuroFilter_EliminatesRestJitter_AndConvergesOnStep()
    {
        var filter = new OneEuroFilter();
        double maxRestDeviation = 0.0;
        for (int i = 0; i < 100; i++)
        {
            double noisy = (i % 2 == 0 ? 1 : -1) * 0.005;
            double v = filter.Filter(noisy, 0.004, minCutoffHz: 6.0, beta: 0.5);
            if (i >= 15)
                maxRestDeviation = Math.Max(maxRestDeviation, Math.Abs(v));
        }
        Assert.True(maxRestDeviation < 0.0025, $"Expected heavy jitter attenuation at rest, got {maxRestDeviation}.");

        double stepOut = 0;
        for (int i = 0; i < 40; i++)
            stepOut = filter.Filter(1.0, 0.004, minCutoffHz: 6.0, beta: 1.0);
        Assert.True(stepOut > 0.95, $"Expected rapid step convergence, got {stepOut}.");
    }

    [Fact]
    public void ForwardRimPreset_UsesAxialDeadzone_SoTopRimSteeringFollowsPchipCurveWithoutJump()
    {
        var tuned = IRacingGamepadToolbox.Core.Profiles.BuiltInProfiles.CreateForwardRimLeftStickTuning();
        Assert.Equal(DeadzoneMode.Axial, tuned.DeadzoneMode);

        // With 14% axial inner deadzone and stick pushed all the way forward (Y = +1.0),
        // X within +/-14% MUST stay strictly 0 (independent of Y!).
        var dz14 = tuned with { InnerDeadzone = 0.14f };
        var (zeroX, fullY) = AxisRemapperPipeline.PreviewStick(0.10f, 1.0f, dz14);
        Assert.Equal(0f, zeroX, 1e-6f);
        Assert.Equal(1.0f, fullY, 1e-4f);

        // Rolling along the top rim (Y = 1.0 vs Y = 0.85) at X = 0.544 must output the EXACT same
        // PCHIP steering angle with zero jump when thumb slips slightly off the rim!
        var (rimX, _) = AxisRemapperPipeline.PreviewStick(0.544f, 1.0f, tuned);
        var (offRimX, _) = AxisRemapperPipeline.PreviewStick(0.544f, 0.85f, tuned);
        Assert.Equal(rimX, offRimX, 1e-6f);
        Assert.True(rimX > 0.08f && rimX < 0.16f, $"Expected fine PCHIP steering (~0.11 at 72% cap) at X=0.544 on top rim, got {rimX:F3}");
        var (fullX, _) = AxisRemapperPipeline.PreviewStick(1.0f, 0f, tuned);
        Assert.Equal(0.72f, fullX, 1e-3f);
    }

    [Fact]
    public void MaxOutputX_CapsFullDeflectionSmoothlyWithoutFlatDeadWall()
    {
        var linear60 = new StickTuningConfig
        {
            InnerDeadzone = 0f,
            OuterSaturation = 1.0f,
            DeadzoneMode = DeadzoneMode.Axial,
            SensitivityScaleX = 1.0f,
            MaxOutputX = 0.60f,
            Curve = new AxisCurveSettings { Mode = CurveMode.Linear }
        };

        // Full left/right stop caps cleanly at exactly +/-0.60
        var (fullLeft, _) = AxisRemapperPipeline.PreviewStick(-1.0f, 1.0f, linear60);
        var (fullRight, fullY) = AxisRemapperPipeline.PreviewStick(1.0f, 1.0f, linear60);
        Assert.Equal(-0.60f, fullLeft, 1e-4f);
        Assert.Equal(0.60f, fullRight, 1e-4f);
        Assert.Equal(1.0f, fullY, 1e-4f); // Y axis stays uncapped!

        // Half stick scales smoothly to 0.30 (preserves full physical thumb travel resolution)
        var (halfRight, _) = AxisRemapperPipeline.PreviewStick(0.50f, 0f, linear60);
        Assert.Equal(0.30f, halfRight, 1e-4f);

        // Even with aggressive SensitivityScaleX = 1.5, output NEVER exceeds MaxOutputX
        var boosted = linear60 with { SensitivityScaleX = 1.5f };
        var (boostedFull, _) = AxisRemapperPipeline.PreviewStick(1.0f, 0f, boosted);
        Assert.Equal(0.60f, boostedFull, 1e-4f);

        // Backward compatibility: legacy JSON deserializing MaxOutputX == 0 falls back safely to 1.0 (never locks steering to 0)
        var legacyZero = linear60 with { MaxOutputX = 0f };
        var (legacyFull, _) = AxisRemapperPipeline.PreviewStick(1.0f, 0f, legacyZero);
        Assert.Equal(1.0f, legacyFull, 1e-4f);
    }
}
