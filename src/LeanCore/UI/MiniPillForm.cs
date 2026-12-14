using System.Drawing.Drawing2D;
using LeanCore.Services;

namespace LeanCore.UI;

public sealed class MiniPillForm : Form
{
    private readonly Font _mainFont = new("Segoe UI", 9.0f, FontStyle.Regular);
    private readonly Font _boldFont = new("Segoe UI", 9.0f, FontStyle.Bold);
    private readonly SolidBrush _textBrush = new(Color.FromArgb(240, 244, 248));
    private readonly SolidBrush _mutedBrush = new(Color.FromArgb(148, 163, 184));
    private readonly SolidBrush _leafBrush = new(Color.FromArgb(74, 222, 128));
    private readonly SolidBrush _boostBgBrush = new(Color.FromArgb(55, 74, 222, 128));
    private readonly SolidBrush _boostHoverBrush = new(Color.FromArgb(95, 74, 222, 128));
    private readonly Pen _borderPen = new(Color.FromArgb(75, 255, 255, 255), 1f);
    private readonly Pen _lockedBorderPen = new(Color.FromArgb(140, 250, 204, 21), 1.2f);
    private readonly Pen _leafStemPen = new(Color.FromArgb(22, 101, 52), 1.4f);

    private double _cpuPercent;
    private uint _ramPercent;
    private int _throttledCount;
    private bool _clickThrough;
    private bool _boostHover;
    private Rectangle _boostButtonRect;
    private GraphicsPath _boostButtonPath;
    private readonly GraphicsPath _leafPath;

    private bool _isDragging;
    private Point _dragStartMouse;
    private Point _dragStartForm;
    private bool _movedDuringDrag;

