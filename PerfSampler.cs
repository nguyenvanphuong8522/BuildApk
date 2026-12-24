using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Số liệu của một giây đo.</summary>
public sealed class PerfSample
{
    public double Seconds;        // tính từ khung hình đầu tiên đo được
    public double Fps;            // 0 = không có khung hình mới (game dừng hình / bị ẩn)
    public double WorstFrameMs;   // khung hình lâu nhất trong giây đó
    public double RamMb;
    public double BatteryTemp;
    public double SkinTemp;       // 0 = máy không cho đọc
    public int ThermalStatus;     // 0 = bình thường, từ 1 trở lên = máy đang giảm hiệu năng vì nóng
}

/// <summary>
/// Đo FPS, RAM, nhiệt độ của game qua adb, dùng được với bản release. FPS lấy từ thời điểm từng khung hình thật sự lên màn hình
/// ("dumpsys SurfaceFlinger --latency": 127 khung gần nhất, khoảng 2 giây ở 60 FPS) nên đọc mỗi giây một lần là không sót khung nào.
/// </summary>
public sealed class PerfSampler
{
    private const int TemperatureEvery = 5;    // giây; đọc nhiệt độ tốn hơn và đổi chậm
    private const double PauseMs = 3000;       // hai khung cách nhau hơn mức này = game bị ẩn / tắt, không tính là giật
    private const int LostLayerAfter = 3;      // số lần liền không có khung mới → tìm lại lớp vẽ (game mở lại thì tên lớp đổi)

    private readonly string _target;
    private readonly string _package;
    private readonly List<double> _frameMs = [];
    private readonly Stopwatch _clock = new();
    private string _layer = "";
    private long _lastFrame;
    private int _emptyReads;
    private int _reads;
    private double _batteryTemp;
    private double _skinTemp;
    private int _thermalStatus;

    public List<PerfSample> Samples { get; } = [];

    /// <summary>Game đang chạy ở lần đọc gần nhất.</summary>
    public bool IsGameRunning { get; private set; }

    /// <summary>PSS của game (phần bộ nhớ dùng chung chỉ tính một phần), đọc lúc dừng đo; 0 = chưa có.</summary>
    public double PssMb { get; private set; }

    public PerfSampler(string target, string package)
    {
        _target = target;
        _package = Regex.Replace(package, @"[^\w.]", "");
    }

    /// <summary>Đọc một lần. Trả về null nếu chưa có khung hình nào để đo.</summary>
    public async Task<PerfSample?> ReadAsync()
    {
        if (_layer.Length == 0 || _emptyReads >= LostLayerAfter)
            await FindLayerAsync();

        string script = "";
        if (_layer.Length > 0)
            script += $"dumpsys SurfaceFlinger --latency '{_layer.Replace("'", "'\\''")}'; ";
        script += $"P=$(pidof {_package} | cut -d' ' -f1); echo \"@@pid $P\"; [ -n \"$P\" ] && grep VmRSS /proc/$P/status; ";
        if (_batteryTemp <= 0 || _reads % TemperatureEvery == 0)
            script += "dumpsys battery | grep temperature; dumpsys thermalservice | grep -E 'Thermal Status|mValue'; ";
        script += "echo @@end";
        _reads++;

        AdbResult r = await Adb.RunAsync(["-s", _target, "shell", script], timeoutMs: 8000);
        if (!r.Output.Contains("@@end"))
            throw new InvalidOperationException("Không đọc được từ điện thoại: " + r.Output.Trim());

        IsGameRunning = Regex.IsMatch(r.Output, @"@@pid \d+");
        ReadTemperature(r.Output);
        PerfSample sample = new PerfSample
        {
            RamMb = ReadNumber(r.Output, @"VmRSS:\s+(\d+)") / 1024,
            BatteryTemp = _batteryTemp,
            SkinTemp = _skinTemp,
            ThermalStatus = _thermalStatus,
        };
        AddFrames(ParseFrames(r.Output), sample);

        PerfSample? result = null;
        if (sample.Fps > 0 || Samples.Count > 0)
        {
            if (Samples.Count == 0)
                _clock.Restart();
            sample.Seconds = _clock.Elapsed.TotalSeconds;
            Samples.Add(sample);
            result = sample;
        }
        return result;
    }

