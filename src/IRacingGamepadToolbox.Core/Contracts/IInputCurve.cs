using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Contracts;

/// <summary>
/// Monotonic 1D response curve mapping normalized magnitude [0, 1] to [0, 1].
/// </summary>
public interface IInputCurve
{
    /// <summary>Curve evaluation mode (parametric or multi-point PCHIP spline).</summary>
    CurveMode Mode { get; }

    /// <summary>Ordered control points defining this curve on [0, 1] x [0, 1].</summary>
    IReadOnlyList<CurvePoint> ControlPoints { get; }

    /// <summary>
    /// Evaluates the curve at a normalized unsigned input in [0, 1].
    /// </summary>
    double Evaluate(double normalizedInput);

    /// <summary>
    /// Verifies non-decreasing monotonicity across [0, 1] without overshoot or inversion.
    /// </summary>
    bool IsMonotonic(int sampleCount = 256);
}
