using IRacingGamepadToolbox.Core.Dynamics;
using IRacingGamepadToolbox.Core.Effects;
using IRacingGamepadToolbox.Core.Models;
using IRacingGamepadToolbox.Core.Profiles;

namespace IRacingGamepadToolbox.Core.Tests;

public sealed class DynamicsAndEffectGraphTests
{
    [Fact]
    public void LeftRightKerbSpatialPanning_BiasesLeftAndRightGripMotorsCorrectly()
    {
        var bodyCfg = new BodyRumbleConfig
        {
            MasterEnabled = true,
            MasterGain = 1.0f,
            LeftLowMotorGain = 1.0f,
            RightHighMotorGain = 1.0f,
            ResponseGamma = 1.0f,
            SmoothingTimeMs = 0f,
            EnableLeftRightSpatialPan = true,
            KerbImpactPanStrength = 1.0f,
            AsymmetricMotorCompensation = 1.0f,
            GripTension = new BodyEffectConfig { Enabled = false },
            Understeer = new BodyEffectConfig { Enabled = false },
            Oversteer = new BodyEffectConfig { Enabled = false },
            BrakeLockupAbs = new BodyEffectConfig { Enabled = false },
            Wheelspin = new BodyEffectConfig { Enabled = false },
            TireScrub = new BodyEffectConfig { Enabled = false },
            SuspensionImpact = new BodyEffectConfig { Enabled = false },
            EngineRpm = new BodyEffectConfig { Enabled = false },
            BrakePitchLoad = new BodyEffectConfig { Enabled = false },
            KerbAndOffTrack = new BodyEffectConfig { Enabled = true, Gain = 1.0f, HighLowBalance = 0.5f }
        };

        var engine = new EffectGraphEngine(new TriggerHapticsConfig(), bodyCfg);

        // Left kerb hit: KerbSideBias = -1.0 -> Left motor strong, Right motor near zero
        var leftDyn = new DynamicsState { IsActive = true, SpeedKph = 120f, KerbEnergy = 0.85f, KerbSideBias = -1.0f };
        var leftRes = engine.Evaluate(in leftDyn, 0.013);
        Assert.True(leftRes.Frame.BodyLowMotor > 0.7f && leftRes.Frame.BodyHighMotor < 0.05f,
            $"Left kerb expected Left>>Right, got L={leftRes.Frame.BodyLowMotor:F2}, R={leftRes.Frame.BodyHighMotor:F2}");

        // Right kerb hit: KerbSideBias = +1.0 -> Right motor strong, Left motor near zero
        engine.Reset();
        var rightDyn = new DynamicsState { IsActive = true, SpeedKph = 120f, KerbEnergy = 0.85f, KerbSideBias = +1.0f };
        var rightRes = engine.Evaluate(in rightDyn, 0.013);
        Assert.True(rightRes.Frame.BodyHighMotor > 0.7f && rightRes.Frame.BodyLowMotor < 0.05f,
            $"Right kerb expected Right>>Left, got L={rightRes.Frame.BodyLowMotor:F2}, R={rightRes.Frame.BodyHighMotor:F2}");
    }

