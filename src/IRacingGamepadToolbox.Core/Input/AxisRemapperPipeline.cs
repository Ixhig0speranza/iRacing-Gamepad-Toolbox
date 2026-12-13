using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Input;

/// <summary>
/// Deterministic, 100% manual input remapping pipeline for sticks and triggers.
/// Supports center calibration, radial/axial deadzones, outer saturation, anti-deadzone,
/// PCHIP/parametric curves, decoupled X/Y scaling, optional speed-proportional sensitivity scaling,
/// and optional slew-rate smoothing. NEVER injects automatic countersteer or closed-loop assist.
/// </summary>
public sealed class AxisRemapperPipeline
{
    private volatile CompiledConfig _compiled;

    private readonly OneEuroFilter _lxFilter = new();
    private readonly OneEuroFilter _lyFilter = new();
    private readonly OneEuroFilter _rxFilter = new();
    private readonly OneEuroFilter _ryFilter = new();
    private readonly OneEuroFilter _ltFilter = new();
    private readonly OneEuroFilter _rtFilter = new();

    private float _prevSteerX;
    private bool _hasPrevSteerX;

    private sealed record CompiledConfig(
        InputRemapperConfig Config,
        IInputCurve LeftStickCurve,
        IInputCurve RightStickCurve,
        IInputCurve LeftTriggerCurve,
        IInputCurve RightTriggerCurve);

    public AxisRemapperPipeline(InputRemapperConfig? initialConfig = null)
    {
        _compiled = Compile(initialConfig ?? new InputRemapperConfig());
    }

    public void UpdateConfig(InputRemapperConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _compiled = Compile(config);
    }

    public void ResetState()
    {
        _lxFilter.Reset();
        _lyFilter.Reset();
        _rxFilter.Reset();
        _ryFilter.Reset();
        _ltFilter.Reset();
        _rtFilter.Reset();
        _prevSteerX = 0f;
        _hasPrevSteerX = false;
    }

    public RemappedGamepadState Process(in RawGamepadState raw, float speedKph, double deltaSeconds)
    {
        var compiled = _compiled;
        var cfg = compiled.Config;
        double dt = deltaSeconds is > 1e-5 and < 0.25 ? deltaSeconds : 1.0 / Math.Max(60, cfg.TargetPollRateHz);

        var (lx, ly) = MapStick(
            raw.LeftStickX,
            raw.LeftStickY,
            cfg.LeftStick,
            compiled.LeftStickCurve,
            speedKph,
            dt,
            _lxFilter,
            _lyFilter,
            applySteeringDynamics: true);

        var (rx, ry) = MapStick(
            raw.RightStickX,
            raw.RightStickY,
            cfg.RightStick,
            compiled.RightStickCurve,
            speedKph: 0f,
            dt,
            _rxFilter,
            _ryFilter,
            applySteeringDynamics: false);

        float lt = MapTrigger(raw.LeftTrigger, cfg.LeftTrigger, compiled.LeftTriggerCurve, dt, _ltFilter);
        float rt = MapTrigger(raw.RightTrigger, cfg.RightTrigger, compiled.RightTriggerCurve, dt, _rtFilter);

        return new RemappedGamepadState(lx, ly, rx, ry, lt, rt, raw.Buttons, raw.TimestampTicks);
    }

    /// <summary>
    /// Stateless single-frame stick preview helper used by the GUI 2D stick visualizer.
    /// </summary>
    public static (float X, float Y) PreviewStick(float rawX, float rawY, StickTuningConfig cfg, float speedKph = 0f)
    {
        var curve = InputCurveFactory.Create(cfg.Curve);
        return EvaluateStickStatic(rawX, rawY, cfg, curve, speedKph);
    }

    /// <summary>
    /// Stateless single-frame trigger preview helper used by the GUI curve canvas.
    /// </summary>
    public static float PreviewTrigger(float rawTrigger, TriggerAxisTuningConfig cfg)
    {
        var curve = InputCurveFactory.Create(cfg.Curve);
        return EvaluateTriggerStatic(rawTrigger, cfg, curve);
    }