    public event Action? BoostRequested;
    public event Action? PopoverRequested;
    public event Action<Point>? PositionChanged;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
            if (_clickThrough)
            {
                cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT;
            }
            return cp;
        }
    }

    public MiniPillForm(Point? initialPosition, bool clickThrough)
    {
        _clickThrough = clickThrough;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        Size = new Size(320, 38);
        BackColor = Color.FromArgb(22, 24, 30);

        SetStyle(ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);

        if (initialPosition.HasValue)
        {
            Location = ClampToWorkingArea(initialPosition.Value, Size);
        }
        else
        {
            Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 14);
        }

        _boostButtonRect = new Rectangle(Width - 72, 6, 62, Height - 12);
        _boostButtonPath = CreateRoundedRect(_boostButtonRect, 6);
        _leafPath = CreateLeafPath(12, 11);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmHelper.ApplyDarkAcrylic(Handle, rounded: true);
        ApplyClickThroughStyle();
    }

    public void UpdateTelemetry(SystemTelemetry telemetry)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => UpdateTelemetry(telemetry));
            return;
        }

        int newCpu = (int)Math.Round(telemetry.CpuPercent);
        int oldCpu = (int)Math.Round(_cpuPercent);
        bool changed = newCpu != oldCpu ||
                       _ramPercent != telemetry.RamPercent ||
                       _throttledCount != telemetry.ThrottledCount;

        _cpuPercent = telemetry.CpuPercent;
        _ramPercent = telemetry.RamPercent;
        _throttledCount = telemetry.ThrottledCount;

        if (changed)
        {
            Invalidate();
        }
    }

    public void SetClickThrough(bool enabled)
    {
        if (_clickThrough == enabled) return;
        _clickThrough = enabled;
        ApplyClickThroughStyle();
        Invalidate();
    }

    private void ApplyClickThroughStyle()
    {
        if (!IsHandleCreated) return;
        long exStyle = NativeMethods.GetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        if (_clickThrough)
        {
            exStyle |= NativeMethods.WS_EX_TRANSPARENT;
        }
        else
        {
            exStyle &= ~NativeMethods.WS_EX_TRANSPARENT;
        }
        NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_isDragging)
        {
            Point current = Cursor.Position;
            int dx = current.X - _dragStartMouse.X;
            int dy = current.Y - _dragStartMouse.Y;
            if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3)
            {
                _movedDuringDrag = true;
            }
            Location = new Point(_dragStartForm.X + dx, _dragStartForm.Y + dy);
            return;
        }

        bool hover = _boostButtonRect.Contains(e.Location);
        if (hover != _boostHover)
        {
            _boostHover = hover;
            Cursor = hover ? Cursors.Hand : Cursors.Default;
            Invalidate(_boostButtonRect);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_boostHover)
        {
            _boostHover = false;
            Cursor = Cursors.Default;
            Invalidate(_boostButtonRect);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (_boostButtonRect.Contains(e.Location))
        {
            BoostRequested?.Invoke();
            return;
        }

        _isDragging = true;
        _movedDuringDrag = false;
        _dragStartMouse = Cursor.Position;
        _dragStartForm = Location;
        Capture = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left || !_isDragging) return;

        _isDragging = false;
        Capture = false;

        if (_movedDuringDrag)
        {
            Location = ClampToWorkingArea(Location, Size);
            PositionChanged?.Invoke(Location);
        }
        else if (!_boostButtonRect.Contains(e.Location))
        {
            PopoverRequested?.Invoke();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        Rectangle borderRect = new(0, 0, Width - 1, Height - 1);
        g.DrawRectangle(_clickThrough ? _lockedBorderPen : _borderPen, borderRect);

        g.FillPath(_leafBrush, _leafPath);
        g.DrawLine(_leafStemPen, 13, 25, 21, 16);

        string throttledText = $"{_throttledCount}";
        string metrics = $"|  CPU {_cpuPercent:0}%  |  RAM {_ramPercent}%";

        Size countSize = TextRenderer.MeasureText(g, throttledText, _boldFont, Size.Empty, TextFormatFlags.NoPadding);
        Size metricsSize = TextRenderer.MeasureText(g, metrics, _mainFont, Size.Empty, TextFormatFlags.NoPadding);

        int x = 30;
        var countRect = new Rectangle(x, 0, countSize.Width + 2, Height);
        TextRenderer.DrawText(g, throttledText, _boldFont, countRect, _leafBrush.Color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        x += countSize.Width + 8;
        var metricsRect = new Rectangle(x, 0, metricsSize.Width + 2, Height);
        TextRenderer.DrawText(g, metrics, _mainFont, metricsRect, _textBrush.Color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int boostWidth = 62;
        int desiredWidth = x + metricsSize.Width + 12 + boostWidth + 10;
        if (desiredWidth != Width)
        {
            Width = desiredWidth;
            _boostButtonRect = new Rectangle(Width - boostWidth - 10, 6, boostWidth, Height - 12);
            _boostButtonPath.Dispose();
            _boostButtonPath = CreateRoundedRect(_boostButtonRect, 6);
            Invalidate();
            return;
        }

        g.FillPath(_boostHover ? _boostHoverBrush : _boostBgBrush, _boostButtonPath);
        g.DrawPath(_borderPen, _boostButtonPath);

        TextRenderer.DrawText(
            g,
            "Boost",
            _boldFont,
            _boostButtonRect,
            Color.FromArgb(187, 247, 208),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }

    private static GraphicsPath CreateLeafPath(int x, int y)
    {
        var path = new GraphicsPath();
        path.AddBezier(x, y + 14, x, y + 3, x + 8, y, x + 13, y + 1);
        path.AddBezier(x + 13, y + 1, x + 13, y + 10, x + 7, y + 15, x, y + 14);
        return path;
    }

    private static GraphicsPath CreateRoundedRect(Rectangle rect, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Point ClampToWorkingArea(Point pos, Size size)
    {
        Screen target = Screen.FromPoint(pos);
        Rectangle wa = target.WorkingArea;
        int x = Math.Clamp(pos.X, wa.Left, Math.Max(wa.Left, wa.Right - size.Width));
        int y = Math.Clamp(pos.Y, wa.Top, Math.Max(wa.Top, wa.Bottom - size.Height));
        return new Point(x, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _mainFont.Dispose();
            _boldFont.Dispose();
            _textBrush.Dispose();
            _mutedBrush.Dispose();
            _leafBrush.Dispose();
            _boostBgBrush.Dispose();
            _boostHoverBrush.Dispose();
            _borderPen.Dispose();
            _lockedBorderPen.Dispose();
            _leafStemPen.Dispose();
            _boostButtonPath.Dispose();
            _leafPath.Dispose();
        }
        base.Dispose(disposing);
    }
}
