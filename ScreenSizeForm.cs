namespace ApkInstaller;

/// <summary>Popup giả lập tỉ lệ màn hình và tai thỏ trên một điện thoại, và trả về như cũ.</summary>
internal sealed class ScreenSizeForm : Form
{
    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);
    private static readonly Color Orange = Color.FromArgb(230, 81, 0);

    private readonly string _target;
    private readonly AppData _data;
    private readonly Label _original = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    private readonly Label _current = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(3, 6, 3, 3) };
    private readonly ComboBox _input = new() { Dock = DockStyle.Fill, MaxDropDownItems = 16, Margin = new Padding(3, 4, 3, 3) };
    private readonly Button _saveSize = new() { Text = "Lưu kèm tên...", AutoSize = true, Height = 28, Enabled = false };
    private readonly Button _removeSize = new() { Text = "Xoá khỏi danh sách", AutoSize = true, Height = 28, Enabled = false };
    private readonly Label _preview = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(3, 4, 3, 8) };
    private readonly ComboBox _cutout = new()
    {
        Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false, Margin = new Padding(3, 4, 3, 8),
    };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(430, 0), Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _apply = new() { Text = "Áp dụng", AutoSize = true, Height = 30, Enabled = false };
    private readonly Button _reset = new() { Text = "Trả về gốc", AutoSize = true, Height = 30, Enabled = false };
    private ScreenInfo? _info;
    private bool _busy;

    /// <summary>Đã đổi hoặc trả về gốc ít nhất một lần trong lúc mở popup.</summary>
    public bool Changed { get; private set; }

    /// <summary>Máy đang bị ép tỉ lệ khác gốc hoặc đang bật tai thỏ giả lập.</summary>
    public bool IsSimulating => _info != null && (_info.Current != Original(_info) || _info.Cutout.Length > 0);

    public string CurrentText
    {
        get
        {
            string text = "";
            if (_info != null)
            {
                text = Describe(_info.Current);
                if (_info.Cutout.Length > 0)
                    text += " + " + ScreenSize.CutoutText(_info.Cutout);
            }
            return text;
        }
    }

    public ScreenSizeForm(string deviceName, string target, AppData data)
    {
        _target = target;
        _data = data;
        Text = $"Tỉ lệ màn hình — {deviceName}";
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _input.Items.AddRange(
        [
            "16:9 (điện thoại ngắn)",
            "18:9",
            "19.5:9",
            "20:9 (điện thoại dài)",
            "21:9 (rất dài)",
            "4:3 (iPad)",
            "16:10 (tablet Android)",
        ]);
        foreach (SavedScreenSize saved in _data.ScreenSizes)
            _input.Items.Insert(0, TextOf(saved));

        FlowLayoutPanel saveButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
        saveButtons.Controls.AddRange([_saveSize, _removeSize]);

        Button close = new Button { Text = "Đóng", AutoSize = true, Height = 30, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        buttons.Controls.AddRange([_apply, _reset, close]);
        Label hint = new Label
        {
            Text = "Nhập tỉ lệ (20:9, 2.22) hoặc độ phân giải (2400x1080), ngang hay dọc đều được.\n" +
                   "Đổi xong nên tắt hẳn game rồi mở lại.",
            AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = Color.Gray, Margin = new Padding(3, 0, 3, 6),
        };

        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
        table.Controls.Add(MakeLabel("Màn gốc:"), 0, 0);
        table.Controls.Add(_original, 1, 0);
        table.Controls.Add(MakeLabel("Đang dùng:"), 0, 1);
        table.Controls.Add(_current, 1, 1);
        table.Controls.Add(MakeLabel("Tỉ lệ mới:"), 0, 2);
        table.Controls.Add(_input, 1, 2);
        table.Controls.Add(_preview, 1, 3);
        table.Controls.Add(saveButtons, 1, 4);
        table.Controls.Add(MakeLabel("Tai thỏ:"), 0, 5);
        table.Controls.Add(_cutout, 1, 5);
        table.Controls.Add(hint, 0, 6);
        table.SetColumnSpan(hint, 2);
        table.Controls.Add(buttons, 0, 7);
        table.SetColumnSpan(buttons, 2);
        table.Controls.Add(_status, 0, 8);
        table.SetColumnSpan(_status, 2);
        Controls.Add(table);

        AcceptButton = _apply;
        CancelButton = close;
        _input.TextChanged += OnInputChanged;
        _saveSize.Click += OnSaveSizeClick;
        _removeSize.Click += OnRemoveSizeClick;
        _apply.Click += OnApplyClick;
        _reset.Click += OnResetClick;
        Shown += OnShown;
    }

    private static Label MakeLabel(string text) =>
        new Label { Text = text, AutoSize = true, Margin = new Padding(3, 6, 8, 3) };

    private static string Describe(Size size) => $"{ScreenSize.ToText(size)}  ({ScreenSize.RatioText(size)})";

    /// <summary>
    /// Màn hình của máy trước khi tool đổi. Thường là kích thước vật lý; riêng máy tự hạ độ phân giải trong Cài đặt
    /// (vd. Samsung 1440x3040 chạy FHD+) thì là mức đó, vì "wm size reset" sẽ đẩy máy lên độ phân giải cao nhất.
    /// </summary>
    private Size Original(ScreenInfo info)
    {
        Size original = info.Physical;
        if (_data.ScreenOriginals.TryGetValue(info.Serial, out string? saved))
        {
            Size savedSize = ScreenSize.ParseSize(saved);
            if (!savedSize.IsEmpty)
                original = savedSize;
        }
        else if (!info.Override.IsEmpty && Math.Abs(ScreenSize.Ratio(info.Override) - ScreenSize.Ratio(info.Physical)) < 0.01)
            original = info.Override;
        return original;
    }

    private async void OnShown(object? sender, EventArgs e)
    {
        SetBusy(true, "Đang đọc màn hình của máy...");
        try
        {
            _info = await ScreenSize.ReadAsync(_target);
            FillInputs(_info);
            SetBusy(false, "");
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    /// <summary>Đưa hai ô nhập về đúng những gì máy đang dùng → bấm "Áp dụng" chỉ đổi thứ người dùng vừa sửa.</summary>
    private void FillInputs(ScreenInfo info)
    {
        if (!IsDisposed)
        {
            _input.Text = ScreenSize.ToText(info.Current);
            _input.SelectAll();

            _cutout.Items.Clear();
            if (info.Cutouts.Count > 0)
            {
                _cutout.Items.Add(ScreenSize.CutoutText(""));
                foreach (string name in info.Cutouts)
                    _cutout.Items.Add(ScreenSize.CutoutText(name));
                _cutout.SelectedIndex = info.Cutouts.IndexOf(info.Cutout) + 1;   // không bật kiểu nào → -1 + 1 = dòng đầu
            }
            else
            {
                _cutout.Items.Add("Máy này không hỗ trợ giả lập");
                _cutout.SelectedIndex = 0;
            }
        }
    }

    private string SelectedCutout(ScreenInfo info)
    {
        string cutout = "";
        if (info.Cutouts.Count > 0 && _cutout.SelectedIndex > 0)
            cutout = info.Cutouts[_cutout.SelectedIndex - 1];
        return cutout;
    }

    private void OnInputChanged(object? sender, EventArgs e) => UpdateView();

    // ---------- Kích thước tự lưu ----------

    private static string TextOf(SavedScreenSize saved) => $"{saved.Value} ({saved.Name})";

    /// <summary>Kích thước tự lưu đang chọn trong ô nhập, null nếu đang gõ tay hoặc chọn mục có sẵn.</summary>
    private SavedScreenSize? SelectedSize()
    {
        SavedScreenSize? selected = null;
        foreach (SavedScreenSize saved in _data.ScreenSizes)
        {
            if (TextOf(saved) == _input.Text)
                selected = saved;
        }
        return selected;
    }

    private static string? CheckSizeName(string[] values)
    {
        string? error = null;
        if (values[0].Length == 0)
            error = "Nhập tên, ví dụ iPad mini.";
        return error;
    }

    private void OnSaveSizeClick(object? sender, EventArgs e)
    {
        string value = ScreenSize.WithoutNote(_input.Text);
        using FieldDialog dlg = new FieldDialog($"Lưu kích thước {value}",
            "Lần sau chọn lại được trong danh sách, dùng cho mọi điện thoại. Trùng tên đã có thì thay kích thước cũ.",
            ("Tên", SelectedSize()?.Name ?? ""));
        dlg.Validator = CheckSizeName;
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            SavedScreenSize? old = null;
            foreach (SavedScreenSize saved in _data.ScreenSizes)
            {
                if (saved.Name.Equals(dlg.Values[0], StringComparison.OrdinalIgnoreCase))
                    old = saved;
            }
            if (old != null)
                RemoveSize(old);
            SavedScreenSize added = new SavedScreenSize { Name = dlg.Values[0], Value = value };
            _data.ScreenSizes.Add(added);
            _input.Items.Insert(0, TextOf(added));
            _input.Text = TextOf(added);
            SaveSizes($"✓ Đã lưu \"{added.Name}\" = {added.Value}.");
        }
    }

    private void OnRemoveSizeClick(object? sender, EventArgs e)
    {
        SavedScreenSize? selected = SelectedSize();
        if (selected != null)
        {
            RemoveSize(selected);
            _input.Text = selected.Value;
            SaveSizes($"Đã xoá \"{selected.Name}\" khỏi danh sách. Màn hình điện thoại không đổi.");
        }
    }

    private void RemoveSize(SavedScreenSize saved)
    {
        _data.ScreenSizes.Remove(saved);
        _input.Items.Remove(TextOf(saved));
    }

    private void SaveSizes(string done)
    {
        try
        {
            _data.Save();
            ShowStatus(done, Green);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowError(ex);
        }
    }

    private async void OnApplyClick(object? sender, EventArgs e)
    {
        if (_info != null && !_busy)
        {
            Size original = Original(_info);
            string? error = ScreenSize.Compute(_input.Text, original, _info.Physical, out Size size);
            string cutout = SelectedCutout(_info);
            if (error == null)
            {
                SetBusy(true, "Đang đổi màn hình...");
                try
                {
                    if (size != _info.Current)
                    {
                        if (size == original)
                            await RestoreAsync(original);
                        else
                        {
                            _info = await ScreenSize.SetAsync(_target, size);
                            _data.ScreenOriginals[_info.Serial] = ScreenSize.ToText(original);
                            _data.Save();
                        }
                        Changed = true;
                    }
                    if (cutout != _info.Cutout)
                    {
                        _info = await ScreenSize.SetCutoutAsync(_target, _info, cutout);
                        Changed = true;
                    }
                    SetBusy(false, "✓ Đã đổi. Test xong nhớ bấm \"Trả về gốc\".");
                    if (!IsSimulating)
                        ShowStatus("✓ Máy đang ở màn gốc.", Green);
                }
                catch (Exception ex)
                {
                    ShowError(ex);
                }
            }
        }
    }

    private async void OnResetClick(object? sender, EventArgs e)
    {
        if (_info != null && !_busy)
        {
            SetBusy(true, "Đang trả màn hình về gốc...");
            try
            {
                Size original = Original(_info);
                if (_info.Current != original)
                {
                    await RestoreAsync(original);
                    Changed = true;
                }
                if (_info.Cutout.Length > 0)
                {
                    _info = await ScreenSize.SetCutoutAsync(_target, _info, "");
                    Changed = true;
                }
                FillInputs(_info);
                SetBusy(false, "✓ Đã trả về gốc.");
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }
    }

    private async Task RestoreAsync(Size original)
    {
        ScreenInfo info = _info!;
        if (original == info.Physical)
            info = await ScreenSize.ResetAsync(_target);
        else
            info = await ScreenSize.SetAsync(_target, original);
        _info = info;
        _data.ScreenOriginals.Remove(info.Serial);
        _data.Save();
    }

    private void SetBusy(bool busy, string status)
    {
        if (!IsDisposed)
        {
            _busy = busy;
            UpdateView();
            Color color = Green;
            if (busy)
                color = Color.Gray;
            else if (IsSimulating)
                color = Orange;
            ShowStatus(status, color);
        }
    }

    private void ShowError(Exception ex)
    {
        SetBusy(false, "");
        ShowStatus("Lỗi: " + ex.Message, Red);
    }

    private void ShowStatus(string text, Color color)
    {
        if (!IsDisposed)
        {
            _status.Text = text;
            _status.ForeColor = color;
        }
    }

    private void UpdateView()
    {
        bool canApply = false;
        if (_info == null)
        {
            _original.Text = _current.Text = "...";
            _preview.Text = "";
        }
        else
        {
            Size original = Original(_info);
            _original.Text = Describe(original);
            _current.Text = CurrentText + (IsSimulating ? "  — đang giả lập" : "");
            _current.ForeColor = IsSimulating ? Orange : ForeColor;

            string? error = ScreenSize.Compute(_input.Text, original, _info.Physical, out Size size);
            canApply = error == null;
            _preview.Text = error ?? "→ " + Describe(size);
            _preview.ForeColor = error == null ? Green : Red;
        }
        _apply.Enabled = canApply && !_busy;
        _saveSize.Enabled = canApply && !_busy;
        _removeSize.Enabled = SelectedSize() != null && !_busy;
        _reset.Enabled = IsSimulating && !_busy;
        _cutout.Enabled = _info != null && _info.Cutouts.Count > 0 && !_busy;
    }
}