    /// <summary>Đọc PSS (khá nặng với game nên chỉ gọi khi đã đo xong).</summary>
    public async Task ReadPssAsync()
    {
        AdbResult r = await Adb.RunAsync(["-s", _target, "shell", $"dumpsys meminfo {_package} | grep TOTAL"], timeoutMs: 20000);
        PssMb = ReadNumber(r.Output, @"TOTAL(?: PSS:)?\s+(\d+)") / 1024;
    }

    /// <summary>Tìm lớp vẽ của game: ưu tiên SurfaceView (Unity vẽ vào đây), lấy lớp có khung hình mới nhất.</summary>
    private async Task FindLayerAsync()
    {
        // Android 14+ bọc tên trong "RequestedLayerState{... parentId=..." → bóc ra
        AdbResult r = await Adb.RunAsync(["-s", _target, "shell",
            $"dumpsys SurfaceFlinger --list | grep -F {_package} | sed -E 's/^RequestedLayerState.(.*) parentId=.*/\\1/' | " +
            "while read -r L; do echo \"@@layer $L\"; dumpsys SurfaceFlinger --latency \"$L\" </dev/null; done"], timeoutMs: 15000);

        string best = "";
        long bestTime = 0;
        bool bestIsSurface = false;
        foreach (string part in r.Output.Split("@@layer "))
        {
            List<long> frames = ParseFrames(part);
            if (frames.Count >= 2)
            {
                string name = part.Split('\n')[0].Trim();
                bool isSurface = name.Contains("SurfaceView");
                bool better = isSurface && !bestIsSurface;
                if (isSurface == bestIsSurface)
                    better = frames[^1] > bestTime;
                if (better)
                {
                    best = name;
                    bestTime = frames[^1];
                    bestIsSurface = isSurface;
                }
            }
        }

        if (best != _layer)
        {
            _layer = best;
            _lastFrame = 0;
        }
        _emptyReads = 0;
    }

    /// <summary>Mỗi dòng "muốn hiện \t thật sự hiện \t vẽ xong" (nano giây); 0 hoặc số cực lớn = khung chưa hiện.</summary>
    public static List<long> ParseFrames(string output)
    {
        List<long> frames = new List<long>();
        foreach (Match m in Regex.Matches(output, @"^\d+\t(\d+)\t\d+\s*$", RegexOptions.Multiline))
        {
            if (long.TryParse(m.Groups[1].Value, out long time) && time > 0 && time < long.MaxValue)
                frames.Add(time);
        }
        frames.Sort();
        return frames;
    }

    private void AddFrames(List<long> frames, PerfSample sample)
    {
        double totalMs = 0;
        int count = 0;
        // Khung cũ nhất trong bộ đệm còn mới hơn khung đã đọc = có đoạn bị trôi mất (đọc chậm): không coi đoạn đó là một khung dài
        bool lost = frames.Count > 100 && frames[0] > _lastFrame;
        for (int i = 0; i < frames.Count; i++)
        {
            if (frames[i] > _lastFrame)
            {
                double ms = (frames[i] - _lastFrame) / 1_000_000.0;
                if (_lastFrame > 0 && !lost && ms < PauseMs)
                {
                    _frameMs.Add(ms);
                    totalMs += ms;
                    count++;
                    sample.WorstFrameMs = Math.Max(sample.WorstFrameMs, ms);
                }
                lost = false;
                _lastFrame = frames[i];
            }
        }

        if (count > 0)
        {
            sample.Fps = count * 1000 / totalMs;
            _emptyReads = 0;
        }
        else
            _emptyReads++;
    }

