using System.Diagnostics;

namespace ApkInstaller;

/// <summary>Cửa sổ Cài đặt: nơi lưu, bản build mới, ADB, khởi động cùng Windows. Đổi gì có hiệu lực và được lưu ngay.</summary>
internal sealed class SettingsForm : Form
{
    private enum FolderKind { Screenshots, Videos, PhoneFiles, Build }

    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);

    private readonly MainForm _main;
    private readonly AppData _data;
    private readonly ToolTip _tips = new();
    private readonly TextBox _screenshots = MakePathBox();
    private readonly TextBox _videos = MakePathBox();
    private readonly TextBox _phoneFiles = MakePathBox();
    private readonly TextBox _build = MakePathBox();
    private readonly CheckBox _prefetch = new() { Text = "Tự copy bản mới về máy", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    private readonly CheckBox _autoInstall = new()
    {
        Text = "Copy xong thì tự cài lên các máy đã tick", AutoSize = true, Margin = new Padding(3, 3, 3, 3), ForeColor = Green,
    };
    private readonly TextBox _adb = new() { Dock = DockStyle.Fill, Margin = new Padding(3, 5, 3, 3) };
    private readonly CheckBox _startup = new() { Text = "Khởi động cùng Windows (chạy ngầm ở khay hệ thống)", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(700, 0), Margin = new Padding(3, 6, 3, 6) };

    public SettingsForm(MainForm main, AppData data)
    {
        _main = main;
        _data = data;
        Text = "Cài đặt";
        Font = new Font("Segoe UI", 9.5f);
        Icon = main.Icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        TableLayoutPanel save = MakeTable();
        AddFolderRow(save, "Ảnh chụp màn hình:", _screenshots, FolderKind.Screenshots);
        AddFolderRow(save, "Video quay màn hình:", _videos, FolderKind.Videos);
        AddFolderRow(save, "File lấy từ điện thoại:", _phoneFiles, FolderKind.PhoneFiles);

        Button firewall = MakeButton("Mở cổng nhận tín hiệu build...", OnFirewallClick);
        Button share = MakeButton("Mở thư mục chia sẻ không cần mật khẩu...", OnShareClick);
        FlowLayoutPanel buildButtons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
        buildButtons.Controls.AddRange([firewall, share]);
        TableLayoutPanel build = MakeTable();
        AddFolderRow(build, "Thư mục build:", _build, FolderKind.Build);
        AddWide(build, _prefetch);
        AddWide(build, _autoInstall);
        AddWide(build, buildButtons);

        TableLayoutPanel adb = MakeTable();
        AddRow(adb, "Đường dẫn adb.exe:", _adb, MakeButton("Chọn...", OnBrowseAdbClick), MakeButton("Tự dò", OnDetectAdbClick));

        TableLayoutPanel general = MakeTable();
        AddWide(general, _startup);

        Button close = new Button { Text = "Đóng", AutoSize = true, Height = 32, Anchor = AnchorStyles.Right, DialogResult = DialogResult.Cancel };
        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(12) };
        table.Controls.Add(MakeGroup("Nơi lưu trên máy tính", save));
        table.Controls.Add(MakeGroup("Bản build mới", build));
        table.Controls.Add(MakeGroup("ADB", adb));
        table.Controls.Add(MakeGroup("Chung", general));
        table.Controls.Add(_status);
        table.Controls.Add(close);
        Controls.Add(table);
        CancelButton = close;
        ActiveControl = close;

        _tips.SetToolTip(_prefetch, $"Mỗi phút kiểm tra thư mục build; có APK mới thì copy sẵn về\n{ApkCache.Dir}\n(giữ {ApkCache.KeepCount} bản mới nhất)");
        _tips.SetToolTip(_autoInstall, "Bản build mới copy về xong → tự cài lên các máy đang tick ở cột \"Cài\".\n" +
                                       "Làm theo ô \"Gỡ bản cũ trước khi cài\": có tick thì tự gỡ app (XOÁ dữ liệu) rồi cài, không hỏi lại;\n" +
                                       "không tick thì cài đè, giữ dữ liệu. Cài xong mỗi máy có thông báo Windows ở góc màn hình.");
        _tips.SetToolTip(firewall, "Cho phép Windows Firewall nhận UDP từ máy build (publish-build.sh).\nChỉ cần làm 1 lần mỗi máy, cần quyền Admin.");
        _tips.SetToolTip(share, "Bật cấu hình Windows để mở thư mục build chia sẻ (vd. \\\\192.168.1.144\\BuildSharing) không cần mật khẩu.");

        _adb.Text = _data.AdbPath;
        ShowValues();
        ShowStatus("Đổi mục nào được lưu ngay mục đó.", Color.Gray);
        _prefetch.Click += OnPrefetchClick;
        _autoInstall.Click += OnAutoInstallClick;
        _startup.Click += OnStartupClick;
        _adb.TextChanged += OnAdbChanged;
        Activated += OnFormActivated;
    }

    // ---------- Bố cục ----------

    private static TextBox MakePathBox() =>
        new TextBox { Dock = DockStyle.Fill, ReadOnly = true, BackColor = SystemColors.Window, Margin = new Padding(3, 5, 3, 3) };

    private static Button MakeButton(string text, EventHandler onClick)
    {
        Button button = new Button { Text = text, AutoSize = true, Height = 30 };
        button.Click += onClick;
        return button;
    }

    private TableLayoutPanel MakeTable()
    {
        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(160)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(370)));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        return table;
    }

    private static GroupBox MakeGroup(string title, Control content)
    {
        GroupBox group = new GroupBox { Text = title, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 6) };
        group.Controls.Add(content);
        return group;
    }

    private static void AddRow(TableLayoutPanel table, string label, Control box, Button first, Button second)
    {
        int row = table.RowCount++;
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 3) }, 0, row);
        table.Controls.Add(box, 1, row);
        table.Controls.Add(first, 2, row);
        table.Controls.Add(second, 3, row);
    }

    private void AddFolderRow(TableLayoutPanel table, string label, TextBox box, FolderKind kind)
    {
        Button change = MakeButton("Đổi...", OnChangeFolderClick);
        Button open = MakeButton("Mở", OnOpenFolderClick);
        change.Tag = kind;
        open.Tag = kind;
        AddRow(table, label, box, change, open);
    }

    private static void AddWide(TableLayoutPanel table, Control control)
    {
        table.Controls.Add(control, 0, table.RowCount++);
        table.SetColumnSpan(control, 4);
    }

    // ---------- Thư mục ----------

    private string PathOf(FolderKind kind)
    {
        string path;
        if (kind == FolderKind.Screenshots)
            path = SaveFolders.Screenshots(_data);
        else if (kind == FolderKind.Videos)
            path = SaveFolders.Videos(_data);
        else if (kind == FolderKind.PhoneFiles)
            path = SaveFolders.PhoneFiles(_data);
        else
            path = _data.BuildFolder;
        return path;
    }

    private void OnChangeFolderClick(object? sender, EventArgs e)
    {
        FolderKind kind = (FolderKind)((Button)sender!).Tag!;
        string current = PathOf(kind);
        using FolderBrowserDialog dlg = new FolderBrowserDialog { Description = "Chọn thư mục", UseDescriptionForTitle = true };
        if (Directory.Exists(current))   // ổ chia sẻ đang mất mạng mà vẫn đặt thì hộp chọn báo lỗi
            dlg.InitialDirectory = current;
        if (dlg.ShowDialog(this) == DialogResult.OK)
            SetFolder(kind, dlg.SelectedPath);
    }

    private void SetFolder(FolderKind kind, string path)
    {
        if (kind != FolderKind.Build && !SaveFolders.CanWrite(path))
            ShowStatus($"Không ghi được vào {path}, chọn thư mục khác.", Red);
        else
        {
            if (kind == FolderKind.Screenshots)
                _data.ScreenshotSaveDir = path;
            else if (kind == FolderKind.Videos)
                _data.VideoSaveDir = path;
            else if (kind == FolderKind.PhoneFiles)
                _data.PhoneSaveDir = path;
            else
                _main.SetBuildFolder(path);
            _main.SaveData();
            ShowValues();
            ShowStatus("Đã lưu.", Green);
        }
    }

    private void OnOpenFolderClick(object? sender, EventArgs e)
    {
        FolderKind kind = (FolderKind)((Button)sender!).Tag!;
        string path = PathOf(kind);
        if (path.Length == 0)
            ShowStatus("Chưa chọn thư mục build.", Red);
        else
        {
            try
            {
                if (kind != FolderKind.Build)
                    Directory.CreateDirectory(path);
                Process.Start("explorer.exe", $"\"{path}\"");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowStatus($"Không mở được {path}: {ex.Message}", Red);
            }
        }
    }

    // ---------- Bản build mới ----------

    private async void OnPrefetchClick(object? sender, EventArgs e)
    {
        bool enabled = _prefetch.Checked;
        _autoInstall.Enabled = enabled;
        ShowStatus("Đã lưu.", Green);
        await _main.SetAutoPrefetchAsync(enabled);
    }

    private void OnAutoInstallClick(object? sender, EventArgs e)
    {
        _main.SetAutoInstall(_autoInstall.Checked);
        ShowStatus("Đã lưu.", Green);
    }

    private void OnShareClick(object? sender, EventArgs e)
    {
        using SmbSetupForm dlg = new SmbSetupForm(false, _main.SaveData, Icon);
        dlg.ShowDialog(this);
    }

    /// <summary>Thêm luật Windows Firewall cho cổng UDP (cần quyền Admin, Windows sẽ hỏi UAC).</summary>
    private void OnFirewallClick(object? sender, EventArgs e)
    {
        int port = _data.NotifyPort;
        string rule = $"APK Installer (UDP {port})";
        string question = $"Mở cổng UDP {port} trong Windows Firewall để nhận tín hiệu build mới từ máy build?\n\nWindows sẽ hỏi quyền Administrator.";
        if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            try
            {
                string args = $"/c netsh advfirewall firewall delete rule name=\"{rule}\" >nul & " +
                              $"netsh advfirewall firewall add rule name=\"{rule}\" dir=in action=allow protocol=UDP localport={port}";
                using Process? p = Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                p?.WaitForExit(15000);
                if (p?.ExitCode == 0)
                    ShowStatus($"Đã mở cổng UDP {port} trong Windows Firewall.", Green);
                else
                    ShowStatus($"Không mở được cổng UDP {port} (mã lỗi {p?.ExitCode}).", Red);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowStatus("Đã huỷ (không cấp quyền Administrator).", Red);
            }
        }
    }

    // ---------- ADB, chung ----------

    private void OnAdbChanged(object? sender, EventArgs e)
    {
        _main.SetAdbPath(_adb.Text);
        ShowAdbState();
    }

    private void OnBrowseAdbClick(object? sender, EventArgs e)
    {
        using OpenFileDialog dlg = new OpenFileDialog { Title = "Chọn adb.exe", Filter = "adb.exe|adb.exe|Tất cả|*.*" };
        if (File.Exists(Adb.AdbPath))
            dlg.InitialDirectory = Path.GetDirectoryName(Adb.AdbPath);
        if (dlg.ShowDialog(this) == DialogResult.OK)
            _adb.Text = dlg.FileName;
    }

    private void OnDetectAdbClick(object? sender, EventArgs e)
    {
        string? found = Adb.DetectAdb();
        if (found == null)
            ShowStatus("Không tìm thấy adb.exe trong Android SDK / Unity / PATH.", Red);
        else
        {
            _adb.Text = found;
            ShowStatus($"Đã tìm thấy {found}", Green);
        }
    }

    private void ShowAdbState()
    {
        if (Adb.IsValid)
        {
            _adb.BackColor = SystemColors.Window;
            ShowStatus("Đã lưu.", Green);
        }
        else
        {
            _adb.BackColor = Color.FromArgb(255, 235, 238);
            ShowStatus("Không có adb.exe ở đường dẫn này.", Red);
        }
    }

    private void OnStartupClick(object? sender, EventArgs e)
    {
        bool wanted = _startup.Checked;
        _main.ToggleStartup();
        _startup.Checked = Startup.IsEnabled;
        if (Startup.IsEnabled == wanted)
            ShowStatus("Đã lưu.", Green);
        else
            ShowStatus("Không đổi được khởi động cùng Windows, lý do ở phần Nhật ký.", Red);
    }

    // ---------- Hiển thị ----------

    // Menu ở khay hệ thống cũng đổi được tự cài và khởi động cùng Windows trong lúc cửa sổ này đang mở
    private void OnFormActivated(object? sender, EventArgs e) => ShowValues();

    private void ShowValues()
    {
        _screenshots.Text = PathOf(FolderKind.Screenshots);
        _videos.Text = PathOf(FolderKind.Videos);
        _phoneFiles.Text = PathOf(FolderKind.PhoneFiles);
        _build.Text = _data.BuildFolder.Length > 0 ? _data.BuildFolder : "(chưa chọn)";
        _prefetch.Checked = _data.AutoPrefetch;
        _autoInstall.Checked = _data.AutoInstall;
        _autoInstall.Enabled = _data.AutoPrefetch;
        _startup.Checked = Startup.IsEnabled;
    }

    private void ShowStatus(string text, Color color)
    {
        _status.Text = text;
        _status.ForeColor = color;
    }
}
