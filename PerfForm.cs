using System.Diagnostics;
using System.Text;

namespace ApkInstaller;

/// <summary>Đo FPS, RAM, nhiệt độ của game trên một điện thoại trong lúc chơi. Không modal, mỗi máy một cửa sổ.</summary>
internal sealed class PerfForm : Form
{
    private const int MaxErrors = 5;   // số lần liền không đọc được thì coi như mất kết nối

    private static readonly Color Green = Color.FromArgb(46, 125, 50);
    private static readonly Color Red = Color.FromArgb(198, 40, 40);

    private readonly string _deviceName;
    private readonly string _package;
    private readonly AppData _data;
    private readonly Label _fps = MakeValue();
    private readonly Label _ram = MakeValue();
    private readonly Label _temperature = MakeValue();
    private readonly PerfChart _chart = new() { Dock = DockStyle.Fill, Margin = new Padding(3, 6, 3, 3) };
    private readonly Label _summary = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
    private readonly Button _main = new() { Width = 130, Height = 32 };
    private readonly NumericUpDown _target = new() { Minimum = 10, Maximum = 240, Width = 60, Margin = new Padding(3, 7, 12, 3) };
    private readonly Button _copy = new() { Text = "Copy kết quả", AutoSize = true, Height = 32, Enabled = false };
    private readonly Button _save = new() { Text = "Lưu CSV...", AutoSize = true, Height = 32, Enabled = false };

    private PerfSampler? _sampler;
    private DateTime _startedAt;
    private bool _running;

    /// <summary>Máy đang đo (DeviceRow.Key): mỗi máy một cửa sổ.</summary>
    public string DeviceKey { get; }

    /// <summary>adb serial; cổng Wi-Fi đổi sau khi kết nối lại nên cập nhật được.</summary>
    public string Target;

    public PerfForm(string deviceKey, string deviceName, string target, string package, AppData data, Icon? icon)
    {
        DeviceKey = deviceKey;
        Target = target;
        _deviceName = deviceName;
        _package = package;
        _data = data;
        Text = $"Đo hiệu năng — {deviceName}";
        Font = new Font("Segoe UI", 9.5f);
        Size = new Size(720, 560);
        MinimumSize = new Size(560, 460);
        StartPosition = FormStartPosition.CenterScreen;
        if (icon != null)
            Icon = icon;

        TableLayoutPanel tiles = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        for (int i = 0; i < 3; i++)
            tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        tiles.Controls.Add(MakeCaption("FPS"), 0, 0);
        tiles.Controls.Add(MakeCaption("RAM"), 1, 0);
        tiles.Controls.Add(MakeCaption("Nhiệt độ"), 2, 0);
        tiles.Controls.Add(_fps, 0, 1);
        tiles.Controls.Add(_ram, 1, 1);
        tiles.Controls.Add(_temperature, 2, 1);

        FlowLayoutPanel buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        buttons.Controls.Add(_main);
        buttons.Controls.Add(new Label { Text = "Mốc FPS:", AutoSize = true, Margin = new Padding(12, 10, 0, 3) });
        buttons.Controls.Add(_target);
        buttons.Controls.Add(_copy);
        buttons.Controls.Add(_save);

        TableLayoutPanel table = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(10) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(tiles, 0, 0);
        table.Controls.Add(_chart, 0, 1);
        table.Controls.Add(_summary, 0, 2);
        table.Controls.Add(buttons, 0, 3);
        table.Controls.Add(_status, 0, 4);
        Controls.Add(table);

        _target.Value = Math.Clamp(data.PerfTargetFps, (int)_target.Minimum, (int)_target.Maximum);
        _main.Click += OnMainClick;
        _target.ValueChanged += OnTargetChanged;
        _copy.Click += OnCopyClick;
        _save.Click += OnSaveClick;
        FormClosed += OnFormClosed;
        SetRunning(false);
        ShowSample(null);
        ShowStatus($"Đo {package}. Mở game, vào đúng cảnh cần đo rồi bấm Bắt đầu.", Color.Gray);
    }

    private static Label MakeCaption(string text) =>
        new Label { Text = text, AutoSize = true, ForeColor = Color.FromArgb(0x66, 0x66, 0x66), Margin = new Padding(3, 0, 3, 0) };

    private static Label MakeValue() =>
        new Label { AutoSize = true, Font = new Font("Segoe UI", 18f), Margin = new Padding(0, 0, 3, 0) };

    private async void OnMainClick(object? sender, EventArgs e)
    {
        if (_running)
            SetRunning(false);   // vòng đo thấy cờ này thì tự kết thúc
        else
            await MeasureAsync();
    }

