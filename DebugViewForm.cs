using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Popup chọn game để bật Firebase DebugView. Danh sách package do người dùng tự nhập, dùng chung cho mọi máy.</summary>
internal sealed partial class DebugViewForm : Form
{
    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);

    private readonly AppData _data;
    private readonly string _current;
    private readonly TextBox _input = new() { Dock = DockStyle.Fill, PlaceholderText = "com.gamee.ten.game", Margin = new Padding(3, 5, 3, 3) };
    private readonly Button _add = new() { Text = "Thêm", AutoSize = true, Height = 30 };
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Size = new Size(620, 240),
    };
    private readonly Button _enable = new() { Text = "Bật cho game này", AutoSize = true, Height = 30 };
    private readonly Button _remove = new() { Text = "Xoá khỏi danh sách", AutoSize = true, Height = 30 };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = Color.Gray, Margin = new Padding(3, 8, 3, 3) };

    /// <summary>Game được chọn khi popup đóng với DialogResult.OK.</summary>
    public string Package { get; private set; } = "";

    /// <param name="current">Package đang bật trên máy này, rỗng nếu đang tắt.</param>
    public DebugViewForm(string deviceName, string current, AppData data)
    {
        _data = data;
        _current = current;
        Text = $"Bật DebugView — {deviceName}";
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        _list.Columns.Add("Package", 380);
        _list.Columns.Add("Game", 125);
        _list.Columns.Add("Máy này", 90);

        TableLayoutPanel inputRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        inputRow.Controls.Add(_input, 0, 0);
        inputRow.Controls.Add(_add, 1, 0);

        Button close = new Button { Text = "Đóng", AutoSize = true, Height = 30, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        buttons.Controls.AddRange([_enable, _remove, close]);

        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(12) };
        table.Controls.Add(inputRow, 0, 0);
        table.Controls.Add(_list, 0, 1);
        table.Controls.Add(buttons, 0, 2);
        table.Controls.Add(_status, 0, 3);
        Controls.Add(table);

        CancelButton = close;
        AddFromApks();
        FillList(_data.LastDebugPackage);
        ShowHint();
        _add.Click += OnAddClick;
        _input.KeyDown += OnInputKeyDown;
        _enable.Click += OnEnableClick;
        _remove.Click += OnRemoveClick;
        _list.ItemActivate += OnEnableClick;
        _list.SelectedIndexChanged += OnSelectionChanged;
    }

    /// <summary>Danh sách còn trống thì lấy sẵn các game trong danh sách APK, khỏi phải nhập lại.</summary>
    private void AddFromApks()
    {
        if (_data.DebugPackages.Count == 0)
        {
            foreach (SavedApk apk in _data.Apks)
            {
                if (apk.PackageName.Length > 0 && !_data.DebugPackages.Contains(apk.PackageName))
                    _data.DebugPackages.Add(apk.PackageName);
            }
        }
    }

    private void FillList(string selected)
    {
        _list.Items.Clear();
        foreach (string package in _data.DebugPackages)
        {
            string state = package == _current ? "● Đang bật" : "";
            ListViewItem item = new ListViewItem([package, _data.GameName(package), state]);
            if (package == _current)
                item.ForeColor = Green;
            _list.Items.Add(item);
            if (package == selected)
                item.Selected = true;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0)
            _list.Items[0].Selected = true;
        if (_list.SelectedItems.Count > 0)
            _list.SelectedItems[0].EnsureVisible();
        UpdateButtons();
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            AddPackage();
        }
    }

    private void OnAddClick(object? sender, EventArgs e) => AddPackage();

    private void AddPackage()
    {
        string package = _input.Text.Trim();
        // Package được ghép vào câu lệnh chạy trên điện thoại nên chỉ nhận đúng dạng tên package
        if (!PackageRegex().IsMatch(package))
            ShowStatus("Package phải có dạng com.gamee.ten.game (chữ không dấu, số, dấu chấm, gạch dưới).", Red);
        else
        {
            if (_data.DebugPackages.Contains(package))
                ShowStatus($"{package} đã có trong danh sách.", Color.Gray);
            else
            {
                _data.DebugPackages.Add(package);
                _data.Save();
                ShowStatus($"Đã thêm {package}.", Green);
            }
            FillList(package);
            _input.Clear();
            _input.Focus();
        }
    }

    private void OnRemoveClick(object? sender, EventArgs e)
    {
        if (_list.SelectedItems.Count > 0)
        {
            string package = _list.SelectedItems[0].Text;
            _data.DebugPackages.Remove(package);
            _data.Save();
            FillList("");
            ShowStatus($"Đã xoá {package} khỏi danh sách. Cài đặt trên điện thoại không đổi.", Color.Gray);
        }
    }

    private void OnEnableClick(object? sender, EventArgs e)
    {
        if (_list.SelectedItems.Count > 0)
        {
            Package = _list.SelectedItems[0].Text;
            _data.LastDebugPackage = Package;
            _data.Save();
            DialogResult = DialogResult.OK;
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        _enable.Enabled = _list.SelectedItems.Count > 0;
        _remove.Enabled = _list.SelectedItems.Count > 0;
    }

    private void ShowHint()
    {
        string hint = "Mỗi máy chỉ bật được một game. Bật game khác thì game cũ tự tắt debug. Game được chọn sẽ bị tắt rồi mở lại.";
        if (_current.Length > 0 && !_data.DebugPackages.Contains(_current))
            hint = $"Máy này đang bật cho {_current} (chưa có trong danh sách).\n" + hint;
        ShowStatus(hint, Color.Gray);
    }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$")]
    private static partial Regex PackageRegex();
}
