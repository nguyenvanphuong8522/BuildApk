using System.Drawing.Drawing2D;

namespace ApkInstaller;

/// <summary>
/// Hướng dẫn dùng tool: mỗi trang là một ảnh nhúng sẵn trong exe (guide\trang*.png), xem không cần mạng.
/// MainForm mở cửa sổ này trên luồng riêng: hộp thoại của tool (ghép nối, hỏi Yes/No) không khoá nó → vừa đọc vừa làm theo.
/// </summary>
internal sealed class GuideForm : Form
{
    private const string PagePrefix = @"guide\";
    private const int WheelPauseMs = 250;   // tới cuối trang phải dừng tay chừng này rồi lăn tiếp mới sang trang, để không lướt quá

    private readonly List<string> _pages = [];
    private readonly Panel _view = new() { Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0) };
    private readonly VScrollBar _scroll = new() { Dock = DockStyle.Fill, Margin = new Padding(0) };   // không dùng AutoScroll của Panel: thu nhỏ rồi mở lại bị dính thanh cuộn ngang thừa
    private readonly PictureBox _picture = new() { SizeMode = PictureBoxSizeMode.AutoSize };
    private readonly Button _previous = new() { Text = "◀ Trang trước", AutoSize = true, Height = 32, Anchor = AnchorStyles.Right, Margin = new Padding(8) };
    private readonly Label _number = new() { AutoSize = true, Anchor = AnchorStyles.None, Margin = new Padding(12, 0, 12, 0) };
    private readonly Button _next = new() { Text = "Trang sau ▶", AutoSize = true, Height = 32, Anchor = AnchorStyles.Left, Margin = new Padding(8) };

    private Bitmap? _page;   // trang đang xem, cỡ gốc
    private int _index;
    private long _wheelAt;

    public GuideForm(Icon? icon)
    {
        Text = "Hướng dẫn dùng APK Installer";
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = LogicalToDeviceUnits(new Size(480, 360));
        Size size = LogicalToDeviceUnits(new Size(900, 940));
        Rectangle screen = Screen.FromPoint(MousePosition).WorkingArea;
        Size = new Size(Math.Min(size.Width, screen.Width), Math.Min(size.Height, screen.Height - 40));
        if (icon != null)
            Icon = icon;

        foreach (string name in typeof(GuideForm).Assembly.GetManifestResourceNames())
        {
            if (name.StartsWith(PagePrefix, StringComparison.Ordinal))
                _pages.Add(name);
        }
        _pages.Sort(StringComparer.Ordinal);

        TableLayoutPanel bar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        bar.Controls.Add(_previous, 0, 0);
        bar.Controls.Add(_number, 1, 0);
        bar.Controls.Add(_next, 2, 0);

        TableLayoutPanel root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(_view, 0, 0);
        root.Controls.Add(_scroll, 1, 0);
        root.Controls.Add(bar, 0, 1);
        root.SetColumnSpan(bar, 2);
        _view.Controls.Add(_picture);
        Controls.Add(root);

        _previous.Click += OnPreviousClick;
        _next.Click += OnNextClick;
        _view.MouseWheel += OnWheel;
        _view.Resize += OnViewResize;
        _scroll.ValueChanged += OnScrolled;
    }

    /// <summary>Bấm nút Hướng dẫn khi cửa sổ đang mở sẵn.</summary>
    public void BringForward()
    {
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ShowPage(0, false);
        _next.Select();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _picture.Image?.Dispose();
            _page?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        bool handled = true;
        if (keyData == Keys.Escape)
            Close();
        else if (keyData == Keys.Right)
            ShowPage(_index + 1, false);
        else if (keyData == Keys.Left)
            ShowPage(_index - 1, false);
        else if (keyData == Keys.Down)
            ScrollPage(LogicalToDeviceUnits(80));
        else if (keyData == Keys.Up)
            ScrollPage(-LogicalToDeviceUnits(80));
        else if (keyData == Keys.PageDown)
        {
            if (!ScrollPage(_view.Height * 9 / 10))
                ShowPage(_index + 1, false);
        }
        else if (keyData == Keys.PageUp)
        {
            if (!ScrollPage(-_view.Height * 9 / 10))
                ShowPage(_index - 1, true);
        }
        else
            handled = base.ProcessCmdKey(ref msg, keyData);
        return handled;
    }

    private void OnPreviousClick(object? sender, EventArgs e) => ShowPage(_index - 1, false);

    private void OnNextClick(object? sender, EventArgs e) => ShowPage(_index + 1, false);

    private void OnViewResize(object? sender, EventArgs e) => FitPage();

    private void OnScrolled(object? sender, EventArgs e) => _picture.Top = -_scroll.Value;

    private void OnWheel(object? sender, MouseEventArgs e)
    {
        if (!ScrollPage(-LogicalToDeviceUnits(e.Delta)) && Environment.TickCount64 - _wheelAt > WheelPauseMs)
        {
            if (e.Delta < 0)
                ShowPage(_index + 1, false);
            else
                ShowPage(_index - 1, true);
        }
        _wheelAt = Environment.TickCount64;
    }

    /// <returns>false nếu đã ở mép trang, không cuộn thêm được.</returns>
    private bool ScrollPage(int pixels)
    {
        int before = _scroll.Value;
        _scroll.Value = Math.Clamp(before + pixels, 0, Math.Max(0, _picture.Height - _view.Height));
        return _scroll.Value != before;
    }

    private void ShowPage(int index, bool fromBottom)
    {
        if (index >= 0 && index < _pages.Count)
        {
            _index = index;
            _page?.Dispose();
            using (Stream stream = typeof(GuideForm).Assembly.GetManifestResourceStream(_pages[index])!)
            using (Image image = Image.FromStream(stream))
                _page = new Bitmap(image);

            FitPage();
            ScrollPage(fromBottom ? _picture.Height : -_picture.Height);
            _number.Text = $"Trang {index + 1} / {_pages.Count}";
            _previous.Enabled = index > 0;
            _next.Enabled = index < _pages.Count - 1;
        }
    }

    /// <summary>Thu trang vừa chiều ngang cửa sổ (không phóng quá cỡ gốc, chữ sẽ nhoè) và giữ nguyên chỗ đang đọc.</summary>
    private void FitPage()
    {
        if (_page != null && _view.Width > 0 && _view.Height > 0)
        {
            int width = Math.Min(_view.Width, _page.Width);
            int height = _page.Height * width / _page.Width;
            int scroll = _scroll.Value * height / Math.Max(1, _picture.Height);

            Bitmap scaled = new Bitmap(width, height);
            using (Graphics g = Graphics.FromImage(scaled))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(_page, 0, 0, width, height);
            }

            Image? old = _picture.Image;
            _picture.Image = scaled;
            _picture.Left = (_view.Width - width) / 2;
            old?.Dispose();

            _scroll.Value = 0;
            _scroll.Maximum = height - 1;
            _scroll.LargeChange = _view.Height;
            _scroll.SmallChange = LogicalToDeviceUnits(40);
            _scroll.Enabled = height > _view.Height;
            ScrollPage(scroll);
        }
    }
}
