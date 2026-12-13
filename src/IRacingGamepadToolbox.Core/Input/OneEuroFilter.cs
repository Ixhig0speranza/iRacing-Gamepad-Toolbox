namespace IRacingGamepadToolbox.Core.Input;

/// <summary>
/// Lightweight 1D One-Euro adaptive low-pass filter for jitter-free rest with crisp fast inputs.
/// </summary>
public sealed class OneEuroFilter
{
    private bool _initialized;
    private double _xPrev;
    private double _dxPrev;

    public double Filter(double x, double dtSeconds, double minCutoffHz, double beta)
    {
        if (dtSeconds <= 1e-6 || double.IsNaN(dtSeconds))
            dtSeconds = 1.0 / 250.0;

        if (!_initialized)
        {
            _initialized = true;
            _xPrev = x;
            _dxPrev = 0.0;
            return x;
        }

        double dx = (x - _xPrev) / dtSeconds;
        double alphaD = ComputeAlpha(dtSeconds, 1.0);
        double dxHat = (alphaD * dx) + ((1.0 - alphaD) * _dxPrev);

        double cutoff = Math.Max(0.5, minCutoffHz + (beta * Math.Abs(dxHat)));
        double alpha = ComputeAlpha(dtSeconds, cutoff);
        double xHat = (alpha * x) + ((1.0 - alpha) * _xPrev);

        _xPrev = xHat;
        _dxPrev = dxHat;
        return xHat;
    }

    public void Reset()
    {
        _initialized = false;
        _xPrev = 0.0;
        _dxPrev = 0.0;
    }

    private static double ComputeAlpha(double dt, double cutoffHz)
    {
        double tau = 1.0 / (2.0 * Math.PI * cutoffHz);
        return 1.0 / (1.0 + (tau / dt));
    }
}
