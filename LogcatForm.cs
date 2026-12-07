using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Một dòng logcat thô (định dạng -v threadtime).</summary>
internal sealed record LogLine(string Time, int Pid, int Tid, char Level, string Tag, string Message);

/// <summary>
/// Một "log" như trong Console của Unity: dòng đầu là nội dung, các dòng sau (stack trace) cùng pid/tid/mức/tag/thời điểm
/// được gom vào. Unity trên Android ghi mỗi Debug.Log thành nhiều dòng logcat, kết thúc bằng một dòng trống.
/// </summary>
internal sealed class LogEntry(LogLine first)
{
    public readonly string Time = first.Time;
    public readonly int Pid = first.Pid, Tid = first.Tid;
    public readonly char Level = first.Level;
    public readonly string Tag = first.Tag;
    public readonly List<string> Lines = [first.Message];

    public string FirstLine => Lines[0];
    public string FullText => string.Join("\n", Lines);
    public string Key => $"{Level}|{Tag}|{FullText}";   // khoá để gom (Collapse) các log giống hệt nhau

    public bool Continues(LogLine l) =>
        l.Pid == Pid && l.Tid == Tid && l.Level == Level && l.Tag == Tag && l.Time == Time && Pid > 0;

    public string ToText() => Pid > 0
        ? string.Join(Environment.NewLine, Lines.Select(m => $"{Time} {Pid,5} {Tid,5} {Level} {Tag}: {m}"))
        : string.Join(Environment.NewLine, Lines);
}

/// <summary>Một dòng đang hiện: một log, hoặc (khi Gom giống nhau) một nhóm log giống hệt nhau.</summary>
internal sealed class ViewRow(LogEntry entry)
{
    public LogEntry Entry = entry;   // log mới nhất của nhóm
    public int Count = 1;
}

/// <summary>Xem logcat của một máy, kiểu Console của Unity: gom stack trace, Collapse, bật/tắt Log/Warning/Error.</summary>
internal sealed partial class LogcatForm : Form
{
    private const int MaxEntries = 100_000;   // giữ tối đa trong bộ nhớ; quá thì bỏ log cũ nhất