    private void ReadTemperature(string output)
    {
        double battery = ReadNumber(output, @"temperature:\s+(\d+)");
        if (battery > 0)
            _batteryTemp = battery / 10;

        Match status = Regex.Match(output, @"Thermal Status:\s+(\d+)");
        if (status.Success)
            _thermalStatus = int.Parse(status.Groups[1].Value);

        // Danh sách in 2 lần (đã lưu, rồi đọc mới từ phần cứng) → lấy dòng SKIN cuối
        MatchCollection skins = Regex.Matches(output, @"mValue=([\d.]+), mType=3\b");
        if (skins.Count > 0)
            _skinTemp = double.Parse(skins[^1].Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static double ReadNumber(string output, string pattern)
    {
        double value = 0;
        Match m = Regex.Match(output, pattern);
        if (m.Success)
            value = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return value;
    }

    // ---------- Tổng kết ----------

    public double AverageFps
    {
        get
        {
            double total = 0;
            foreach (double ms in _frameMs)
                total += ms;
            return total > 0 ? _frameMs.Count * 1000 / total : 0;
        }
    }

    /// <summary>FPS tính trên 1% khung hình chậm nhất: thể hiện các cú giật mà FPS trung bình che mất.</summary>
    public double Low1Fps
    {
        get
        {
            double fps = 0;
            if (_frameMs.Count > 0)
            {
                List<double> sorted = new List<double>(_frameMs);
                sorted.Sort();
                int count = Math.Max(1, sorted.Count / 100);
                double total = 0;
                for (int i = sorted.Count - count; i < sorted.Count; i++)
                    total += sorted[i];
                fps = count * 1000 / total;
            }
            return fps;
        }
    }

    public string Summary(int targetFps)
    {
        int active = 0;
        int onTarget = 0;
        double minFps = double.MaxValue;
        double maxRam = 0;
        int maxStatus = 0;
        foreach (PerfSample s in Samples)
        {
            if (s.Fps > 0)
            {
                active++;
                minFps = Math.Min(minFps, s.Fps);
                if (Math.Round(s.Fps) >= targetFps)
                    onTarget++;
            }
            maxRam = Math.Max(maxRam, s.RamMb);
            maxStatus = Math.Max(maxStatus, s.ThermalStatus);
        }

        string text = "";
        if (active > 0)
        {
            PerfSample first = Samples[0];
            PerfSample last = Samples[^1];
            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"FPS trung bình {AverageFps:0.0}  •  1% chậm nhất {Low1Fps:0}  •  giây thấp nhất {minFps:0}");
            sb.AppendLine($"Đạt mốc {targetFps} FPS: {100.0 * onTarget / active:0}% thời gian (tính trên {active} lần đọc, mỗi giây một lần)");
            sb.Append($"RAM cao nhất {maxRam:0} MB");
            if (PssMb > 0)
                sb.Append($"  •  PSS lúc dừng {PssMb:0} MB");
            sb.AppendLine();
            if (first.SkinTemp > 0)
                sb.Append($"Vỏ máy {first.SkinTemp:0.0} → {last.SkinTemp:0.0} °C  •  ");
            if (first.BatteryTemp > 0)
                sb.Append($"Pin {first.BatteryTemp:0.0} → {last.BatteryTemp:0.0} °C  •  ");
            sb.Append(ThermalText(maxStatus));
            text = sb.ToString();
        }
        return text;
    }

    public static string ThermalText(int status)
    {
        string text = "Không bị giảm hiệu năng vì nóng";
        if (status == 1)
            text = "Máy nóng nhẹ (mức 1)";
        else if (status > 1)
            text = $"Máy giảm hiệu năng vì nóng (mức {status})";
        return text;
    }

    public string ToCsv()
    {
        StringBuilder sb = new StringBuilder();
        sb.AppendLine("giay,fps,khung_lau_nhat_ms,ram_mb,nhiet_vo,nhiet_pin,muc_nong");
        foreach (PerfSample s in Samples)
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{s.Seconds:0.0},{s.Fps:0.0},{s.WorstFrameMs:0.0},{s.RamMb:0},{s.SkinTemp:0.0},{s.BatteryTemp:0.0},{s.ThermalStatus}"));
        return sb.ToString();
    }
}
