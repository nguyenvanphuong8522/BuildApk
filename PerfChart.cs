using System.Drawing.Drawing2D;

namespace ApkInstaller;

/// <summary>Biểu đồ FPS theo thời gian của cả lần đo, có đường mốc; rê chuột để xem từng giây.</summary>
internal sealed class PerfChart : Control
{
    private static readonly Color LineColor = Color.FromArgb(0x25, 0x7D, 0xE0);
    private static readonly Color TextColor = Color.FromArgb(0x66, 0x66, 0x66);
    private static readonly Color StrongText = Color.FromArgb(0x19, 0x19, 0x19);
    private static readonly Color GridColor = Color.FromArgb(0xE6, 0xE6, 0xE6);
    private static readonly int[] TopValues = [60, 90, 120, 144, 240];

    private const int MinSpan = 60;   // giây; lần đo ngắn thì biểu đồ vẫn rộng 1 phút

    private List<PerfSample> _samples = [];
    private int _target = 55;
    private int _hoverX = -1;

    public PerfChart()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
    }

    public void SetData(List<PerfSample> samples, int target)
    {
        _samples = samples;
        _target = target;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _hoverX = e.X;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverX = -1;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int textHeight = Font.Height;
        int axisWidth = TextRenderer.MeasureText("240", Font).Width + 4;
        int targetWidth = TextRenderer.MeasureText($"Mốc {_target}", Font).Width + 4;
        Rectangle plot = new Rectangle(axisWidth, textHeight, Width - axisWidth - targetWidth, Height - textHeight * 2 - 6);
        double span = MinSpan;
        double top = TopFps();
        if (_samples.Count > 0)
            span = Math.Max(MinSpan, _samples[^1].Seconds);

        DrawAxes(g, plot, span, top, textHeight);
        DrawTarget(g, plot, top, textHeight);
        DrawLine(g, plot, span, top);
        if (_hoverX >= plot.Left && _hoverX <= plot.Right && _samples.Count > 0)
            DrawHover(g, plot, span, top);
    }

    private double TopFps()
    {
        double max = _target;
        foreach (PerfSample s in _samples)
            max = Math.Max(max, s.Fps);

        double top = TopValues[^1];
        for (int i = TopValues.Length - 1; i >= 0; i--)
        {
            if (TopValues[i] + 3 >= max)   // 60 Hz đo ra 60,4 thì vẫn dùng thang 60
                top = TopValues[i];
        }
        return top;
    }

    private static float X(Rectangle plot, double span, double seconds) => (float)(plot.Left + plot.Width * seconds / span);

    private static float Y(Rectangle plot, double top, double fps) => (float)(plot.Bottom - plot.Height * Math.Min(fps, top) / top);

    private void DrawAxes(Graphics g, Rectangle plot, double span, double top, int textHeight)
    {
        using Pen grid = new Pen(GridColor, 1);
        for (int i = 0; i <= 4; i += 2)
        {
            double fps = top * i / 4;
            float y = Y(plot, top, fps);
            g.DrawLine(grid, plot.Left, y, plot.Right, y);
            Rectangle label = new Rectangle(0, (int)y - textHeight / 2, plot.Left - 4, textHeight);
            TextRenderer.DrawText(g, $"{fps:0}", Font, label, TextColor, TextFormatFlags.Right);
        }
        TextRenderer.DrawText(g, "0:00", Font, new Point(plot.Left - 4, plot.Bottom + 4), TextColor);
        Rectangle end = new Rectangle(plot.Right - 100, plot.Bottom + 4, 100, textHeight);
        TextRenderer.DrawText(g, TimeText(span), Font, end, TextColor, TextFormatFlags.Right);
    }

    private void DrawTarget(Graphics g, Rectangle plot, double top, int textHeight)
    {
        float y = Y(plot, top, _target);
        using Pen pen = new Pen(TextColor, 1.5f) { DashPattern = [4f, 2.7f] };
        g.DrawLine(pen, plot.Left, y, plot.Right, y);
        TextRenderer.DrawText(g, $"Mốc {_target}", Font, new Point(plot.Right + 2, (int)y - textHeight / 2), TextColor);
    }

    // Giây không có hình (game bị ẩn) thì ngắt đường, không vẽ tụt xuống 0
    private void DrawLine(Graphics g, Rectangle plot, double span, double top)
    {
        using Pen pen = new Pen(LineColor, 2) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        List<PointF> points = new List<PointF>();
        foreach (PerfSample s in _samples)
        {
            if (s.Fps > 0)
                points.Add(new PointF(X(plot, span, s.Seconds), Y(plot, top, s.Fps)));
            else
            {
                Flush(g, pen, points);
                points.Clear();
            }
        }
        Flush(g, pen, points);
    }

    private static void Flush(Graphics g, Pen pen, List<PointF> points)
    {
        if (points.Count > 1)
            g.DrawLines(pen, points.ToArray());
        else if (points.Count == 1)
            g.DrawLine(pen, points[0].X, points[0].Y, points[0].X + 0.1f, points[0].Y);
    }

    private void DrawHover(Graphics g, Rectangle plot, double span, double top)
    {
        PerfSample near = _samples[0];
        foreach (PerfSample s in _samples)
        {
            if (Math.Abs(X(plot, span, s.Seconds) - _hoverX) < Math.Abs(X(plot, span, near.Seconds) - _hoverX))
                near = s;
        }

        float x = X(plot, span, near.Seconds);
        using Pen cross = new Pen(TextColor, 1);
        g.DrawLine(cross, x, plot.Top, x, plot.Bottom);
        if (near.Fps > 0)
        {
            float y = Y(plot, top, near.Fps);
            using SolidBrush ring = new SolidBrush(BackColor);
            using SolidBrush dot = new SolidBrush(LineColor);
            g.FillEllipse(ring, x - 6, y - 6, 12, 12);
            g.FillEllipse(dot, x - 4, y - 4, 8, 8);
        }

        string text = $"{near.Fps:0} FPS  (lúc {TimeText(near.Seconds)})\nKhung lâu nhất {near.WorstFrameMs:0} ms\nRAM {near.RamMb:0} MB";
        if (near.Fps <= 0)
            text = $"Không có hình  (lúc {TimeText(near.Seconds)})\nRAM {near.RamMb:0} MB";
        Size size = TextRenderer.MeasureText(text, Font);
        int left = (int)x + 10;
        if (left + size.Width + 12 > Width)
            left = (int)x - size.Width - 22;
        Rectangle box = new Rectangle(left, plot.Top + 4, size.Width + 12, size.Height + 8);
        using SolidBrush back = new SolidBrush(BackColor);
        using Pen border = new Pen(Color.Silver, 1);
        g.FillRectangle(back, box);
        g.DrawRectangle(border, box);
        TextRenderer.DrawText(g, text, Font, new Point(box.Left + 6, box.Top + 4), StrongText);
    }

    public static string TimeText(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
}
