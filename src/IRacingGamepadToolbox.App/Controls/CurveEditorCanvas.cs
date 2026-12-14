using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using IRacingGamepadToolbox.App.Services;
using IRacingGamepadToolbox.Core.Contracts;
using IRacingGamepadToolbox.Core.Input;
using IRacingGamepadToolbox.Core.Models;

namespace IRacingGamepadToolbox.App.Controls;

/// <summary>
/// Interactive 60fps motorsport response curve canvas supporting:
/// - Smooth Fritsch-Carlson PCHIP & parametric curve rendering
/// - Left-click to add control point, drag to reposition (strictly monotone), right-click to delete
/// - Real-time raw vs mapped dynamic crosshair dot
/// </summary>
public sealed class CurveEditorCanvas : FrameworkElement
{
    private const double PadLeft = 36;
    private const double PadRight = 16;
    private const double PadTop = 16;
    private const double PadBottom = 28;
    private const double HitRadius = 11.0;

    private AxisCurveSettings _settings = new();
    private IInputCurve _curve = new ParametricCurve(CurveMode.Linear);
    private List<CurvePoint> _editablePoints = [];
    private int _draggingIndex = -1;
    private bool _draggingCeiling;
    private double _outputCeiling = 1.0;
    private bool _allowCeilingEdit;
    private double _liveRawInput;
    private double _liveMappedOutput;

    public event Action<AxisCurveSettings>? CurveChanged;
    public event Action<double>? OutputCeilingChanged;

