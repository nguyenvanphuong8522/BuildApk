using System.Diagnostics;

namespace ApkInstaller;

/// <summary>Duyệt file trên một điện thoại và lấy về máy tính. Không modal, mỗi máy một cửa sổ.</summary>
internal sealed class PhoneFilesForm : Form
{
    /// <summary>Mục trong ô "Đi nhanh tới".</summary>
    private sealed class Place
    {
        public string Name = "";
        public string Path = "";
        public override string ToString() => Name;
    }

    private const int NameColumn = 0;
    private const int SizeColumn = 1;
    private const int TimeColumn = 2;

    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);

    private readonly AppData _data;
    private readonly TextBox _path = new() { Dock = DockStyle.Fill, Margin = new Padding(3, 5, 3, 3) };
    private readonly Button _up = new() { Text = "↑ Lên", AutoSize = true, Height = 30 };
    private readonly Button _refresh = new() { Text = "Làm mới", AutoSize = true, Height = 30 };
    private readonly ComboBox _places = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, Margin = new Padding(3, 5, 3, 3) };
    private readonly ListView _list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Fill };
    private readonly Button _pull = new() { Width = 170, Height = 34 };
    private readonly Button _changeDir = new() { Text = "Đổi chỗ lưu...", AutoSize = true, Height = 34 };
    private readonly Button _openDir = new() { Text = "Mở chỗ lưu", AutoSize = true, Height = 34 };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };

    private List<PhoneFile> _files = [];
    private string _folder = "";
    private int _sortColumn = NameColumn;
    private bool _loading;
    private CancellationTokenSource? _cancel;   // khác null = đang lấy file
    private PhoneFile? _pulling;
    private string _pullingOrder = "";
    private string _localPath = "";
    private string _lastSaved = "";

    /// <summary>Máy đang xem (DeviceRow.Key): mỗi máy một cửa sổ.</summary>
    public string DeviceKey { get; }

    /// <summary>adb serial; cổng Wi-Fi đổi sau khi kết nối lại nên cập nhật được.</summary>
    public string Target;

    private string SaveDir => SaveFolders.PhoneFiles(_data);

    public PhoneFilesForm(string deviceKey, string deviceName, string target, AppData data, Icon? icon)
    {
        DeviceKey = deviceKey;
        Target = target;
        _data = data;
        Text = $"File trên máy — {deviceName}";
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(760, 600);
        MinimumSize = new Size(600, 380);
        StartPosition = FormStartPosition.CenterScreen;
        if (icon != null)
            Icon = icon;

        TableLayoutPanel top = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_up, 0, 0);
        top.Controls.Add(_path, 1, 0);
        top.Controls.Add(_refresh, 2, 0);
        top.Controls.Add(_places, 3, 0);

        ImageList icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(16, 16) };
        icons.Images.Add(SystemIcons.GetStockIcon(StockIconId.Folder, 16));
        icons.Images.Add(SystemIcons.GetStockIcon(StockIconId.DocumentNoAssociation, 16));
        _list.SmallImageList = icons;
        _list.Columns.Add("Tên", 430);
        _list.Columns.Add("Dung lượng", 100, HorizontalAlignment.Right);
        _list.Columns.Add("Sửa lúc", 140);

        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(_pull);
        buttons.Controls.Add(_changeDir);
        buttons.Controls.Add(_openDir);

        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(10) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(top, 0, 0);
        table.Controls.Add(_list, 0, 1);
        table.Controls.Add(buttons, 0, 2);
        table.Controls.Add(_status, 0, 3);
        Controls.Add(table);

        FillPlaces();
        UpdateButtons();
        Shown += OnShown;
        FormClosing += OnFormClosing;
        FormClosed += OnFormClosed;
        _up.Click += OnUpClick;
        _refresh.Click += OnRefreshClick;
        _path.KeyDown += OnPathKeyDown;
        _places.SelectionChangeCommitted += OnPlaceChosen;
        _list.ItemActivate += OnItemActivate;
        _list.KeyDown += OnListKeyDown;
        _list.ColumnClick += OnColumnClick;
        _list.SelectedIndexChanged += OnSelectionChanged;
        _pull.Click += OnPullClick;
        _changeDir.Click += OnChangeDirClick;
        _openDir.Click += OnOpenDirClick;
        _timer.Tick += OnTimerTick;
    }

    private void FillPlaces()
    {
        AddPlace("Đi nhanh tới...", "");
        AddPlace("Bộ nhớ trong", PhoneFiles.Root);
        AddPlace("Download", PhoneFiles.Root + "/Download");
        AddPlace("Ảnh chụp bằng camera", PhoneFiles.Root + "/DCIM");
        AddPlace("Pictures", PhoneFiles.Root + "/Pictures");
        AddPlace("Movies", PhoneFiles.Root + "/Movies");

        List<string> packages = new List<string>();
        foreach (SavedApk apk in _data.Apks)
        {
            if (apk.PackageName.Length > 0 && !packages.Contains(apk.PackageName))
            {
                packages.Add(apk.PackageName);
                string name = apk.Label.Length > 0 ? apk.Label : apk.PackageName;
                AddPlace("Dữ liệu game " + name, $"{PhoneFiles.Root}/Android/data/{apk.PackageName}/files");
            }
        }
        _places.SelectedIndex = 0;
    }

    private void AddPlace(string name, string path) => _places.Items.Add(new Place { Name = name, Path = path });

    // ---------- Duyệt thư mục ----------

    private async void OnShown(object? sender, EventArgs e)
    {
        if (_data.PhoneFolder.Length > 0)
            await OpenFolderAsync(_data.PhoneFolder);
        if (_folder.Length == 0 && !IsDisposed)   // lần đầu, hoặc máy này không có thư mục xem lần trước
            await OpenFolderAsync(PhoneFiles.Root);
    }

    private async Task OpenFolderAsync(string folder)
    {
        if (!_loading && _cancel == null)
        {
            folder = PhoneFiles.Normalize(folder);
            _loading = true;
            UpdateButtons();
            ShowStatus($"Đang mở {folder}...", Color.Gray);
            try
            {
                List<PhoneFile> files = await PhoneFiles.ListAsync(Target, folder);
                if (!IsDisposed)
                {
                    _files = files;
                    _folder = folder;
                    FillList();
                    ShowSelection();
                    _data.PhoneFolder = folder;
                    _data.Save();
                }
            }
            catch (InvalidOperationException ex)
            {
                ShowStatus(ex.Message, Red);
            }
            _loading = false;
            if (!IsDisposed)
            {
                _path.Text = _folder;
                UpdateButtons();
            }
        }
    }

    private void FillList()
    {
        _files.Sort(Compare);
        ListViewItem[] items = new ListViewItem[_files.Count];
        for (int i = 0; i < _files.Count; i++)
        {
            PhoneFile file = _files[i];
            string size = "";
            if (!file.IsFolder && file.Size < 1024)
                size = $"{file.Size} B";
            else if (!file.IsFolder)
                size = MainForm.FormatSize(file.Size);
            items[i] = new ListViewItem([file.Name, size, file.Modified.ToString("dd/MM/yyyy HH:mm")], file.IsFolder ? 0 : 1) { Tag = file };
        }
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(items);
        _list.EndUpdate();
    }

    /// <summary>Thư mục luôn đứng trước. Theo tên thì A → Z; theo dung lượng / thời gian thì lớn nhất / mới nhất trước.</summary>
    private int Compare(PhoneFile a, PhoneFile b)
    {
        int result = b.IsFolder.CompareTo(a.IsFolder);
        if (result == 0 && _sortColumn == SizeColumn)
            result = b.Size.CompareTo(a.Size);
        else if (result == 0 && _sortColumn == TimeColumn)
            result = b.Modified.CompareTo(a.Modified);
        if (result == 0)
            result = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
        return result;
    }

    private async void OnUpClick(object? sender, EventArgs e) => await OpenFolderAsync(PhoneFiles.Parent(_folder));

    private async void OnRefreshClick(object? sender, EventArgs e) => await OpenFolderAsync(_folder);

    private async void OnPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            await OpenFolderAsync(_path.Text);
        }
    }

    private async void OnPlaceChosen(object? sender, EventArgs e)
    {
        if (_places.SelectedItem is Place { Path.Length: > 0 } place)
        {
            _places.SelectedIndex = 0;
            await OpenFolderAsync(place.Path);
        }
    }

    private async void OnItemActivate(object? sender, EventArgs e)
    {
        List<PhoneFile> selected = SelectedFiles();
        if (selected.Count == 1 && selected[0].IsFolder)
            await OpenFolderAsync(selected[0].Path);
        else if (_cancel == null)
            await PullSelectedAsync();
    }

    private async void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Back)
            await OpenFolderAsync(PhoneFiles.Parent(_folder));
    }

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        _sortColumn = e.Column;
        FillList();
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        if (!_loading && _cancel == null)
            ShowSelection();
    }

    private List<PhoneFile> SelectedFiles()
    {
        List<PhoneFile> selected = new List<PhoneFile>();
        foreach (ListViewItem item in _list.SelectedItems)
            selected.Add((PhoneFile)item.Tag!);
        return selected;
    }

    private void ShowSelection()
    {
        List<PhoneFile> selected = SelectedFiles();
        if (selected.Count == 0)
            ShowStatus($"{_files.Count} mục. Bấm đúp để vào thư mục; chọn file (giữ Ctrl để chọn nhiều) rồi bấm Lấy về máy tính.", Color.Gray);
        else
        {
            long size = 0;
            foreach (PhoneFile file in selected)
            {
                if (!file.IsFolder)
                    size += file.Size;
            }
            ShowStatus($"Đã chọn {selected.Count} mục, các file nặng {MainForm.FormatSize(size)}. Sẽ lưu vào {SaveDir}", Color.Gray);
        }
    }

    // ---------- Lấy file ----------

    private async void OnPullClick(object? sender, EventArgs e)
    {
        if (_cancel != null)
            _cancel.Cancel();
        else
            await PullSelectedAsync();
    }

    private async Task PullSelectedAsync()
    {
        List<PhoneFile> files = SelectedFiles();
        if (files.Count == 0)
            ShowStatus("Chưa chọn file nào. Bấm vào file cần lấy trước (giữ Ctrl để chọn nhiều).", Red);
        else
        {
            using CancellationTokenSource cancel = new CancellationTokenSource();
            _cancel = cancel;
            UpdateButtons();
            _timer.Start();
            int done = 0;
            string error = "";
            try
            {
                string saveDir = SaveDir;
                Directory.CreateDirectory(saveDir);
                for (int i = 0; i < files.Count && !cancel.IsCancellationRequested; i++)
                {
                    _pulling = files[i];
                    _pullingOrder = files.Count > 1 ? $" {i + 1}/{files.Count}" : "";
                    _localPath = PhoneFiles.UniquePath(saveDir, files[i]);
                    ShowProgress();
                    string result = await PhoneFiles.PullAsync(Target, files[i], _localPath, cancel.Token);
                    if (result.Length == 0)
                    {
                        done++;
                        _lastSaved = _localPath;
                    }
                    else
                        error = $"{files[i].Name}: {result}";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
            }

            bool cancelled = cancel.IsCancellationRequested;
            _cancel = null;
            _pulling = null;
            if (!IsDisposed)
            {
                _timer.Stop();
                UpdateButtons();
                if (cancelled)
                    ShowStatus($"Đã huỷ. Lấy xong {done}/{files.Count} mục.", Red);
                else if (error.Length > 0)
                    ShowStatus($"Lấy được {done}/{files.Count} mục. Lỗi: {error}", Red);
                else
                    ShowStatus($"✓ Đã lấy {done} mục về {SaveDir}", Green);
            }
        }
    }

    private void OnTimerTick(object? sender, EventArgs e) => ShowProgress();

    private void ShowProgress()
    {
        if (_pulling != null)
        {
            string percent = "";
            FileInfo local = new FileInfo(_localPath);
            if (!_pulling.IsFolder && _pulling.Size > 0 && local.Exists)
                percent = $"  {100 * local.Length / _pulling.Size}% của {MainForm.FormatSize(_pulling.Size)}";
            ShowStatus($"Đang lấy{_pullingOrder}: {_pulling.Name}{percent}", Color.Gray);
        }
    }

    private void OnChangeDirClick(object? sender, EventArgs e)
    {
        using FolderBrowserDialog dlg = new FolderBrowserDialog
        {
            Description = "Lưu file lấy từ điện thoại vào", UseDescriptionForTitle = true, InitialDirectory = SaveDir,
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _data.PhoneSaveDir = dlg.SelectedPath;
            _data.Save();
            ShowSelection();
        }
    }

    private void OnOpenDirClick(object? sender, EventArgs e)
    {
        string dir = SaveDir;
        Directory.CreateDirectory(dir);
        if (File.Exists(_lastSaved) || Directory.Exists(_lastSaved))
            Process.Start("explorer.exe", $"/select,\"{_lastSaved}\"");
        else
            Process.Start("explorer.exe", $"\"{dir}\"");
    }

    private void UpdateButtons()
    {
        bool pulling = _cancel != null;
        bool idle = !pulling && !_loading;
        _pull.Text = pulling ? "■ Huỷ" : "⬇ Lấy về máy tính";
        _pull.Enabled = !_loading;
        _up.Enabled = idle && _folder.Length > 1;
        _refresh.Enabled = idle && _folder.Length > 0;
        _path.ReadOnly = !idle;
        _places.Enabled = idle;
        _changeDir.Enabled = idle;
    }

    // Đóng cửa sổ khi đang lấy file = huỷ
    private void OnFormClosing(object? sender, FormClosingEventArgs e) => _cancel?.Cancel();

    private void OnFormClosed(object? sender, FormClosedEventArgs e) => _timer.Dispose();

    private void ShowStatus(string text, Color color)
    {
        if (!IsDisposed)
        {
            _status.Text = text;
            _status.ForeColor = color;
        }
    }
}
