namespace ApkInstaller;

/// <summary>Popup hiện cấu hình một điện thoại; có nút Copy để dán vào báo cáo lỗi.</summary>
internal sealed class DeviceInfoForm : Form
{
    private readonly Func<Task<List<InfoRow>>> _loader;
    private readonly DataGridView _grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false, RowHeadersVisible = false, ColumnHeadersVisible = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText,
    };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.Gray, Margin = new Padding(3, 9, 3, 3) };
    private readonly Button _copy = new() { Text = "Copy tất cả", AutoSize = true, Height = 30 };
    private readonly Button _reload = new() { Text = "Làm mới", AutoSize = true, Height = 30 };
    private List<InfoRow> _rows = [];

    public DeviceInfoForm(string title, Func<Task<List<InfoRow>>> loader)
    {
        _loader = loader;
        Text = $"Thông tin máy — {title}";
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(620, 720);
        MinimumSize = new Size(420, 400);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        KeyPreview = true;

        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 38 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 62 });
        _grid.Columns[0].DefaultCellStyle.ForeColor = Color.FromArgb(90, 90, 90);
        _grid.Columns[1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _grid.RowTemplate.Height = 26;

        var close = new Button { Text = "Đóng", AutoSize = true, Height = 30, DialogResult = DialogResult.Cancel };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 6, 8, 8) };
        bottom.Controls.AddRange([_copy, _reload, close, _status]);
        CancelButton = close;

        Controls.Add(_grid);
        Controls.Add(bottom);

        _copy.Click += (_, _) =>
        {
            if (_rows.Count == 0) return;
            Clipboard.SetText(DeviceInfo.ToText(Text.Replace("Thông tin máy — ", ""), _rows));
            _status.Text = "Đã copy vào clipboard.";
        };
        _reload.Click += async (_, _) => await LoadAsync();
        Shown += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _copy.Enabled = _reload.Enabled = false;
        _status.Text = "Đang đọc cấu hình...";
        try
        {
            _rows = await _loader();
            Fill();
            _status.Text = "";
        }
        catch (Exception ex)
        {
            _status.Text = "";
            _grid.Rows.Clear();
            _grid.Rows.Add("Lỗi", ex.Message);
        }
        finally
        {
            if (!IsDisposed) _copy.Enabled = _reload.Enabled = true;
        }
    }

    private void Fill()
    {
        _grid.Rows.Clear();
        var groupFont = new Font(Font, FontStyle.Bold);
        foreach (var g in _rows.GroupBy(r => r.Group))
        {
            var header = _grid.Rows[_grid.Rows.Add(g.Key, "")];
            header.DefaultCellStyle.Font = groupFont;
            header.DefaultCellStyle.BackColor = Color.FromArgb(235, 240, 248);
            header.DefaultCellStyle.SelectionBackColor = Color.FromArgb(235, 240, 248);
            header.DefaultCellStyle.ForeColor = Color.FromArgb(21, 101, 192);
            header.DefaultCellStyle.SelectionForeColor = Color.FromArgb(21, 101, 192);
            foreach (var r in g) _grid.Rows.Add("    " + r.Key, r.Value);
        }
        _grid.ClearSelection();
    }
}
