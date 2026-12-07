namespace ApkInstaller;

/// <summary>Hộp thoại nhập vài ô text, có thể thêm nút phụ (vd. "Tự tìm").</summary>
internal sealed class FieldDialog : Form
{
    private readonly List<TextBox> _boxes = [];
    private readonly FlowLayoutPanel _extra = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };

    /// <summary>Trả về thông báo lỗi nếu dữ liệu chưa hợp lệ, null nếu OK.</summary>
    public Func<string[], string?>? Validator;

    public string[] Values => _boxes.Select(b => b.Text.Trim()).ToArray();

    public TextBox Box(int index) => _boxes[index];

    public FieldDialog(string title, string? note, params (string Label, string Value)[] fields)
    {
        Text = title;
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new Padding(12) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        var row = 0;

        if (!string.IsNullOrEmpty(note))
        {
            var l = new Label { Text = note, AutoSize = true, MaximumSize = new Size(470, 0), Margin = new Padding(3, 0, 3, 12) };
            t.Controls.Add(l, 0, row);
            t.SetColumnSpan(l, 2);
            row++;
        }

        foreach (var (label, value) in fields)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 3) }, 0, row);
            var box = new TextBox { Text = value, Dock = DockStyle.Fill };
            _boxes.Add(box);
            t.Controls.Add(box, 1, row);
            row++;
        }

        t.Controls.Add(_extra, 1, row++);

        var ok = new Button { Text = "OK", Width = 90, Height = 28 };
        var cancel = new Button { Text = "Huỷ", Width = 90, Height = 28, DialogResult = DialogResult.Cancel };
        ok.Click += (_, _) =>
        {
            var error = Validator?.Invoke(Values);
            if (error != null)
            {
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        t.Controls.Add(buttons, 0, row);
        t.SetColumnSpan(buttons, 2);

        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(t);
    }

    public void AddExtraButton(string text, Func<FieldDialog, Task> onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 26 };
        b.Click += async (_, _) =>
        {
            b.Enabled = false;
            try { await onClick(this); }
            finally { b.Enabled = true; }
        };
        _extra.Controls.Add(b);
    }
}
