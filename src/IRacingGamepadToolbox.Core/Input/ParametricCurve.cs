using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Input;

/// <summary>
/// Analytic parametric response curves (Linear, Power gamma, and smooth S-Curve).
/// </summary>
public sealed class ParametricCurve : IInputCurve
{
    private readonly double _gamma;
    private readonly double _sStrength;
    private readonly IReadOnlyList<CurvePoint> _previewPoints;

    public CurveMode Mode { get; }
    public IReadOnlyList<CurvePoint> ControlPoints => _previewPoints;

    public ParametricCurve(CurveMode mode, double gamma = 1.0, double sCurveStrength = 0.35)
    {
        Mode = mode == CurveMode.CustomPchip ? CurveMode.Power : mode;
        _gamma = Math.Clamp(gamma, 0.25, 4.0);
        _sStrength = Math.Clamp(sCurveStrength, 0.0, 1.0);
        _previewPoints = SamplePreviewPoints();
    }

    public double Evaluate(double normalizedInput)
    {
        if (double.IsNaN(normalizedInput) || normalizedInput <= 0.0)
            return 0.0;
        if (normalizedInput >= 1.0)
            return 1.0;

        return Mode switch
        {
            CurveMode.Linear => normalizedInput,
            CurveMode.Power => Math.Pow(normalizedInput, _gamma),
            CurveMode.SCurve => EvaluateSCurve(normalizedInput),
            _ => normalizedInput
        };
    }

    public bool IsMonotonic(int sampleCount = 256)
    {
        int steps = Math.Max(8, sampleCount);
        double prev = Evaluate(0.0);
        for (int i = 1; i <= steps; i++)
        {
            double cur = Evaluate((double)i / steps);
            if (cur + 1e-9 < prev)
                return false;
            prev = cur;
        }
        return true;
    }

    private double EvaluateSCurve(double u)
    {
        // Smooth monotone blend between linear (u) and cubic smoothstep (3u^2 - 2u^3),
        // optionally shaped with gamma for fine low-end steering control.
        double shaped = Math.Pow(u, _gamma);
        double smooth = shaped * shaped * (3.0 - (2.0 * shaped));
        return ((1.0 - _sStrength) * shaped) + (_sStrength * smooth);
    }

    private CurvePoint[] SamplePreviewPoints()
    {
        var pts = new CurvePoint[5];
        for (int i = 0; i < 5; i++)
        {
            double x = i * 0.25;
            pts[i] = new CurvePoint(x, Evaluate(x));
        }
        return pts;
    }
}

public static class InputCurveFactory
{
    public static IInputCurve Create(AxisCurveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Mode switch
        {
            CurveMode.Linear => new ParametricCurve(CurveMode.Linear),
            CurveMode.Power => new ParametricCurve(CurveMode.Power, settings.Gamma),
            CurveMode.SCurve => new ParametricCurve(CurveMode.SCurve, settings.Gamma, settings.SCurveStrength),
            CurveMode.CustomPchip => new PchipCurve(settings.ControlPoints),
            _ => new ParametricCurve(CurveMode.Linear)
        };
    }
}