    private async Task MeasureAsync()
    {
        PerfSampler sampler = new PerfSampler(Target, _package);
        _sampler = sampler;
        _startedAt = DateTime.Now;
        _summary.Text = "";
        SetRunning(true);
        ShowStatus("Đang chờ khung hình của game...", Color.Gray);

        int errors = 0;
        Stopwatch watch = new Stopwatch();
        while (_running && !IsDisposed)
        {
            watch.Restart();
            try
            {
                PerfSample? sample = await sampler.ReadAsync();
                errors = 0;
                ShowReading(sampler, sample);
            }
            catch (Exception ex)
            {
                errors++;
                ShowStatus(ex.Message, Red);
                if (errors >= MaxErrors)
                    SetRunning(false);
            }
            int wait = 1000 - (int)watch.ElapsedMilliseconds;
            if (_running && wait > 0)
                await Task.Delay(wait);
        }

        if (!IsDisposed && sampler.Samples.Count > 0)
        {
            _main.Enabled = false;
            if (errors == 0)
            {
                ShowStatus("Đang đọc RAM chi tiết...", Color.Gray);
                await sampler.ReadPssAsync();
                ShowStatus($"✓ Đã đo {PerfChart.TimeText(sampler.Samples[^1].Seconds)}. Copy hoặc lưu CSV để so với bản khác.", Green);
            }
            else
                ShowStatus("Mất kết nối, đã dừng đo. Số liệu phía trên là phần đo được trước đó.", Red);
        }
        else if (errors == 0)
            ShowStatus("Chưa đo được gì: game chưa mở, hoặc máy này không cho đọc khung hình.", Red);

        if (!IsDisposed)
        {
            _main.Enabled = true;
            UpdateSummary();
        }
    }

    private void ShowReading(PerfSampler sampler, PerfSample? sample)
    {
        if (!IsDisposed)
        {
            ShowSample(sample);
            _chart.SetData(sampler.Samples, (int)_target.Value);
            UpdateSummary();
            if (!sampler.IsGameRunning)
                ShowStatus("Game chưa chạy trên máy, đang chờ...", Color.Gray);
            else if (sample == null || sample.Fps <= 0)
                ShowStatus("Không có khung hình mới (game bị ẩn hoặc đang dừng hình).", Color.Gray);
            else
                ShowStatus($"● Đang đo  {PerfChart.TimeText(sample.Seconds)}", Green);
        }
    }

    private void ShowSample(PerfSample? sample)
    {
        _fps.Text = "—";
        _ram.Text = "—";
        _temperature.Text = "—";
        if (sample != null)
        {
            if (sample.Fps > 0)
                _fps.Text = $"{sample.Fps:0}";
            if (sample.RamMb > 0)
                _ram.Text = $"{sample.RamMb:0} MB";
            if (sample.SkinTemp > 0)
                _temperature.Text = $"{sample.SkinTemp:0.0} °C";
            else if (sample.BatteryTemp > 0)
                _temperature.Text = $"{sample.BatteryTemp:0.0} °C";
        }
    }

    private void UpdateSummary()
    {
        if (_sampler != null)
            _summary.Text = _sampler.Summary((int)_target.Value);
    }

    private void SetRunning(bool running)
    {
        _running = running;
        if (!IsDisposed)
        {
            _main.Text = running ? "■ Dừng" : "▶ Bắt đầu";
            bool hasData = !running && _sampler != null && _sampler.Samples.Count > 0;
            _copy.Enabled = hasData;
            _save.Enabled = hasData;
        }
    }

    private void OnTargetChanged(object? sender, EventArgs e)
    {
        _data.PerfTargetFps = (int)_target.Value;
        _data.Save();
        if (_sampler != null)
            _chart.SetData(_sampler.Samples, (int)_target.Value);
        UpdateSummary();
    }

    private void OnCopyClick(object? sender, EventArgs e)
    {
        Clipboard.SetText($"{_deviceName}  •  {_package}  •  {_startedAt:dd/MM/yyyy HH:mm}\r\n{_summary.Text}");
        ShowStatus("Đã copy vào clipboard.", Green);
    }

    private void OnSaveClick(object? sender, EventArgs e)
    {
        using SaveFileDialog dlg = new SaveFileDialog
        {
            Title = "Lưu số liệu đo", Filter = "CSV|*.csv", FileName = $"HieuNang_{_startedAt:yyyy-MM-dd_HH-mm}.csv",
        };
        if (_sampler != null && dlg.ShowDialog(this) == DialogResult.OK)
        {
            try
            {
                File.WriteAllText(dlg.FileName, _sampler.ToCsv(), Encoding.UTF8);
                ShowStatus("✓ Đã lưu " + dlg.FileName, Green);
            }
            catch (Exception ex)
            {
                ShowStatus("Không lưu được: " + ex.Message, Red);
            }
        }
    }

    private void OnFormClosed(object? sender, FormClosedEventArgs e) => _running = false;

    private void ShowStatus(string text, Color color)
    {
        if (!IsDisposed)
        {
            _status.Text = text;
            _status.ForeColor = color;
        }
    }
}