    private readonly Func<List<(string Name, string Serial)>> _devices;
    private readonly ComboBox _deviceBox = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, Margin = new Padding(3, 5, 3, 3) };
    private readonly Button _startButton = new() { Text = "▶ Bắt đầu", AutoSize = true, Margin = new Padding(3) };
    private readonly CheckBox _collapse = Toggle("Gom giống nhau", true);
    private readonly CheckBox _showLog = Toggle("ⓘ 0", true);
    private readonly CheckBox _showWarn = Toggle("⚠ 0", true);
    private readonly CheckBox _showError = Toggle("⛔ 0", true);
    private readonly TextBox _searchBox = new() { Width = 220, Margin = new Padding(3, 5, 3, 3), PlaceholderText = "Tìm (tag hoặc nội dung)..." };
    private readonly CheckBox _unityOnly = new() { Text = "Chỉ log Unity", AutoSize = true, Checked = true, Margin = new Padding(10, 7, 3, 3) };
    private readonly CheckBox _appOnly = new() { Text = "Chỉ app:", AutoSize = true, Margin = new Padding(10, 7, 0, 3) };
    private readonly TextBox _packageBox = new() { Width = 240, Margin = new Padding(0, 5, 3, 3), PlaceholderText = "com.company.game" };
    private readonly CheckBox _pauseBox = new() { Text = "Tạm dừng", AutoSize = true, Margin = new Padding(10, 7, 3, 3) };
    private readonly CheckBox _autoScroll = new() { Text = "Tự cuộn", AutoSize = true, Checked = true, Margin = new Padding(3, 7, 3, 3) };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, VirtualMode = true, FullRowSelect = true, HideSelection = false,
        Font = new Font("Consolas", 9f), HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly TextBox _detail = new()
    {
        Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
        Font = new Font("Consolas", 9f), BackColor = Color.White,
    };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0) };
    private readonly System.Windows.Forms.Timer _flushTimer = new() { Interval = 150 };
    private readonly System.Windows.Forms.Timer _pidTimer = new() { Interval = 2000 };

    private readonly List<LogEntry> _all = [];
    private readonly List<ViewRow> _view = [];
    private readonly Dictionary<string, ViewRow> _groups = [];   // Gom giống nhau: khoá → dòng đang hiện
    private readonly ConcurrentQueue<LogLine> _incoming = new();
    private readonly HashSet<int> _appPids = [];   // mọi PID app từng có (app khởi động lại → PID mới, vẫn giữ log cũ)
    private LogEntry? _open;          // log đang nhận thêm dòng stack trace
    private long _openTick;
    private int _countLog, _countWarn, _countError;
    private Process? _proc;
    private string? _serial;
    private string _deviceName = "";
    private bool _readingPid;

    private static CheckBox Toggle(string text, bool on) => new()
    {
        Text = text, Appearance = Appearance.Button, AutoSize = true, Checked = on, Margin = new Padding(2, 3, 2, 3),
        FlatStyle = FlatStyle.System,
    };

    public LogcatForm(Func<List<(string Name, string Serial)>> devices, string? serial, string package, Icon? icon)
    {
        _devices = devices;
        Text = "Logcat";
        Icon = icon;
        Font = new Font("Segoe UI", 9f);
        Size = new Size(1300, 800);
        MinimumSize = new Size(800, 400);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _packageBox.Text = package;
        _appOnly.Checked = package.Length > 0;
        _showWarn.ForeColor = WarnColor;
        _showError.ForeColor = ErrorColor;

        _list.Columns.Add("Thời gian", 150);
        _list.Columns.Add("", 26);
        _list.Columns.Add("Tag", 150);
        _list.Columns.Add("Nội dung", 860);
        _list.Columns.Add("Số lần", 60, HorizontalAlignment.Right);
        _list.RetrieveVirtualItem += (_, e) => e.Item = MakeItem(_view[e.ItemIndex]);
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(_list, true);   // tránh nháy khi log chạy nhanh
        _list.SelectedIndexChanged += (_, _) => ShowDetail();
        _list.VirtualItemsSelectionRangeChanged += (_, _) => ShowDetail();
        _list.ContextMenuStrip = new ContextMenuStrip();
        _list.ContextMenuStrip.Items.Add("Copy (cả stack trace)", null, (_, _) => CopySelected());
        _list.ContextMenuStrip.Items.Add("Chỉ xem tag này", null, (_, _) => { if (SelectedRows().FirstOrDefault() is { } r) _searchBox.Text = r.Entry.Tag; });

        var tips = new ToolTip();
        tips.SetToolTip(_collapse, "Như nút Collapse của Unity: log giống hệt nhau (cả stack trace) chỉ hiện 1 dòng, kèm số lần");
        tips.SetToolTip(_unityOnly, "Chỉ giữ log có tag đúng bằng \"Unity\" (Debug.Log / LogWarning / LogError / Exception)\n" +
                                    "và các tag báo crash: " + string.Join(", ", CrashTags) + ".\n" +
                                    "Ẩn log hệ thống chạy trong process game như ViewRootImpl, InsetsController, SurfaceView...");
        tips.SetToolTip(_showLog, "Hiện / ẩn log thường (Verbose, Debug, Info)");
        tips.SetToolTip(_showWarn, "Hiện / ẩn Warning");
        tips.SetToolTip(_showError, "Hiện / ẩn Error và crash");

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4, 4, 4, 2), WrapContents = true };
        bar.Controls.AddRange(
        [
            new Label { Text = "Máy:", AutoSize = true, Margin = new Padding(3, 8, 0, 3) }, _deviceBox, _startButton,
            Button("Xoá", ClearAsync, "Xoá log đang hiện và log cũ trên máy (logcat -c)"),
            _collapse, _pauseBox, _autoScroll, _unityOnly, _appOnly, _packageBox, _searchBox,
            _showLog, _showWarn, _showError,
            Button("Lưu file...", SaveAsync, "Lưu các log đang hiện (đã lọc, đủ stack trace) ra file .txt"),
        ]);

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_detail);
        Controls.Add(split);
        Controls.Add(bar);
        Controls.Add(_status);
        Load += (_, _) => split.SplitterDistance = Math.Max(100, split.Height - 170);   // khung chi tiết ~170px như Unity

        FillDevices(serial);
        _startButton.Click += async (_, _) => { if (_proc != null) Stop(); else await StartAsync(); };
        _deviceBox.DropDown += (_, _) => FillDevices(_serial);
        _deviceBox.SelectionChangeCommitted += async (_, _) => { Stop(); ClearView(); await StartAsync(); };
        foreach (var t in new[] { _collapse, _showLog, _showWarn, _showError }) t.CheckedChanged += (_, _) => RebuildView();
        _searchBox.TextChanged += (_, _) => RebuildView();
        _unityOnly.CheckedChanged += (_, _) => RebuildView();
        _appOnly.CheckedChanged += async (_, _) => { await RefreshPidsAsync(); RebuildView(); };
        _packageBox.Leave += async (_, _) => { _appPids.Clear(); await RefreshPidsAsync(); RebuildView(); };
        _pauseBox.CheckedChanged += (_, _) => UpdateStatus();
        _flushTimer.Tick += (_, _) => Flush();
        _pidTimer.Tick += async (_, _) => await RefreshPidsAsync();
        KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.C && _list.Focused) { CopySelected(); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.F) { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; }
        };
        Shown += async (_, _) => await StartAsync();
        FormClosed += (_, _) => { Stop(); _flushTimer.Dispose(); _pidTimer.Dispose(); };
        _flushTimer.Start();
        _pidTimer.Start();
    }

    private static Button Button(string text, Func<Task> action, string tip)
    {
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(3) };
        b.Click += async (_, _) => await action();
        new ToolTip().SetToolTip(b, tip);
        return b;
    }

    private void FillDevices(string? select)
    {
        var list = _devices();
        _deviceBox.Items.Clear();
        foreach (var d in list) _deviceBox.Items.Add(new DeviceItem(d.Name, d.Serial));
        var idx = list.FindIndex(d => d.Serial == select);
        _deviceBox.SelectedIndex = idx >= 0 ? idx : list.Count > 0 ? 0 : -1;
    }

    private sealed record DeviceItem(string Name, string Serial)
    {
        public override string ToString() => $"{Name}  ({Serial})";
    }

    // ===================== Đọc logcat =====================

    private async Task StartAsync()
    {
        if (_proc != null) return;
        if (_deviceBox.SelectedItem is not DeviceItem d)
        {
            _status.Text = "Chưa có máy nào đang kết nối. Kết nối máy ở cửa sổ chính rồi bấm ▶ Bắt đầu.";
            return;
        }
        _serial = d.Serial;
        _deviceName = d.Name;
        Text = $"Logcat — {d.Name}";

        var psi = new ProcessStartInfo(Adb.AdbPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        // -T 3000: hiện 3000 dòng gần nhất rồi theo dõi tiếp
        foreach (var a in new[] { "-s", d.Serial, "logcat", "-v", "threadtime", "-T", "3000" }) psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) _incoming.Enqueue(Parse(e.Data)); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _incoming.Enqueue(new LogLine("", 0, 0, '!', "adb", e.Data)); };
        p.Exited += (_, _) =>
        {
            if (IsDisposed) return;
            try { BeginInvoke(() => { if (_proc == p) { _proc = null; p.Dispose(); UpdateStatus("Logcat đã dừng (máy mất kết nối?). Bấm ▶ Bắt đầu để xem tiếp."); } }); }
            catch { }
        };
        try
        {
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _proc = p;
        }
        catch (Exception ex)
        {
            p.Dispose();
            _status.Text = "Không chạy được adb: " + ex.Message;
            return;
        }
        _appPids.Clear();
        await RefreshPidsAsync();
        UpdateStatus();
    }

    private void Stop()
    {
        var p = _proc;
        _proc = null;
        if (p != null)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }   // chỉ tiến trình "adb logcat" này, không đụng adb server
            p.Dispose();
        }
        UpdateStatus();
    }

    [GeneratedRegex(@"^(\d\d-\d\d \d\d:\d\d:\d\d\.\d+)\s+(\d+)\s+(\d+)\s+([VDIWEFA])\s+(.*?)\s*: ?(.*)$")]
    private static partial Regex ThreadtimeRegex();

    private static LogLine Parse(string raw)
    {
        var m = ThreadtimeRegex().Match(raw);
        return m.Success
            ? new LogLine(m.Groups[1].Value, int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), m.Groups[4].Value[0],
                m.Groups[5].Value, m.Groups[6].Value.TrimEnd())
            : new LogLine("", 0, 0, '-', "", raw);   // "--------- beginning of main" ...
    }

    /// <summary>Lọc "Chỉ app": hỏi PID hiện tại của package (app khởi động lại thì PID đổi).</summary>
    private async Task RefreshPidsAsync()
    {
        var pkg = _packageBox.Text.Trim();
        if (!_appOnly.Checked || pkg.Length == 0 || _serial == null || _readingPid || _proc == null) return;
        _readingPid = true;
        try
        {
            var r = await Adb.RunAsync(["-s", _serial, "shell", "pidof", pkg], timeoutMs: 5000);
            var added = false;
            foreach (var part in r.Output.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(part, out var pid)) added |= _appPids.Add(pid);
            if (added) RebuildView();   // log trước khi biết PID cũng hiện ra
            UpdateStatus();
        }
        finally { _readingPid = false; }
    }

    // ===================== Gom dòng thành log =====================

    private void Flush()
    {
        if (_pauseBox.Checked) return;
        var changed = false;
        while (_incoming.TryDequeue(out var l))
        {
            changed = true;
            if (_open != null && _open.Continues(l))
            {
                if (l.Message.Trim().Length == 0) { Commit(); continue; }   // Unity kết thúc mỗi log bằng 1 dòng trống
                _open.Lines.Add(l.Message);
                _openTick = Environment.TickCount64;
                continue;
            }
            Commit();
            if (l.Pid > 0 && l.Message.Trim().Length == 0) continue;   // dòng trống lẻ
            _open = new LogEntry(l);
            _openTick = Environment.TickCount64;
        }
        // Không có dòng tiếp theo trong ~250ms → log đã đủ, đưa lên danh sách
        if (_open != null && Environment.TickCount64 - _openTick > 250) { Commit(); changed = true; }
        if (!changed) return;

        if (_all.Count > MaxEntries)
        {
            _all.RemoveRange(0, _all.Count - MaxEntries);
            RebuildView();
            return;
        }
        _list.VirtualListSize = _view.Count;
        _list.Invalidate();   // số lần của nhóm có thể đã tăng
        if (_autoScroll.Checked && _view.Count > 0) _list.EnsureVisible(_view.Count - 1);
        if (_list.SelectedIndices.Count > 0) ShowDetail();   // cập nhật số lần (×N) của log đang xem
        UpdateStatus();
    }

    private void Commit()
    {
        if (_open == null) return;
        var e = _open;
        _open = null;
        _all.Add(e);
        AddToView(e);
    }

    private void AddToView(LogEntry e)
    {
        if (!PassesFilter(e)) return;
        Count(e);
        if (!LevelShown(e.Level)) return;
        if (_collapse.Checked)
        {
            if (_groups.TryGetValue(e.Key, out var row)) { row.Count++; row.Entry = e; return; }
            _groups[e.Key] = row = new ViewRow(e);
            _view.Add(row);
        }
        else _view.Add(new ViewRow(e));
    }

    // Tag báo game văng: crash của Unity, exception Java, tín hiệu native, tombstone
    private static readonly string[] CrashTags = ["CRASH", "AndroidRuntime", "libc", "DEBUG"];

    // Lọc theo app + chữ tìm (bộ đếm ⓘ ⚠ ⛔ tính trên kết quả này, như Unity)
    private bool PassesFilter(LogEntry e)
    {
        if (e.Level == '!') return true;   // lỗi của adb: luôn hiện
        var crash = CrashTags.Contains(e.Tag);
        if (_unityOnly.Checked && e.Tag != "Unity" && !crash) return false;
        // Tombstone (tag DEBUG) do tiến trình crash_dump ghi, PID khác game → không lọc theo PID
        var pidFree = _unityOnly.Checked && e.Tag == "DEBUG";
        if (!pidFree && _appOnly.Checked && _packageBox.Text.Trim().Length > 0 && (e.Pid == 0 || !_appPids.Contains(e.Pid))) return false;
        var q = _searchBox.Text.Trim();
        return q.Length == 0
               || e.Tag.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Lines.Any(m => m.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    private static int Kind(char level) => level switch { 'W' => 1, 'E' or 'F' or 'A' or '!' => 2, _ => 0 };

    private bool LevelShown(char level) => Kind(level) switch { 1 => _showWarn.Checked, 2 => _showError.Checked, _ => _showLog.Checked };

    private void Count(LogEntry e)
    {
        switch (Kind(e.Level))
        {
            case 1: _countWarn++; break;
            case 2: _countError++; break;
            default: _countLog++; break;
        }
    }

    private void RebuildView()
    {
        var selected = SelectedRows().FirstOrDefault()?.Entry;
        _view.Clear();
        _groups.Clear();
        _countLog = _countWarn = _countError = 0;
        foreach (var e in _all) AddToView(e);
        _list.VirtualListSize = _view.Count;
        _list.SelectedIndices.Clear();
        var keep = selected == null ? -1 : _view.FindIndex(r => r.Entry == selected || r.Entry.Key == selected.Key);
        if (keep >= 0) { _list.SelectedIndices.Add(keep); _list.EnsureVisible(keep); }
        else if (_autoScroll.Checked && _view.Count > 0) _list.EnsureVisible(_view.Count - 1);
        _list.Invalidate();
        ShowDetail();
        UpdateStatus();
    }

    private void ClearView()
    {
        _all.Clear();
        _open = null;
        while (_incoming.TryDequeue(out _)) { }
        RebuildView();
    }

    // ===================== Hiển thị =====================

    private static readonly Color VerboseColor = Color.FromArgb(140, 140, 140);
    private static readonly Color DebugColor = Color.FromArgb(30, 90, 160);
    private static readonly Color WarnColor = Color.FromArgb(200, 110, 0);
    private static readonly Color ErrorColor = Color.FromArgb(200, 30, 30);

    private static ListViewItem MakeItem(ViewRow row)
    {
        var e = row.Entry;
        var item = new ListViewItem(e.Time);
        item.SubItems.Add(e.Level is '-' ? "" : e.Level.ToString());
        item.SubItems.Add(e.Tag);
        item.SubItems.Add(e.Lines.Count > 1 ? $"{e.FirstLine}   ⋯ (+{e.Lines.Count - 1} dòng)" : e.FirstLine);
        item.SubItems.Add(row.Count > 1 ? row.Count.ToString("N0") : "");
        item.ForeColor = e.Level switch
        {
            'V' or '-' => VerboseColor,
            'D' => DebugColor,
            'W' => WarnColor,
            'E' or 'F' or 'A' or '!' => ErrorColor,
            _ => Color.Black,
        };
        if (e.Level is 'F' or 'A') item.BackColor = Color.FromArgb(255, 230, 230);
        return item;
    }

    private void ShowDetail()
    {
        var rows = SelectedRows().ToList();
        if (rows.Count == 0) { _detail.Text = ""; return; }
        var r = rows[0];
        var head = $"{r.Entry.Time}   PID {r.Entry.Pid}   {r.Entry.Level}/{r.Entry.Tag}" + (r.Count > 1 ? $"   (×{r.Count:N0})" : "");
        _detail.Text = head + Environment.NewLine + string.Join(Environment.NewLine, r.Entry.Lines);
    }

    private void UpdateStatus(string? message = null)
    {
        _showLog.Text = $"ⓘ {_countLog:N0}";
        _showWarn.Text = $"⚠ {_countWarn:N0}";
        _showError.Text = $"⛔ {_countError:N0}";
        _startButton.Text = _proc != null ? "■ Dừng" : "▶ Bắt đầu";
        if (message != null) { _status.Text = message; return; }
        var state = _proc != null ? (_pauseBox.Checked ? "⏸ Tạm dừng (vẫn nhận log ngầm)" : "● Đang xem") : "■ Đã dừng";
        var app = _appOnly.Checked && _packageBox.Text.Trim().Length > 0
            ? _appPids.Count > 0 ? $"   app PID: {string.Join(", ", _appPids)}" : "   app chưa chạy (chưa có PID)"
            : "";
        _status.Text = $"{state}   {_deviceName}   hiện {_view.Count:N0} dòng / {_all.Count:N0} log{app}";
    }

    // ===================== Lệnh =====================

    private IEnumerable<ViewRow> SelectedRows() => _list.SelectedIndices.Cast<int>().OrderBy(i => i).Where(i => i < _view.Count).Select(i => _view[i]);

    private void CopySelected()
    {
        var text = string.Join(Environment.NewLine, SelectedRows().Select(r => r.Entry.ToText()));
        if (text.Length > 0) Clipboard.SetText(text);
    }

    private async Task ClearAsync()
    {
        ClearView();
        if (_serial != null) await Adb.RunAsync(["-s", _serial, "logcat", "-c"], timeoutMs: 10000);
    }

    private Task SaveAsync()
    {
        using var dlg = new SaveFileDialog
        {
            Filter = "Text (*.txt)|*.txt",
            FileName = $"logcat_{string.Concat(_deviceName.Split(Path.GetInvalidFileNameChars()))}_{DateTime.Now:yyyyMMdd_HHmmss}.txt",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            File.WriteAllLines(dlg.FileName,
                _view.Select(r => r.Count > 1 ? $"[x{r.Count}] " + r.Entry.ToText() : r.Entry.ToText()), new UTF8Encoding(false));
        return Task.CompletedTask;
    }
}
