using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Effects;

internal enum SpatialBiasSource
{
    None = 0,
    Kerb = 1,
    Impact = 2,
    TireSlip = 3,
    Lockup = 4
}

internal sealed class BodyEffectNode(
    string id,
    string displayName,
    Func<DynamicsState, float, float> signalEvaluator,
    Func<BodyRumbleConfig, BodyEffectConfig> configSelector,
    SpatialBiasSource biasSource,
    float attackTauSec = 0.010f,
    float releaseTauSec = 0.045f) : IEffectNode
{
    private Func<BodyRumbleConfig> _configProvider = () => new BodyRumbleConfig();
    private float _envelope;

    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public EffectTarget Target => EffectTarget.BodyRumble;

    public void BindConfigProvider(Func<BodyRumbleConfig> provider) => _configProvider = provider;

    public EffectOutput Evaluate(in DynamicsState dynamics, double deltaSeconds)
    {
        float dt = (float)Math.Clamp(deltaSeconds, 1.0 / 360.0, 0.1);
        var root = _configProvider();
        var cfg = configSelector(root);

        float target = 0f;
        if (dynamics.IsActive && cfg.Enabled && cfg.Gain > 0.001f)
        {
            float signal = Math.Clamp(signalEvaluator(dynamics, dt), 0f, 1f);
            target = Math.Clamp(signal * Math.Clamp(cfg.Gain, 0f, 2f), 0f, 1f);
        }

        // Smooth attack/release per-channel envelope eliminates harsh clicking while keeping impacts punchy.
        // Bypassed when global smoothing is explicitly set near zero (e.g. instant-response diagnostics).
        float level;
        if (root.SmoothingTimeMs <= 1.0f)
        {
            _envelope = target;
            level = target;
        }
        else
        {
            float tau = target >= _envelope ? attackTauSec : releaseTauSec;
            if (tau <= 1e-4f)
                _envelope = target;
            else
                _envelope += (target - _envelope) * (1f - MathF.Exp(-dt / tau));
            level = Math.Clamp(_envelope, 0f, 1f);
        }

        if (level <= 0.001f)
            return EffectOutput.Zero;

        // Clean linear Low (Left) / High (Right) motor split without artificial sqrt(2) clipping boost
        float rightShare = Math.Clamp(cfg.HighLowBalance, 0f, 1f);
        float leftShare = 1f - rightShare;

        // Optional Left/Right Spatial Tire, Kerb & Impact Panning
        if (root.EnableLeftRightSpatialPan && biasSource != SpatialBiasSource.None)
        {
            float panStrength = biasSource is SpatialBiasSource.Kerb or SpatialBiasSource.Impact
                ? Math.Clamp(root.KerbImpactPanStrength, 0f, 1f)
                : Math.Clamp(root.TireSlipPanStrength, 0f, 1f);

            float sideBias = biasSource switch
            {
                SpatialBiasSource.Kerb => dynamics.KerbSideBias,
                SpatialBiasSource.Impact => dynamics.ImpactSideBias,
                SpatialBiasSource.TireSlip => dynamics.TireSlipSideBias,
                SpatialBiasSource.Lockup => dynamics.LockupSideBias,
                _ => 0f
            };

            float clampedBias = Math.Clamp(sideBias, -1f, 1f);
            float absBias = Math.Abs(clampedBias);
            if (panStrength > 0.01f && absBias > 0.02f)
            {
                // High-contrast spatial panning: sideBias in [-1, +1] (-1 = Left grip, +1 = Right grip).
                // Boosts directional contrast so left/right tire slip and one-sided kerbs isolate sharply
                // onto the slipping side without opposite-grip bleed muddying blind tactile feel.
                float shapedBias = Math.Sign(clampedBias) * Math.Clamp(MathF.Pow(absBias, 0.55f) * 1.18f, 0f, 1f);
                float spatialRight = 0.5f + (0.5f * shapedBias);
                float spatialLeft = 1f - spatialRight;
                float effectiveBlend = Math.Clamp(panStrength * MathF.Pow(absBias, 0.50f) * 1.15f, 0f, 1f);

                leftShare = (leftShare * (1f - effectiveBlend)) + (spatialLeft * effectiveBlend);
                rightShare = (rightShare * (1f - effectiveBlend)) + (spatialRight * effectiveBlend);
            }
        }

        return new EffectOutput
        {
            MeterLevel = level,
            BodyLow = Math.Clamp(level * leftShare, 0f, 1f),
            BodyHigh = Math.Clamp(level * rightShare, 0f, 1f)
        };
    }

    public void Reset()
    {
        _envelope = 0f;
    }
}