    [Fact]
    public void SmoothAsphaltStraight_StaysCalm_AndDiscreteImpactPunchesClearlyOnHitSide()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        // 1) Bumpy laser-scanned asphalt (~0.12 m/s alternating shock jitter, ~0.9 m/s^2 vert jitter)
        //    Must produce ZERO fake kerb and ZERO fake impact chatter (reduced road sampling noise!).
        float maxSmoothRoadMotor = 0f;
        float maxSmoothKerb = 0f;
        float maxSmoothImpact = 0f;
        int tick = 1;
        for (int i = 0; i < 45; i++)
        {
            float jitter = (i % 2 == 0 ? 1f : -1f) * 0.12f;
            var smooth = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1, // Asphalt1
                SpeedMetersPerSecond = 44f, // 158 kph
                Gear = 4,
                Rpm = 5800f,
                Throttle = 0.8f,
                ThrottleRaw = 0.8f,
                Clutch = 1.0f, // Engaged in iRacing!
                LongitudinalAccel = 1.2f,
                VerticalAccel = 9.81f + (jitter * 7f),
                ShockVelLF = jitter,
                ShockVelRF = jitter * 0.8f,
                ShockVelLR = -jitter * 0.9f,
                ShockVelRR = -jitter * 0.7f
            };
            var d = est.Update(in smooth, meta, 1.0 / 60.0);
            var res = graph.Evaluate(in d, 1.0 / 60.0);
            maxSmoothKerb = Math.Max(maxSmoothKerb, d.KerbEnergy);
            maxSmoothImpact = Math.Max(maxSmoothImpact, d.SuspensionImpact);
            maxSmoothRoadMotor = Math.Max(maxSmoothRoadMotor, Math.Max(res.Frame.BodyLowMotor, res.Frame.BodyHighMotor));
        }

        Assert.Equal(0f, maxSmoothKerb, 1e-3f);
        Assert.Equal(0f, maxSmoothImpact, 1e-3f);
        Assert.True(maxSmoothRoadMotor < 0.30f, $"Bumpy normal asphalt must stay calm (engine purr only, no fake road/impact buzz), got {maxSmoothRoadMotor:F3}");

        // 2) Sudden sharp LEFT sausage-kerb impact spike (sustained 3 ticks of real compression)!
        float peakImpactSig = 0f;
        float impactBiasAtPeak = 0f;
        float peakImpactLeftMotor = 0f;
        for (int i = 0; i < 8; i++)
        {
            var hit = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 44f,
                Gear = 4,
                Rpm = 5800f,
                Throttle = 0.8f,
                ThrottleRaw = 0.8f,
                Clutch = 1.0f,
                VerticalAccel = i < 3 ? 9.81f + 4.5f : 9.81f,
                ShockVelLF = i < 3 ? 0.65f : 0.01f,
                ShockVelLR = i < 3 ? 0.45f : 0.01f,
                ShockVelRF = 0.01f,
                ShockVelRR = 0.01f
            };
            var d = est.Update(in hit, meta, 1.0 / 60.0);
            var res = graph.Evaluate(in d, 1.0 / 60.0);
            if (d.SuspensionImpact > peakImpactSig)
            {
                peakImpactSig = d.SuspensionImpact;
                impactBiasAtPeak = d.ImpactSideBias;
            }
            peakImpactLeftMotor = Math.Max(peakImpactLeftMotor, res.Frame.BodyLowMotor);
        }

        Assert.True(peakImpactSig > 0.65f, $"Discrete impact must trigger strongly, got {peakImpactSig:F3}");
        Assert.True(impactBiasAtPeak < -0.50f, $"Left hit must bias left (< -0.5), got {impactBiasAtPeak:F3}");
        Assert.True(peakImpactLeftMotor > 0.65f && peakImpactLeftMotor > maxSmoothRoadMotor * 2.4f,
            $"Left impact motor punch ({peakImpactLeftMotor:F2}) must jump clearly over normal road ({maxSmoothRoadMotor:F2})");
    }

    [Fact]
    public void CorneringTension_Understeer_AndOversteer_AllTriggerCleanlyWithDistinctMotorSignatures()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };
        int tick = 1;

        // A) Hard corner near grip limit (1.05 G) -> TireTension builds cleanly with low-freq weight
        float tensionPeak = 0f;
        for (int i = 0; i < 25; i++)
        {
            var corner = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 35f,
                Gear = 3,
                Rpm = 6200f,
                Throttle = 0.5f,
                ThrottleRaw = 0.5f,
                LateralAccel = 10.3f, // ~1.05 G left corner
                YawRateRadPerSec = 10.3f / 35f, // Neutral yaw
                SteeringWheelAngleRad = 0.65f,
                SteeringWheelAngleMaxRad = 7.85f, // 900-deg wheel!
                VerticalAccel = 9.81f
            };
            var d = est.Update(in corner, meta, 1.0 / 75.0);
            tensionPeak = Math.Max(tensionPeak, d.TireTension);
        }
        Assert.True(tensionPeak > 0.45f, $"1.05G corner must build strong tire tension, got {tensionPeak:F3}");

        // B) Mid-corner Front Understeer on 900-deg steering rack (high steer angle, lagging yaw rate)
        float understeerPeak = 0f;
        float understeerHighMotor = 0f;
        for (int i = 0; i < 20; i++)
        {
            var push = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 34f,
                Gear = 3,
                Rpm = 6000f,
                Throttle = 0.4f,
                ThrottleRaw = 0.4f,
                LateralAccel = 11.4f,
                YawRateRadPerSec = 0.21f, // Significantly less than neutral 11.4/34 = 0.335 rad/s!
                SteeringWheelAngleRad = 1.75f, // ~100 deg wheel lock on 900-deg car
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in push, meta, 1.0 / 75.0);
            var res = graph.Evaluate(in d, 1.0 / 75.0);
            understeerPeak = Math.Max(understeerPeak, d.Understeer);
            understeerHighMotor = Math.Max(understeerHighMotor, res.Frame.BodyHighMotor);
        }
        Assert.True(understeerPeak > 0.50f, $"Front understeer on 900-deg rack must fire clearly, got {understeerPeak:F3}");
        Assert.True(understeerHighMotor > 0.35f, $"Front understeer must drive crisp right high-freq motor, got {understeerHighMotor:F3}");

        // C) Corner-exit Power Oversteer (yaw excess + countersteer)
        float oversteerPeak = 0f;
        float r2PowerOversteerAmp = 0f;
        for (int i = 0; i < 20; i++)
        {
            var slide = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 28f,
                Gear = 2,
                Rpm = 6800f,
                Throttle = 0.85f,
                ThrottleRaw = 0.95f,
                LongitudinalAccel = 1.0f,
                LateralAccel = -9.5f,
                YawRateRadPerSec = -0.82f, // Big tail-out yaw rate
                SteeringWheelAngleRad = 0.45f, // Countersteering opposite to yaw!
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in slide, meta, 1.0 / 75.0);
            var res = graph.Evaluate(in d, 1.0 / 75.0);
            oversteerPeak = Math.Max(oversteerPeak, d.Oversteer);
            r2PowerOversteerAmp = Math.Max(r2PowerOversteerAmp, res.Frame.RightTrigger.Vibration.Amplitude);
        }
        Assert.True(oversteerPeak > 0.70f, $"Rear oversteer must fire clearly, got {oversteerPeak:F3}");
        Assert.True(r2PowerOversteerAmp > 0.45f, $"Power oversteer must vibrate R2 trigger, got {r2PowerOversteerAmp:F3}");
    }

    [Fact]
    public void TrueKerbStrip_TriggersCrispKerbAndLeftRightBias()
    {
        var est = new VehicleDynamicsEstimator();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        DynamicsState d = default;
        for (int i = 0; i < 12; i++)
        {
            var kerb = new TelemetryFrame
            {
                TickCount = i + 1,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 11, // Rumble1
                SpeedMetersPerSecond = 38f,
                Gear = 3,
                Rpm = 6000f,
                RumblePitchLF = 36f,
                RumblePitchLR = 32f,
                ShockVelLF = (i % 2 == 0 ? 1f : -1f) * 0.38f,
                ShockVelLR = (i % 2 == 0 ? 1f : -1f) * 0.30f,
                VerticalAccel = 9.81f
            };
            d = est.Update(in kerb, meta, 1.0 / 75.0);
        }

        Assert.True(d.KerbEnergy > 0.55f, $"Real kerb must produce strong KerbEnergy, got {d.KerbEnergy:F3}");
        Assert.True(d.KerbSideBias < -0.50f, $"Left kerb must bias left (< -0.5), got {d.KerbSideBias:F3}");
    }

    [Fact]
    public void OneSidedKerbWithAsphaltCenter_TriggersStrongDirectionalKerbAndIndependentGripMotors()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        // Simulate REAL iRacing kerb riding: car CG stays on Asphalt1 (Material=1), RumblePitch=0,
        // ONLY left wheels oscillate on kerb ribs via 360 Hz _ST shock arrays!
        float leftKerbL = 0f, leftKerbR = 0f, leftKerbEnergy = 0f, leftBias = 0f;
        int tick = 1;
        for (int i = 0; i < 20; i++)
        {
            float sign = (i % 2 == 0) ? 1f : -1f;
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1, // CG still on Asphalt!
                SpeedMetersPerSecond = 38f,
                Gear = 3,
                Rpm = 5800f,
                Throttle = 0.6f,
                ThrottleRaw = 0.6f,
                Clutch = 1.0f,
                HasSubTickShock = true,
                ShockVelLF = sign * 0.24f,
                ShockVelLR = sign * 0.20f,
                ShockVelRF = 0.02f,
                ShockVelRR = -0.02f,
                ShockVelPeakLF = sign * 0.30f,
                ShockVelPeakLR = sign * 0.26f,
                ShockVelPeakRF = 0.03f,
                ShockVelPeakRR = -0.03f,
                ShockVelSpanLF = 0.44f,
                ShockVelSpanLR = 0.38f,
                ShockVelSpanRF = 0.05f,
                ShockVelSpanRR = 0.04f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (i >= 8)
            {
                leftKerbEnergy = Math.Max(leftKerbEnergy, d.KerbEnergy);
                leftBias = Math.Min(leftBias, d.KerbSideBias);
                leftKerbL = Math.Max(leftKerbL, r.Frame.BodyLowMotor);
                leftKerbR = Math.Max(leftKerbR, r.Frame.BodyHighMotor);
            }
        }

        Assert.True(leftKerbEnergy > 0.60f, $"Asphalt-CG Left kerb must trigger strongly, got {leftKerbEnergy:F3}");
        Assert.True(leftBias < -0.80f, $"Asphalt-CG Left kerb must bias strongly left, got {leftBias:F3}");
        Assert.True(leftKerbL > 0.60f && leftKerbL > leftKerbR * 2.5f,
            $"Left kerb must isolate onto Left grip (L={leftKerbL:F2}, R={leftKerbR:F2})");

        // Now reset and ride RIGHT kerb with Asphalt CG!
        est.Reset();
        graph.Reset();
        float rightKerbL = 0f, rightKerbR = 0f, rightKerbEnergy = 0f, rightBias = 0f;
        for (int i = 0; i < 20; i++)
        {
            float sign = (i % 2 == 0) ? 1f : -1f;
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 38f,
                Gear = 3,
                Rpm = 5800f,
                Throttle = 0.6f,
                ThrottleRaw = 0.6f,
                Clutch = 1.0f,
                HasSubTickShock = true,
                ShockVelLF = 0.02f,
                ShockVelLR = -0.02f,
                ShockVelRF = sign * 0.24f,
                ShockVelRR = sign * 0.20f,
                ShockVelPeakLF = 0.03f,
                ShockVelPeakLR = -0.03f,
                ShockVelPeakRF = sign * 0.30f,
                ShockVelPeakRR = sign * 0.26f,
                ShockVelSpanLF = 0.05f,
                ShockVelSpanLR = 0.04f,
                ShockVelSpanRF = 0.44f,
                ShockVelSpanRR = 0.38f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (i >= 8)
            {
                rightKerbEnergy = Math.Max(rightKerbEnergy, d.KerbEnergy);
                rightBias = Math.Max(rightBias, d.KerbSideBias);
                rightKerbL = Math.Max(rightKerbL, r.Frame.BodyLowMotor);
                rightKerbR = Math.Max(rightKerbR, r.Frame.BodyHighMotor);
            }
        }

        Assert.True(rightKerbEnergy > 0.60f, $"Asphalt-CG Right kerb must trigger strongly, got {rightKerbEnergy:F3}");
        Assert.True(rightBias > 0.80f, $"Asphalt-CG Right kerb must bias strongly right, got {rightBias:F3}");
        Assert.True(rightKerbR > 0.60f && rightKerbR > rightKerbL * 2.5f,
            $"Right kerb must isolate onto Right grip (L={rightKerbL:F2}, R={rightKerbR:F2})");
    }

    [Fact]
    public void RealisticModerateSuspensionImpact_PunchesLeftAndRightGripsIndependently()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };
        int tick = 1;

        // Warm up on smooth road
        for (int i = 0; i < 10; i++)
        {
            var calm = new TelemetryFrame { TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 40f, Gear = 4, Rpm = 5600f, Throttle = 0.7f, ThrottleRaw = 0.7f, Clutch = 1.0f, VerticalAccel = 9.81f };
            var d = est.Update(in calm, meta, 1.0 / 60.0);
            graph.Evaluate(in d, 1.0 / 60.0);
        }

        // Moderate 0.30 m/s RIGHT wheel kerb-lip bump (common on GT3/Formula cars!)
        float peakImp = 0f, peakL = 0f, peakR = 0f, peakBias = 0f;
        for (int i = 0; i < 6; i++)
        {
            bool bump = i < 2;
            var hit = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 40f,
                Gear = 4,
                Rpm = 5600f,
                Throttle = 0.7f,
                ThrottleRaw = 0.7f,
                Clutch = 1.0f,
                HasSubTickShock = true,
                ShockVelRF = bump ? 0.24f : 0.01f,
                ShockVelPeakRF = bump ? 0.32f : 0.01f,
                ShockVelPeakRR = bump ? 0.22f : 0.01f,
                ShockVelPeakLF = 0.02f,
                ShockVelPeakLR = 0.02f,
                VerticalAccel = bump ? 12.2f : 9.81f
            };
            var d = est.Update(in hit, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (d.SuspensionImpact > peakImp)
            {
                peakImp = d.SuspensionImpact;
                peakBias = d.ImpactSideBias;
            }
            peakL = Math.Max(peakL, r.Frame.BodyLowMotor);
            peakR = Math.Max(peakR, r.Frame.BodyHighMotor);
        }

        Assert.True(peakImp > 0.45f, $"Moderate 0.32 m/s suspension bump must trigger clearly, got {peakImp:F3}");
        Assert.True(peakBias > 0.80f, $"Right suspension bump must bias strictly right, got {peakBias:F3}");
        Assert.True(peakR > 0.60f && peakR > peakL * 3.0f,
            $"Right suspension bump must punch Right grip independently (L={peakL:F2}, R={peakR:F2})");
    }

    [Fact]
    public void CorneringTireSlip_SeparatesLeftAndRightGripsClearly()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };
        int tick = 1;

        // Right-hand corner (LatAccel < 0 -> Left outer tires heavily loaded & pushing!)
        float rightTurnL = 0f, rightTurnR = 0f;
        for (int i = 0; i < 20; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 34f,
                Gear = 3,
                Rpm = 6000f,
                Throttle = 0.4f,
                ThrottleRaw = 0.4f,
                Clutch = 1.0f,
                LateralAccel = -10.8f,
                YawRateRadPerSec = -0.20f,
                SteeringWheelAngleRad = -1.35f,
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (i >= 10)
            {
                rightTurnL = Math.Max(rightTurnL, r.Frame.BodyLowMotor);
                rightTurnR = Math.Max(rightTurnR, r.Frame.BodyHighMotor);
            }
        }
        Assert.True(rightTurnL > 0.65f && rightTurnL > rightTurnR * 2.2f,
            $"Right-hand turn (Left outer tires sliding) must isolate Left grip (L={rightTurnL:F2}, R={rightTurnR:F2})");

        // Left-hand corner (LatAccel > 0 -> Right outer tires heavily loaded & pushing!)
        est.Reset();
        graph.Reset();
        float leftTurnL = 0f, leftTurnR = 0f;
        for (int i = 0; i < 20; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 34f,
                Gear = 3,
                Rpm = 6000f,
                Throttle = 0.4f,
                ThrottleRaw = 0.4f,
                Clutch = 1.0f,
                LateralAccel = +10.8f,
                YawRateRadPerSec = +0.20f,
                SteeringWheelAngleRad = +1.35f,
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (i >= 10)
            {
                leftTurnL = Math.Max(leftTurnL, r.Frame.BodyLowMotor);
                leftTurnR = Math.Max(leftTurnR, r.Frame.BodyHighMotor);
            }
        }
        Assert.True(leftTurnR > 0.65f && leftTurnR > leftTurnL * 2.2f,
            $"Left-hand turn (Right outer tires sliding) must isolate Right grip (L={leftTurnL:F2}, R={leftTurnR:F2})");
    }

    [Fact]
    public void LiveIRacingDiskOnlyShockVel_ZeroShock_StillTriggersHeavyLowFreqKerbAndImpactViaChassisAndFfb()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };
        int tick = 1;

        // 1) Simulate real live iRacing GT3 where LFshockVel..RRshockVel are ALL 0 (disk-only .ibt!)
        //    and car CG stays on Asphalt1, while left wheels mount a kerb (RollRate + VertAccel + SteeringTorque_ST spike!).
        float peakKerb = 0f, peakKerbLow = 0f, peakKerbHigh = 0f, kerbBias = 0f;
        for (int i = 0; i < 18; i++)
        {
            float sign = (i % 2 == 0) ? 1f : -1f;
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1, // CG still on Asphalt!
                SpeedMetersPerSecond = 38f,
                Gear = 3,
                Rpm = 5800f,
                Throttle = 0.6f,
                ThrottleRaw = 0.6f,
                Clutch = 1.0f,
                // Zero shock velocities (disk-only!)
                HasSubTickVertAccel = true,
                VerticalAccel = 9.81f + (sign * 1.9f),
                VertAccelMin = 8.1f,
                VertAccelMax = 11.7f,
                HasSubTickRollRate = true,
                RollRateRadPerSec = i == 0 ? 0.24f : sign * 0.19f,
                RollRatePeak = i == 0 ? 0.26f : sign * 0.22f,
                RollRateSpan = 0.30f,
                HasSubTickSteerTorque = true,
                SteeringWheelTorqueNm = 4.0f + (sign * 2.1f),
                SteerTorquePeakNm = 4.0f + (sign * 2.5f),
                SteerTorqueSpanNm = 3.2f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            if (i >= 5)
            {
                peakKerb = Math.Max(peakKerb, d.KerbEnergy);
                kerbBias = Math.Min(kerbBias, d.KerbSideBias);
                peakKerbLow = Math.Max(peakKerbLow, r.Frame.BodyLowMotor);
                peakKerbHigh = Math.Max(peakKerbHigh, r.Frame.BodyHighMotor);
            }
        }

        Assert.True(peakKerb > 0.65f, $"Disk-only ShockVel kerb must still trigger strongly via Roll+Vert+FFB, got {peakKerb:F3}");
        Assert.True(kerbBias < -0.50f, $"Positive entry RollRate (left wheel lifted) must bias Left (< -0.5), got {kerbBias:F3}");
        Assert.True(peakKerbLow > 0.80f && peakKerbLow > peakKerbHigh * 2.0f,
            $"Left kerb must punch heavy low-freq Left motor (L={peakKerbLow:F2}, R={peakKerbHigh:F2})");

        // 2) Reset and test symmetric suspension bump / dip with ZERO ShockVel (VertAccel + PitchRate only!)
        est.Reset();
        graph.Reset();
        for (int i = 0; i < 8; i++)
        {
            var calm = new TelemetryFrame { TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1, SpeedMetersPerSecond = 44f, Gear = 4, Rpm = 5600f, Throttle = 0.7f, ThrottleRaw = 0.7f, Clutch = 1.0f, VerticalAccel = 9.81f };
            var d = est.Update(in calm, meta, 1.0 / 60.0);
            graph.Evaluate(in d, 1.0 / 60.0);
        }

        float peakImp = 0f, peakImpLow = 0f, peakImpHigh = 0f;
        for (int i = 0; i < 6; i++)
        {
            bool bump = i < 2;
            var hit = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 44f,
                Gear = 4,
                Rpm = 5600f,
                Throttle = 0.7f,
                ThrottleRaw = 0.7f,
                Clutch = 1.0f,
                VerticalAccel = bump ? 12.1f : 9.81f, // +2.29 m/s^2 moderate crest/pothole
                PitchRateRadPerSec = bump ? 0.22f : 0f
            };
            var d = est.Update(in hit, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            peakImp = Math.Max(peakImp, d.SuspensionImpact);
            peakImpLow = Math.Max(peakImpLow, r.Frame.BodyLowMotor);
            peakImpHigh = Math.Max(peakImpHigh, r.Frame.BodyHighMotor);
        }

        Assert.True(peakImp > 0.50f, $"Zero-ShockVel moderate Vert+Pitch bump must trigger cleanly, got {peakImp:F3}");
        Assert.True(peakImpLow > 0.75f && peakImpLow > peakImpHigh * 2.5f,
            $"Suspension impact must be heavy low-frequency dominant (L={peakImpLow:F2}, R={peakImpHigh:F2})");
    }

    [Fact]
    public void LiveVlnFerrari296Gt3Replay_FlatAndHillyAsphaltStayCalm_WhileRedWhiteKerbsPunchAndChatter()
    {
        // Regression test modeled directly from real live Ferrari 296 GT3 @ Gesamtstrecke VLN iracing_dump.txt!
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };
        int tick = 1;

        // Phase A: Pit exit & smooth asphalt 27-48 kph with steering torque spikes (TqSp=3.7) & tiny SV=0.02/0.03
        float maxPitKerb = 0f, maxPitImp = 0f, maxPitMotor = 0f;
        for (int i = 0; i < 15; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 10f,
                Gear = 1,
                Rpm = 4200f,
                Throttle = 0.35f,
                ThrottleRaw = 0.35f,
                Clutch = 1.0f,
                HasLiveShockVel = true,
                HasSubTickShock = true,
                ShockVelLF = 0.02f,
                ShockVelRF = 0.03f,
                ShockVelPeakLF = 0.02f,
                ShockVelPeakRF = 0.03f,
                VerticalAccel = 9.7f,
                RollRateRadPerSec = 0.05f,
                HasSubTickSteerTorque = true,
                SteeringWheelTorqueNm = 2.5f,
                SteerTorquePeakNm = 3.9f,
                SteerTorqueSpanNm = 3.7f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            maxPitKerb = Math.Max(maxPitKerb, d.KerbEnergy);
            maxPitImp = Math.Max(maxPitImp, d.SuspensionImpact);
            maxPitMotor = Math.Max(maxPitMotor, Math.Max(r.Frame.BodyLowMotor, r.Frame.BodyHighMotor));
        }

        Assert.Equal(0f, maxPitKerb, 1e-3f);
        Assert.Equal(0f, maxPitImp, 1e-3f);
        Assert.True(maxPitMotor < 0.15f, $"Pit exit smooth asphalt with TqSp=3.7 must stay calm, got {maxPitMotor:F2}");

        // Phase B: Fast hilly Nordschleife asphalt 190 kph (Vz=13.6, RollR=0.13, TqSp=3.6, SV=0.06/0.06)
        float maxHillKerb = 0f, maxHillImp = 0f, maxHillMotor = 0f;
        for (int i = 0; i < 15; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 53f,
                Gear = 5,
                Rpm = 6200f,
                Throttle = 0.90f,
                ThrottleRaw = 0.90f,
                Clutch = 1.0f,
                HasLiveShockVel = true,
                HasSubTickShock = true,
                ShockVelLF = 0.05f,
                ShockVelRF = 0.06f,
                ShockVelPeakLF = 0.06f,
                ShockVelPeakRF = 0.06f,
                VerticalAccel = i == 5 ? 13.6f : 11.2f,
                RollRateRadPerSec = 0.13f,
                HasSubTickSteerTorque = true,
                SteeringWheelTorqueNm = 5.0f,
                SteerTorqueSpanNm = 3.6f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            maxHillKerb = Math.Max(maxHillKerb, d.KerbEnergy);
            maxHillImp = Math.Max(maxHillImp, d.SuspensionImpact);
            maxHillMotor = Math.Max(maxHillMotor, Math.Max(r.Frame.BodyLowMotor, r.Frame.BodyHighMotor));
        }

        Assert.Equal(0f, maxHillKerb, 1e-3f);
        Assert.Equal(0f, maxHillImp, 1e-3f);
        Assert.True(maxHillMotor < 0.20f, $"Fast hilly Nordschleife asphalt (SV=0.06) must NOT saturate motor, got {maxHillMotor:F2}");

        // Phase C: Real VLN RIGHT red/white concrete kerb mount (SV=0.04/0.62 -> Mat=5 concrete kerb ribs SV=0.16/0.22)!
        float kerbPeak = 0f, impPeak = 0f, kerbL = 0f, kerbR = 0f;
        for (int i = 0; i < 12; i++)
        {
            float s = (i % 2 == 0) ? 1f : -1f;
            bool mount = i < 2;
            var f = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = mount ? 1 : 5, // Concrete1 red/white kerb on VLN!
                SpeedMetersPerSecond = 22f,
                Gear = 2,
                Rpm = 5600f,
                Throttle = 0.65f,
                ThrottleRaw = 0.65f,
                Clutch = 1.0f,
                HasLiveShockVel = true,
                HasSubTickShock = true,
                ShockVelLF = mount ? 0.04f : s * 0.10f,
                ShockVelRF = mount ? 0.50f : s * 0.22f,
                ShockVelPeakLF = mount ? 0.04f : s * 0.12f,
                ShockVelPeakRF = mount ? 0.62f : s * 0.24f,
                ShockVelSpanRF = mount ? 0.68f : 0.36f,
                VerticalAccel = mount ? 12.7f : 9.4f
            };
            var d = est.Update(in f, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            kerbPeak = Math.Max(kerbPeak, d.KerbEnergy);
            impPeak = Math.Max(impPeak, d.SuspensionImpact);
            kerbL = Math.Max(kerbL, r.Frame.BodyLowMotor);
            kerbR = Math.Max(kerbR, r.Frame.BodyHighMotor);
        }

        Assert.True(kerbPeak > 0.65f, $"VLN right red/white kerb must fire strong KerbEnergy, got {kerbPeak:F2}");
        Assert.True(impPeak > 0.80f, $"VLN right kerb mount (0.62 m/s) must fire strong SuspensionImpact, got {impPeak:F2}");
        Assert.True(kerbR > 0.85f && kerbR > kerbL * 3.0f && kerbR > Math.Max(0.05f, maxHillMotor) * 4.0f,
            $"VLN right kerb must isolate strongly on Right grip (R={kerbR:F2}, L={kerbL:F2}) far above calm asphalt ({maxHillMotor:F2})");
    }

    [Fact]
    public void LiveIRacingClutchEngagedOne_TriggersWheelspinAndAllTenBodyEffectsRespond()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        // In iRacing SDK, Clutch == 1.0 means pedal RELEASED (engaged/driving)!
        float peakSpin = 0f;
        float peakSpinMeter = 0f;
        for (int i = 1; i <= 15; i++)
        {
            var spinFrame = new TelemetryFrame
            {
                TickCount = i,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 18f, // 65 kph in 2nd gear
                Gear = 2,
                Rpm = 5000f + (i * 180f), // Rapid wheelspin RPM surge
                Throttle = 0.92f,
                ThrottleRaw = 0.92f,
                Clutch = 1.0f, // Real live iRacing engaged clutch!
                LongitudinalAccel = 0.4f, // Wheels spinning -> weak forward acceleration
                VerticalAccel = 9.81f
            };
            var d = est.Update(in spinFrame, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            peakSpin = Math.Max(peakSpin, d.DrivenWheelspin);
            peakSpinMeter = Math.Max(peakSpinMeter, r.NodeMeters[EffectIds.BodyWheelspin]);
        }

        Assert.True(peakSpin > 0.35f, $"Wheelspin must fire when iRacing Clutch==1.0 (engaged), got {peakSpin:F3}");
        Assert.True(peakSpinMeter > 0.30f, $"BodyWheelspin meter must activate clearly, got {peakSpinMeter:F3}");
    }

    [Fact]
    public void PitSpeedLimiterActive_SuppressesFalseTcWheelspinAndRedlineOnRightTrigger()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        // Holding full throttle in pit lane with Pit Speed Limiter active (EngineWarnings bit 0x10):
        // iRacing cuts Throttle below ThrottleRaw and holds constant speed (LongAccel = 0).
        // Right trigger MUST stay completely silent (zero false TC, wheelspin, or redline buzz)!
        for (int i = 1; i <= 15; i++)
        {
            var pitFrame = new TelemetryFrame
            {
                TickCount = i,
                IsOnTrack = true,
                OnPitRoad = true,
                TrackSurface = TrackSurfaceKind.ApproachingPits,
                EngineWarnings = 0x10, // irsdk_pitSpeedLimiter
                PitSpeedLimiterActive = true,
                SpeedMetersPerSecond = 16.7f, // 60 kph pit speed limit
                Gear = 1,
                Rpm = 6200f,
                ShiftIndicatorPct = 0.95f,
                Throttle = 0.32f,
                ThrottleRaw = 1.00f,
                Clutch = 1.0f,
                LongitudinalAccel = 0.0f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in pitFrame, meta, 1.0 / 60.0);
            var r = graph.Evaluate(in d, 1.0 / 60.0);
            Assert.Equal(0f, d.TractionControlCut, 1e-4f);
            Assert.Equal(0f, d.DrivenWheelspin, 1e-4f);
            Assert.Equal(0f, d.RedlineCue, 1e-4f);
            Assert.Equal(0f, r.Frame.RightTrigger.Vibration.Amplitude, 1e-4f);
            Assert.Equal(0f, r.Frame.RightTriggerImpulse, 1e-4f);
        }

        // Exiting pit lane (EngineWarnings = 0): real TC cut immediately fires RT again!
        var trackTcFrame = new TelemetryFrame
        {
            TickCount = 16,
            IsOnTrack = true,
            OnPitRoad = false,
            TrackSurface = TrackSurfaceKind.OnTrack,
            EngineWarnings = 0,
            PitSpeedLimiterActive = false,
            SpeedMetersPerSecond = 28f,
            Gear = 2,
            Rpm = 6400f,
            Throttle = 0.45f,
            ThrottleRaw = 1.00f,
            Clutch = 1.0f,
            LongitudinalAccel = 2.0f,
            VerticalAccel = 9.81f
        };
        var dTrack = est.Update(in trackTcFrame, meta, 1.0 / 60.0);
        var rTrack = graph.Evaluate(in dTrack, 1.0 / 60.0);
        Assert.True(dTrack.TractionControlCut > 0.7f, "Real TC cut must immediately resume once pit limiter turns off.");
        Assert.True(rTrack.Frame.RightTriggerImpulse > 0.7f, "Xbox RT trigger must fire once pit limiter is off.");
    }

    [Fact]
    public void DuplicateSixtyHzTicks_PreserveDerivativesWithoutZeroFlicker()
    {
        var est = new VehicleDynamicsEstimator();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        var f1 = new TelemetryFrame
        {
            TickCount = 100,
            IsOnTrack = true,
            TrackSurface = TrackSurfaceKind.OnTrack,
            SpeedMetersPerSecond = 20f,
            Gear = 2,
            Rpm = 5000f,
            Throttle = 0.90f,
            ThrottleRaw = 0.90f,
            LongitudinalAccel = 0.6f,
            VerticalAccel = 9.81f
        };
        est.Update(in f1, meta, 1.0 / 75.0);

        // Fresh tick #101 with rapid RPM surge (wheelspin!)
        var f2 = f1 with { TickCount = 101, Rpm = 5450f, SpeedMetersPerSecond = 20.02f };
        var dFresh = est.Update(in f2, meta, 1.0 / 75.0);

        // Duplicate tick #101 (simulating 75 Hz loop polling 60 Hz SHM before iRacing advances)
        var dDup = est.Update(in f2, meta, 1.0 / 75.0);

        Assert.True(dFresh.DrivenWheelspin > 0.10f, $"Fresh wheelspin tick should rise, got {dFresh.DrivenWheelspin:F3}");
        Assert.True(dDup.DrivenWheelspin >= dFresh.DrivenWheelspin * 0.95f,
            $"Duplicate 60 Hz tick must NOT collapse derivative wheelspin! fresh={dFresh.DrivenWheelspin:F3}, dup={dDup.DrivenWheelspin:F3}");
    }

    [Fact]
    public void PureVibrationMode_DisablesTriggerResistance_WhilePreservingAbsAndTcVibration()
    {
        var trigCfg = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            PureVibrationMode = true
        };
        var engine = new EffectGraphEngine(trigCfg, new BodyRumbleConfig());

        var dyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 130f,
            Brake = 0.9f,
            AbsPulse = 0.8f,
            TractionControlCut = 0.7f,
            GripUtilization = 0.9f
        };

        var res = engine.Evaluate(in dyn, 0.013);
        Assert.Equal(TriggerResistanceMode.Off, res.Frame.LeftTrigger.Resistance.Mode);
        Assert.Equal(TriggerResistanceMode.Off, res.Frame.RightTrigger.Resistance.Mode);
        Assert.True(res.Frame.LeftTrigger.Vibration.Amplitude > 0.4f);
        Assert.True(res.Frame.RightTrigger.Vibration.Amplitude > 0.4f);
        Assert.True(res.Frame.LeftTriggerImpulse > 0.8f, "Xbox LT impulse must fire strongly on ABS.");
        Assert.True(res.Frame.RightTriggerImpulse > 0.7f, "Xbox RT impulse must fire strongly on TC.");
        Assert.Equal(0f, res.NodeMeters[EffectIds.BodyWheelspin], 1e-4f);
    }

    [Fact]
    public void LowSpeedMute_SilencesChassisEffectsBelowThreshold()
    {
        var bodyCfg = new BodyRumbleConfig
        {
            MasterEnabled = true,
            SmoothingTimeMs = 0f,
            LowSpeedMuteKph = 10f,
            EngineRpm = new BodyEffectConfig { Enabled = false }
        };
        var engine = new EffectGraphEngine(new TriggerHapticsConfig(), bodyCfg);

        var dyn = new DynamicsState { IsActive = true, SpeedKph = 3f, KerbEnergy = 1.0f, Oversteer = 1.0f };
        var res = engine.Evaluate(in dyn, 0.013);
        Assert.Equal(0f, res.Frame.BodyLowMotor);
        Assert.Equal(0f, res.Frame.BodyHighMotor);
    }

    [Fact]
    public void VehicleDynamicsEstimator_DetectsGearShiftKick_AndDecaysCleanly()
    {
        var est = new VehicleDynamicsEstimator();
        var session = new SessionMetadata { CarPath = "ferrari296gt3", RedlineRpm = 8000f };

        var f1 = new TelemetryFrame { TickCount = 1, IsOnTrack = true, SpeedMetersPerSecond = 45f, Gear = 2, Rpm = 7600f, Throttle = 1f, ThrottleRaw = 1f };
        var d1 = est.Update(in f1, session, 0.013);
        Assert.Equal(0f, d1.ShiftKick);

        // Upshift 2 -> 3
        var f2 = f1 with { TickCount = 2, Gear = 3, Rpm = 5800f };
        var d2 = est.Update(in f2, session, 0.013, shiftPulseDurationMs: 80f);
        Assert.True(d2.ShiftKick > 0.7f, $"Expected strong shift kick on gear change, got {d2.ShiftKick}");

        // After ~140ms pulse must fully decay to 0
        DynamicsState dLater = d2;
        for (int i = 0; i < 12; i++)
            dLater = est.Update(f2 with { TickCount = 3 + i }, session, 0.013, shiftPulseDurationMs: 80f);
        Assert.Equal(0f, dLater.ShiftKick, 1e-4f);
    }

    [Fact]
    public void SingleChannelNodeTest_FiresTargetedNodeEvenWhenCarIdle()
    {
        var engine = new EffectGraphEngine();
        engine.TriggerNodeTest(EffectIds.L2Abs, durationSeconds: 0.4f, amplitude: 0.8f);

        var res = engine.Evaluate(default, 0.013);
        Assert.True(res.Frame.LeftTrigger.Vibration.Amplitude >= 0.75f);
        Assert.Equal(0.8f, res.NodeMeters[EffectIds.L2Abs], 1e-3f);
    }

    [Fact]
    public void BuiltInProfiles_ContainFlagshipThreeAndRoundTripJsonAndCarMatch()
    {
        var all = BuiltInProfiles.CreateAll();
        Assert.Equal(8, all.Count);
        Assert.Equal("默认设置", all.First(p => p.Id == "iracing-native").Name);
        Assert.Equal("柔和线性设置", all.First(p => p.Id == "dse-soft-linear").Name);
        Assert.Equal("LMU设置", all.First(p => p.Id == "lmu-style").Name);
        Assert.Equal("极限竞速8设置", all.First(p => p.Id == "forza8-style").Name);
        Assert.Equal("GT3设置", all.First(p => p.Id == "gt3-abs").Name);
        Assert.Equal("方程式设置", all.First(p => p.Id == "formula-noabs").Name);
        Assert.Equal("纳斯卡设置", all.First(p => p.Id == "oval-nascar").Name);
        Assert.False(all.Any(p => p.Id == "light-pure-vib"));
        var softLinear = all.First(p => p.Id == "dse-soft-linear");
        Assert.True(softLinear.Body.MasterGain is >= 0.75f and <= 0.90f);
        Assert.True(softLinear.Triggers.LeftTrigger.ProgressiveDamping.BaseStrength <= 0.10f);
        Assert.True(softLinear.Triggers.LeftTrigger.ProgressiveDamping.DynamicStiffening <= 0.20f);
        Assert.True(softLinear.Triggers.RightTrigger.ThrottleDamping.BaseStrength <= 0.08f);
        Assert.True(softLinear.Triggers.RightTrigger.ThrottleDamping.DynamicStiffening <= 0.15f);
        foreach (var p in all)
            Assert.Equal(0.72f, p.Input.LeftStick.MaxOutputX, 1e-3f);
        var lmuCheck = all.First(p => p.Id == "lmu-style");
        Assert.Equal(DeadzoneMode.Axial, lmuCheck.Input.LeftStick.DeadzoneMode);
        Assert.Equal(0.72f, lmuCheck.Input.LeftStick.MaxOutputX, 1e-3f);
        Assert.Equal(0.562, lmuCheck.Input.LeftStick.Curve.ControlPoints[2].X, 1e-3);
        Assert.Equal(0.346, lmuCheck.Input.LeftStick.Curve.ControlPoints[2].Y, 1e-3);

        // Verify JSON round-trip
        var lmu = BuiltInProfiles.CreateLmuStyle();
        string json = ProfileStore.ExportProfileJson(lmu);
        var restored = ProfileStore.ImportProfileJson(json);
        Assert.NotNull(restored);
        Assert.Equal(lmu.Id, restored!.Id);
        Assert.Equal(lmu.Input.LeftStick.SpeedSensitivity, restored.Input.LeftStick.SpeedSensitivity, 1e-4f);

        // Verify car matching
        string tempPath = Path.Combine(Path.GetTempPath(), $"toolbox_test_{Guid.NewGuid():N}.json");
        try
        {
            var store = new ProfileStore(tempPath);
            Assert.Equal("gt3-abs", store.MatchProfileForCar(new SessionMetadata { CarPath = "ferrari296gt3" })?.Id);
            Assert.Equal("formula-noabs", store.MatchProfileForCar(new SessionMetadata { CarPath = "porsche992cup" })?.Id);
            Assert.Equal("lmu-style", store.MatchProfileForCar(new SessionMetadata { CarPath = "cadillacvseriesrgtp", CarClassShortName = "LMDh" })?.Id);
            Assert.Equal("oval-nascar", store.MatchProfileForCar(new SessionMetadata { CarScreenName = "NASCAR Cup Series NextGen" })?.Id);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void FlatStraightawayCruiseAndDryAcceleration_ProduceZeroContinuousBuzz()
    {
        var est = new VehicleDynamicsEstimator();
        var lmu = BuiltInProfiles.CreateLmuStyle();
        var graph = new EffectGraphEngine(lmu.Triggers, lmu.Body);
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", IdleRpm = 1200f, RedlineRpm = 8000f };

        float maxMotor = 0f;
        float maxWheelspin = 0f;
        float speed = 22f; // 79 kph accelerating cleanly in 2nd/3rd gear with full traction (dRPM/RPM == dV/V)
        float rpm = 4000f;
        for (int i = 0; i < 60; i++)
        {
            float dt = 1f / 60f;
            float accel = 4.2f; // brisk dry acceleration, NO wheelspin!
            speed += accel * dt;
            rpm = 4000f * (speed / 22f); // locked gear ratio -> dRPM/RPM == dV/V

            var f = new TelemetryFrame
            {
                TickCount = i + 1,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = speed,
                Gear = 2,
                Rpm = Math.Min(rpm, 6800f),
                Throttle = 0.85f,
                ThrottleRaw = 0.85f,
                Clutch = 1.0f,
                LongitudinalAccel = accel,
                VerticalAccel = 9.81f,
                ShockVelLF = 0.02f,
                ShockVelRF = 0.02f,
                ShockVelLR = -0.02f,
                ShockVelRR = -0.02f
            };
            var d = est.Update(in f, meta, dt);
            var res = graph.Evaluate(in d, dt);
            maxWheelspin = Math.Max(maxWheelspin, d.DrivenWheelspin);
            maxMotor = Math.Max(maxMotor, Math.Max(res.Frame.BodyLowMotor, res.Frame.BodyHighMotor));
        }

        Assert.Equal(0f, maxWheelspin, 1e-3f);
        Assert.Equal(0f, maxMotor, 1e-3f);
    }

    [Fact]
    public void FullStackCorneringTireSlip_StronglySeparatesLeftAndRightGripsAcrossAllBackends()
    {
        var lmu = BuiltInProfiles.CreateLmuStyle();
        var meta = new SessionMetadata { CarPath = "ferrari296gt3", IdleRpm = 1200f, RedlineRpm = 8000f };

        // 1) RIGHT turn (LatAccel < 0) -> LEFT outer tires heavily loaded & slipping (+ trail braking!)
        var estL = new VehicleDynamicsEstimator();
        var graphL = new EffectGraphEngine(lmu.Triggers, lmu.Body);
        float leftSlipL = 0f, leftSlipR = 0f;
        for (int i = 0; i < 30; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = i + 1,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 34f,
                Gear = 3,
                Rpm = 6000f,
                Brake = 0.30f,
                Throttle = 0.25f,
                ThrottleRaw = 0.25f,
                Clutch = 1.0f,
                LongitudinalAccel = -3.0f,
                LateralAccel = -11.2f, // Right turn -> Left tires loaded/slipping
                YawRateRadPerSec = -0.20f,
                SteeringWheelAngleRad = -1.65f,
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = estL.Update(in f, meta, 1.0 / 60.0);
            var res = graphL.Evaluate(in d, 1.0 / 60.0);
            if (i >= 12)
            {
                leftSlipL = Math.Max(leftSlipL, res.Frame.BodyLowMotor);
                leftSlipR = Math.Max(leftSlipR, res.Frame.BodyHighMotor);
            }
        }
        Assert.True(leftSlipL > 0.65f && leftSlipL > leftSlipR * 2.8f,
            $"Left tire slip must dominate Left grip (L={leftSlipL:F2}, R={leftSlipR:F2})");

        // 2) LEFT turn (LatAccel > 0) -> RIGHT outer tires heavily loaded & slipping (+ trail braking!)
        var estR = new VehicleDynamicsEstimator();
        var graphR = new EffectGraphEngine(lmu.Triggers, lmu.Body);
        float rightSlipL = 0f, rightSlipR = 0f;
        for (int i = 0; i < 30; i++)
        {
            var f = new TelemetryFrame
            {
                TickCount = i + 1,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 34f,
                Gear = 3,
                Rpm = 6000f,
                Brake = 0.30f,
                Throttle = 0.25f,
                ThrottleRaw = 0.25f,
                Clutch = 1.0f,
                LongitudinalAccel = -3.0f,
                LateralAccel = 11.2f, // Left turn -> Right tires loaded/slipping
                YawRateRadPerSec = 0.20f,
                SteeringWheelAngleRad = 1.65f,
                SteeringWheelAngleMaxRad = 7.85f,
                VerticalAccel = 9.81f
            };
            var d = estR.Update(in f, meta, 1.0 / 60.0);
            var res = graphR.Evaluate(in d, 1.0 / 60.0);
            if (i >= 12)
            {
                rightSlipL = Math.Max(rightSlipL, res.Frame.BodyLowMotor);
                rightSlipR = Math.Max(rightSlipR, res.Frame.BodyHighMotor);
            }
        }
        Assert.True(rightSlipR > 0.65f && rightSlipR > rightSlipL * 2.8f,
            $"Right tire slip must dominate Right grip (L={rightSlipL:F2}, R={rightSlipR:F2})");
    }

    [Fact]
    public void Ds5BrakeTrigger_FiresCrispVibrationUnderThresholdBrakingAbsAndPureVibrationMode()
    {
        var defaultTrig = new TriggerHapticsConfig();
        var graph = new EffectGraphEngine(defaultTrig, new BodyRumbleConfig());

        // 1) Hard threshold braking near grip limit (before ABS trips) -> L2 fires tactile vibration
        var thresholdDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 180f,
            Brake = 0.85f,
            BrakePitchLoad = 0.80f,
            GripUtilization = 0.93f
        };
        var resThresh = graph.Evaluate(in thresholdDyn, 1.0 / 60.0);
        Assert.True(resThresh.Frame.LeftTrigger.Vibration.Amplitude >= 0.50f,
            $"Expected L2 threshold-braking vibration on DS5, got {resThresh.Frame.LeftTrigger.Vibration.Amplitude:F2}");
        Assert.True(resThresh.Frame.LeftTrigger.Vibration.FrequencyHz is >= 12f and <= 24f);

        // 2) Pure vibration mode medium braking -> L2 still delivers clear vibration
        var pureGraph = new EffectGraphEngine(defaultTrig with { PureVibrationMode = true }, new BodyRumbleConfig());
        var medBrakeDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 120f,
            Brake = 0.55f,
            BrakePitchLoad = 0.55f,
            GripUtilization = 0.60f
        };
        var resPure = pureGraph.Evaluate(in medBrakeDyn, 1.0 / 60.0);
        Assert.True(resPure.Frame.LeftTrigger.Vibration.Amplitude >= 0.30f,
            $"Expected L2 vibration in DS5 PureVibrationMode, got {resPure.Frame.LeftTrigger.Vibration.Amplitude:F2}");
    }

    [Fact]
    public void AllTwentyBodyAndTriggerEffects_FireAndSilenceCleanlyAcrossDs5AndXbox()
    {
        // Enable every single one of the 10 body effects + 10 trigger effects and verify each fires cleanly
        var bodyAllOn = new BodyRumbleConfig
        {
            MasterEnabled = true,
            SmoothingTimeMs = 0f,
            EngineRpm = new BodyEffectConfig { Enabled = true, Gain = 1.0f, HighLowBalance = 0.5f }
        };
        var trigAllOn = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            PureVibrationMode = false
        };
        var graph = new EffectGraphEngine(trigAllOn, bodyAllOn);

        var richDyn = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 150f,
            NormalizedRpm = 0.92f,
            Throttle = 0.85f,
            Brake = 0.80f,
            Gear = 4,
            GripUtilization = 0.96f,
            TireTension = 0.85f,
            Understeer = 0.70f,
            Oversteer = 0.65f,
            TireScrub = 0.60f,
            AbsPulse = 0.80f,
            AbsActiveFlag = true,
            NonAbsLockup = 0.70f,
            BrakePitchLoad = 0.80f,
            BrakeOnKerb = 0.75f,
            TractionControlCut = 0.75f,
            DrivenWheelspin = 0.72f,
            PowerOversteer = 0.68f,
            ShiftKick = 0.90f,
            RedlineCue = 0.95f,
            KerbEnergy = 0.80f,
            SuspensionImpact = 0.85f
        };

        var resAll = graph.Evaluate(in richDyn, 1.0 / 60.0);
        Assert.Equal(20, resAll.NodeMeters.Count);
        foreach (var (nodeId, level) in resAll.NodeMeters)
        {
            Assert.True(level > 0.10f, $"Effect node [{nodeId}] failed to activate under matching dynamics (got {level:F3}).");
        }
        Assert.True(resAll.Frame.BodyLowMotor > 0.2f && resAll.Frame.BodyHighMotor > 0.2f);
        Assert.True(resAll.Frame.LeftTrigger.Vibration.Amplitude > 0.5f);
        Assert.True(resAll.Frame.RightTrigger.Vibration.Amplitude > 0.5f);
        Assert.True(resAll.Frame.LeftTrigger.Resistance.EndStrength > 0.4f);
        Assert.True(resAll.Frame.RightTrigger.Resistance.EndStrength > 0.4f);
        Assert.True(resAll.Frame.LeftTriggerImpulse > 0.5f);
        Assert.True(resAll.Frame.RightTriggerImpulse > 0.5f);

        // Verify disabling ALL LT and ALL RT trigger effects silences BOTH DS5 AND Xbox triggers completely!
        var trigAllOff = new TriggerHapticsConfig
        {
            MasterEnabled = true,
            PureVibrationMode = false,
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Enabled = false },
                NonAbsLockup = new TriggerVibrationEffectConfig { Enabled = false },
                BrakeOnKerb = new TriggerVibrationEffectConfig { Enabled = false },
                ProgressiveDamping = new TriggerDampingConfig { Enabled = false }
            },
            RightTrigger = new RightTriggerEffectsConfig
            {
                TractionControl = new TriggerVibrationEffectConfig { Enabled = false },
                Wheelspin = new TriggerVibrationEffectConfig { Enabled = false },
                PowerOversteer = new TriggerVibrationEffectConfig { Enabled = false },
                GearShiftKick = new TriggerVibrationEffectConfig { Enabled = false },
                RedlineCue = new TriggerVibrationEffectConfig { Enabled = false },
                ThrottleDamping = new TriggerDampingConfig { Enabled = false }
            }
        };
        var silentTrigGraph = new EffectGraphEngine(trigAllOff, bodyAllOn);
        var resSilent = silentTrigGraph.Evaluate(in richDyn, 1.0 / 60.0);
        Assert.Equal(0f, resSilent.Frame.LeftTrigger.Vibration.Amplitude, 1e-3f);
        Assert.Equal(0f, resSilent.Frame.RightTrigger.Vibration.Amplitude, 1e-3f);
        Assert.Equal(0f, resSilent.Frame.LeftTrigger.Resistance.EndStrength, 1e-3f);
        Assert.Equal(0f, resSilent.Frame.RightTrigger.Resistance.EndStrength, 1e-3f);
        Assert.Equal(0f, resSilent.Frame.LeftTriggerImpulse, 1e-3f);
        Assert.Equal(0f, resSilent.Frame.RightTriggerImpulse, 1e-3f);

        // Verify single-channel trigger test honors custom MaxFrequencyHz slider
        var customFreqTrig = new TriggerHapticsConfig
        {
            LeftTrigger = new LeftTriggerEffectsConfig
            {
                AbsPulse = new TriggerVibrationEffectConfig { Enabled = true, Gain = 1.0f, MaxFrequencyHz = 36f }
            }
        };
        var auditionGraph = new EffectGraphEngine(customFreqTrig, bodyAllOn);
        auditionGraph.TriggerNodeTest(EffectIds.L2Abs, 0.5f, 0.8f);
        var idle = new DynamicsState { IsActive = false };
        var resAudition = auditionGraph.Evaluate(in idle, 1.0 / 60.0);
        Assert.Equal(36f, resAudition.Frame.LeftTrigger.Vibration.FrequencyHz, 0.1f);
        Assert.True(resAudition.Frame.LeftTriggerImpulse > 0.5f);
    }

    [Fact]
    public void CalibratedTelemetry_FixesGt3AbsRelease_DownshiftTcSuppression_AndLowProfileAstroturfKerbs()
    {
        var est = new VehicleDynamicsEstimator();
        var graph = new EffectGraphEngine();
        var meta = new SessionMetadata { CarPath = "bmwm4gt3", RedlineRpm = 7200f };
        int tick = 1;

        // 1) Self-calibrate GT3 peak grip (~1.65G clean cornering) so moderate 55% braking (~1.0G) does NOT fire premature L2 ABS!
        for (int i = 0; i < 90; i++)
        {
            var highG = new TelemetryFrame
            {
                TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 42f, Gear = 3, Rpm = 5800f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f,
                LateralAccel = 16.2f, YawRateRadPerSec = 16.2f / 42f, VerticalAccel = 9.81f
            };
            est.Update(in highG, meta, 1.0 / 60.0);
        }

        var modBrake = new TelemetryFrame
        {
            TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
            SpeedMetersPerSecond = 45f, Gear = 4, Rpm = 5400f, Brake = 0.55f, BrakeRaw = 0.55f, Clutch = 1.0f,
            LongitudinalAccel = -9.8f, BrakeAbsActive = false, VerticalAccel = 9.81f
        };
        var dModBrake = est.Update(in modBrake, meta, 1.0 / 60.0);
        var rModBrake = graph.Evaluate(in dModBrake, 1.0 / 60.0);
        Assert.Equal(0f, rModBrake.Frame.LeftTrigger.Vibration.Amplitude, 1e-3f);

        // 2) True ABS triggers immediately and releases cleanly to 0 on brake release (zero 220ms sluggish lag!)
        var absOn = modBrake with { TickCount = tick++, Brake = 0.92f, BrakeRaw = 0.92f, LongitudinalAccel = -14.5f, BrakeAbsActive = true };
        var dAbsOn = est.Update(in absOn, meta, 1.0 / 60.0);
        Assert.True(dAbsOn.AbsPulse > 0.75f, $"Expected instant ABS pulse, got {dAbsOn.AbsPulse:F2}");

        var brakeOff = modBrake with { TickCount = tick++, Brake = 0.0f, BrakeRaw = 0.0f, LongitudinalAccel = 0f, BrakeAbsActive = false };
        var dBrakeOff = est.Update(in brakeOff, meta, 1.0 / 60.0);
        Assert.Equal(0f, dBrakeOff.AbsPulse, 1e-3f);

        // 3) Non-ABS physical lockup: brake held at 75% while deceleration suddenly drops from 1.35G -> 0.85G
        est.Reset();
        for (int i = 0; i < 6; i++)
        {
            var firm = new TelemetryFrame
            {
                TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 48f - (i * 0.2f), Gear = 4, Rpm = 5600f, Brake = 0.75f, BrakeRaw = 0.75f, Clutch = 1.0f,
                LongitudinalAccel = -13.2f, BrakeAbsActive = false, VerticalAccel = 9.81f
            };
            est.Update(in firm, meta, 1.0 / 60.0);
        }
        var locked = new TelemetryFrame
        {
            TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
            SpeedMetersPerSecond = 46f, Gear = 4, Rpm = 5300f, Brake = 0.78f, BrakeRaw = 0.78f, Clutch = 1.0f,
            LongitudinalAccel = -8.2f, BrakeAbsActive = false, VerticalAccel = 9.81f
        };
        var dLocked = est.Update(in locked, meta, 1.0 / 60.0);
        Assert.True(dLocked.NonAbsLockup > 0.35f, $"Expected physical decel-drop lockup detection, got {dLocked.NonAbsLockup:F2}");

        // 4) Downshift auto-blip / braking with ThrottleRaw != Throttle must NOT false-fire TC, and 3rd-gear uphill must NOT false-spin!
        var downshift = new TelemetryFrame
        {
            TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
            SpeedMetersPerSecond = 34f, Gear = 3, Rpm = 6200f, Brake = 0.60f, ThrottleRaw = 0.25f, Throttle = 0.0f, Clutch = 1.0f,
            LongitudinalAccel = -8.0f, VerticalAccel = 9.81f
        };
        var dDownshift = est.Update(in downshift, meta, 1.0 / 60.0);
        Assert.Equal(0f, dDownshift.TractionControlCut, 1e-3f);

        est.Reset();
        float maxUphillSpin = 0f;
        for (int i = 0; i < 20; i++)
        {
            var uphill = new TelemetryFrame
            {
                TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 29f + (i * 0.01f), Gear = 3, Rpm = 5200f + (i * 2f),
                Throttle = 1.0f, ThrottleRaw = 1.0f, Clutch = 1.0f, LongitudinalAccel = 0.6f, VerticalAccel = 9.81f
            };
            maxUphillSpin = Math.Max(maxUphillSpin, est.Update(in uphill, meta, 1.0 / 60.0).DrivenWheelspin);
        }
        Assert.Equal(0f, maxUphillSpin, 1e-3f);

        // 5) Low-profile single-wheel flat kerb (span 0.13 m/s on left, CG on Asphalt) & Astroturf (Mat=28) must NOT be missed!
        est.Reset();
        float flatKerbPeak = 0f, flatKerbBias = 0f;
        for (int i = 0; i < 12; i++)
        {
            float s = (i % 2 == 0) ? 1f : -1f;
            var flatKerb = new TelemetryFrame
            {
                TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 1,
                SpeedMetersPerSecond = 34f, Gear = 3, Rpm = 5600f, Throttle = 0.6f, ThrottleRaw = 0.6f, Clutch = 1.0f,
                HasLiveShockVel = true, HasSubTickShock = true,
                ShockVelLF = s * 0.08f, ShockVelLR = s * 0.07f, ShockVelRF = 0.02f, ShockVelRR = -0.02f,
                ShockVelPeakLF = s * 0.09f, ShockVelPeakLR = s * 0.08f, ShockVelPeakRF = 0.02f, ShockVelPeakRR = -0.02f,
                ShockVelSpanLF = 0.13f, ShockVelSpanLR = 0.11f, ShockVelSpanRF = 0.04f, ShockVelSpanRR = 0.03f,
                VerticalAccel = 9.81f
            };
            var d = est.Update(in flatKerb, meta, 1.0 / 60.0);
            flatKerbPeak = Math.Max(flatKerbPeak, d.KerbEnergy);
            if (d.KerbEnergy > 0.1f) flatKerbBias = d.KerbSideBias;
        }
        Assert.True(flatKerbPeak > 0.18f, $"Low-profile flat kerb must not be missed, got {flatKerbPeak:F2}");
        Assert.True(flatKerbBias < -0.40f, $"Left flat kerb must bias left, got {flatKerbBias:F2}");

        var astroturf = new TelemetryFrame
        {
            TickCount = tick++, IsOnTrack = true, TrackSurface = TrackSurfaceKind.OnTrack, TrackSurfaceMaterial = 28,
            SpeedMetersPerSecond = 36f, Gear = 3, Rpm = 5800f, Throttle = 0.7f, ThrottleRaw = 0.7f, Clutch = 1.0f,
            VerticalAccel = 9.81f
        };
        var dAstro = est.Update(in astroturf, meta, 1.0 / 60.0);
        Assert.True(dAstro.KerbEnergy > 0.45f, $"Astroturf kerb exit (Mat=28) must register kerb, got {dAstro.KerbEnergy:F2}");
    }

    [Fact]
    public void PhysicalFrontUndersteer_SteeringTorqueDropTriggersPush_WhileCleanHairpinWithLinearTorqueStaysCalm()
    {
        var est = new VehicleDynamicsEstimator();
        var meta = new SessionMetadata { CarPath = "bmwm4gt3", RedlineRpm = 7500f };
        int tick = 1;

        // 1) Calibrate linear front steering stiffness in moderate clean cornering (steer=0.45 rad, torque=7.5 Nm)
        for (int i = 0; i < 15; i++)
        {
            var entry = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 16f, // ~58 kph
                Gear = 2,
                Rpm = 5200f,
                Throttle = 0.35f,
                ThrottleRaw = 0.35f,
                Clutch = 1.0f,
                LateralAccel = 5.8f, // ~0.59 G
                YawRateRadPerSec = 5.8f / 16f,
                SteeringWheelAngleRad = 0.45f,
                SteeringWheelAngleMaxRad = 7.85f,
                SteeringWheelTorqueNm = 7.5f,
                VerticalAccel = 9.81f
            };
            est.Update(in entry, meta, 1.0 / 60.0);
        }

        // 2) Clean tight slow hairpin (54 kph, high steer lock 1.15 rad, linear healthy FFB torque 15.5 Nm, matching yaw rate):
        //    Must NOT false-trigger heavy understeer!
        float maxCleanHairpinPush = 0f;
        for (int i = 0; i < 15; i++)
        {
            var hairpin = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 15f, // 54 kph tight hairpin
                Gear = 1,
                Rpm = 5600f,
                Throttle = 0.40f,
                ThrottleRaw = 0.40f,
                Clutch = 1.0f,
                LateralAccel = 8.8f, // ~0.90 G
                YawRateRadPerSec = 8.8f / 15f, // 0.587 rad/s clean tight turn!
                SteeringWheelAngleRad = 1.15f,
                SteeringWheelAngleMaxRad = 7.85f,
                SteeringWheelTorqueNm = 15.5f, // Healthy rising self-aligning torque!
                VerticalAccel = 9.81f
            };
            maxCleanHairpinPush = Math.Max(maxCleanHairpinPush, est.Update(in hairpin, meta, 1.0 / 60.0).Understeer);
        }
        Assert.True(maxCleanHairpinPush < 0.12f,
            $"Clean slow hairpin with linear rising steering torque must stay free of false understeer, got {maxCleanHairpinPush:F3}");

        // 3) Now front tires wash out (driver adds lock to 1.35 rad while self-aligning SteeringWheelTorque collapses 15.5 -> 7.2 Nm!):
        //    Must immediately trigger strong physical understeer!
        float peakTorqueCollapsePush = 0f;
        for (int i = 0; i < 12; i++)
        {
            var washout = new TelemetryFrame
            {
                TickCount = tick++,
                IsOnTrack = true,
                TrackSurface = TrackSurfaceKind.OnTrack,
                SpeedMetersPerSecond = 15f,
                Gear = 1,
                Rpm = 5500f,
                Throttle = 0.45f,
                ThrottleRaw = 0.45f,
                Clutch = 1.0f,
                LateralAccel = 8.6f,
                YawRateRadPerSec = 8.6f / 15f,
                SteeringWheelAngleRad = 1.35f, // More lock added...
                SteeringWheelAngleMaxRad = 7.85f,
                SteeringWheelTorqueNm = 7.2f,  // ...while pneumatic trail collapses (wheel goes light)!
                VerticalAccel = 9.81f
            };
            peakTorqueCollapsePush = Math.Max(peakTorqueCollapsePush, est.Update(in washout, meta, 1.0 / 60.0).Understeer);
        }
        Assert.True(peakTorqueCollapsePush > 0.55f,
            $"SteeringWheelTorque pneumatic-trail collapse must trigger crisp physical understeer, got {peakTorqueCollapsePush:F3}");
    }

    [Fact]
    public void XboxBodyMotors_DiscreteKerbPulseAnd360HzTransientBoost_FireOnKerbsAndStayQuietOnSmoothAsphalt()
    {
        var graph = new EffectGraphEngine();
        var smoothState = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 140f,
            RoadWaveLeft360 = new SubTickWave6(0.08f, -0.07f, 0.09f, -0.08f, 0.06f, -0.05f, IsValid: true),
            RoadWaveRight360 = new SubTickWave6(0.07f, -0.06f, 0.08f, -0.07f, 0.05f, -0.04f, IsValid: true)
        };
        var smoothRes = graph.Evaluate(in smoothState, 1.0 / 60.0);
        Assert.Equal(0f, smoothRes.Frame.BodyLowMotor, 1e-4f);
        Assert.Equal(0f, smoothRes.Frame.BodyHighMotor, 1e-4f);

        var kerbState = new DynamicsState
        {
            IsActive = true,
            SpeedKph = 140f,
            KerbEnergy = 0.55f,
            KerbSideBias = -0.95f,
            RoadWaveLeft360 = new SubTickWave6(0.75f, -0.68f, 0.72f, -0.64f, 0.70f, -0.62f, IsValid: true),
            RoadWaveRight360 = default
        };
        var kerbRes = graph.Evaluate(in kerbState, 1.0 / 60.0);
        Assert.True(kerbRes.Frame.BodyLowMotor > 0.30f, $"Expected strong Xbox left kerb pulse, got {kerbRes.Frame.BodyLowMotor:F3}");
        Assert.True(kerbRes.Frame.BodyLowMotor > kerbRes.Frame.BodyHighMotor * 2.5f,
            $"Expected clear left bias on Xbox kerb, got L={kerbRes.Frame.BodyLowMotor:F3}, R={kerbRes.Frame.BodyHighMotor:F3}");
    }
}
