using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.Core.Input;

/// <summary>
/// Fritsch-Carlson Monotone Piecewise Cubic Hermite Interpolating Polynomial (PCHIP)
/// over [0, 1] -> [0, 1]. Strictly preserves monotonicity without overshoot or inversion.
/// </summary>
public sealed class PchipCurve : IInputCurve
{
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly double[] _m;
    private readonly IReadOnlyList<CurvePoint> _points;

    public CurveMode Mode => CurveMode.CustomPchip;
    public IReadOnlyList<CurvePoint> ControlPoints => _points;

    public PchipCurve(IEnumerable<CurvePoint> rawPoints)
    {
        var sanitized = SanitizeControlPoints(rawPoints);
        _points = sanitized;
        int n = sanitized.Count;
        _x = new double[n];
        _y = new double[n];
        for (int i = 0; i < n; i++)
        {
            _x[i] = sanitized[i].X;
            _y[i] = sanitized[i].Y;
        }

        _m = ComputeFritschCarlsonSlopes(_x, _y);
    }

    public double Evaluate(double normalizedInput)
    {
        if (double.IsNaN(normalizedInput) || normalizedInput <= 0.0)
            return 0.0;
        if (normalizedInput >= 1.0)
            return 1.0;

        int n = _x.Length;
        if (n == 2)
            return normalizedInput;

        // Binary search segment [k, k+1]
        int lo = 0;
        int hi = n - 2;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (normalizedInput < _x[mid])
                hi = mid - 1;
            else if (normalizedInput > _x[mid + 1])
                lo = mid + 1;
            else
            {
                lo = mid;
                break;
            }
        }

        int k = Math.Clamp(lo, 0, n - 2);
        double h = _x[k + 1] - _x[k];
        if (h <= 1e-12)
            return _y[k];

        double t = (normalizedInput - _x[k]) / h;
        double t2 = t * t;
        double t3 = t2 * t;

        double h00 = (2.0 * t3) - (3.0 * t2) + 1.0;
        double h10 = t3 - (2.0 * t2) + t;
        double h01 = (-2.0 * t3) + (3.0 * t2);
        double h11 = t3 - t2;

        double val = (h00 * _y[k]) + (h10 * h * _m[k]) + (h01 * _y[k + 1]) + (h11 * h * _m[k + 1]);
        return Math.Clamp(val, _y[k], _y[k + 1]);
    }

    public bool IsMonotonic(int sampleCount = 256)
    {
        int steps = Math.Max(8, sampleCount);
        double prev = Evaluate(0.0);
        for (int i = 1; i <= steps; i++)
        {
            double x = (double)i / steps;
            double cur = Evaluate(x);
            if (cur + 1e-9 < prev || cur < -1e-9 || cur > 1.0 + 1e-9)
                return false;
            prev = cur;
        }
        return true;
    }

    public static IReadOnlyList<CurvePoint> SanitizeControlPoints(IEnumerable<CurvePoint> rawPoints)
    {
        var sorted = (rawPoints ?? [])
            .Where(p => !double.IsNaN(p.X) && !double.IsNaN(p.Y))
            .Select(p => new CurvePoint(Math.Clamp(p.X, 0.0, 1.0), Math.Clamp(p.Y, 0.0, 1.0)))
            .OrderBy(p => p.X)
            .ToList();

        var result = new List<CurvePoint> { new(0.0, 0.0) };
        double runningY = 0.0;

        foreach (var pt in sorted)
        {
            if (pt.X <= 1e-4 || pt.X >= 1.0 - 1e-4)
                continue;

            double clampedY = Math.Max(runningY, pt.Y);
            if (pt.X - result[^1].X < 1e-3)
            {
                // Merge nearly identical X values while maintaining non-decreasing Y
                result[^1] = new CurvePoint(result[^1].X, Math.Max(result[^1].Y, clampedY));
                runningY = result[^1].Y;
                continue;
            }

            result.Add(new CurvePoint(pt.X, clampedY));
            runningY = clampedY;
        }

        result.Add(new CurvePoint(1.0, 1.0));
        return result;
    }

    private static double[] ComputeFritschCarlsonSlopes(double[] x, double[] y)
    {
        int n = x.Length;
        var m = new double[n];
        if (n == 2)
        {
            double s = (y[1] - y[0]) / Math.Max(x[1] - x[0], 1e-12);
            m[0] = s;
            m[1] = s;
            return m;
        }

        var h = new double[n - 1];
        var delta = new double[n - 1];
        for (int k = 0; k < n - 1; k++)
        {
            h[k] = x[k + 1] - x[k];
            delta[k] = h[k] > 1e-12 ? (y[k + 1] - y[k]) / h[k] : 0.0;
        }

        // Interior tangents via weighted harmonic mean (Brodlie / Fritsch-Butland)
        for (int k = 1; k < n - 1; k++)
        {
            if (delta[k - 1] <= 0.0 || delta[k] <= 0.0)
            {
                m[k] = 0.0;
            }
            else
            {
                double w1 = (2.0 * h[k]) + h[k - 1];
                double w2 = h[k] + (2.0 * h[k - 1]);
                m[k] = (w1 + w2) / ((w1 / delta[k - 1]) + (w2 / delta[k]));
            }
        }

        // Non-centered shape-preserving three-point endpoint derivatives
        m[0] = ComputeEndpointSlope(h[0], h[1], delta[0], delta[1]);
        m[n - 1] = ComputeEndpointSlope(h[n - 2], h[n - 3], delta[n - 2], delta[n - 3]);

        // Final Fritsch-Carlson overshoot guard: alpha^2 + beta^2 <= 9
        for (int k = 0; k < n - 1; k++)
        {
            if (delta[k] <= 1e-12)
            {
                m[k] = 0.0;
                m[k + 1] = 0.0;
                continue;
            }

            double alpha = m[k] / delta[k];
            double beta = m[k + 1] / delta[k];
            double radiusSq = (alpha * alpha) + (beta * beta);
            if (radiusSq > 9.0)
            {
                double tau = 3.0 / Math.Sqrt(radiusSq);
                m[k] = tau * alpha * delta[k];
                m[k + 1] = tau * beta * delta[k];
            }
        }

        return m;
    }

    private static double ComputeEndpointSlope(double h0, double h1, double d0, double d1)
    {
        if (d0 <= 0.0)
            return 0.0;

        double m = (((2.0 * h0) + h1) * d0 - (h0 * d1)) / Math.Max(h0 + h1, 1e-12);
        if (m < 0.0)
            return 0.0;
        if (m > 3.0 * d0)
            return 3.0 * d0;
        return m;
    }
}
