using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// Pluggable node inside the first-principles haptic Effect Graph.
/// </summary>
public interface IEffectNode
{
    /// <summary>Stable configuration key (e.g., "l2.abs", "r2.tc", "body.oversteer").</summary>
    string Id { get; }

    /// <summary>User-facing localized display title.</summary>
    string DisplayName { get; }

    /// <summary>Channel routed by this node.</summary>
    EffectTarget Target { get; }

    /// <summary>
    /// Evaluates the node contribution for the current dynamics snapshot.
    /// </summary>
    /// <param name="dynamics">Derived vehicle dynamics state.</param>
    /// <param name="deltaSeconds">Elapsed step time in seconds.</param>
    /// <returns>Normalized effect output before global mastering.</returns>
    EffectOutput Evaluate(in DynamicsState dynamics, double deltaSeconds);

    /// <summary>Resets any internal edge-detector or filter state (e.g., on car change or track exit).</summary>
    void Reset();
}