    private (float X, float Y) MapStick(
        float rawX,
        float rawY,
        StickTuningConfig cfg,
        IInputCurve curve,
        float speedKph,
        double dt,
        OneEuroFilter filterX,
        OneEuroFilter filterY,
        bool applySteeringDynamics)
    {
        var (mx, my) = EvaluateStickStatic(rawX, rawY, cfg, curve, applySteeringDynamics ? speedKph : 0f);

        if (cfg.Smoothing > 1e-4f)
        {
            double s = Math.Clamp(cfg.Smoothing, 0f, 1f);
            double minCutoff = 32.0 - (26.0 * s); // 32 Hz (minimal) down to 6 Hz (strong smoothing)
            double beta = 1.8 - (1.2 * s);
            mx = (float)Math.Clamp(filterX.Filter(mx, dt, minCutoff, beta), -1.0, 1.0);
            my = (float)Math.Clamp(filterY.Filter(my, dt, minCutoff, beta), -1.0, 1.0);
        }

        if (applySteeringDynamics && cfg.SteeringRateLimit > 1e-3f)
        {
            mx = ApplySlewRateLimiter(mx, cfg.SteeringRateLimit, cfg.SteeringReturnRateMultiplier, dt);
        }
        else if (applySteeringDynamics)
        {
            _prevSteerX = mx;
            _hasPrevSteerX = true;
        }

        return (Math.Clamp(mx, -1f, 1f), Math.Clamp(my, -1f, 1f));
    }

    private float ApplySlewRateLimiter(float targetX, float baseRatePerSec, float returnRateMultiplier, double dt)
    {
        if (!_hasPrevSteerX)
        {
            _prevSteerX = targetX;
            _hasPrevSteerX = true;
            return targetX;
        }

        // Moving closer to center uses return-rate multiplier; moving outward uses base rate.
        bool returningToCenter = Math.Abs(targetX) < Math.Abs(_prevSteerX) && Math.Sign(targetX) == Math.Sign(_prevSteerX)
            || Math.Abs(targetX) < 1e-4f;
        float mult = returningToCenter ? Math.Clamp(returnRateMultiplier, 0.2f, 2.5f) : 1.0f;
        float maxStep = (float)(Math.Max(0.25f, baseRatePerSec * mult) * dt);

        float delta = targetX - _prevSteerX;
        float next = Math.Abs(delta) <= maxStep
            ? targetX
            : _prevSteerX + (Math.Sign(delta) * maxStep);

        _prevSteerX = Math.Clamp(next, -1f, 1f);
        return _prevSteerX;
    }

