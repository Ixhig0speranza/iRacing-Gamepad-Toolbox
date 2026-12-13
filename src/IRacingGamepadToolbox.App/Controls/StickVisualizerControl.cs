using System.Windows;
using System.Windows.Media;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.App.Controls;

/// <summary>
/// Real-time 2D circular stick radar displaying inner deadzone, outer saturation ring,
/// raw physical thumbstick dot, and post-curve mapped output dot.
/// </summary>
public sealed class StickVisualizerControl : FrameworkElement
{
    private float _innerDeadzone = 0.04f;
    private float _outerSaturation = 0.98f;
    private float _maxOutputX = 1.0f;
    private DeadzoneMode _deadzoneMode = DeadzoneMode.Radial;
    private float _rawX, _rawY, _mappedX, _mappedY;

    public void UpdateTuning(float innerDeadzone, float outerSaturation, DeadzoneMode mode, float maxOutputX = 1.0f)
    {
        _innerDeadzone = Math.Clamp(innerDeadzone, 0f, 0.45f);
        _outerSaturation = Math.Clamp(outerSaturation, 0.5f, 1.0f);
        _maxOutputX = maxOutputX <= 0.01f ? 1.0f : Math.Clamp(maxOutputX, 0.15f, 1.0f);
        _deadzoneMode = mode;
        InvalidateVisual();
    }

    public void UpdateLiveAxes(float rawX, float rawY, float mappedX, float mappedY)
    {
        if (Math.Abs(rawX - _rawX) > 0.002f || Math.Abs(rawY - _rawY) > 0.002f ||
            Math.Abs(mappedX - _mappedX) > 0.002f || Math.Abs(mappedY - _mappedY) > 0.002f)
        {
            _rawX = rawX;
            _rawY = rawY;
            _mappedX = mappedX;
            _mappedY = mappedY;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var dc = drawingContext;
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 60)
            return;

        double r = (size / 2.0) - 8.0;
        Point c = new(ActualWidth / 2.0, ActualHeight / 2.0);

        // Outer disc
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(6, 6, 8)), new Pen(new SolidColorBrush(Color.FromRgb(42, 42, 52)), 1.5), c, r, r);

        // Crosshairs
        var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(70, 161, 161, 170)), 1);
        dc.DrawLine(crossPen, new Point(c.X - r, c.Y), new Point(c.X + r, c.Y));
        dc.DrawLine(crossPen, new Point(c.X, c.Y - r), new Point(c.X, c.Y + r));

        // Outer saturation ring
        double outerR = r * _outerSaturation;
        var outerPen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 176, 32)), 1.2) { DashStyle = DashStyles.Dash };
        dc.DrawEllipse(null, outerPen, c, outerR, outerR);

        // Inner deadzone (circle for radial, cross-band square for axial)
        double innerR = r * _innerDeadzone;
        var innerPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 255, 71, 87)), 1.2) { DashStyle = DashStyles.Dot };
        var innerFill = new SolidColorBrush(Color.FromArgb(30, 255, 71, 87));
        if (_deadzoneMode == DeadzoneMode.Radial)
        {
            dc.DrawEllipse(innerFill, innerPen, c, innerR, innerR);
        }
        else
        {
            dc.DrawRectangle(innerFill, innerPen, new Rect(c.X - innerR, c.Y - r, innerR * 2, r * 2));
            dc.DrawRectangle(innerFill, innerPen, new Rect(c.X - r, c.Y - innerR, r * 2, innerR * 2));
        }

        // Optional X max-output ceiling vertical guide rails
        if (_maxOutputX < 0.995f)
        {
            double maxXOffset = r * _maxOutputX;
            var capPen = new Pen(new SolidColorBrush(Color.FromArgb(165, 255, 176, 32)), 1.2) { DashStyle = DashStyles.Dash };
            double yHalf = Math.Sqrt(Math.Max(0.0, (r * r) - (maxXOffset * maxXOffset)));
            dc.DrawLine(capPen, new Point(c.X - maxXOffset, c.Y - yHalf), new Point(c.X - maxXOffset, c.Y + yHalf));
            dc.DrawLine(capPen, new Point(c.X + maxXOffset, c.Y - yHalf), new Point(c.X + maxXOffset, c.Y + yHalf));
        }

        // Raw point (white ring)
        Point rawPt = new(c.X + (_rawX * r), c.Y - (_rawY * r));
        Point mapPt = new(c.X + (_mappedX * r), c.Y - (_mappedY * r));

        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(100, 0, 212, 255)), 1.2), rawPt, mapPt);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(160, 226, 232, 240)), null, rawPt, 4.0, 4.0);

        // Mapped point (glowing cyan)
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(65, 0, 212, 255)), null, mapPt, 9.5, 9.5);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0, 212, 255)), new Pen(Brushes.White, 1.2), mapPt, 5.0, 5.0);
    }
}
