using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ApkInstaller;

public sealed class MainForm : Form
{
    private readonly AppData _data = AppData.Load();

    private readonly DataGridView _deviceGrid = MakeGrid();
    private readonly DataGridView _apkGrid = MakeGrid();
    private readonly RichTextBox _logBox = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White,
        Font = new Font("Consolas", 9f), DetectUrls = false, HideSelection = false,
    };
    private readonly CheckBox _optDowngrade = new() { Text = "Cho phép hạ version (-d)", AutoSize = true, Margin = new Padding(12, 10, 3, 3) };
    private readonly CheckBox _optGrant = new() { Text = "Tự cấp quyền (-g)", AutoSize = true, Margin = new Padding(6, 10, 3, 3) };
    private readonly CheckBox _optLaunch = new() { Text = "Mở app sau khi cài", AutoSize = true, Margin = new Padding(6, 10, 3, 3) };
    private readonly CheckBox _optClean = new()
    {
        Text = "Gỡ bản cũ trước khi cài (xoá dữ liệu)", AutoSize = true, Margin = new Padding(6, 10, 3, 3),
        ForeColor = Color.FromArgb(198, 40, 40),
    };
    private readonly Button _installButton = new()
    {
        Text = "CÀI ĐẶT", Width = 150, Height = 38, BackColor = Color.FromArgb(46, 125, 50), ForeColor = Color.White,
        FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Margin = new Padding(3),
    };
    private Button _latestButton = null!;
    private readonly Label _autoStatus = new() { AutoSize = true, Margin = new Padding(4, 7, 4, 0) };
    private readonly Label _copyStatus = new() { AutoSize = true, ForeColor = Color.FromArgb(21, 101, 192), Margin = new Padding(4, 7, 4, 0) };
    private readonly System.Windows.Forms.Timer _prefetchTimer = new() { Interval = 60_000 };
    private readonly System.Windows.Forms.Timer _latestJsonTimer = new() { Interval = 15_000 };
    private UdpBuildListener? _udp;
    private NotifyIcon _tray = null!;
    private readonly HashSet<string> _noticeKeys = [];     // tín hiệu build đã/đang xử lý
    private readonly HashSet<string> _verifiedKeys = [];   // bản đã kiểm tra sha256
    private string? _lastLatestJsonKey;
    private bool _checkingLatestJson;
    private Task<string?>? _copyTask;
    private string? _copyKey;
    private bool _prefetching;
    private readonly HashSet<string> _installingPaths = new(StringComparer.OrdinalIgnoreCase);   // không xoá file đang cài
    private readonly ToolTip _tips = new();
    private readonly SplitContainer _topSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Vertical };
    private readonly SplitContainer _mainSplit = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 4000 };

    private List<AdbDevice> _online = [];
    private readonly Dictionary<string, string> _debugPackages = new();   // adb serial → game đang bật Firebase DebugView, rỗng = đang tắt
    private readonly HashSet<string> _checkedUnsaved = [];   // thiết bị chưa lưu được tick (theo adb serial)
    private bool _refreshingDevices, _refreshingApks, _suppressGridEvents;

    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);
    private static readonly Color Blue = Color.FromArgb(21, 101, 192);
    private static readonly Color Gray = Color.FromArgb(120, 120, 120);
    private static readonly Color Orange = Color.FromArgb(230, 81, 0);

    /// <summary>Một dòng trong bảng thiết bị: thiết bị đã lưu (có thể đang offline) hoặc thiết bị đang cắm/kết nối nhưng chưa lưu.</summary>
    private sealed class DeviceRow
    {
        public SavedDevice? Saved;
        public AdbDevice? Online;
        public string Key => Saved != null ? "s:" + Saved.Id : "u:" + Online!.Serial;
        public string Name => Saved is { Name.Length: > 0 } ? Saved.Name
            : Online is { Model.Length: > 0 } ? Online.Model : Online?.Serial ?? Saved?.Address ?? "?";
        public bool IsReady => Online?.IsReady == true;
    }

    private readonly bool _startHidden;
    private bool _exiting;

    public MainForm(bool startHidden = false)
    {
        _startHidden = startHidden;
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Text = $"APK Installer v{version?.Major}.{version?.Minor}";
        Font = new Font("Segoe UI", 9f);
        Size = new Size(1250, 780);
        MinimumSize = new Size(950, 580);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;
        Icon = LoadAppIcon(null) ?? SystemIcons.Application;

        // Icon khay hệ thống: tool chạy ngầm ở đây (bấm X / thu nhỏ = ẩn xuống khay) + hiện thông báo Windows
        _tray = new NotifyIcon
        {
            Icon = LoadAppIcon(SystemInformation.SmallIconSize) ?? Icon, Text = "APK Installer", Visible = true,
            ContextMenuStrip = BuildTrayMenu(),
        };
        _tray.BalloonTipClicked += (_, _) => RestoreWindow();
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ToggleWindow(); };
        FormClosed += (_, _) =>
        {
            _tray.Visible = false;
            _tray.Dispose();
            _udp?.Dispose();
            // Đóng các cửa sổ Logcat → dừng tiến trình "adb logcat" của chúng (không để chạy mồ côi)
            foreach (var f in Application.OpenForms.OfType<LogcatForm>().ToList()) f.Close();
        };

        BuildLayout();
        WireEvents();
    }

    // ===================== Layout =====================

    private static DataGridView MakeGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BackgroundColor = Color.White,
            BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            EditMode = DataGridViewEditMode.EditOnEnter,
        };
        g.RowTemplate.Height = 26;
        return g;
    }

    private static DataGridViewTextBoxColumn TextCol(string header, float weight, string? format = null) => new()
    {
        HeaderText = header, FillWeight = weight, ReadOnly = true,
        DefaultCellStyle = format == null ? new DataGridViewCellStyle() : new DataGridViewCellStyle { Format = format },
    };

    private Button MakeButton(string text, Func<Task> onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Height = 28, Margin = new Padding(0, 0, 4, 4) };
        b.Click += async (_, _) => await Guard(onClick);
        return b;
    }

    private static TableLayoutPanel MakeButtonGroups()
    {
        TableLayoutPanel groups = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 2, 0, 2) };
        groups.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        groups.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return groups;
    }

    /// <summary>Một nhóm = một hàng: tên nhóm bên trái, các nút bên phải (hẹp quá thì xuống dòng trong nhóm).</summary>
    /// <returns>Tên nhóm và hàng nút, để ẩn / hiện được cả nhóm.</returns>
    private static Control[] AddButtonGroup(TableLayoutPanel groups, string name, Control[] controls)
    {
        int row = groups.RowCount++;
        groups.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        buttons.Controls.AddRange(controls);
        Label title = new Label { Text = name, AutoSize = true, ForeColor = Gray, Margin = new Padding(0, 6, 8, 0) };
        groups.Controls.Add(title, 0, row);
        groups.Controls.Add(buttons, 1, row);
        return [title, buttons];
    }

    /// <summary>Nhóm đóng mở được: bấm tab thì hiện / ẩn hàng nút của nhóm; nhóm nào đang mở được nhớ cho lần sau.</summary>
    private void AddTabGroup(TableLayoutPanel groups, FlowLayoutPanel tabs, string id, string name, Control[] controls)
    {
        CheckBox tab = new CheckBox
        {
            Name = id, Tag = AddButtonGroup(groups, name, controls), Checked = _data.OpenButtonGroups.Contains(id),
            Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, AutoSize = true, Margin = new Padding(0, 0, 4, 6),
        };
        tab.FlatAppearance.BorderColor = Color.Silver;
        tab.FlatAppearance.CheckedBackColor = Color.FromArgb(214, 232, 250);
        string buttonNames = "";
        foreach (Control control in controls)
            buttonNames += control.Text + "\n";
        _tips.SetToolTip(tab, buttonNames.TrimEnd());
        ShowGroup(tab);
        tab.CheckedChanged += OnGroupTabChanged;
        tabs.Controls.Add(tab);
    }

    private static void ShowGroup(CheckBox tab)
    {
        Control[] group = (Control[])tab.Tag!;
        foreach (Control control in group)
            control.Visible = tab.Checked;
        tab.Text = (tab.Checked ? "▾ " : "▸ ") + group[0].Text;
    }

    private void OnGroupTabChanged(object? sender, EventArgs e)
    {
        CheckBox tab = (CheckBox)sender!;
        ShowGroup(tab);
        _data.OpenButtonGroups.Remove(tab.Name);
        if (tab.Checked)
            _data.OpenButtonGroups.Add(tab.Name);
        SaveData();
    }

    private ToolStripMenuItem MenuItem(string text, Func<Task> onClick)
    {
        var m = new ToolStripMenuItem(text);
        m.Click += async (_, _) => await Guard(onClick);
        return m;
    }

    private async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log("Lỗi: " + ex.Message, Red); }
    }

    private void BuildLayout()
    {
        // --- Thanh trên ---
        FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        Button settings = MakeButton("⚙ Cài đặt...", ShowSettingsAsync);
        _tips.SetToolTip(settings, "Nơi lưu ảnh, video; thư mục build, tự copy / tự cài bản mới; adb.exe; khởi động cùng Windows.");
        top.Controls.Add(settings);
        top.Controls.Add(MakeButton("Khởi động lại ADB", RestartAdbAsync));
        Button guide = MakeButton("? Hướng dẫn", ShowGuideAsync);
        _tips.SetToolTip(guide, "Mở hướng dẫn dùng tool. Vừa đọc vừa làm theo được.");

        TableLayoutPanel header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(8, 8, 8, 0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(top, 0, 0);
        header.Controls.Add(guide, 1, 0);

        // --- Thiết bị ---
        _deviceGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Cài", FillWeight = 12, MinimumWidth = 36 });
        _deviceGrid.Columns.Add(TextCol("Tên", 50));
        _deviceGrid.Columns.Add(TextCol("Địa chỉ", 50));
        _deviceGrid.Columns.Add(TextCol("Trạng thái", 45));
        _deviceGrid.Columns.Add(TextCol("DebugView", 40));
        _deviceGrid.ContextMenuStrip = new ContextMenuStrip();
        _deviceGrid.ContextMenuStrip.Items.AddRange(
        [
            MenuItem("Thông tin máy...", ShowDeviceInfoAsync),
            MenuItem("Xem Logcat...", ShowLogcatAsync),
            MenuItem("Tỉ lệ màn hình...", ShowScreenSizeAsync),
            MenuItem("Chụp màn hình", CaptureSelectedAsync),
            MenuItem("Chụp tất cả máy đã tick", CaptureCheckedAsync),
            MenuItem("Quay video...", ShowScreenRecordAsync),
            MenuItem("Đo hiệu năng...", ShowPerfAsync),
            MenuItem("File trên máy...", ShowPhoneFilesAsync),
            MenuItem("Bật Firebase DebugView...", EnableDebugViewAsync),
            MenuItem("Tắt Firebase DebugView", DisableDebugViewAsync),
            new ToolStripSeparator(),
            MenuItem("Kết nối", ConnectSelectedAsync),
            MenuItem("Ngắt kết nối", DisconnectSelectedAsync),
            MenuItem("Lưu / Sửa...", EditDeviceAsync),
            MenuItem("Wi-Fi cổng cố định 5555 (đang cắm USB)", TcpipAsync),
            new ToolStripSeparator(),
            MenuItem("Xoá khỏi danh sách", RemoveDeviceAsync),
        ]);

        Button capture = MakeButton("Chụp màn hình", CaptureSelectedAsync);
        _tips.SetToolTip(capture, "Chụp máy đang chọn: ảnh được copy sẵn để dán, và lưu vào thư mục chọn trong ⚙ Cài đặt.\nChụp nhiều máy cùng lúc: chuột phải vào bảng → Chụp tất cả máy đã tick.");

        Button debugOn = MakeButton("Bật DebugView...", EnableDebugViewAsync);
        _tips.SetToolTip(debugOn, "Bật Firebase DebugView trên máy đang chọn: chọn game trong danh sách package bạn tự nhập.\nGame sẽ bị tắt rồi mở lại. Bật xong rút dây được; khởi động lại điện thoại thì phải bật lại.");
        Button debugOff = MakeButton("Tắt DebugView", DisableDebugViewAsync);
        _tips.SetToolTip(debugOff, "Tắt Firebase DebugView trên máy đang chọn, để event lại tính vào báo cáo Analytics.\nGame đang mở thì bị tắt rồi mở lại.");

        TableLayoutPanel devButtons = MakeButtonGroups();
        FlowLayoutPanel tabs = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0) };
        devButtons.Controls.Add(tabs, 0, devButtons.RowCount++);
        devButtons.SetColumnSpan(tabs, 2);
        devButtons.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        AddTabGroup(devButtons, tabs, "connect", "Kết nối",
        [
            MakeButton("Ghép nối mới...", PairAsync),
            MakeButton("Kết nối", ConnectSelectedAsync),
            MakeButton("Kết nối tất cả", ConnectAllAsync),
            MakeButton("Ngắt", DisconnectSelectedAsync),
            MakeButton("Wi-Fi cổng cố định (USB)", TcpipAsync),
        ]);
        AddTabGroup(devButtons, tabs, "screen", "Màn hình",
        [
            capture,
            MakeButton("Quay video...", ShowScreenRecordAsync),
            MakeButton("Tỉ lệ màn hình...", ShowScreenSizeAsync),
        ]);
        AddTabGroup(devButtons, tabs, "game", "Kiểm tra game",
        [
            MakeButton("Logcat...", ShowLogcatAsync),
            MakeButton("Đo hiệu năng...", ShowPerfAsync),
            debugOn,
            debugOff,
            MakeButton("File trên máy...", ShowPhoneFilesAsync),
        ]);
        AddTabGroup(devButtons, tabs, "list", "Danh sách máy",
        [
            MakeButton("Thông tin máy...", ShowDeviceInfoAsync),
            MakeButton("Thêm thủ công...", AddDeviceAsync),
            MakeButton("Sửa...", EditDeviceAsync),
            MakeButton("Xoá", RemoveDeviceAsync),
            MakeButton("Tạo bộ cài...", CreateSetupAsync),
        ]);
        var devGroup = new GroupBox { Text = "Thiết bị  (tick cột \"Cài\" để chọn máy sẽ cài; double-click = xem thông tin máy)", Dock = DockStyle.Fill, Padding = new Padding(6) };
        devGroup.Controls.Add(_deviceGrid);
        devGroup.Controls.Add(devButtons);

        // --- APK ---
        _apkGrid.Columns.Add(TextCol("File APK", 60));
        _apkGrid.Columns.Add(TextCol("App", 35));
        _apkGrid.Columns.Add(TextCol("Package", 50));
        _apkGrid.Columns.Add(TextCol("Version", 30));
        _apkGrid.Columns.Add(TextCol("Dung lượng", 25));
        _apkGrid.Columns.Add(TextCol("Sửa lúc", 32, "dd/MM HH:mm"));
        _apkGrid.Columns[4].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _apkGrid.MultiSelect = true;
        _apkGrid.ShowCellToolTips = true;
        _apkGrid.ContextMenuStrip = new ContextMenuStrip();
        _apkGrid.ContextMenuStrip.Items.AddRange(
        [
            MenuItem("Cài lên thiết bị đã tick", InstallAsync),
            MenuItem("Mở thư mục chứa file", OpenApkFolderAsync),
            MenuItem("Copy đường dẫn", CopyApkPathAsync),
            new ToolStripSeparator(),
            MenuItem("Xoá khỏi danh sách", RemoveApksAsync),
        ]);

        _latestButton = MakeButton("⟳ Lấy APK mới nhất", GetLatestApkAsync);
        _latestButton.Name = "latestButton";
        _latestButton.Font = new Font(Font, FontStyle.Bold);
        _latestButton.ForeColor = Blue;
        UpdateLatestTooltip();

        TableLayoutPanel apkButtons = MakeButtonGroups();
        AddButtonGroup(apkButtons, "Lấy APK",
        [
            _latestButton,
            MakeButton("Thêm APK...", AddApkFilesAsync),
            MakeButton("Thêm thư mục...", AddApkFolderAsync),
            _autoStatus,
        ]);
        AddButtonGroup(apkButtons, "Danh sách APK",
        [
            MakeButton("Mở thư mục", OpenApkFolderAsync),
            MakeButton("Làm mới", RefreshApkGridAsync),
            MakeButton("Xoá khỏi DS", RemoveApksAsync),
            _copyStatus,
        ]);
        _tips.SetToolTip(_autoStatus, "Đổi trong ⚙ Cài đặt → Bản build mới.");
        var apkGroup = new GroupBox { Text = "APK  (kéo thả file / thư mục vào đây; double-click = cài)", Dock = DockStyle.Fill, Padding = new Padding(6) };
        apkGroup.Controls.Add(_apkGrid);
        apkGroup.Controls.Add(apkButtons);

        _topSplit.Panel1.Controls.Add(devGroup);
        _topSplit.Panel2.Controls.Add(apkGroup);

        // --- Thanh cài đặt ---
        _installButton.FlatAppearance.BorderSize = 0;
        _installButton.Click += async (_, _) => await Guard(InstallAsync);
        var installBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 4, 6, 4) };
        installBar.Controls.Add(_installButton);
        installBar.Controls.Add(_optDowngrade);
        installBar.Controls.Add(_optGrant);
        installBar.Controls.Add(_optLaunch);
        installBar.Controls.Add(_optClean);
        var sep = new Label { AutoSize = false, Width = 1, Height = 30, BackColor = Color.Silver, Margin = new Padding(14, 5, 10, 0) };
        installBar.Controls.Add(sep);
        var clearButton = MakeButton("Xoá data", ClearDataAsync);
        clearButton.ForeColor = Red;
        _tips.SetToolTip(clearButton, "Tắt app → xoá toàn bộ dữ liệu (như mới cài, không gỡ app) → mở lại app\ntrên các máy đã tick");
        foreach (var b in new[] { MakeButton("Mở app", LaunchAsync), clearButton, MakeButton("Gỡ app", UninstallAsync) })
        {
            b.Margin = new Padding(0, 6, 4, 0);
            installBar.Controls.Add(b);
        }

        _mainSplit.Panel1.Controls.Add(_topSplit);
        _mainSplit.Panel1.Controls.Add(installBar);

        // --- Nhật ký ---
        _logBox.ContextMenuStrip = new ContextMenuStrip();
        _logBox.ContextMenuStrip.Items.Add("Copy", null, (_, _) => { if (_logBox.SelectionLength > 0) _logBox.Copy(); });
        _logBox.ContextMenuStrip.Items.Add("Xoá nhật ký", null, (_, _) => _logBox.Clear());
        var logGroup = new GroupBox { Text = "Nhật ký", Dock = DockStyle.Fill, Padding = new Padding(6) };
        logGroup.Controls.Add(_logBox);
        _mainSplit.Panel2.Controls.Add(logGroup);

        Controls.Add(_mainSplit);
        Controls.Add(header);
    }

    private void WireEvents()
    {
        Load += async (_, _) => await Guard(OnLoadAsync);
        Activated += async (_, _) => await Guard(RefreshApkGridAsync);   // quay lại từ Unity → cập nhật APK vừa build
        FormClosing += (_, e) =>
        {
            // Bấm X → ẩn xuống khay, tool vẫn nghe bản build mới. Thoát thật: chuột phải icon khay → Thoát.
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            SaveData();
        };
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized && Visible) HideToTray(); };
        Shown += (_, _) =>
        {
            if (!_startHidden) { BeginInvoke(async () => await Guard(FirstRunAsync)); return; }
            Hide();   // khởi động cùng Windows (--tray): chạy ngầm luôn, không hiện cửa sổ
            Opacity = 1;
        };
        if (_startHidden) Opacity = 0;   // tránh nháy cửa sổ trước khi ẩn
        _timer.Tick += async (_, _) => await Guard(RefreshDevicesAsync);
        Activated += OnFormActivated;
        _prefetchTimer.Tick += async (_, _) => await Guard(PrefetchAsync);
        _toastTimer.Tick += (_, _) => FlushInstallToasts();

        _optDowngrade.CheckedChanged += (_, _) => { _data.OptDowngrade = _optDowngrade.Checked; SaveData(); };
        _optGrant.CheckedChanged += (_, _) => { _data.OptGrant = _optGrant.Checked; SaveData(); };
        _optLaunch.CheckedChanged += (_, _) => { _data.OptLaunch = _optLaunch.Checked; SaveData(); };
        _optClean.CheckedChanged += (_, _) => { _data.OptClean = _optClean.Checked; SaveData(); };

        // Tick checkbox có hiệu lực ngay, không phải đợi rời ô
        _deviceGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_deviceGrid.IsCurrentCellDirty && _deviceGrid.CurrentCell?.ColumnIndex == 0)
                _deviceGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _deviceGrid.CellValueChanged += (_, e) =>
        {
            if (_suppressGridEvents || e.RowIndex < 0 || e.ColumnIndex != 0) return;
            var gr = _deviceGrid.Rows[e.RowIndex];
            SetChecked((DeviceRow)gr.Tag!, gr.Cells[0].Value is true);
        };
        _deviceGrid.CellDoubleClick += async (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex > 0) await Guard(ShowDeviceInfoAsync);
        };
        _deviceGrid.CellMouseDown += (_, e) => SelectOnRightClick(_deviceGrid, e);
        _deviceGrid.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Delete) await Guard(RemoveDeviceAsync); };

        _apkGrid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0) await Guard(InstallAsync); };
        _apkGrid.CellMouseDown += (_, e) => SelectOnRightClick(_apkGrid, e);
        _apkGrid.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Delete) await Guard(RemoveApksAsync); };
        _apkGrid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 4 && e.Value is long size)
            {
                e.Value = FormatSize(size);
                e.FormattingApplied = true;
            }
        };

        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) await Guard(() => AddApkPathsAsync(paths));
        };
    }

    private static void SelectOnRightClick(DataGridView grid, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
        var row = grid.Rows[e.RowIndex];
        if (row.Selected) return;
        grid.ClearSelection();
        row.Selected = true;
        grid.CurrentCell = row.Cells[Math.Max(1, e.ColumnIndex)];
    }

    private async Task OnLoadAsync()
    {
        _topSplit.SplitterDistance = (int)(_topSplit.Width * 0.5);
        _mainSplit.SplitterDistance = Math.Max(250, _mainSplit.Height - 200);

        _optDowngrade.Checked = _data.OptDowngrade;
        _optGrant.Checked = _data.OptGrant;
        _optLaunch.Checked = _data.OptLaunch;
        _optClean.Checked = _data.OptClean;

        var adb = File.Exists(_data.AdbPath) ? _data.AdbPath : Adb.DetectAdb() ?? _data.AdbPath;
        SetAdbPath(adb);

        ImportBundledDevices();
        RebuildDeviceGrid([]);
        await RefreshApkGridAsync();

        if (!Adb.IsValid)
        {
            Log("Chưa tìm thấy adb.exe. Mở ⚙ Cài đặt để trỏ tới platform-tools\\adb.exe " +
                "(Unity: ...\\Editor\\Data\\PlaybackEngines\\AndroidPlayer\\SDK\\platform-tools).", Orange);
        }
        else
        {
            Log($"ADB: {Adb.AdbPath}", Gray);
            if (Adb.FindAapt() == null)
                Log("Không thấy aapt (build-tools) → không đọc được package/version của APK; vẫn cài được.", Orange);
            await Adb.RunAsync(["start-server"], timeoutMs: 20000);
        }
        if (_data.Devices.Count == 0)
            Log("Bắt đầu: bật Wireless debugging trên điện thoại → bấm \"Ghép nối mới...\" ở nhóm Kết nối (chỉ cần làm 1 lần mỗi máy).", Blue);

        await RefreshDevicesAsync();
        _timer.Start();

        UpdateAutoStatus();
        StartBuildSignals();
        if (_data.AutoPrefetch)
            _ = Guard(PrefetchAsync);   // kiểm tra bản mới ngay, không chờ copy xong
        _prefetchTimer.Start();
        await CheckLatestJsonAsync();
    }

    // ===================== Log / tiện ích =====================

    private void Log(string message, Color? color = null)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => Log(message, color));
            return;
        }
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.SelectionLength = 0;
        _logBox.SelectionColor = Gray;
        _logBox.AppendText(DateTime.Now.ToString("HH:mm:ss  "));
        _logBox.SelectionColor = color ?? Color.Black;
        _logBox.AppendText(message + Environment.NewLine);
        _logBox.SelectionColor = Color.Black;
        _logBox.ScrollToCaret();
    }

    private void LogOutput(AdbResult r, string prefix = "")
    {
        foreach (var line in r.Output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            Log($"{prefix}   {line}", Gray);
    }

    internal void SaveData()
    {
        try { _data.Save(); }
        catch (Exception ex) { Log("Không lưu được dữ liệu: " + ex.Message, Red); }
    }

    private bool EnsureAdb()
    {
        if (Adb.IsValid) return true;
        MessageBox.Show(this, "Chưa có đường dẫn adb.exe hợp lệ. Mở ⚙ Cài đặt, bấm \"Tự dò\" hoặc \"Chọn...\".", Text,
            MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private void Info(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    private bool Confirm(string message) =>
        MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{bytes / 1024.0:0} KB",
    };

    // ===================== Cài đặt =====================

    private Task ShowSettingsAsync()
    {
        SettingsForm? open = Application.OpenForms.OfType<SettingsForm>().FirstOrDefault();
        if (open != null)
            open.Activate();   // mở từ khay hệ thống khi cửa sổ Cài đặt đang mở sẵn
        else
        {
            using SettingsForm dlg = new SettingsForm(this, _data);
            dlg.ShowDialog(this);
        }
        return Task.CompletedTask;
    }

    internal void SetAdbPath(string path)
    {
        Adb.AdbPath = path.Trim().Trim('"');
        _data.AdbPath = Adb.AdbPath;
        SaveData();
    }

    internal void SetBuildFolder(string path)
    {
        _data.BuildFolder = path;
        SaveData();
        UpdateLatestTooltip();
        UpdateAutoStatus();
        Log($"Thư mục build: {_data.BuildFolder}", Gray);
    }

    internal async Task SetAutoPrefetchAsync(bool enabled)
    {
        _data.AutoPrefetch = enabled;
        SaveData();
        UpdateAutoStatus();
        if (enabled)
            await Guard(PrefetchAsync);
    }

    internal void SetAutoInstall(bool enabled)
    {
        _data.AutoInstall = enabled;
        SaveData();
        UpdateAutoStatus();
    }

    /// <summary>Hai tuỳ chọn này nằm trong Cài đặt nên hiện ở cửa sổ chính là đang bật gì: tự cài có thể xoá dữ liệu trên điện thoại.</summary>
    private void UpdateAutoStatus()
    {
        _autoStatus.ForeColor = Gray;
        if (_data.BuildFolder.Length == 0)
            _autoStatus.Text = "Chưa chọn thư mục build";
        else if (!_data.AutoPrefetch)
            _autoStatus.Text = "Không tự lấy bản mới";
        else if (!_data.AutoInstall)
            _autoStatus.Text = "Tự copy bản mới về máy";
        else
        {
            _autoStatus.Text = "● Tự cài bản mới (máy đã tick)";
            _autoStatus.ForeColor = Green;
        }
    }

    private async Task RestartAdbAsync()
    {
        if (!EnsureAdb()) return;
        Log("Khởi động lại ADB server...");
        _timer.Stop();
        try
        {
            LogOutput(await Adb.RunAsync(["kill-server"], timeoutMs: 15000));
            LogOutput(await Adb.RunAsync(["start-server"], timeoutMs: 20000));
            var v = await Adb.RunAsync(["version"]);
            Log(v.Output.Split('\n').FirstOrDefault()?.Trim() ?? "", Gray);
        }
        finally { _timer.Start(); }
        await RefreshDevicesAsync();
    }

    // ===================== Bảng thiết bị =====================

    private static List<AdbDevice> MatchesOf(SavedDevice d, List<AdbDevice> online) =>
        online.Where(x =>
                x.Serial == d.Address
                || (d.Serial.Length > 0 && (x.Serial == d.Serial || x.Serial.StartsWith($"adb-{d.Serial}-")))
                || (d.Host.Length > 0 && x.Serial.StartsWith(d.Host + ":")))
            .OrderByDescending(x => x.IsReady)
            .ThenByDescending(x => x.Serial == d.Address)
            .ToList();

    private List<DeviceRow> BuildDeviceRows(List<AdbDevice> online)
    {
        var rows = new List<DeviceRow>();
        var used = new HashSet<string>();
        foreach (var d in _data.Devices)
        {
            var matches = MatchesOf(d, online);
            foreach (var m in matches) used.Add(m.Serial);
            rows.Add(new DeviceRow { Saved = d, Online = matches.FirstOrDefault() });
        }
        // adb liệt kê cùng một máy Wi-Fi 2 lần (ip:port và tên mDNS adb-...._adb-tls-connect._tcp) → chỉ hiện 1 dòng
        var unsaved = online.Where(x => !used.Contains(x.Serial)).ToList();
        unsaved.RemoveAll(x => x.Serial.Contains("._adb-tls-connect")
                               && unsaved.Any(y => y.Serial.Contains(':') && y.Model == x.Model && y.State == x.State));
        rows.AddRange(unsaved.Select(x => new DeviceRow { Online = x }));
        return rows;
    }

    private void RebuildDeviceGrid(List<AdbDevice> online)
    {
        var rows = BuildDeviceRows(online);
        var current = _deviceGrid.Rows.Cast<DataGridViewRow>().Select(r => ((DeviceRow)r.Tag!).Key).ToList();
        _suppressGridEvents = true;
        try
        {
            if (rows.Select(r => r.Key).SequenceEqual(current))
            {
                for (var i = 0; i < rows.Count; i++) FillDeviceRow(_deviceGrid.Rows[i], rows[i], false);
                return;
            }

            var selected = SelectedDeviceRow()?.Key;
            _deviceGrid.Rows.Clear();
            foreach (var r in rows)
            {
                var gr = _deviceGrid.Rows[_deviceGrid.Rows.Add()];
                FillDeviceRow(gr, r, true);
            }
            foreach (DataGridViewRow gr in _deviceGrid.Rows)
            {
                if (((DeviceRow)gr.Tag!).Key != selected) continue;
                _deviceGrid.CurrentCell = gr.Cells[1];
                break;
            }
        }
        finally { _suppressGridEvents = false; }
    }

    private void FillDeviceRow(DataGridViewRow gr, DeviceRow r, bool includeCheck)
    {
        gr.Tag = r;
        if (includeCheck) gr.Cells[0].Value = IsChecked(r);
        gr.Cells[1].Value = r.Saved == null ? $"{r.Name}  (chưa lưu)" : r.Name;
        gr.Cells[2].Value = r.Saved?.Address is { Length: > 0 } a ? a : r.Online?.Serial;
        gr.Cells[1].ToolTipText = r.Saved is { Model.Length: > 0 } ? $"{r.Saved.Model}  •  serial {r.Saved.Serial}" : r.Online?.Serial;
        gr.Cells[2].ToolTipText = r.Online != null ? $"adb serial: {r.Online.Serial}" : "";

        var (text, color) = r.Online?.State switch
        {
            "device" => (r.Online.IsWireless ? "● Đã kết nối (Wi-Fi)" : "● Đã kết nối (USB)", Green),
            "unauthorized" => ("Chờ xác nhận trên ĐT", Orange),
            "offline" => ("Offline", Orange),
            null => ("Chưa kết nối", Gray),
            var s => (s, Orange),
        };
        gr.Cells[3].Value = text;
        gr.Cells[3].Style.ForeColor = color;
        gr.Cells[3].Style.SelectionForeColor = Color.White;
        FillDebugCell(gr.Cells[4], r);
        gr.DefaultCellStyle.Font = r.Saved == null ? new Font(Font, FontStyle.Italic) : null;
    }

    /// <summary>Cột DebugView: đang bật cho game nào, đang tắt, hoặc để trống khi máy chưa kết nối.</summary>
    private void FillDebugCell(DataGridViewCell cell, DeviceRow r)
    {
        string text = "";
        string tip = "";
        Color color = Gray;
        if (r.IsReady && _debugPackages.TryGetValue(r.Online!.Serial, out string? package))
        {
            if (package.Length == 0)
                text = "Tắt";
            else
            {
                string game = _data.GameName(package);
                if (game.Length == 0)
                    game = package;
                text = "Bật: " + game;
                tip = "Firebase DebugView đang bật cho " + package;
                color = Green;
            }
        }
        cell.Value = text;
        cell.ToolTipText = tip;
        cell.Style.ForeColor = color;
        cell.Style.SelectionForeColor = Color.White;
    }

    private bool IsChecked(DeviceRow r) =>
        r.Saved != null ? _data.CheckedDeviceIds.Contains(r.Saved.Id) : _checkedUnsaved.Contains(r.Online!.Serial);

    private void SetChecked(DeviceRow r, bool value)
    {
        if (r.Saved != null)
        {
            _data.CheckedDeviceIds.Remove(r.Saved.Id);
            if (value) _data.CheckedDeviceIds.Add(r.Saved.Id);
            SaveData();
        }
        else if (value) _checkedUnsaved.Add(r.Online!.Serial);
        else _checkedUnsaved.Remove(r.Online!.Serial);
    }

    private DeviceRow? SelectedDeviceRow() => _deviceGrid.CurrentRow?.Tag as DeviceRow;

    private List<DeviceRow> CheckedDeviceRows() =>
        _deviceGrid.Rows.Cast<DataGridViewRow>().Select(r => (DeviceRow)r.Tag!).Where(IsChecked).ToList();

    private async Task RefreshDevicesAsync()
    {
        if (_refreshingDevices || !Adb.IsValid) return;
        _refreshingDevices = true;
        try
        {
            _online = await Adb.GetDevicesAsync();
            RebuildDeviceGrid(_online);
        }
        finally { _refreshingDevices = false; }
        await ReadDebugViewAsync(false);
    }

    /// <summary>
    /// Đọc trạng thái DebugView của các máy đang kết nối. Bảng làm mới 4 giây một lần nhưng mỗi máy chỉ đọc một lần lúc vừa kết nối,
    /// để không hỏi điện thoại liên tục khi đang chơi; again = đọc lại hết.
    /// </summary>
    private async Task ReadDebugViewAsync(bool again)
    {
        List<string> ready = new List<string>();
        foreach (AdbDevice device in _online)
        {
            if (device.IsReady)
                ready.Add(device.Serial);
        }

        // Máy vừa mất kết nối có thể là đang khởi động lại (DebugView tự tắt) → quên đi để lần sau đọc lại
        foreach (string serial in _debugPackages.Keys.ToList())
        {
            if (!ready.Contains(serial))
                _debugPackages.Remove(serial);
        }

        List<Task> reads = new List<Task>();
        foreach (string serial in ready)
        {
            if (again || !_debugPackages.ContainsKey(serial))
                reads.Add(ReadDebugViewOfAsync(serial));
        }
        if (reads.Count > 0)
        {
            await Task.WhenAll(reads);
            RebuildDeviceGrid(_online);
        }
    }

    private async Task ReadDebugViewOfAsync(string serial)
    {
        string? package = await FirebaseDebugView.ReadAsync(serial);
        if (package != null)
            _debugPackages[serial] = package;
    }

    private Task RereadDebugViewAsync() => ReadDebugViewAsync(true);

    // Quay lại cửa sổ tool: có thể vừa bật / tắt bằng lệnh adb ở chỗ khác
    private async void OnFormActivated(object? sender, EventArgs e) => await Guard(RereadDebugViewAsync);

    // ===================== Kết nối =====================

    /// <returns>true nếu "adb connect" báo đã kết nối.</returns>
    private async Task<bool> TryConnectAsync(string address)
    {
        Log($"adb connect {address}");
        var r = await Adb.RunAsync(["connect", address], timeoutMs: 15000);
        LogOutput(r);
        return r.Output.Contains("connected to", StringComparison.OrdinalIgnoreCase)
               && !r.Output.Contains("failed", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Đọc serial / model của máy và lưu vào SavedDevice.</summary>
    private async Task FillDeviceInfoAsync(SavedDevice d, string target)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var r = await Adb.RunAsync(["-s", target, "shell", "getprop ro.serialno; getprop ro.product.manufacturer; getprop ro.product.model"], timeoutMs: 10000);
            var lines = r.Output.Split('\n').Select(l => l.Trim()).ToArray();
            if (r.Ok && lines.Length >= 3 && lines[0].Length > 0)
            {
                d.Serial = lines[0];
                var manufacturer = lines[1].Length > 0 ? char.ToUpper(lines[1][0]) + lines[1][1..] : "";
                d.Model = $"{manufacturer} {lines[2]}".Trim();
                if (d.Name.Length == 0) d.Name = d.Model;
                break;
            }
            await Task.Delay(1000);   // vừa connect xong máy có thể còn "offline" vài giây
        }
        d.LastConnected = DateTime.Now;
    }

    /// <summary>
    /// Kết nối thiết bị đã lưu. Thứ tự: đang kết nối sẵn → cổng mới tìm qua mDNS (theo serial/IP) → địa chỉ đã lưu → hỏi người dùng.
    /// </summary>
    /// <returns>adb serial để dùng với "-s", hoặc null nếu không kết nối được.</returns>
    private async Task<string?> ConnectSavedAsync(SavedDevice d, bool interactive)
    {
        _online = await Adb.GetDevicesAsync();
        var already = MatchesOf(d, _online).FirstOrDefault(x => x.IsReady);
        if (already != null) return already.Serial;

        var tried = new HashSet<string>();

        // 1. Wireless debugging quảng bá IP:cổng hiện tại qua mDNS → không cần nhập lại cổng
        var services = await Adb.GetMdnsAsync();
        var svc = services.Where(s => !s.IsPairing)
            .FirstOrDefault(s => (d.Serial.Length > 0 && s.SerialHint == d.Serial) || s.Host == d.Host);
        if (svc != null)
        {
            if (svc.Address != d.Address) Log($"[{d.Name}] Tìm thấy qua mDNS: {svc.Address} (cũ: {d.Address})", Blue);
            tried.Add(svc.Address);
            if (await TryConnectAsync(svc.Address))
                return await AfterConnectAsync(d, svc.Host, svc.Port);
        }

        // 2. Địa chỉ đã lưu (vd. cổng cố định 5555 bật bằng adb tcpip)
        if (d.Port > 0 && tried.Add(d.Address) && await TryConnectAsync(d.Address))
            return await AfterConnectAsync(d, d.Host, d.Port);

        // Biết serial mà chưa kết nối lần nào = máy nạp từ DanhSachMay.json, chưa ghép nối với máy tính này
        if (d.Serial.Length > 0 && d.LastConnected == null)
        {
            string message = $"\"{d.Name}\" chưa ghép nối với máy tính này. Bấm \"Ghép nối mới...\" (nhóm Kết nối) và làm theo hướng dẫn (chỉ cần 1 lần).";
            Log(message, Orange);
            if (interactive)
                Info(message);
            return null;
        }

        if (!interactive)
        {
            Log($"[{d.Name}] Không kết nối được. Kiểm tra Wireless debugging đang bật và cùng Wi-Fi.", Red);
            return null;
        }

        // 3. Hỏi cổng mới
        while (true)
        {
            var address = AskConnectAddress(d.Name, d.Host, d.Address);
            if (address == null) return null;
            Adb.TryParseHostPort(address, out var host, out var port);
            if (await TryConnectAsync(address))
                return await AfterConnectAsync(d, host, port);
            Log($"[{d.Name}] Kết nối {address} thất bại.", Red);
        }
    }

    private async Task<string> AfterConnectAsync(SavedDevice d, string host, int port)
    {
        d.Host = host;
        d.Port = port;
        var target = $"{host}:{port}";
        await FillDeviceInfoAsync(d, target);
        SaveData();
        await RefreshDevicesAsync();
        var state = _online.FirstOrDefault(x => x.Serial == target)?.State;
        if (state == "unauthorized")
            Log($"[{d.Name}] Máy báo chưa cho phép: xác nhận trên điện thoại, hoặc ghép nối lại bằng \"Ghép nối mới...\" (nhóm Kết nối).", Orange);
        else
            Log($"[{d.Name}] Đã kết nối {target}", Green);
        return target;
    }

    /// <summary>Hỏi IP:cổng kết nối. Cho phép chỉ nhập số cổng (giữ IP cũ).</summary>
    private string? AskConnectAddress(string name, string host, string current)
    {
        using var dlg = new FieldDialog($"Kết nối {name}",
            "Không tự tìm được cổng. Trên điện thoại mở Developer options → Wireless debugging, " +
            "xem dòng \"IP address & Port\" (khác cổng ghép nối). Có thể chỉ nhập số cổng.",
            ("IP:Port", current));
        dlg.Validator = v => Normalize(v[0]) == null ? "Nhập dạng 192.168.1.167:37123 hoặc chỉ số cổng." : null;
        return dlg.ShowDialog(this) == DialogResult.OK ? Normalize(dlg.Values[0]) : null;

        string? Normalize(string s)
        {
            s = s.Trim();
            if (int.TryParse(s, out var p) && host.Length > 0 && p is > 0 and < 65536) return $"{host}:{p}";
            return Adb.TryParseHostPort(s, out var h, out var port) ? $"{h}:{port}" : null;
        }
    }

    private async Task ConnectSelectedAsync()
    {
        if (!EnsureAdb()) return;
        var row = SelectedDeviceRow();
        if (row == null) return;
        if (row.Saved == null)
        {
            Info(row.IsReady ? "Thiết bị này đang kết nối. Bấm \"Sửa...\" (nhóm Danh sách máy) để lưu vào danh sách." : "Thiết bị chưa sẵn sàng: " + row.Online?.State);
            return;
        }
        await ConnectSavedAsync(row.Saved, true);
    }

    /// <summary>Popup cấu hình máy đang chọn (tự kết nối nếu là máy đã lưu mà đang chưa kết nối).</summary>
    private async Task ShowDeviceInfoAsync()
    {
        if (!EnsureAdb()) return;
        var row = SelectedDeviceRow();
        if (row == null) return;

        var target = row.IsReady ? row.Online!.Serial
            : row.Saved != null ? await ConnectSavedAsync(row.Saved, true) : null;
        if (target == null)
        {
            Info($"\"{row.Name}\" chưa kết nối nên không đọc được thông tin máy.");
            return;
        }

        // Version game: theo APK đang chọn, không có thì lấy APK đầu danh sách đã biết package
        var package = SelectedApk()?.PackageName is { Length: > 0 } p ? p
            : _data.Apks.FirstOrDefault(a => a.PackageName.Length > 0)?.PackageName ?? "";

        using var dlg = new DeviceInfoForm(row.Name, () => DeviceInfo.ReadAsync(target, package));
        dlg.ShowDialog(this);
    }

    /// <summary>Cửa sổ Logcat cho máy đang chọn (mỗi máy mở được một cửa sổ riêng, không chặn cửa sổ chính).</summary>
    private async Task ShowLogcatAsync()
    {
        if (!EnsureAdb()) return;
        var row = SelectedDeviceRow();
        string? target = null;
        if (row != null)
            target = row.IsReady ? row.Online!.Serial
                : row.Saved != null ? await ConnectSavedAsync(row.Saved, true) : null;
        if (target != null) await RefreshDevicesAsync();

        // Lọc "Chỉ app" mặc định theo APK đang chọn (hoặc APK đầu danh sách đã biết package)
        var package = SelectedApk()?.PackageName is { Length: > 0 } p ? p
            : _data.Apks.FirstOrDefault(a => a.PackageName.Length > 0)?.PackageName ?? "";

        var form = new LogcatForm(
            () => BuildDeviceRows(_online).Where(r => r.IsReady).Select(r => (r.Name, r.Online!.Serial)).ToList(),
            target, package, Icon);
        form.Show();   // không modal: vừa xem log vừa cài / mở app được
    }

    /// <summary>Popup giả lập tỉ lệ màn hình trên máy đang chọn (để test UI mà không cần nhiều điện thoại).</summary>
    private async Task ShowScreenSizeAsync()
    {
        DeviceRow? row = SelectedDeviceRow();
        if (EnsureAdb() && row != null)
        {
            string? target = null;
            if (row.IsReady)
                target = row.Online!.Serial;
            else if (row.Saved != null)
                target = await ConnectSavedAsync(row.Saved, true);

            if (target == null)
                Info($"\"{row.Name}\" chưa kết nối nên không đổi được màn hình.");
            else
            {
                using ScreenSizeForm dlg = new ScreenSizeForm(row.Name, target, _data);
                dlg.ShowDialog(this);
                if (dlg.IsSimulating)
                    Log($"[{row.Name}] Màn hình đang giả lập {dlg.CurrentText}. Test xong nhớ bấm \"Tỉ lệ màn hình...\" → \"Trả về gốc\".", Orange);
                else if (dlg.Changed)
                    Log($"[{row.Name}] Màn hình đã về gốc {dlg.CurrentText}", Green);
            }
        }
    }

    private async Task CaptureSelectedAsync()
    {
        DeviceRow? row = SelectedDeviceRow();
        if (row != null)
            await CaptureAsync([row]);
    }

    private async Task CaptureCheckedAsync()
    {
        List<DeviceRow> rows = CheckedDeviceRows();
        if (rows.Count == 0)
            Info("Chưa tick máy nào ở cột \"Cài\".");
        else
            await CaptureAsync(rows);
    }

    /// <summary>Chụp các máy cùng một lúc, lưu ảnh và copy vào clipboard.</summary>
    private async Task CaptureAsync(List<DeviceRow> rows)
    {
        if (EnsureAdb())
        {
            // Kết nối xong hết rồi mới chụp, để ảnh của các máy cùng một thời điểm
            List<(string Name, string Target)> ready = new List<(string Name, string Target)>();
            foreach (DeviceRow row in rows)
            {
                string? target = null;
                if (row.IsReady)
                    target = row.Online!.Serial;
                else if (row.Saved != null)
                    target = await ConnectSavedAsync(row.Saved, rows.Count == 1);

                if (target != null)
                    ready.Add((row.Name, target));
                else
                    Log($"[{row.Name}] Chưa kết nối nên không chụp được.", Red);
            }

            List<Task<string?>> captures = new List<Task<string?>>();
            foreach ((string name, string target) in ready)
                captures.Add(CaptureOneAsync(name, target));

            List<string> paths = new List<string>();
            foreach (string? path in await Task.WhenAll(captures))
            {
                if (path != null)
                    paths.Add(path);
            }
            if (paths.Count > 0)
                CopyImages(paths);
        }
    }

    private async Task<string?> CaptureOneAsync(string name, string target)
    {
        string? path = null;
        try
        {
            Log($"[{name}] Đang chụp màn hình...", Gray);
            path = await Screenshot.CaptureAsync(target, name, SaveFolders.Screenshots(_data));
            Log($"[{name}] Đã lưu ảnh {path}", Green);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Log($"[{name}] {ex.Message}", Red);
        }
        return path;
    }

    /// <summary>Một ảnh thì copy ảnh (dán vào khung chat được), nhiều ảnh thì copy các file.</summary>
    private void CopyImages(List<string> paths)
    {
        try
        {
            if (paths.Count == 1)
            {
                using Image image = Image.FromFile(paths[0]);
                Clipboard.SetImage(image);
            }
            else
            {
                System.Collections.Specialized.StringCollection files = new System.Collections.Specialized.StringCollection();
                files.AddRange(paths.ToArray());
                Clipboard.SetFileDropList(files);
            }
            Log($"Đã copy {paths.Count} ảnh, bấm Ctrl+V để dán.", Gray);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Log("Ảnh đã lưu nhưng không copy được (clipboard đang bị app khác giữ), thử chụp lại.", Orange);
        }
    }

    /// <summary>Cửa sổ quay video màn hình của máy đang chọn (mỗi máy một cửa sổ, không chặn cửa sổ chính).</summary>
    private async Task ShowScreenRecordAsync()
    {
        DeviceRow? row = SelectedDeviceRow();
        if (EnsureAdb() && row != null)
        {
            string? target = null;
            if (row.IsReady)
                target = row.Online!.Serial;
            else if (row.Saved != null)
                target = await ConnectSavedAsync(row.Saved, true);

            if (target == null)
                Info($"\"{row.Name}\" chưa kết nối nên không quay được.");
            else
            {
                ScreenRecordForm? form = null;
                foreach (ScreenRecordForm open in Application.OpenForms.OfType<ScreenRecordForm>())
                {
                    if (open.DeviceKey == row.Key)
                        form = open;
                }

                if (form == null)
                {
                    form = new ScreenRecordForm(row.Key, row.Name, target, _data, Icon);
                    form.Show();
                }
                else
                {
                    if (!form.IsBusy)
                        form.Target = target;   // vừa kết nối lại: cổng có thể đã đổi
                    form.WindowState = FormWindowState.Normal;
                    form.Activate();
                }
            }
        }
    }

    /// <summary>Cửa sổ đo FPS, RAM, nhiệt độ của game trên máy đang chọn (mỗi máy một cửa sổ, không chặn cửa sổ chính).</summary>
    private async Task ShowPerfAsync()
    {
        DeviceRow? row = SelectedDeviceRow();
        if (EnsureAdb() && row != null)
        {
            // Game cần đo: theo APK đang chọn, không có thì lấy APK đầu danh sách đã biết package
            string package = SelectedApk()?.PackageName ?? "";
            foreach (SavedApk apk in _data.Apks)
            {
                if (package.Length == 0)
                    package = apk.PackageName;
            }

            string? target = null;
            if (package.Length > 0)
            {
                if (row.IsReady)
                    target = row.Online!.Serial;
                else if (row.Saved != null)
                    target = await ConnectSavedAsync(row.Saved, true);
            }

            if (package.Length == 0)
                Info("Thêm APK của game vào danh sách trước (để biết cần đo app nào).");
            else if (target == null)
                Info($"\"{row.Name}\" chưa kết nối nên không đo được.");
            else
            {
                PerfForm? form = null;
                foreach (PerfForm open in Application.OpenForms.OfType<PerfForm>())
                {
                    if (open.DeviceKey == row.Key)
                        form = open;
                }

                if (form == null)
                {
                    form = new PerfForm(row.Key, row.Name, target, package, _data, Icon);
                    form.Show();
                }
                else
                {
                    form.Target = target;   // vừa kết nối lại: cổng có thể đã đổi, lần đo sau dùng cổng mới
                    form.WindowState = FormWindowState.Normal;
                    form.Activate();
                }
            }
        }
    }

    /// <summary>Cửa sổ duyệt file trên máy đang chọn và lấy về máy tính (mỗi máy một cửa sổ, không chặn cửa sổ chính).</summary>
    private async Task ShowPhoneFilesAsync()
    {
        DeviceRow? row = SelectedDeviceRow();
        if (EnsureAdb() && row != null)
        {
            string? target = null;
            if (row.IsReady)
                target = row.Online!.Serial;
            else if (row.Saved != null)
                target = await ConnectSavedAsync(row.Saved, true);

            if (target == null)
                Info($"\"{row.Name}\" chưa kết nối nên không xem file được.");
            else
            {
                PhoneFilesForm? form = null;
                foreach (PhoneFilesForm open in Application.OpenForms.OfType<PhoneFilesForm>())
                {
                    if (open.DeviceKey == row.Key)
                        form = open;
                }

                if (form == null)
                {
                    form = new PhoneFilesForm(row.Key, row.Name, target, _data, Icon);
                    form.Show();
                }
                else
                {
                    form.Target = target;   // vừa kết nối lại: cổng có thể đã đổi
                    form.WindowState = FormWindowState.Normal;
                    form.Activate();
                }
            }
        }
    }

    private Task EnableDebugViewAsync() => SetDebugViewAsync(true);

    private Task DisableDebugViewAsync() => SetDebugViewAsync(false);

    /// <summary>Bật (cho game chọn trong popup) hoặc tắt Firebase DebugView trên máy đang chọn.</summary>
    private async Task SetDebugViewAsync(bool enabled)
    {
        DeviceRow? row = SelectedDeviceRow();
        if (EnsureAdb() && row != null)
        {
            string? target = null;
            if (row.IsReady)
                target = row.Online!.Serial;
            else if (row.Saved != null)
                target = await ConnectSavedAsync(row.Saved, true);

            if (target == null)
                Info($"\"{row.Name}\" chưa kết nối nên không đổi DebugView được.");
            else if (enabled)
            {
                string current = await FirebaseDebugView.ReadAsync(target) ?? "";
                using DebugViewForm dlg = new DebugViewForm(row.Name, current, _data);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                    await EnableDebugViewOnAsync(row.Name, target, dlg.Package);
            }
            else
                await DisableDebugViewOnAsync(row.Name, target);

            if (target != null)
                await ReadDebugViewAsync(true);
        }
    }

    private async Task EnableDebugViewOnAsync(string name, string target, string package)
    {
        try
        {
            (TimeSpan clockGap, string stopped) = await FirebaseDebugView.EnableAsync(target, package);
            if (stopped.Length > 0)
                Log($"[{name}] Đã tắt {stopped} vì game này đang chạy ở chế độ debug.", Gray);
            Log($"[{name}] Đã bật DebugView cho {package}. Máy có thể mất vài phút mới hiện trên Firebase.", Green);
            if (Math.Abs(clockGap.TotalMinutes) >= 10)
            {
                string direction = clockGap > TimeSpan.Zero ? "nhanh" : "chậm";
                Log($"[{name}] Giờ điện thoại {direction} hơn máy tính {FormatGap(clockGap.Duration())}: DebugView có thể không hiện. Chỉnh ngày giờ đúng trên cả hai máy.", Orange);
            }
            await LaunchOnAsync(name, target, package);
        }
        catch (InvalidOperationException ex)
        {
            Log($"[{name}] {ex.Message}", Red);
        }
    }

    private async Task DisableDebugViewOnAsync(string name, string target)
    {
        try
        {
            (string package, bool wasRunning) = await FirebaseDebugView.DisableAsync(target);
            if (package.Length == 0)
                Log($"[{name}] Máy này không bật DebugView cho game nào.", Gray);
            else
                Log($"[{name}] Đã tắt DebugView của {package}.", Green);
            if (wasRunning)
                await LaunchOnAsync(name, target, package);
        }
        catch (InvalidOperationException ex)
        {
            Log($"[{name}] {ex.Message}", Red);
        }
    }

    private static string FormatGap(TimeSpan gap)
    {
        string text;
        if (gap.TotalDays >= 1)
            text = $"{gap.TotalDays:0.#} ngày";
        else if (gap.TotalHours >= 1)
            text = $"{gap.TotalHours:0.#} giờ";
        else
            text = $"{gap.TotalMinutes:0} phút";
        return text;
    }

    private async Task ConnectAllAsync()
    {
        if (!EnsureAdb()) return;
        foreach (var d in _data.Devices.ToList())
            await ConnectSavedAsync(d, false);
        await RefreshDevicesAsync();
    }

    private async Task DisconnectSelectedAsync()
    {
        if (!EnsureAdb()) return;
        var row = SelectedDeviceRow();
        if (row?.Online == null) return;
        if (!row.Online.IsWireless)
        {
            Info("Thiết bị đang cắm USB, rút cáp để ngắt.");
            return;
        }
        LogOutput(await Adb.RunAsync(["disconnect", row.Online.Serial]));
        await RefreshDevicesAsync();
    }

    // ===================== Ghép nối / thêm / sửa / xoá =====================

    private async Task PairAsync()
    {
        if (!EnsureAdb()) return;
        using var dlg = new FieldDialog("Ghép nối thiết bị mới",
            "Trên điện thoại: Settings → Developer options → Wireless debugging → \"Pair device with pairing code\".\n" +
            "Để nguyên màn hình đó, nhập IP:Port và mã 6 số đang hiện (hoặc bấm \"Tự tìm IP:Port\"). " +
            "Máy tính và điện thoại phải cùng Wi-Fi, tắt VPN.",
            ("IP:Port ghép nối", ""), ("Mã ghép nối", ""), ("Tên (tuỳ chọn)", ""));
        dlg.AddExtraButton("Tự tìm IP:Port", async d =>
        {
            var s = (await Adb.GetMdnsAsync()).FirstOrDefault(x => x.IsPairing);
            if (s == null)
                MessageBox.Show(d, "Chưa thấy. Hãy mở màn hình \"Pair device with pairing code\" trên điện thoại rồi thử lại, hoặc nhập tay.",
                    d.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            else
            {
                d.Box(0).Text = s.Address;
                d.Box(1).Focus();
            }
        });
        dlg.Validator = v =>
            !Adb.TryParseHostPort(v[0], out _, out _) ? "IP:Port không hợp lệ (vd. 192.168.1.167:38625)." :
            v[1].Length == 0 ? "Nhập mã ghép nối." : null;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        var values = dlg.Values;
        Adb.TryParseHostPort(values[0], out var host, out var pairPort);
        Log($"adb pair {host}:{pairPort}");
        var r = await Adb.RunAsync(["pair", $"{host}:{pairPort}", values[1]], timeoutMs: 30000);
        LogOutput(r);
        if (!r.Output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
        {
            Log("Ghép nối thất bại. Thử: \"Khởi động lại ADB\", kiểm tra mã/cổng còn hiệu lực (mã đổi mỗi lần mở lại), cùng Wi-Fi, tắt VPN.", Red);
            return;
        }
        Log("Ghép nối thành công. Đang tìm cổng kết nối...", Green);

        // Sau khi ghép nối, điện thoại quảng bá cổng kết nối qua mDNS
        string? address = null;
        for (var i = 0; i < 8 && address == null; i++)
        {
            var s = (await Adb.GetMdnsAsync()).FirstOrDefault(x => !x.IsPairing && x.Host == host);
            if (s != null) address = s.Address;
            else await Task.Delay(1000);
        }

        var device = new SavedDevice { Name = values[2], Host = host };
        string? target = null;
        while (target == null)
        {
            address ??= AskConnectAddress(values[2].Length > 0 ? values[2] : host, host, host + ":");
            if (address == null) return;
            if (await TryConnectAsync(address)) target = address;
            else address = null;
        }
        Adb.TryParseHostPort(target, out _, out var port);
        device.Port = port;
        await FillDeviceInfoAsync(device, target);
        AddOrMergeDevice(device, values[2]);
        await RefreshDevicesAsync();
        Log($"Đã lưu \"{device.Name}\". Lần sau chỉ cần bật Wireless debugging và bấm Kết nối / Cài đặt.", Green);
    }

    /// <summary>Thêm thiết bị; nếu đã có máy cùng serial thì cập nhật máy đó thay vì tạo bản trùng.</summary>
    private SavedDevice AddOrMergeDevice(SavedDevice device, string nameOverride = "")
    {
        var existing = device.Serial.Length > 0 ? _data.Devices.FirstOrDefault(x => x.Serial == device.Serial) : null;
        if (existing != null)
        {
            existing.Host = device.Host;
            existing.Port = device.Port;
            existing.Model = device.Model;
            existing.LastConnected = device.LastConnected;
            if (nameOverride.Length > 0) existing.Name = nameOverride;
            device = existing;
        }
        else
        {
            if (nameOverride.Length > 0) device.Name = nameOverride;
            if (device.Name.Length == 0) device.Name = device.Address;
            _data.Devices.Add(device);
            _data.CheckedDeviceIds.Add(device.Id);
        }
        SaveData();
        return device;
    }

    /// <summary>Tạo bộ cài một file exe cho máy tính khác: có sẵn adb, aapt và danh sách máy đang lưu.</summary>
    private Task CreateSetupAsync()
    {
        string exe = Environment.ProcessPath!;
        if (!Setup.IsStandalone(exe))
            Info("Bản đang chạy cần cài .NET nên không gửi cho máy khác được. Hãy mở bản trong thư mục publish-standalone.");
        else
        {
            using SaveFileDialog dlg = new SaveFileDialog
            {
                Title = "Tạo bộ cài cho máy khác", Filter = "File cài đặt (*.exe)|*.exe", FileName = Setup.DefaultFileName,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
            {
                Setup.Create(exe, _data.Devices, dlg.FileName);
                Log($"Đã tạo {dlg.FileName}, kèm {_data.Devices.Count} máy trong danh sách (người nhận thấy được tên máy). " +
                    "Máy khác chỉ cần bấm đúp file này.", Green);
            }
        }
        return Task.CompletedTask;
    }

    /// <summary>Nạp danh sách máy gửi kèm bộ cài (nếu có).</summary>
    private void ImportBundledDevices()
    {
        try
        {
            int added = DeviceList.ImportBundled(_data);
            SaveData();
            if (added > 0)
                Log($"Đã nạp {added} máy từ danh sách gửi kèm. Mỗi máy cần ghép nối với máy tính này 1 lần: bấm \"Ghép nối mới...\" (nhóm Kết nối).", Blue);
        }
        catch (Exception ex)
        {
            Log($"Không đọc được {DeviceList.BundledPath}: {ex.Message}", Red);
        }
    }

    private async Task AddDeviceAsync()
    {
        using var dlg = new FieldDialog("Thêm thiết bị",
            "Dùng cho máy đã ghép nối trước đó, hoặc máy đã bật adb tcpip (cổng 5555).",
            ("Tên", ""), ("IP", ""), ("Cổng", "5555"));
        dlg.Validator = v => v[1].Length == 0 ? "Nhập IP." : !int.TryParse(v[2], out var p) || p is <= 0 or > 65535 ? "Cổng không hợp lệ." : null;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var v = dlg.Values;
        var d = new SavedDevice { Name = v[0], Host = v[1], Port = int.Parse(v[2]) };
        if (d.Name.Length == 0) d.Name = d.Address;
        _data.Devices.Add(d);
        _data.CheckedDeviceIds.Add(d.Id);
        SaveData();
        await RefreshDevicesAsync();
        if (Adb.IsValid) await ConnectSavedAsync(d, false);
    }

    private async Task EditDeviceAsync()
    {
        var row = SelectedDeviceRow();
        if (row == null) return;
        if (row.Saved == null)
        {
            await SaveUnsavedAsync(row);
            return;
        }
        var d = row.Saved;
        using var dlg = new FieldDialog("Sửa thiết bị", d.Model.Length > 0 ? $"{d.Model}   •   serial {d.Serial}" : null,
            ("Tên", d.Name), ("IP", d.Host), ("Cổng", d.Port > 0 ? d.Port.ToString() : ""));
        dlg.Validator = v => v[1].Length == 0 ? "Nhập IP." : v[2].Length > 0 && !int.TryParse(v[2], out _) ? "Cổng không hợp lệ." : null;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var vals = dlg.Values;
        d.Name = vals[0].Length > 0 ? vals[0] : d.Name;
        d.Host = vals[1];
        d.Port = int.TryParse(vals[2], out var p) ? p : 0;
        SaveData();
        await RefreshDevicesAsync();
    }

    /// <summary>Lưu thiết bị đang kết nối nhưng chưa có trong danh sách.</summary>
    private async Task SaveUnsavedAsync(DeviceRow row)
    {
        if (row.Online is not { IsReady: true } on)
        {
            Info("Thiết bị chưa sẵn sàng (" + row.Online?.State + ").");
            return;
        }
        var d = new SavedDevice();
        await FillDeviceInfoAsync(d, on.Serial);

        if (Adb.TryParseHostPort(on.Serial, out var host, out var port))
        {
            d.Host = host;
            d.Port = port;
        }
        else if (on.Serial.Contains("._adb-tls-connect"))
        {
            var svc = (await Adb.GetMdnsAsync()).FirstOrDefault(s => !s.IsPairing && on.Serial.StartsWith(s.Instance));
            if (svc != null)
            {
                d.Host = svc.Host;
                d.Port = svc.Port;
            }
        }
        else if (!Confirm("Thiết bị đang cắm USB. Lưu lại để lần sau nhận ra khi cắm USB?\n\n" +
                          "Muốn cài qua Wi-Fi mà không phải nhập cổng: chọn \"No\" rồi bấm \"Wi-Fi cổng cố định (USB)\" ở nhóm Kết nối."))
            return;

        using var dlg = new FieldDialog("Lưu thiết bị", $"{d.Model}   •   serial {d.Serial}", ("Tên", d.Name));
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var saved = AddOrMergeDevice(d, dlg.Values[0]);
        if (_checkedUnsaved.Remove(on.Serial) && !_data.CheckedDeviceIds.Contains(saved.Id))
            _data.CheckedDeviceIds.Add(saved.Id);
        SaveData();
        await RefreshDevicesAsync();
    }

    private async Task RemoveDeviceAsync()
    {
        var row = SelectedDeviceRow();
        if (row?.Saved == null) return;
        if (!Confirm($"Xoá \"{row.Saved.Name}\" khỏi danh sách?")) return;
        _data.Devices.Remove(row.Saved);
        _data.CheckedDeviceIds.Remove(row.Saved.Id);
        SaveData();
        await RefreshDevicesAsync();
    }

    /// <summary>
    /// Máy đang cắm USB: bật adbd nghe cổng 5555 qua Wi-Fi (adb tcpip 5555) rồi connect.
    /// Cổng giữ nguyên tới khi điện thoại khởi động lại → không phải ghép nối / nhập cổng.
    /// </summary>
    private async Task TcpipAsync()
    {
        if (!EnsureAdb()) return;
        var row = SelectedDeviceRow();
        if (row?.Online is not { IsReady: true } on)
        {
            Info("Chọn một thiết bị đang kết nối (cắm USB, đã cho phép USB debugging).");
            return;
        }
        if (on.IsWireless && !Confirm("Thiết bị đang kết nối qua Wi-Fi. Vẫn chuyển sang cổng cố định 5555?")) return;

        var ipResult = await Adb.RunAsync(["-s", on.Serial, "shell", "ip -f inet addr show wlan0"]);
        var m = Regex.Match(ipResult.Output, @"inet (\d+\.\d+\.\d+\.\d+)/");
        if (!m.Success)
        {
            LogOutput(ipResult);
            Log("Không lấy được IP Wi-Fi của điện thoại (đã bật Wi-Fi chưa?).", Red);
            return;
        }
        var ip = m.Groups[1].Value;
        var d = row.Saved ?? new SavedDevice();
        await FillDeviceInfoAsync(d, on.Serial);

        Log($"adb tcpip 5555 ({d.Name}, IP {ip})");
        LogOutput(await Adb.RunAsync(["-s", on.Serial, "tcpip", "5555"]));
        await Task.Delay(2500);

        var address = $"{ip}:5555";
        var ok = await TryConnectAsync(address);
        if (!ok)
        {
            await Task.Delay(2000);
            ok = await TryConnectAsync(address);
        }
        if (!ok)
        {
            Log("Kết nối cổng 5555 thất bại. Kiểm tra máy tính và điện thoại cùng mạng Wi-Fi.", Red);
            return;
        }
        d.Host = ip;
        d.Port = 5555;
        if (row.Saved == null) AddOrMergeDevice(d);
        else SaveData();
        await RefreshDevicesAsync();
        Log($"Đã kết nối {address}. Có thể rút cáp; cổng 5555 giữ nguyên tới khi điện thoại khởi động lại.", Green);
    }

    // ===================== APK =====================

    private SavedApk? SelectedApk() => _apkGrid.CurrentRow?.Tag as SavedApk;

    private List<SavedApk> SelectedApks() =>
        _apkGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => (SavedApk)r.Tag!).ToList();

    private Task AddApkFilesAsync()
    {
        using var dlg = new OpenFileDialog { Title = "Chọn APK", Filter = "Android package (*.apk)|*.apk", Multiselect = true };
        if (Directory.Exists(_data.LastFolder)) dlg.InitialDirectory = _data.LastFolder;
        return dlg.ShowDialog(this) == DialogResult.OK ? AddApkPathsAsync(dlg.FileNames) : Task.CompletedTask;
    }

    private void UpdateLatestTooltip() =>
        _tips.SetToolTip(_latestButton, _data.BuildFolder.Length > 0
            ? $"Lấy file .apk mới nhất trong:\n{_data.BuildFolder}\n(đổi trong ⚙ Cài đặt)"
            : "Chưa chọn thư mục build — bấm để chọn");

    private bool PickBuildFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Thư mục chứa APK build (lấy file mới nhất)", UseDescriptionForTitle = true };
        if (Directory.Exists(_data.BuildFolder)) dlg.InitialDirectory = _data.BuildFolder;
        else if (Directory.Exists(_data.LastFolder)) dlg.InitialDirectory = _data.LastFolder;
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        SetBuildFolder(dlg.SelectedPath);
        return true;
    }

    /// <summary>File .apk mới nhất (theo giờ sửa) trong thư mục build. Chạy nền vì có thể là ổ mạng chậm.</summary>
    private static Task<FileInfo?> FindNewestApkAsync(string folder) => Task.Run(() =>
    {
        if (!Directory.Exists(folder)) return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        return new DirectoryInfo(folder).EnumerateFiles("*.apk", options)
            .OrderByDescending(f => f.LastWriteTime)
            .FirstOrDefault();
    });

    /// <summary>File còn đang được ghi/copy lên thư mục build không (dung lượng còn đổi hoặc vừa sửa xong).</summary>
    private static async Task<bool> IsStillWritingAsync(FileInfo f)
    {
        var size = f.Length;
        await Task.Delay(1500);
        f.Refresh();
        return f.Length != size || DateTime.Now - f.LastWriteTime < TimeSpan.FromSeconds(5);
    }

    /// <summary>
    /// Bấm nút: tìm APK mới nhất trong thư mục build → copy về máy (nếu chưa có) → thêm lên đầu danh sách và chọn.
    /// Sau đó bấm CÀI ĐẶT là cài từ ổ máy này lên tất cả máy đã tick.
    /// </summary>
    private async Task GetLatestApkAsync()
    {
        if (_data.BuildFolder.Length == 0 && !PickBuildFolder()) return;
        var folder = _data.BuildFolder;

        _latestButton.Enabled = false;
        try
        {
            var newest = await FindNewestApkAsync(folder);
            if (newest == null)
            {
                Log(Directory.Exists(folder) ? $"Không có file .apk nào trong {folder}" : $"Không mở được thư mục {folder} (ổ mạng chưa kết nối?)", Red);
                return;
            }
            Log($"APK mới nhất: {newest.Name}  ({FormatSize(newest.Length)}, {newest.LastWriteTime:dd/MM HH:mm})", Blue);

            if (!ApkCache.IsCached(newest) && await IsStillWritingAsync(newest))
            {
                Log("⚠ File vẫn đang được ghi/copy lên thư mục build. Đợi xong rồi bấm lại.", Orange);
                return;
            }

            var local = await EnsureLocalCopyAsync(newest);
            if (local != null) await AddLocalCopyAsync(newest, local, select: true);
        }
        finally
        {
            _latestButton.Enabled = true;
        }
    }

    /// <summary>Đưa bản copy trên máy vào danh sách, bỏ dòng trỏ tới file gốc trên ổ mạng (nếu có).</summary>
    private async Task AddLocalCopyAsync(FileInfo source, string local, bool select)
    {
        _data.Apks.RemoveAll(a => string.Equals(a.FilePath, source.FullName, StringComparison.OrdinalIgnoreCase));
        var selected = SelectedApk()?.FilePath;
        await AddApkPathsAsync([local]);
        if (!select) SelectApk(selected);
    }

    /// <summary>
    /// Trả về đường dẫn bản copy trên máy; copy nếu chưa có. Nếu đang copy đúng file này (vd. tự copy ngầm) thì chờ nó xong.
    /// </summary>
    private async Task<string?> EnsureLocalCopyAsync(FileInfo source, bool quiet = false)
    {
        if (ApkCache.IsCached(source))
        {
            if (!quiet) Log("Đã có sẵn bản copy trên máy, không cần copy lại.", Gray);
            return ApkCache.PathFor(source);
        }

        var key = $"{source.FullName}|{source.Length}|{source.LastWriteTimeUtc.Ticks}";
        while (_copyTask is { } running)
        {
            if (_copyKey == key)
            {
                Log("Đang copy file này ngầm, chờ xong...", Gray);
                return await running;
            }
            await running;   // đang copy file khác → chờ xong rồi mới copy file này
        }

        _copyKey = key;
        var task = RunCopyAsync(source);
        if (!task.IsCompleted) _copyTask = task;   // xong ngay (lỗi sớm) thì RunCopyAsync đã tự dọn
        return await task;

        // Dọn _copyTask trước khi task hoàn thành → ai đang chờ sẽ thấy null ngay khi tiếp tục
        async Task<string?> RunCopyAsync(FileInfo s)
        {
            try { return await CopyToLocalAsync(s); }
            finally
            {
                _copyTask = null;
                _copyKey = null;
            }
        }
    }

    private async Task<string?> CopyToLocalAsync(FileInfo source)
    {
        Log($"Copy {source.Name} ({FormatSize(source.Length)}) về máy...");
        var sw = Stopwatch.StartNew();
        var oldText = _latestButton.Text;
        var progress = new Progress<double>(p =>
        {
            _latestButton.Text = $"Đang copy {p:P0}";
            _copyStatus.Text = $"Đang copy {source.Name}: {p:P0}";
        });
        try
        {
            var dest = await ApkCache.CopyAsync(source, progress);
            var seconds = Math.Max(0.1, sw.Elapsed.TotalSeconds);
            Log($"✓ Đã copy xong ({seconds:0}s, {source.Length / (1024.0 * 1024) / seconds:0} MB/s): {dest}", Green);
            CleanupCache();
            return dest;
        }
        catch (Exception ex)
        {
            Log("Copy thất bại: " + ex.Message, Red);
            return null;
        }
        finally
        {
            _latestButton.Text = oldText;
            _copyStatus.Text = "";
        }
    }

    /// <summary>Xoá bản copy cũ (giữ vài bản mới nhất) và bỏ chúng khỏi danh sách.</summary>
    private void CleanupCache()
    {
        var inUse = _installingPaths.ToList();
        var deleted = ApkCache.Cleanup(inUse);
        if (deleted.Count == 0) return;
        _data.Apks.RemoveAll(a => deleted.Contains(a.FilePath, StringComparer.OrdinalIgnoreCase));
        SaveData();
        RebuildApkGrid();
        Log($"Đã xoá {deleted.Count} bản copy cũ trên máy.", Gray);
    }

    /// <summary>Định kỳ: thấy bản mới trong thư mục build thì copy sẵn về máy, để lúc bấm cài không phải chờ.</summary>
    private async Task PrefetchAsync()
    {
        if (!_data.AutoPrefetch || _copyTask != null || _prefetching || _installingPaths.Count > 0) return;
        if (_data.BuildFolder.Length == 0) return;
        _prefetching = true;
        try
        {
            // Máy build có ghi latest.json → để CheckLatestJsonAsync lo (chính xác hơn quét thư mục)
            var folder = _data.BuildFolder;
            if (await Task.Run(() => File.Exists(Path.Combine(folder, LatestJsonName)))) return;

            var newest = await FindNewestApkAsync(folder);
            if (newest == null || ApkCache.IsCached(newest)) return;
            if (await IsStillWritingAsync(newest)) return;   // đang được copy lên → lần sau
            if (_copyTask != null || _installingPaths.Count > 0) return;
            Log($"Phát hiện bản mới trong thư mục build: {newest.Name} → tự copy về máy.", Blue);
            var local = await EnsureLocalCopyAsync(newest);
            if (local == null) return;
            await AddLocalCopyAsync(newest, local, select: false);
            MarkNewBuild(local, newest.Name, "");
        }
        finally { _prefetching = false; }
    }

    // ===================== Tín hiệu build mới (UDP + latest.json) =====================

    private const string LatestJsonName = "latest.json";

    private void StartBuildSignals()
    {
        _udp = new UdpBuildListener();
        var error = _udp.Start(_data.NotifyPort);
        if (error != null)
            Log($"Không mở được cổng UDP {_data.NotifyPort} để nghe tín hiệu build mới: {error}", Orange);
        else
            Log($"Đang nghe tín hiệu build mới (UDP cổng {_data.NotifyPort}) và theo dõi {LatestJsonName} trong thư mục build.", Gray);

        _udp.Received += (notice, from) =>
        {
            if (IsDisposed) return;
            BeginInvoke(async () => await Guard(() => OnNoticeAsync(notice, $"UDP từ {from.Address}")));
        };
        _latestJsonTimer.Tick += async (_, _) => await Guard(CheckLatestJsonAsync);
        _latestJsonTimer.Start();
    }

    /// <summary>Dự phòng cho UDP: đọc latest.json (máy build ghi sau khi copy APK xong) mỗi 15 giây.</summary>
    private async Task CheckLatestJsonAsync()
    {
        if (!_data.AutoPrefetch || _data.BuildFolder.Length == 0 || _checkingLatestJson) return;
        _checkingLatestJson = true;
        try
        {
            var path = Path.Combine(_data.BuildFolder, LatestJsonName);
            var text = await Task.Run(() =>
            {
                try { return File.Exists(path) ? File.ReadAllText(path) : null; }
                catch { return null; }   // ổ mạng chập chờn / máy build đang ghi đè → lần sau
            });
            if (text == null || BuildNotice.Parse(text) is not { } notice || notice.Key == _lastLatestJsonKey) return;
            _lastLatestJsonKey = notice.Key;
            await OnNoticeAsync(notice, LatestJsonName);
        }
        finally { _checkingLatestJson = false; }
    }

    /// <summary>Có tín hiệu bản mới: copy về máy → kiểm tra sha256 → thêm lên đầu danh sách, đánh dấu MỚI, báo.</summary>
    private async Task OnNoticeAsync(BuildNotice notice, string from)
    {
        if (!_data.AutoPrefetch || _data.BuildFolder.Length == 0) return;
        if (!_noticeKeys.Add(notice.Key)) return;   // đã/đang xử lý (UDP gửi 3 lần + latest.json)

        var done = false;
        try
        {
            // UDP có thể tới trước khi ổ mạng thấy file mới → chờ tối đa ~20 giây
            var source = new FileInfo(Path.Combine(_data.BuildFolder, notice.File));
            bool Ready() { source.Refresh(); return source.Exists && (notice.Size <= 0 || source.Length == notice.Size); }
            for (var i = 0; i < 10 && !await Task.Run(Ready); i++) await Task.Delay(2000);
            if (!await Task.Run(Ready))
            {
                // Có thể là build của project khác trong văn phòng → chỉ ghi nhẹ
                Log($"Tín hiệu build ({from}): {notice.File} không có trong {_data.BuildFolder}, bỏ qua.", Gray);
                done = true;
                return;
            }

            var alreadyCached = ApkCache.IsCached(source);
            if (!alreadyCached)
                Log($"📦 Có bản build mới ({from}): {notice.File}" + (notice.Version.Length > 0 ? $"  v{notice.Version}" : ""), Blue);

            var local = await EnsureLocalCopyAsync(source, quiet: true);
            if (local == null) return;

            if (notice.Sha256.Length == 64 && _verifiedKeys.Add(notice.Key))
            {
                var sha = await Task.Run(() => BuildNotice.Sha256Of(local));
                if (sha != notice.Sha256)
                {
                    _verifiedKeys.Remove(notice.Key);
                    Log($"✗ {notice.File}: sha256 không khớp với máy build (file hỏng khi copy?). Đã xoá bản copy, sẽ thử lại.", Red);
                    try { File.Delete(local); } catch { }
                    return;
                }
                if (!alreadyCached) Log("✓ sha256 khớp với máy build.", Green);
            }

            if (!alreadyCached)
            {
                await AddLocalCopyAsync(source, local, select: _installingPaths.Count == 0);
                MarkNewBuild(local, notice.File, notice.Version);
            }
            done = true;
        }
        finally
        {
            if (!done) _noticeKeys.Remove(notice.Key);   // lỗi → tín hiệu sau (hoặc latest.json đổi) được thử lại
        }
    }

    /// <summary>Tô "MỚI" cho bản vừa về (tới khi cài xong), hiện thông báo Windows và nháy taskbar.</summary>
    private void MarkNewBuild(string localPath, string fileName, string version)
    {
        var apk = _data.Apks.FirstOrDefault(a => string.Equals(a.FilePath, localPath, StringComparison.OrdinalIgnoreCase));
        if (apk != null) apk.IsNew = true;
        SaveData();
        RebuildApkGrid();

        var autoCount = _data.AutoInstall ? CheckedDeviceRows().Count : 0;
        Toast("Có bản build mới",
              $"{fileName}{(version.Length > 0 ? $"  (v{version})" : "")}\n" +
              (autoCount > 0 ? $"Đã copy về máy, đang tự {(_data.OptClean ? "gỡ bản cũ rồi cài" : "cài")} lên {autoCount} máy đã tick..."
                             : "Đã copy về máy, sẵn sàng cài."),
              ToolTipIcon.Info);
        if (Visible && !ContainsFocus) FlashTaskbar();

        // Chạy riêng: OnNoticeAsync / PrefetchAsync xong ngay, việc cài (có thể vài phút) không giữ chúng lại
        if (_data.AutoInstall && apk != null)
            BeginInvoke(async () => await Guard(() => AutoInstallAsync(localPath)));
    }

    public void RestoreWindow()
    {
        if (IsDisposed) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
        if (!_data.GuideShown || !_data.SmbPromptShown) BeginInvoke(async () => await Guard(FirstRunAsync));
    }

    // ===================== Hướng dẫn =====================

    private bool _guideOpen;
    private volatile GuideForm? _guide;

    /// <summary>Cửa sổ hiện ra lần đầu: mở hướng dẫn trước; bảng thư mục chia sẻ đợi đến khi đóng hướng dẫn.</summary>
    private async Task FirstRunAsync()
    {
        if (!_data.GuideShown)
        {
            _data.GuideShown = true;
            SaveData();
            await ShowGuideAsync();
        }
        else if (!_guideOpen)
            await FirstRunSmbCheckAsync();
    }

    private Task ShowGuideAsync()
    {
        if (!_guideOpen)
        {
            _guideOpen = true;
            Thread thread = new Thread(RunGuide) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        else if (_guide is { IsHandleCreated: true } guide)
            guide.BeginInvoke(guide.BringForward);
        return Task.CompletedTask;
    }

    /// <summary>Luồng riêng: hộp thoại của cửa sổ chính không khoá hướng dẫn → đang ghép nối vẫn cuộn đọc được.</summary>
    private void RunGuide()
    {
        using (GuideForm guide = new GuideForm(Icon))
        {
            _guide = guide;
            Application.Run(guide);
            _guide = null;
        }
        try { BeginInvoke(OnGuideClosed); }
        catch (InvalidOperationException) { }   // tool vừa thoát
    }

    private async void OnGuideClosed()
    {
        _guideOpen = false;
        if (CanFocus)   // đang ẩn hoặc đang mở hộp thoại khác thì để lần mở cửa sổ sau
            await Guard(FirstRunAsync);
    }

    // ===================== Cấu hình mở thư mục chia sẻ (guest + ký SMB) =====================

    private bool _smbChecking;

    /// <summary>Lần đầu mở tool (cửa sổ hiện ra): chưa bật đủ thì hiện popup để bật.</summary>
    private async Task FirstRunSmbCheckAsync()
    {
        if (_data.SmbPromptShown || _smbChecking) return;
        _smbChecking = true;
        try
        {
            var status = await SmbSetup.CheckAsync();
            _data.SmbPromptShown = true;
            SaveData();
            if (status.Ok)
            {
                Log("Cấu hình mở thư mục chia sẻ: đã bật đủ (guest + không bắt buộc ký SMB).", Gray);
                return;
            }
            Log("Máy này chưa bật cấu hình mở thư mục chia sẻ không cần mật khẩu → mở popup Cài đặt.", Orange);
            using var dlg = new SmbSetupForm(firstRun: true, SaveData, Icon) { Initial = status };
            dlg.ShowDialog(this);
        }
        finally { _smbChecking = false; }
    }

    // ===================== Chạy ngầm (khay hệ thống) =====================

    private static Icon? LoadAppIcon(Size? size)
    {
        try
        {
            using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico");
            if (stream == null) return null;
            return size is { } s ? new Icon(stream, s) : new Icon(stream);
        }
        catch { return null; }
    }

    private ToolStripMenuItem _trayAutoInstall = null!;
    private ToolStripMenuItem _trayStartup = null!;

    private ContextMenuStrip BuildTrayMenu()
    {
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Mở APK Installer", null, (_, _) => RestoreWindow()) { Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
        _trayAutoInstall = new ToolStripMenuItem("Tự cài bản mới lên máy đã tick", null, (_, _) => SetAutoInstall(!_data.AutoInstall));
        _trayStartup = new ToolStripMenuItem("Khởi động cùng Windows (chạy ngầm)", null, (_, _) => ToggleStartup());
        var settings = new ToolStripMenuItem("Cài đặt...", null, (_, _) => { RestoreWindow(); _ = Guard(ShowSettingsAsync); });
        menu.Items.AddRange([open, new ToolStripSeparator(), _trayAutoInstall, _trayStartup, settings, new ToolStripSeparator(),
            new ToolStripMenuItem("Thoát", null, (_, _) => ExitApp())]);
        menu.Opening += (_, _) =>
        {
            _trayAutoInstall.Checked = _data.AutoInstall;
            _trayAutoInstall.Enabled = _data.AutoPrefetch;
            _trayStartup.Checked = Startup.IsEnabled;
        };
        return menu;
    }

    private void ToggleWindow()
    {
        if (Visible && WindowState != FormWindowState.Minimized && ContainsFocus) HideToTray();
        else RestoreWindow();
    }

    private void HideToTray()
    {
        Hide();   // ẩn hẳn: không còn trên taskbar, chỉ còn icon ở khay hệ thống
        if (_data.TrayHintShown) return;
        _data.TrayHintShown = true;
        SaveData();
        Toast("APK Installer vẫn chạy ngầm", "Vẫn nhận bản build mới và tự cài.\nBấm icon ở khay hệ thống để mở lại; chuột phải → Thoát để tắt hẳn.", ToolTipIcon.Info);
    }

    private void ExitApp()
    {
        if (!_installButton.Enabled)
        {
            RestoreWindow();
            if (!Confirm("Đang cài APK lên điện thoại. Thoát bây giờ sẽ dừng việc cài.\n\nVẫn thoát?")) return;
        }
        if (!IsRecording())
        {
            _exiting = true;
            Close();
        }
    }

    /// <summary>Đang quay video thì đưa cửa sổ quay lên và báo dừng trước, để không mất video.</summary>
    private bool IsRecording()
    {
        ScreenRecordForm? busy = null;
        foreach (ScreenRecordForm form in Application.OpenForms.OfType<ScreenRecordForm>())
        {
            if (form.IsBusy)
                busy = form;
        }

        if (busy != null)
        {
            busy.WindowState = FormWindowState.Normal;
            busy.Activate();
            MessageBox.Show(busy, "Đang quay video màn hình. Bấm \"Dừng và lưu\" xong rồi hãy thoát.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        return busy != null;
    }

    internal void ToggleStartup()
    {
        try
        {
            Startup.SetEnabled(!Startup.IsEnabled);
            Log(Startup.IsEnabled ? "Đã bật khởi động cùng Windows (chạy ngầm ở khay hệ thống)." : "Đã tắt khởi động cùng Windows.", Blue);
        }
        catch (Exception ex) { Log("Không đổi được khởi động cùng Windows: " + ex.Message, Red); }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FlashWInfo
    {
        public uint CbSize;
        public IntPtr Hwnd;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashWInfo info);

    /// <summary>Nháy nút trên taskbar tới khi người dùng mở cửa sổ.</summary>
    private void FlashTaskbar()
    {
        var info = new FlashWInfo
        {
            CbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FlashWInfo>(),
            Hwnd = Handle,
            Flags = 3 | 12,   // FLASHW_ALL | FLASHW_TIMERNOFG
        };
        FlashWindowEx(ref info);
    }

    private Task AddApkFolderAsync()
    {
        using var dlg = new FolderBrowserDialog { Description = "Thêm tất cả APK trong thư mục", UseDescriptionForTitle = true };
        if (Directory.Exists(_data.LastFolder)) dlg.InitialDirectory = _data.LastFolder;
        return dlg.ShowDialog(this) == DialogResult.OK ? AddApkPathsAsync([dlg.SelectedPath]) : Task.CompletedTask;
    }

    private async Task AddApkPathsAsync(IEnumerable<string> paths)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) files.AddRange(Directory.GetFiles(p, "*.apk").OrderByDescending(File.GetLastWriteTime));
            else if (File.Exists(p) && p.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) files.Add(p);
        }
        if (files.Count == 0)
        {
            Log("Không có file .apk nào.", Orange);
            return;
        }

        string? last = null;
        foreach (var f in files.AsEnumerable().Reverse())
        {
            var full = Path.GetFullPath(f);
            var existing = _data.Apks.FirstOrDefault(a => string.Equals(a.FilePath, full, StringComparison.OrdinalIgnoreCase));
            if (existing != null) _data.Apks.Remove(existing);
            _data.Apks.Insert(0, existing ?? new SavedApk { FilePath = full });   // mới thêm lên đầu
            last = full;
        }
        if (!ApkCache.IsInCache(files[0]))
        {
            _data.LastFolder = Path.GetDirectoryName(files[0]) ?? _data.LastFolder;
            Log($"Đã thêm {files.Count} APK.", Gray);
        }
        SaveData();
        await RefreshApkGridAsync();
        SelectApk(last);
    }

    private void SelectApk(string? path)
    {
        foreach (DataGridViewRow gr in _apkGrid.Rows)
        {
            if (!string.Equals(((SavedApk)gr.Tag!).FilePath, path, StringComparison.OrdinalIgnoreCase)) continue;
            _apkGrid.ClearSelection();
            _apkGrid.CurrentCell = gr.Cells[0];
            gr.Selected = true;
            return;
        }
    }

    private void RebuildApkGrid()
    {
        var selected = SelectedApk()?.FilePath;
        var scroll = _apkGrid.FirstDisplayedScrollingRowIndex;
        _apkGrid.Rows.Clear();
        foreach (var a in _data.Apks)
        {
            var gr = _apkGrid.Rows[_apkGrid.Rows.Add()];
            gr.Tag = a;
            var exists = File.Exists(a.FilePath);
            gr.Cells[0].Value = (a.IsNew ? "★ MỚI   " : "") + Path.GetFileName(a.FilePath);
            gr.Cells[0].ToolTipText = a.FilePath;
            if (a.IsNew)
            {
                gr.DefaultCellStyle.BackColor = Color.FromArgb(232, 245, 233);
                gr.DefaultCellStyle.Font = new Font(_apkGrid.Font, FontStyle.Bold);
            }
            gr.Cells[1].Value = a.Label;
            gr.Cells[2].Value = a.PackageName;
            gr.Cells[3].Value = a.VersionName.Length > 0 ? $"{a.VersionName} ({a.VersionCode})" : "";
            if (exists)
            {
                var fi = new FileInfo(a.FilePath);
                gr.Cells[4].Value = fi.Length;
                gr.Cells[5].Value = fi.LastWriteTime;
            }
            else
            {
                gr.Cells[4].Value = "không còn file";
                gr.DefaultCellStyle.ForeColor = Color.Silver;
            }
        }
        if (scroll >= 0 && scroll < _apkGrid.RowCount) _apkGrid.FirstDisplayedScrollingRowIndex = scroll;
        if (selected != null) SelectApk(selected);
    }

    private async Task RefreshApkGridAsync()
    {
        if (_refreshingApks) return;
        _refreshingApks = true;
        try
        {
            RebuildApkGrid();
            var stale = _data.Apks.Where(a => File.Exists(a.FilePath) && File.GetLastWriteTime(a.FilePath) != a.InfoForWriteTime).ToList();
            if (stale.Count == 0 || Adb.FindAapt() == null) return;
            foreach (var a in stale) await UpdateApkInfoAsync(a);
            SaveData();
            RebuildApkGrid();
        }
        finally { _refreshingApks = false; }
    }

    /// <summary>Đọc package / version bằng aapt nếu file đã đổi kể từ lần đọc trước.</summary>
    private static async Task UpdateApkInfoAsync(SavedApk a)
    {
        if (!File.Exists(a.FilePath)) return;
        var writeTime = File.GetLastWriteTime(a.FilePath);
        if (writeTime == a.InfoForWriteTime) return;
        var info = await Adb.ReadApkInfoAsync(a.FilePath);
        a.InfoForWriteTime = writeTime;
        if (info == null) return;
        a.PackageName = info.PackageName;
        a.VersionName = info.VersionName;
        a.VersionCode = info.VersionCode;
        a.Label = info.Label;
    }

    private async Task RemoveApksAsync()
    {
        var items = SelectedApks();
        if (items.Count == 0) return;
        foreach (var a in items) _data.Apks.Remove(a);
        SaveData();
        await RefreshApkGridAsync();
    }

    private Task OpenApkFolderAsync()
    {
        var a = SelectedApk();
        if (a == null) return Task.CompletedTask;
        if (File.Exists(a.FilePath)) Process.Start("explorer.exe", $"/select,\"{a.FilePath}\"");
        else if (Path.GetDirectoryName(a.FilePath) is { } dir && Directory.Exists(dir)) Process.Start("explorer.exe", $"\"{dir}\"");
        return Task.CompletedTask;
    }

    private Task CopyApkPathAsync()
    {
        if (SelectedApk() is { } a) Clipboard.SetText(a.FilePath);
        return Task.CompletedTask;
    }

    // ===================== Cài đặt / mở / gỡ =====================

    /// <summary>Kết nối lần lượt các máy đã tick, trả về danh sách (tên, adb serial).
    /// interactive = false (tự cài): không hỏi cổng, máy nào không kết nối được thì bỏ qua.</summary>
    private async Task<List<(string Name, string Target)>> ConnectCheckedAsync(bool interactive = true)
    {
        var rows = CheckedDeviceRows();
        if (rows.Count == 0)
        {
            if (interactive) Info("Tick chọn ít nhất một thiết bị (cột \"Cài\" trong bảng Thiết bị).");
            return [];
        }
        var targets = new List<(string, string)>();
        foreach (var r in rows)
        {
            var target = r.Saved != null ? await ConnectSavedAsync(r.Saved, interactive) : r.IsReady ? r.Online!.Serial : null;
            if (target == null) Log($"[{r.Name}] Bỏ qua: chưa kết nối được.", Red);
            else targets.Add((r.Name, target));
        }
        await RefreshDevicesAsync();
        return targets;
    }

    private Task InstallAsync() => InstallApkAsync(SelectedApk(), auto: false);

    /// <summary>
    /// Cài APK lên các máy đang tick. auto = true: do bản build mới tự về → không hỏi gì, không gỡ app,
    /// luôn hiện thông báo Windows cho từng máy. Trả về false nếu đang bận cài bản khác (chưa bắt đầu).
    /// </summary>
    private async Task<bool> InstallApkAsync(SavedApk? apk, bool auto)
    {
        if (!EnsureAdb()) return true;
        if (apk == null)
        {
            if (!auto) Info("Chọn một APK trong danh sách.");
            return true;
        }
        if (!File.Exists(apk.FilePath))
        {
            if (!auto) Info("Không còn file:\n" + apk.FilePath);
            return true;
        }
        if (!_installButton.Enabled) return false;   // đang cài

        _installButton.Enabled = false;
        _installButton.Text = "Đang cài...";
        _installingPaths.Add(apk.FilePath);
        try
        {
            await UpdateApkInfoAsync(apk);
            var clean = _optClean.Checked;   // tự cài cũng theo ô "Gỡ bản cũ" (không hỏi lại)
            if (clean && apk.PackageName.Length == 0)
            {
                if (!auto)
                {
                    Info("Không đọc được package name của APK (thiếu aapt) nên không gỡ bản cũ được. Bỏ tick \"Gỡ bản cũ\" để cài đè.");
                    return true;
                }
                Log("⚡ Không đọc được package name (thiếu aapt) → không gỡ được bản cũ, chỉ cài đè.", Orange);
                clean = false;
            }
            var targets = await ConnectCheckedAsync(interactive: !auto);
            if (targets.Count == 0)
            {
                if (auto)
                {
                    Log("⚡ Tự cài: không có máy nào đang tick kết nối được.", Red);
                    Toast("Tự cài thất bại", "Không có máy nào đang tick kết nối được.\nKiểm tra Wireless debugging trên điện thoại.", ToolTipIcon.Warning);
                }
                return true;
            }
            if (clean && !auto && !Confirm($"Gỡ {apk.PackageName} rồi cài mới trên: {string.Join(", ", targets.Select(t => t.Name))}?\n\n" +
                                  "Dữ liệu game trên các máy này sẽ bị XOÁ."))
                return true;

            var size = FormatSize(new FileInfo(apk.FilePath).Length);
            Log($"{(auto ? "⚡ Tự cài" : "Cài")} {Path.GetFileName(apk.FilePath)} ({size}) lên {targets.Count} thiết bị" +
                (clean ? " (gỡ bản cũ trước, xoá dữ liệu)..." : "..."), Blue);
            var sw = Stopwatch.StartNew();
            var results = await Task.WhenAll(targets.Select(t => InstallOneAsync(apk, t.Name, t.Target, clean, auto)));
            var okCount = results.Count(x => x);
            if (okCount > 0 && apk.IsNew)
            {
                apk.IsNew = false;   // đã cài → bỏ đánh dấu MỚI
                SaveData();
            }
            Log($"Xong: {okCount}/{results.Length} thành công, {sw.Elapsed.TotalSeconds:0.0}s.", okCount == results.Length ? Green : Red);
            return true;
        }
        finally
        {
            _installingPaths.Remove(apk.FilePath);
            _installButton.Enabled = true;
            _installButton.Text = "CÀI ĐẶT";
            RebuildApkGrid();
        }
    }

    private string? _autoInstallPath;   // bản mới nhất đang chờ tự cài (bản cũ hơn đang chờ thì bỏ)

    /// <summary>Bản build mới vừa copy về xong → tự cài lên các máy đang tick (nếu bật "rồi tự cài...").</summary>
    private async Task AutoInstallAsync(string localPath)
    {
        if (!_data.AutoInstall) return;
        _autoInstallPath = localPath;
        while (true)
        {
            // Đang cài bản khác → đợi xong rồi cài
            while (!_installButton.Enabled) await Task.Delay(1000);
            if (!_data.AutoInstall || _autoInstallPath != localPath) return;   // tắt tuỳ chọn / đã có bản mới hơn
            var apk = _data.Apks.FirstOrDefault(a => string.Equals(a.FilePath, localPath, StringComparison.OrdinalIgnoreCase));
            if (apk == null || !apk.IsNew) return;   // đã bị xoá khỏi danh sách / đã cài tay
            if (CheckedDeviceRows().Count == 0)
            {
                Log("⚡ Có bản mới nhưng chưa tick máy nào ở cột \"Cài\" → không tự cài.", Orange);
                Toast("Có bản build mới (chưa tự cài)", "Chưa tick máy nào ở cột \"Cài\".", ToolTipIcon.Warning);
                return;
            }
            if (await InstallApkAsync(apk, auto: true)) return;
        }
    }

    /// <summary>Cài lên 1 máy; báo Windows khi xong (tự cài: luôn báo; cài tay: chỉ khi đang không nhìn cửa sổ tool).</summary>
    private async Task<bool> InstallOneAsync(SavedApk apk, string name, string target, bool clean, bool auto)
    {
        var sw = Stopwatch.StartNew();
        var error = await InstallOneCoreAsync(apk, name, target, clean, interactive: !auto);
        if (auto || !ContainsFocus)
        {
            _toastApp = (apk.Label.Length > 0 ? apk.Label : Path.GetFileNameWithoutExtension(apk.FilePath)) +
                        (apk.VersionName.Length > 0 ? $" {apk.VersionName}" : "");
            _toastClean = clean;
            _toastBatch.Add((name, error, sw.Elapsed));
            _toastTimer.Stop();   // gom các máy xong gần nhau thành 1 thông báo
            _toastTimer.Start();
        }
        return error == null;
    }

    // Windows xếp hàng thông báo (~10 giây/cái) → nhiều máy xong cùng lúc thì gộp lại, không thì máy cuối báo rất trễ
    private readonly List<(string Name, string? Error, TimeSpan Time)> _toastBatch = [];
    private string _toastApp = "";
    private bool _toastClean;   // lượt cài có gỡ bản cũ (mất dữ liệu) → ghi rõ trong thông báo
    private readonly System.Windows.Forms.Timer _toastTimer = new() { Interval = 1500 };

    // "INSTALL_FAILED_X. Giải thích...\n..." → "Giải thích..." (dễ đọc hơn mã lỗi)
    private static string ShortReason(string error)
    {
        var first = error.Split('\n')[0];
        var dot = first.StartsWith("INSTALL_") ? first.IndexOf(". ") : -1;
        return (dot > 0 ? first[(dot + 2)..] : first).TrimEnd('.');
    }

    private static string DeviceLabel(string name) => name.StartsWith("máy", StringComparison.OrdinalIgnoreCase) ? name : "máy " + name;

    private void FlushInstallToasts()
    {
        _toastTimer.Stop();
        if (_toastBatch.Count == 0) return;
        var items = _toastBatch.ToList();
        _toastBatch.Clear();

        if (items.Count == 1)
        {
            var (name, error, time) = items[0];
            if (error == null)
                Toast($"✓ {(_toastClean ? "Đã gỡ bản cũ & cài xong" : "Đã cài xong")} {DeviceLabel(name)}",
                      $"{_toastApp}  ({time.TotalSeconds:0}s)" + (_toastClean ? "\nDữ liệu game đã bị xoá (như mới cài)." : ""), ToolTipIcon.Info);
            else Toast($"✗ Cài thất bại {DeviceLabel(name)}", $"{_toastApp}\n{error}", ToolTipIcon.Error);
            return;
        }

        var ok = items.Count(i => i.Error == null);
        var title = (ok == items.Count ? $"✓ Đã cài xong {items.Count} máy"
            : ok == 0 ? $"✗ Cài thất bại {items.Count} máy"
            : $"Cài xong {ok}/{items.Count} máy") + (_toastClean && ok > 0 ? " (đã gỡ bản cũ)" : "");
        var lines = items.OrderBy(i => i.Error != null).Select(i =>
            i.Error == null ? $"✓ {i.Name}" : $"✗ {i.Name}: {ShortReason(i.Error)}");
        var text = _toastApp + "\n" + string.Join("\n", lines);
        Toast(title, text.Length > 250 ? text[..247] + "..." : text, ok == items.Count ? ToolTipIcon.Info : ToolTipIcon.Warning);
    }

    /// <summary>Trả về null nếu cài xong, ngược lại là lý do thất bại.</summary>
    private async Task<string?> InstallOneCoreAsync(SavedApk apk, string name, string target, bool clean, bool interactive)
    {
        if (clean)
        {
            // Máy chưa cài app thì uninstall báo lỗi "Unknown package" — bỏ qua, vẫn cài tiếp
            var u = await Adb.RunAsync(["-s", target, "uninstall", apk.PackageName], timeoutMs: 120000);
            Log(u.Output.Contains("Success") ? $"[{name}] Đã gỡ bản cũ {apk.PackageName}" : $"[{name}] Chưa có bản cũ để gỡ",
                Gray);
        }

        var args = new List<string> { "-s", target, "install", "-r" };
        if (_optDowngrade.Checked) args.Add("-d");
        if (_optGrant.Checked) args.Add("-g");
        args.Add(apk.FilePath);

        Log($"[{name}] Đang cài...");
        var sw = Stopwatch.StartNew();
        var r = await Adb.RunAsync(args, line =>
        {
            if (line.Trim().Length > 0) Log($"[{name}]   {line.Trim()}", Gray);
        }, timeoutMs: 15 * 60 * 1000);

        if (!r.Output.Contains("Success"))
        {
            var code = Regex.Match(r.Output, @"INSTALL_[A-Z_]+").Value;
            var reason = code.Length > 0 ? $"{code}. {Explain(code)}".Trim() : AdbReason(r.Output);
            Log($"[{name}] Cài thất bại: {reason}", Red);

            var pkg = apk.PackageName.Length > 0 ? apk.PackageName
                : Regex.Match(r.Output, @"(?:Existing package|Package) ([\w\.]+)") is { Success: true } pm ? pm.Groups[1].Value : "";
            if (code is not ("INSTALL_FAILED_UPDATE_INCOMPATIBLE" or "INSTALL_FAILED_VERSION_DOWNGRADE") || pkg.Length == 0)
                return reason;
            if (!interactive)
            {
                // Tự cài không bao giờ tự gỡ app (mất dữ liệu) → để người dùng tự quyết
                Log($"[{name}] Tự cài không gỡ app cũ. Bấm CÀI ĐẶT để chọn gỡ rồi cài lại.", Orange);
                return reason + "\nBấm CÀI ĐẶT trong tool để gỡ bản cũ rồi cài lại.";
            }
            if (!Confirm($"[{name}] {Explain(code)}\n\nGỡ bản đang cài ({pkg}) rồi cài lại?\nDữ liệu game trên máy này sẽ bị XOÁ."))
                return reason;

            Log($"[{name}] Gỡ {pkg}...");
            LogOutput(await Adb.RunAsync(["-s", target, "uninstall", pkg], timeoutMs: 120000), $"[{name}]");
            r = await Adb.RunAsync(args, line =>
            {
                if (line.Trim().Length > 0) Log($"[{name}]   {line.Trim()}", Gray);
            }, timeoutMs: 15 * 60 * 1000);
            if (!r.Output.Contains("Success"))
            {
                string retryReason = AdbReason(r.Output);
                Log($"[{name}] Cài lại vẫn thất bại: {retryReason}", Red);
                return "Gỡ rồi cài lại vẫn thất bại: " + retryReason;
            }
        }

        Log($"[{name}] ✓ Cài xong ({sw.Elapsed.TotalSeconds:0.0}s)", Green);
        if (_optLaunch.Checked) await LaunchOnAsync(name, target, apk.PackageName);
        return null;
    }

    // Lấy lý do từ chính output của adb (bỏ dòng tiến trình và phần đầu "failed to install <file>:")
    private static string AdbReason(string output)
    {
        List<string> lines = new List<string>();
        foreach (string raw in output.Split('\n'))
        {
            string line = Regex.Replace(raw.Trim(), @"^adb(\.exe)?: failed to install .*?\.apk:", "").Trim();
            if (line.Length > 0 && !line.StartsWith("Performing "))
                lines.Add(line);
        }

        string reason;
        if (lines.Count > 0)
            reason = string.Join(" ", lines);
        else
            reason = "Máy không trả về lý do (kết nối có thể bị đóng giữa chừng).";
        return reason;
    }

    /// <summary>Thông báo Windows ở góc màn hình (bấm vào → mở tool).</summary>
    private void Toast(string title, string text, ToolTipIcon icon)
    {
        if (IsDisposed) return;
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text.Length > 0 ? text : " ";
        _tray.BalloonTipIcon = icon;
        _tray.ShowBalloonTip(10_000);
    }

    private static string Explain(string code) => code switch
    {
        "INSTALL_FAILED_UPDATE_INCOMPATIBLE" => "Chữ ký (keystore) khác bản đang cài trên máy.",
        "INSTALL_FAILED_VERSION_DOWNGRADE" => "versionCode thấp hơn bản đang cài (thử tick \"Cho phép hạ version\").",
        "INSTALL_FAILED_INSUFFICIENT_STORAGE" => "Điện thoại hết bộ nhớ.",
        "INSTALL_FAILED_USER_RESTRICTED" => "Bị từ chối trên điện thoại (Xiaomi: bật \"Install via USB\" trong Developer options).",
        "INSTALL_FAILED_NO_MATCHING_ABIS" => "APK không hỗ trợ CPU của máy (kiểm tra ARMv7/ARM64 trong Player Settings).",
        "INSTALL_FAILED_OLDER_SDK" => "Android trên máy thấp hơn Minimum API Level của APK.",
        "INSTALL_PARSE_FAILED_NO_CERTIFICATES" => "APK chưa được ký.",
        "INSTALL_FAILED_TEST_ONLY" => "APK test-only.",
        _ => "",
    };

    private async Task LaunchOnAsync(string name, string target, string pkg)
    {
        if (pkg.Length == 0)
        {
            Log($"[{name}] Không biết package name (thiếu aapt) nên không mở app được.", Orange);
            return;
        }
        var r = await Adb.RunAsync(["-s", target, "shell", "monkey", "-p", pkg, "-c", "android.intent.category.LAUNCHER", "1"], timeoutMs: 20000);
        if (r.Output.Contains("Events injected")) Log($"[{name}] Đã mở {pkg}", Gray);
        else LogOutput(r, $"[{name}]");
    }

    private async Task LaunchAsync()
    {
        if (!EnsureAdb()) return;
        if (SelectedApk() is not { } apk) return;
        await UpdateApkInfoAsync(apk);
        foreach (var (name, target) in await ConnectCheckedAsync())
            await LaunchOnAsync(name, target, apk.PackageName);
    }

    private async Task UninstallAsync()
    {
        if (!EnsureAdb()) return;
        if (SelectedApk() is not { } apk) return;
        await UpdateApkInfoAsync(apk);
        if (apk.PackageName.Length == 0)
        {
            Info("Không đọc được package name của APK này (thiếu aapt).");
            return;
        }
        var names = string.Join(", ", CheckedDeviceRows().Select(r => r.Name));
        if (names.Length == 0)
        {
            Info("Tick chọn thiết bị trước.");
            return;
        }
        if (!Confirm($"Gỡ {apk.PackageName} trên: {names}?\nDữ liệu app trên máy sẽ bị xoá.")) return;
        foreach (var (name, target) in await ConnectCheckedAsync())
        {
            var r = await Adb.RunAsync(["-s", target, "uninstall", apk.PackageName], timeoutMs: 120000);
            Log($"[{name}] Gỡ {apk.PackageName}: {r.Output.Trim()}", r.Output.Contains("Success") ? Green : Red);
        }
    }

    /// <summary>
    /// Như cài mới mà không gỡ app: tắt app (am force-stop) → xoá dữ liệu (pm clear) → mở lại.
    /// Chạy song song trên các máy đã tick.
    /// </summary>
    private async Task ClearDataAsync()
    {
        if (!EnsureAdb()) return;
        if (SelectedApk() is not { } apk)
        {
            Info("Chọn APK của game trong danh sách (để biết package cần xoá data).");
            return;
        }
        await UpdateApkInfoAsync(apk);
        var pkg = apk.PackageName;
        if (pkg.Length == 0)
        {
            Info("Không đọc được package name của APK này (thiếu aapt).");
            return;
        }
        var names = string.Join(", ", CheckedDeviceRows().Select(r => r.Name));
        if (names.Length == 0)
        {
            Info("Tick chọn thiết bị trước.");
            return;
        }
        if (!Confirm($"Xoá toàn bộ dữ liệu của {pkg} trên: {names}?\n\n" +
                     "App sẽ bị tắt, xoá data (như mới cài, không gỡ app) rồi mở lại.\nKhông khôi phục được.")) return;

        var targets = await ConnectCheckedAsync();
        await Task.WhenAll(targets.Select(async t =>
        {
            var (name, target) = t;
            await Adb.RunAsync(["-s", target, "shell", "am", "force-stop", pkg], timeoutMs: 20000);
            var r = await Adb.RunAsync(["-s", target, "shell", "pm", "clear", pkg], timeoutMs: 60000);
            if (!r.Output.Contains("Success"))
            {
                var reason = r.Output.Contains("Unknown package") || r.Output.Contains("not found") ? " (máy chưa cài app này)" : "";
                Log($"[{name}] Xoá data {pkg} thất bại{reason}: {r.Output.Trim()}", Red);
                return;
            }
            Log($"[{name}] ✓ Đã xoá data {pkg}", Green);
            await LaunchOnAsync(name, target, pkg);
        }));
    }
}