    private static (float X, float Y) EvaluateStickStatic(
        float rawX,
        float rawY,
        StickTuningConfig cfg,
        IInputCurve curve,
        float speedKph)
    {
        double cx = Math.Clamp(rawX - cfg.CenterOffsetX, -1.0, 1.0);
        double cy = Math.Clamp(rawY - cfg.CenterOffsetY, -1.0, 1.0);

        double inner = Math.Clamp(cfg.InnerDeadzone, 0.0, 0.45);
        double outer = Math.Clamp(cfg.OuterSaturation, inner + 0.05, 1.0);
        double antiDz = Math.Clamp(cfg.AntiDeadzone, 0.0, 0.30);

        double ox;
        double oy;

        if (cfg.DeadzoneMode == DeadzoneMode.Radial)
        {
            double mag = Math.Sqrt((cx * cx) + (cy * cy));
            if (mag <= inner || mag <= 1e-9)
            {
                ox = 0.0;
                oy = 0.0;
            }
            else
            {
                double u = Math.Clamp((Math.Min(mag, 1.0) - inner) / (outer - inner), 0.0, 1.0);
                double shaped = curve.Evaluate(u);
                double outMag = shaped > 0.0 ? antiDz + ((1.0 - antiDz) * shaped) : 0.0;
                ox = (cx / mag) * outMag;
                oy = (cy / mag) * outMag;
            }
        }
        else
        {
            ox = MapSignedAxis(cx, inner, outer, antiDz, curve);
            oy = MapSignedAxis(cy, inner, outer, antiDz, curve);
        }

        // Decoupled X/Y sensitivity scaling
        ox *= Math.Clamp(cfg.SensitivityScaleX, 0.1f, 2.0f);
        oy *= Math.Clamp(cfg.SensitivityScaleY, 0.1f, 2.0f);

        // Pure manual X-axis maximum output cap (lets players define custom max steering angle, e.g. 60%)
        double maxOutX = cfg.MaxOutputX <= 0.01f ? 1.0 : Math.Clamp(cfg.MaxOutputX, 0.15, 1.0);
        ox = Math.Clamp(ox, -1.0, 1.0) * maxOutX;

        // Pure manual speed-proportional steering gain scaling (LMU-style high-speed steadiness)
        if (cfg.SpeedSensitivity > 1e-4f && speedKph > 1.0f)
        {
            double refSpeed = Math.Max(40.0, cfg.SpeedSensitivityReferenceKph);
            double vRatio = Math.Clamp(speedKph / refSpeed, 0.0, 1.0);
            double attenuation = Math.Clamp(cfg.SpeedSensitivity, 0.0, 0.75) * Math.Pow(vRatio, 1.25);
            double speedGain = Math.Max(0.25, 1.0 - attenuation);
            ox *= speedGain;
        }

        return ((float)Math.Clamp(ox, -maxOutX, maxOutX), (float)Math.Clamp(oy, -1.0, 1.0));
    }

    private static float MapTrigger(
        float rawTrigger,
        TriggerAxisTuningConfig cfg,
        IInputCurve curve,
        double dt,
        OneEuroFilter filter)
    {
        float mapped = EvaluateTriggerStatic(rawTrigger, cfg, curve);
        if (cfg.Smoothing > 1e-4f)
        {
            double s = Math.Clamp(cfg.Smoothing, 0f, 1f);
            double minCutoff = 30.0 - (24.0 * s);
            mapped = (float)Math.Clamp(filter.Filter(mapped, dt, minCutoff, 1.5), 0.0, 1.0);
        }
        return mapped;
    }

    private static float EvaluateTriggerStatic(float rawTrigger, TriggerAxisTuningConfig cfg, IInputCurve curve)
    {
        double inner = Math.Clamp(cfg.InnerDeadzone, 0.0, 0.45);
        double outer = Math.Clamp(cfg.OuterSaturation, inner + 0.05, 1.0);
        double antiDz = Math.Clamp(cfg.AntiDeadzone, 0.0, 0.30);

        double val = Math.Clamp(rawTrigger, 0.0, 1.0);
        if (val <= inner)
            return 0f;

        double u = Math.Clamp((val - inner) / (outer - inner), 0.0, 1.0);
        double shaped = curve.Evaluate(u);
        double outVal = shaped > 0.0 ? antiDz + ((1.0 - antiDz) * shaped) : 0.0;
        return (float)Math.Clamp(outVal, 0.0, 1.0);
    }

    private static double MapSignedAxis(double value, double inner, double outer, double antiDz, IInputCurve curve)
    {
        double abs = Math.Abs(value);
        if (abs <= inner)
            return 0.0;

        double u = Math.Clamp((abs - inner) / (outer - inner), 0.0, 1.0);
        double shaped = curve.Evaluate(u);
        double outMag = shaped > 0.0 ? antiDz + ((1.0 - antiDz) * shaped) : 0.0;
        return Math.Sign(value) * outMag;
    }

    private static CompiledConfig Compile(InputRemapperConfig config) => new(
        config,
        InputCurveFactory.Create(config.LeftStick.Curve),
        InputCurveFactory.Create(config.RightStick.Curve),
        InputCurveFactory.Create(config.LeftTrigger.Curve),
        InputCurveFactory.Create(config.RightTrigger.Curve));
}
