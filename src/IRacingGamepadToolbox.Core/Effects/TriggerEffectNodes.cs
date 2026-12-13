using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Effects;

internal sealed class TriggerVibrationNode(
    string id,
    string displayName,
    EffectTarget target,
    int priority,
    Func<DynamicsState, float> signalSelector,
    Func<TriggerHapticsConfig, TriggerVibrationEffectConfig> configSelector,
    float defaultStartPosition = 0.08f) : IEffectNode
{
    private Func<TriggerHapticsConfig> _configProvider = () => new TriggerHapticsConfig();

    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public EffectTarget Target { get; } = target;

    public void BindConfigProvider(Func<TriggerHapticsConfig> provider) => _configProvider = provider;

    public EffectOutput Evaluate(in DynamicsState dynamics, double deltaSeconds)
    {
        if (!dynamics.IsActive)
            return EffectOutput.Zero;

        var cfg = configSelector(_configProvider());
        if (!cfg.Enabled || cfg.Gain <= 0.001f)
            return EffectOutput.Zero;

        float raw = Math.Clamp(signalSelector(dynamics), 0f, 1f);
        float thresh = Math.Clamp(cfg.Threshold, 0f, 0.95f);
        if (raw <= thresh)
            return EffectOutput.Zero;

        float normalized = Math.Clamp((raw - thresh) / Math.Max(0.05f, 1f - thresh), 0f, 1f);
        float amplitude = Math.Clamp(normalized * Math.Clamp(cfg.Gain, 0f, 2f), 0f, 1f);
        float minHz = Math.Clamp(cfg.MinFrequencyHz, 4f, 40f);
        float maxHz = Math.Clamp(Math.Max(minHz, cfg.MaxFrequencyHz), 4f, 40f);
        float freqHz = minHz + ((maxHz - minHz) * normalized);

        return new EffectOutput
        {
            MeterLevel = amplitude,
            TriggerVibrationAmplitude = amplitude,
            TriggerVibrationFrequencyHz = freqHz,
            TriggerStartPosition = defaultStartPosition,
            Priority = priority
        };
    }

    public void Reset()
    {
    }
}

internal sealed class TriggerDampingNode(
    string id,
    string displayName,
    EffectTarget target,
    Func<DynamicsState, float> dynamicLoadSelector,
    Func<TriggerHapticsConfig, TriggerDampingConfig> configSelector) : IEffectNode
{
    private Func<TriggerHapticsConfig> _configProvider = () => new TriggerHapticsConfig();

    public string Id { get; } = id;
    public string DisplayName { get; } = displayName;
    public EffectTarget Target { get; } = target;

    public void BindConfigProvider(Func<TriggerHapticsConfig> provider) => _configProvider = provider;

    public EffectOutput Evaluate(in DynamicsState dynamics, double deltaSeconds)
    {
        if (!dynamics.IsActive)
            return EffectOutput.Zero;

        var root = _configProvider();
        if (root.PureVibrationMode)
            return EffectOutput.Zero;

        var cfg = configSelector(root);
        if (!cfg.Enabled)
            return EffectOutput.Zero;

        float baseStr = Math.Clamp(cfg.BaseStrength, 0f, 1f);
        float load = Math.Clamp(dynamicLoadSelector(dynamics), 0f, 1f);
        float extra = load * Math.Clamp(cfg.DynamicStiffening, 0f, 1.5f) * 0.65f;
        float totalEnd = Math.Clamp(baseStr + extra, 0f, 1f);

        if (totalEnd <= 0.01f)
            return EffectOutput.Zero;

        return new EffectOutput
        {
            MeterLevel = totalEnd,
            TriggerStartPosition = Math.Clamp(cfg.StartPosition, 0f, 0.8f),
            TriggerResistanceStrength = baseStr,
            TriggerResistanceEndStrength = totalEnd
        };
    }

    public void Reset()
    {
    }
}
