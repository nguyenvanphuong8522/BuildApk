using System.Diagnostics;
using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>
/// Quay video màn hình một điện thoại ("adb shell screenrecord"), dừng thì tự lấy file về máy tính rồi xoá trên điện thoại.
/// Không modal: vừa quay vừa xem logcat / dùng cửa sổ chính được.
/// </summary>
internal sealed class ScreenRecordForm : Form
{
    private enum State { Idle, Starting, Recording, Saving, PullFailed }

    private const int MaxSeconds = 180;        // giới hạn của screenrecord
    private const int BitRate = 8_000_000;     // mặc định 20 Mbps: 3 phút ~450 MB, kéo qua Wi-Fi quá lâu
    private const string RemoteDir = "/sdcard/Movies";

    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);

    private readonly string _deviceName;
    private readonly AppData _data;
    private readonly Label _clock = new() { AutoSize = true, Font = new Font("Consolas", 22f), Margin = new Padding(3, 0, 3, 6) };
    private readonly Button _main = new() { Width = 190, Height = 38, Margin = new Padding(3) };
    private readonly Button _folder = new() { Text = "Mở thư mục", AutoSize = true, Height = 38, Margin = new Padding(3) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(400, 0), Margin = new Padding(3, 8, 3, 3) };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };

    private State _state = State.Idle;
    private volatile int _pid;          // tiến trình screenrecord trên điện thoại, để dừng đúng nó
    private DateTime _startedAt;
    private string _fileName = "";
    private string _remotePath = "";
    private string _recordOutput = "";
    private string _savedPath = "";
    private bool _closeWhenDone;

    /// <summary>Máy đang quay (DeviceRow.Key): mỗi máy một cửa sổ.</summary>
    public string DeviceKey { get; }

    /// <summary>adb serial; cổng Wi-Fi đổi sau khi kết nối lại nên cập nhật được.</summary>
    public string Target;

    public bool IsBusy => _state != State.Idle && _state != State.PullFailed;

    private string SaveDir => SaveFolders.Videos(_data);

    public ScreenRecordForm(string deviceKey, string deviceName, string target, AppData data, Icon? icon)
    {
        DeviceKey = deviceKey;
        Target = target;
        _deviceName = deviceName;
        _data = data;
        Text = $"Quay video — {deviceName}";
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        if (icon != null)
            Icon = icon;

        Label hint = new Label
        {
            Text = "Nên mở game trước rồi mới bấm quay, để video đúng chiều ngang.\n" +
                   "Mỗi lần tối đa 3 phút, video không có tiếng. Đang quay thì FPS có thể thấp hơn bình thường.",
            AutoSize = true, MaximumSize = new Size(400, 0), ForeColor = Color.Gray, Margin = new Padding(3, 6, 3, 0),
        };
        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0) };
        buttons.Controls.AddRange([_main, _folder]);
        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(12) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 410));
        table.Controls.Add(_clock, 0, 0);
        table.Controls.Add(buttons, 0, 1);
        table.Controls.Add(hint, 0, 2);
        table.Controls.Add(_status, 0, 3);
        Controls.Add(table);

        _main.Click += OnMainClick;
        _folder.Click += OnFolderClick;
        _timer.Tick += OnTick;
        FormClosing += OnFormClosing;
        FormClosed += OnFormClosed;
        SetState(State.Idle);
        ShowTime(0);
    }

    private async void OnMainClick(object? sender, EventArgs e)
    {
        if (_state == State.Idle)
            await RecordAsync();
        else if (_state == State.Recording)
            await StopAsync();
        else if (_state == State.PullFailed)
            await SaveAsync();
    }

    /// <summary>Quay cho tới khi bấm dừng, hết 3 phút hoặc mất kết nối, rồi lấy video về.</summary>
    private async Task RecordAsync()
    {
        DateTime now = DateTime.Now;
        _fileName = $"{Regex.Replace(_deviceName, @"[^\w\-]+", "_").Trim('_')}_{now:yyyy-MM-dd_HH-mm-ss}.mp4";
        _remotePath = $"{RemoteDir}/ApkInstaller_{now:yyyyMMdd_HHmmss}.mp4";
        _pid = 0;
        ShowTime(0);
        SetState(State.Starting);
        ShowStatus("Đang bắt đầu quay...", Color.Gray);

        // exec: screenrecord giữ nguyên PID vừa in ra → "kill -2" đúng tiến trình này, như bấm Ctrl+C để nó đóng file mp4 đàng hoàng
        string script = $"mkdir -p {RemoteDir}; echo PID $$; exec screenrecord --time-limit {MaxSeconds} --bit-rate {BitRate} {_remotePath}";
        AdbResult r = await Adb.RunAsync(["-s", Target, "shell", script], OnRecordLine, (MaxSeconds + 30) * 1000);
        _pid = 0;
        _recordOutput = Regex.Replace(r.Output, @"PID \d+", "").Trim();
        await SaveAsync();
    }

    // Chạy trên thread nền: chỉ ghi lại PID, giao diện do OnTick cập nhật
    private void OnRecordLine(string line)
    {
        Match m = Regex.Match(line, @"^PID (\d+)");
        if (m.Success)
            _pid = int.Parse(m.Groups[1].Value);
    }

    private async Task StopAsync()
    {
        SetState(State.Saving);
        ShowStatus("Đang dừng quay...", Color.Gray);
        AdbResult r = await Adb.RunAsync(["-s", Target, "shell", $"kill -2 {_pid}"], timeoutMs: 15000);
        if (!r.Ok && _pid > 0)   // _pid = 0: máy đã tự dừng trước khi lệnh tới
            ShowStatus("Không gửi được lệnh dừng (mất kết nối?). Máy sẽ tự dừng khi đủ 3 phút.", Red);
    }

    private async Task SaveAsync()
    {
        SetState(State.Saving);
        ShowStatus("Đang lấy video về máy tính...", Color.Gray);

        string local = Path.Combine(SaveDir, _fileName);
        string error = "";
        bool missing = false;   // điện thoại không tạo được video → không có gì để lấy lại
        try
        {
            Directory.CreateDirectory(SaveDir);
            AdbResult r = await Adb.RunAsync(["-s", Target, "pull", _remotePath, local], timeoutMs: 10 * 60 * 1000);
            FileInfo file = new FileInfo(local);
            missing = r.Output.Contains("No such file") || r.Output.Contains("does not exist") || (r.Ok && file.Exists && file.Length == 0);
            if (missing)
                error = "Máy không quay được video. " + _recordOutput;
            else if (!r.Ok || !file.Exists)
                error = "Chưa lấy được video: " + r.Output.Trim();

            if (error.Length > 0)
                file.Delete();
            if (error.Length == 0 || missing)
                await Adb.RunAsync(["-s", Target, "shell", "rm", "-f", _remotePath], timeoutMs: 15000);
        }
        catch (Exception ex)
        {
            error = "Chưa lấy được video: " + ex.Message;
        }

        if (!IsDisposed)
        {
            if (error.Length == 0)
            {
                _savedPath = local;
                SetState(State.Idle);
                ShowStatus($"✓ Đã lưu {_fileName} ({new FileInfo(local).Length / 1048576.0:0.0} MB)", Green);
            }
            else if (missing)
            {
                SetState(State.Idle);
                ShowStatus(error.Trim(), Red);
            }
            else
            {
                SetState(State.PullFailed);
                ShowStatus($"{error}\nVideo vẫn còn trên điện thoại ({_remotePath}). Kết nối lại máy, bấm \"Quay video...\" " +
                           "ở cửa sổ chính, rồi bấm \"Lấy lại video\".", Red);
            }

            if (_closeWhenDone && error.Length == 0)
                Close();
            _closeWhenDone = false;
        }
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        if (_state == State.Starting && _pid > 0)
        {
            _startedAt = DateTime.Now;
            SetState(State.Recording);
            ShowStatus("● Đang quay", Red);
            if (_closeWhenDone)
                await StopAsync();
        }
        else if (_state == State.Recording)
            ShowTime(Math.Min(MaxSeconds, (int)(DateTime.Now - _startedAt).TotalSeconds));
    }

    private void OnFolderClick(object? sender, EventArgs e)
    {
        if (File.Exists(_savedPath))
            Process.Start("explorer.exe", $"/select,\"{_savedPath}\"");
        else
        {
            Directory.CreateDirectory(SaveDir);
            Process.Start("explorer.exe", $"\"{SaveDir}\"");
        }
    }

    // Đóng cửa sổ lúc đang quay → dừng, lưu xong rồi mới đóng
    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (IsBusy && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _closeWhenDone = true;
            if (_state == State.Recording)
                await StopAsync();
        }
    }

    private void OnFormClosed(object? sender, FormClosedEventArgs e) => _timer.Dispose();

    private void SetState(State state)
    {
        if (!IsDisposed)
        {
            _state = state;
            _timer.Enabled = state == State.Starting || state == State.Recording;
            _main.Enabled = state == State.Idle || state == State.Recording || state == State.PullFailed;
            if (state == State.Recording)
                _main.Text = "■ Dừng và lưu";
            else if (state == State.PullFailed)
                _main.Text = "Lấy lại video";
            else if (state == State.Saving)
                _main.Text = "Đang lưu...";
            else
                _main.Text = "● Bắt đầu quay";
            if (_main.Enabled)
                ActiveControl = _main;   // lúc nút bị khoá, focus nhảy sang "Mở thư mục" → trả lại để Enter / Space vẫn là quay / dừng
        }
    }

    private void ShowTime(int seconds) =>
        _clock.Text = $"{seconds / 60}:{seconds % 60:00} / {MaxSeconds / 60}:{MaxSeconds % 60:00}";

    private void ShowStatus(string text, Color color)
    {
        if (!IsDisposed)
        {
            _status.Text = text;
            _status.ForeColor = color;
        }
    }
}