    public CurveEditorCanvas()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        ClipToBounds = true;
    }

    public void SetCurve(AxisCurveSettings settings)
    {
        _settings = settings;
        _curve = InputCurveFactory.Create(settings);
        _editablePoints = settings.Mode == CurveMode.CustomPchip
            ? PchipCurve.SanitizeControlPoints(settings.ControlPoints).ToList()
            : _curve.ControlPoints.ToList();
        InvalidateVisual();
    }

    public void SetOutputCeiling(double ceiling01, bool allowEdit)
    {
        double clamped = Math.Clamp(ceiling01, 0.15, 1.0);
        if (Math.Abs(clamped - _outputCeiling) > 1e-4 || _allowCeilingEdit != allowEdit)
        {
            _outputCeiling = clamped;
            _allowCeilingEdit = allowEdit;
            InvalidateVisual();
        }
    }

    public void SetLivePoint(double rawAbs01, double mappedAbs01)
    {
        double nr = Math.Clamp(rawAbs01, 0.0, 1.0);
        double nm = Math.Clamp(mappedAbs01, 0.0, 1.0);
        if (Math.Abs(nr - _liveRawInput) > 0.002 || Math.Abs(nm - _liveMappedOutput) > 0.002)
        {
            _liveRawInput = nr;
            _liveMappedOutput = nm;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var dc = drawingContext;
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 80 || h < 80)
            return;

        // Background
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(6, 6, 8)), new Pen(new SolidColorBrush(Color.FromRgb(35, 35, 43)), 1), new Rect(0, 0, w, h), 10, 10);

        Rect plot = GetPlotRect(w, h);
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(65, 161, 161, 170)), 1);
        var diagPen = new Pen(new SolidColorBrush(Color.FromArgb(95, 161, 161, 170)), 1) { DashStyle = DashStyles.Dash };
        var labelBrush = new SolidColorBrush(Color.FromRgb(161, 161, 170));
        var typeface = new Typeface("Segoe UI");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 4x4 Grid & axis labels
        for (int i = 0; i <= 4; i++)
        {
            double frac = i * 0.25;
            double x = plot.Left + (frac * plot.Width);
            double y = plot.Bottom - (frac * plot.Height);

            dc.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));

            string pct = $"{i * 25}%";
            var ftX = new FormattedText(pct, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, labelBrush, dpi);
            dc.DrawText(ftX, new Point(x - (ftX.Width / 2), plot.Bottom + 5));

            var ftY = new FormattedText(pct, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10, labelBrush, dpi);
            dc.DrawText(ftY, new Point(4, y - (ftY.Height / 2)));
        }

        // Linear 1:1 reference line
        dc.DrawLine(diagPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Top));

        // Optional output ceiling horizontal guide line (when capped below 100%)
        double ceiling = _outputCeiling;
        if (ceiling < 0.995)
        {
            Point ceilLeft = DataToScreen(0.0, ceiling, plot);
            Point ceilRight = DataToScreen(1.0, ceiling, plot);
            var ceilPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 255, 176, 32)), 1.3) { DashStyle = DashStyles.Dash };
            dc.DrawLine(ceilPen, ceilLeft, ceilRight);

            var ceilFt = new FormattedText(
                Loc.T($"最大输出上限 {ceiling * 100.0:F0}%", $"Max Output Ceiling {ceiling * 100.0:F0}%"),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                typeface,
                10.5,
                new SolidColorBrush(Color.FromRgb(255, 176, 32)),
                dpi);
            dc.DrawText(ceilFt, new Point(plot.Right - ceilFt.Width - 6, Math.Max(plot.Top + 2, ceilRight.Y - ceilFt.Height - 3)));
        }

        // Curve area fill + crisp glowing stroke (scaled by output ceiling so canvas matches real output!)
        var curveGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var cCtx = curveGeo.Open())
        using (var fCtx = fillGeo.Open())
        {
            const int samples = 128;
            Point startPt = DataToScreen(0.0, _curve.Evaluate(0.0) * ceiling, plot);
            cCtx.BeginFigure(startPt, isFilled: false, isClosed: false);
            fCtx.BeginFigure(new Point(plot.Left, plot.Bottom), isFilled: true, isClosed: true);
            fCtx.LineTo(startPt, isStroked: false, isSmoothJoin: false);

            for (int i = 1; i <= samples; i++)
            {
                double x = (double)i / samples;
                double y = _curve.Evaluate(x) * ceiling;
                Point pt = DataToScreen(x, y, plot);
                cCtx.LineTo(pt, isStroked: true, isSmoothJoin: true);
                fCtx.LineTo(pt, isStroked: false, isSmoothJoin: false);
            }
            fCtx.LineTo(new Point(plot.Right, plot.Bottom), isStroked: false, isSmoothJoin: false);
        }
        curveGeo.Freeze();
        fillGeo.Freeze();

        bool enabled = IsEnabled;
        Brush curveStroke = enabled
            ? new SolidColorBrush(Color.FromRgb(0, 212, 255))
            : new SolidColorBrush(Color.FromRgb(113, 113, 122));
        Brush curveFill = enabled
            ? new SolidColorBrush(Color.FromArgb(38, 0, 212, 255))
            : new SolidColorBrush(Color.FromArgb(20, 113, 113, 122));

        dc.DrawGeometry(curveFill, null, fillGeo);
        dc.DrawGeometry(null, new Pen(curveStroke, 2.5), curveGeo);

        // Live physical input -> mapped output crosshair
        if (enabled)
        {
            Point livePt = DataToScreen(_liveRawInput, _liveMappedOutput, plot);
            var livePen = new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 176, 32)), 1) { DashStyle = DashStyles.Dot };
            dc.DrawLine(livePen, new Point(livePt.X, plot.Top), new Point(livePt.X, plot.Bottom));
            dc.DrawLine(livePen, new Point(plot.Left, livePt.Y), new Point(plot.Right, livePt.Y));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(75, 255, 176, 32)), null, livePt, 9, 9);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 176, 32)), new Pen(Brushes.White, 1.2), livePt, 4.5, 4.5);
        }

        // Draggable PCHIP control points (plus draggable top-right max output endpoint when ceiling edit enabled)
        bool interactive = enabled && _settings.Mode == CurveMode.CustomPchip;
        for (int i = 0; i < _editablePoints.Count; i++)
        {
            Point sp = DataToScreen(_editablePoints[i].X, _editablePoints[i].Y * ceiling, plot);
            bool isStart = i == 0;
            bool isRightEnd = i == _editablePoints.Count - 1;
            bool isEnd = isStart || isRightEnd;
            Brush fill = !enabled
                ? new SolidColorBrush(Color.FromRgb(100, 116, 139))
                : isRightEnd && _allowCeilingEdit
                    ? (_draggingCeiling ? new SolidColorBrush(Color.FromRgb(255, 71, 87)) : new SolidColorBrush(Color.FromRgb(255, 176, 32)))
                    : !interactive
                        ? new SolidColorBrush(Color.FromRgb(100, 116, 139))
                        : isEnd
                            ? new SolidColorBrush(Color.FromRgb(46, 213, 115))
                            : i == _draggingIndex
                                ? new SolidColorBrush(Color.FromRgb(255, 71, 87))
                                : new SolidColorBrush(Color.FromRgb(0, 212, 255));

            double radius = isRightEnd && _allowCeilingEdit ? 7.0 : (isEnd ? 5.0 : 6.5);
            dc.DrawEllipse(fill, new Pen(new SolidColorBrush(Color.FromRgb(6, 6, 8)), 2), sp, radius, radius);
        }

        // Corner hint
        string hint = !enabled
            ? Loc.T("未开启虚拟手柄重映射 · 曲线编辑已锁定", "Virtual remapping off · curve editing locked")
            : _allowCeilingEdit
                ? Loc.T("左键加点/拖拽 · 拖右端黄点改最大输出 · 右键删点", "Left-click add/drag · Drag yellow dot for ceiling · Right-click delete")
                : interactive
                    ? Loc.T("左键加点/拖拽 · 右键删点", "Left-click add/drag · Right-click delete")
                    : Loc.T("参数模式 · 点击画布自动切换为自由多点", "Parametric mode · Click canvas to edit points");
        var hintFt = new FormattedText(hint, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 10.5, new SolidColorBrush(Color.FromRgb(138, 138, 150)), dpi);
        dc.DrawText(hintFt, new Point(plot.Left + 6, plot.Top + 4));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled) return;
        Rect plot = GetPlotRect(ActualWidth, ActualHeight);
        Point pos = e.GetPosition(this);

        int hit = FindHitControlPoint(pos, plot);
        if (_allowCeilingEdit && hit == _editablePoints.Count - 1)
        {
            _draggingCeiling = true;
            CaptureMouse();
            InvalidateVisual();
            return;
        }

        // Switch to CustomPchip automatically if user interacts with curve directly
        if (_settings.Mode != CurveMode.CustomPchip)
        {
            _editablePoints = _curve.ControlPoints.ToList();
            _settings = _settings with { Mode = CurveMode.CustomPchip, ControlPoints = _editablePoints.ToList() };
        }

        if (hit > 0 && hit < _editablePoints.Count - 1)
        {
            _draggingIndex = hit;
            CaptureMouse();
            InvalidateVisual();
            return;
        }

        // Add new interior control point if clicking inside plot area
        if (plot.Contains(pos) && _editablePoints.Count < 12)
        {
            var (dx, dyScreen) = ScreenToData(pos, plot);
            dx = Math.Clamp(dx, 0.04, 0.96);
            double dy = Math.Clamp(dyScreen / Math.Max(0.15, _outputCeiling), 0.0, 1.0);
            _editablePoints.Add(new CurvePoint(dx, dy));
            _editablePoints = PchipCurve.SanitizeControlPoints(_editablePoints).ToList();

            // Select newly inserted point for immediate dragging
            _draggingIndex = _editablePoints.FindIndex(p => Math.Abs(p.X - dx) < 0.015);
            if (_draggingIndex <= 0 || _draggingIndex >= _editablePoints.Count - 1)
                _draggingIndex = -1;
            else
                CaptureMouse();

            EmitUpdatedCurve();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Rect plot = GetPlotRect(ActualWidth, ActualHeight);

        if (_draggingCeiling)
        {
            var (_, dyScreen) = ScreenToData(e.GetPosition(this), plot);
            double nextCeiling = Math.Round(Math.Clamp(dyScreen, 0.15, 1.0), 2);
            if (Math.Abs(nextCeiling - _outputCeiling) >= 0.005)
            {
                _outputCeiling = nextCeiling;
                InvalidateVisual();
                OutputCeilingChanged?.Invoke(nextCeiling);
            }
            return;
        }

        if (_draggingIndex <= 0 || _draggingIndex >= _editablePoints.Count - 1)
            return;

        var (dx, dyScreen2) = ScreenToData(e.GetPosition(this), plot);
        double dy = Math.Clamp(dyScreen2 / Math.Max(0.15, _outputCeiling), 0.0, 1.0);

        // Clamp strictly between neighbor X and neighbor Y so monotonicity is visual and tactile!
        double minX = _editablePoints[_draggingIndex - 1].X + 0.03;
        double maxX = _editablePoints[_draggingIndex + 1].X - 0.03;
        double minY = _editablePoints[_draggingIndex - 1].Y;
        double maxY = _editablePoints[_draggingIndex + 1].Y;

        double nx = Math.Clamp(dx, minX, maxX);
        double ny = Math.Clamp(dy, minY, maxY);
        _editablePoints[_draggingIndex] = new CurvePoint(Math.Round(nx, 3), Math.Round(ny, 3));
        EmitUpdatedCurve();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_draggingCeiling)
        {
            _draggingCeiling = false;
            ReleaseMouseCapture();
            InvalidateVisual();
        }
        if (_draggingIndex >= 0)
        {
            _draggingIndex = -1;
            ReleaseMouseCapture();
            InvalidateVisual();
        }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (!IsEnabled || _settings.Mode != CurveMode.CustomPchip || _editablePoints.Count <= 3)
            return;

        Rect plot = GetPlotRect(ActualWidth, ActualHeight);
        int hit = FindHitControlPoint(e.GetPosition(this), plot);
        if (hit > 0 && hit < _editablePoints.Count - 1)
        {
            _editablePoints.RemoveAt(hit);
            EmitUpdatedCurve();
        }
    }

    private void EmitUpdatedCurve()
    {
        var updated = _settings with
        {
            Mode = CurveMode.CustomPchip,
            ControlPoints = _editablePoints.ToList()
        };
        _settings = updated;
        _curve = InputCurveFactory.Create(updated);
        InvalidateVisual();
        CurveChanged?.Invoke(updated);
    }

    private int FindHitControlPoint(Point mousePos, Rect plot)
    {
        for (int i = 0; i < _editablePoints.Count; i++)
        {
            Point sp = DataToScreen(_editablePoints[i].X, _editablePoints[i].Y * _outputCeiling, plot);
            if ((sp - mousePos).Length <= HitRadius)
                return i;
        }
        return -1;
    }

    private static Rect GetPlotRect(double w, double h) =>
        new(PadLeft, PadTop, Math.Max(20, w - PadLeft - PadRight), Math.Max(20, h - PadTop - PadBottom));

    private static Point DataToScreen(double x, double y, Rect plot) =>
        new(plot.Left + (x * plot.Width), plot.Bottom - (y * plot.Height));

    private static (double X, double Y) ScreenToData(Point p, Rect plot) =>
        (Math.Clamp((p.X - plot.Left) / plot.Width, 0.0, 1.0),
         Math.Clamp((plot.Bottom - p.Y) / plot.Height, 0.0, 1.0));
}
