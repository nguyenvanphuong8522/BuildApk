using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApkInstaller;

public sealed record InfoRow(string Group, string Key, string Value);

/// <summary>Đọc cấu hình điện thoại bằng một lệnh adb shell duy nhất rồi tách theo từng phần.</summary>
public static class DeviceInfo
{
    public static async Task<List<InfoRow>> ReadAsync(string target, string package)
    {
        var parts = new List<string>
        {
            "echo @@props; getprop",
            "echo @@mem; cat /proc/meminfo",
            "echo @@cpuinfo; cat /proc/cpuinfo",
            "echo @@cores; cat /sys/devices/system/cpu/possible",
            "echo @@freq; cat /sys/devices/system/cpu/cpu*/cpufreq/cpuinfo_max_freq",
            "echo @@df; df -k /data",
            "echo @@wmsize; wm size",
            "echo @@wmdensity; wm density",
            "echo @@fps; dumpsys display | grep -oE 'fps=[0-9.]+' | sort -u",
            "echo @@gles; dumpsys SurfaceFlinger | grep -m1 GLES",
            "echo @@features; pm list features | grep -i vulkan",
            "echo @@battery; dumpsys battery",
            "echo @@ip; ip -f inet addr show wlan0",
        };
        if (package.Length > 0)
            parts.Add($"echo @@pkg; dumpsys package {package} | grep -E 'versionName=|versionCode=|firstInstallTime=|lastUpdateTime='");

        // "2>/dev/null" từng lệnh: máy không cho đọc file nào thì bỏ qua file đó
        var script = string.Join("; ", parts.Select(p => p + " 2>/dev/null"));
        var r = await Adb.RunAsync(["-s", target, "shell", script], timeoutMs: 30000);
        if (!r.Output.Contains("@@props"))
            throw new InvalidOperationException("Không đọc được thông tin máy: " + r.Output.Trim());

        var s = Split(r.Output);
        var props = ParseProps(s.GetValueOrDefault("props", ""));
        string P(string key) => props.GetValueOrDefault(key, "");

        var rows = new List<InfoRow>();
        void Add(string group, string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) rows.Add(new InfoRow(group, key, value.Trim()));
        }

        // ---------- Máy ----------
        const string G1 = "Máy";
        var manufacturer = Cap(P("ro.product.manufacturer"));
        Add(G1, "Hãng", manufacturer);
        Add(G1, "Model", P("ro.product.model"));
        Add(G1, "Tên thương mại", FirstNonEmpty(P("ro.product.marketname"), P("ro.config.marketing_name"), P("ro.product.vendor.marketname")));
        Add(G1, "Tên mã", P("ro.product.device"));
        Add(G1, "Serial", P("ro.serialno"));
        var sdk = P("ro.build.version.sdk");
        Add(G1, "Android", $"{P("ro.build.version.release")}  (API {sdk})");
        Add(G1, "Bản vá bảo mật", P("ro.build.version.security_patch"));
        Add(G1, "Build", P("ro.build.display.id"));

        // ---------- CPU ----------
        const string G2 = "CPU";
        var socModel = P("ro.soc.model");
        var chip = socModel.Length > 0 ? $"{Cap(P("ro.soc.manufacturer"))} {socModel}".Trim()
            : Regex.Match(s.GetValueOrDefault("cpuinfo", ""), @"^Hardware\s*:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value;
        Add(G2, "Chip", chip);
        Add(G2, "Platform", FirstNonEmpty(P("ro.board.platform"), P("ro.hardware")));
        var cores = Regex.Match(s.GetValueOrDefault("cores", ""), @"(\d+)-(\d+)");
        if (cores.Success) Add(G2, "Số nhân", (int.Parse(cores.Groups[2].Value) - int.Parse(cores.Groups[1].Value) + 1).ToString());
        var freqs = Regex.Matches(s.GetValueOrDefault("freq", ""), @"^\d+$", RegexOptions.Multiline)
            .Select(m => long.Parse(m.Value)).Where(f => f > 0).Distinct().OrderByDescending(f => f).ToList();
        if (freqs.Count > 0)
            Add(G2, "Xung nhịp tối đa", string.Join(" / ", freqs.Select(f => (f / 1_000_000.0).ToString("0.00", CultureInfo.InvariantCulture))) + " GHz");
        Add(G2, "Kiến trúc (ABI)", P("ro.product.cpu.abilist").Replace(",", ", "));

        // ---------- GPU ----------
        const string G3 = "GPU";
        var gles = s.GetValueOrDefault("gles", "").Trim();
        var glesMatch = Regex.Match(gles, @"GLES:\s*([^,]+),\s*([^,]+),\s*(OpenGL ES [\d.]+)");
        if (glesMatch.Success)
        {
            Add(G3, "Hãng GPU", glesMatch.Groups[1].Value);
            Add(G3, "GPU", glesMatch.Groups[2].Value);
            Add(G3, "OpenGL ES", glesMatch.Groups[3].Value.Replace("OpenGL ES ", ""));
        }
        else
        {
            Add(G3, "GPU", gles.Replace("GLES:", ""));
            if (int.TryParse(P("ro.opengles.version"), out var glv))
                Add(G3, "OpenGL ES", $"{glv >> 16}.{glv & 0xFFFF}");
        }
        var features = s.GetValueOrDefault("features", "");
        var vkVersion = Regex.Match(features, @"vulkan\.version=(\d+)");
        if (vkVersion.Success && long.TryParse(vkVersion.Groups[1].Value, out var vv))
            Add(G3, "Vulkan", $"Có — {vv >> 22}.{(vv >> 12) & 0x3FF}.{vv & 0xFFF}");
        else
            Add(G3, "Vulkan", features.Contains("vulkan") ? "Có" : "Không");

        // ---------- Bộ nhớ ----------
        const string G4 = "Bộ nhớ";
        var mem = s.GetValueOrDefault("mem", "");
        long Kb(string key) => Regex.Match(mem, $@"^{key}:\s*(\d+)", RegexOptions.Multiline) is { Success: true } m ? long.Parse(m.Groups[1].Value) : 0;
        var memTotal = Kb("MemTotal");
        if (memTotal > 0) Add(G4, "RAM", $"{Gb(memTotal * 1024)}  (còn trống {Gb(Kb("MemAvailable") * 1024)})");
        var df = s.GetValueOrDefault("df", "").Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && !l.StartsWith("Filesystem")) ?? "";
        var dfCols = df.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (dfCols.Length >= 4 && long.TryParse(dfCols[1], out var dfTotal) && long.TryParse(dfCols[3], out var dfFree))
            Add(G4, "Bộ nhớ trong", $"{Gb(dfTotal * 1024)}  (còn trống {Gb(dfFree * 1024)})");

        // ---------- Màn hình ----------
        const string G5 = "Màn hình";
        var wmSize = s.GetValueOrDefault("wmsize", "");
        var physSize = Regex.Match(wmSize, @"Physical size:\s*(\S+)").Groups[1].Value;
        var overSize = Regex.Match(wmSize, @"Override size:\s*(\S+)").Groups[1].Value;
        Add(G5, "Độ phân giải", overSize.Length > 0 ? $"{overSize}  (gốc {physSize})" : physSize);
        var wmDensity = s.GetValueOrDefault("wmdensity", "");
        var physDpi = Regex.Match(wmDensity, @"Physical density:\s*(\d+)").Groups[1].Value;
        var overDpi = Regex.Match(wmDensity, @"Override density:\s*(\d+)").Groups[1].Value;
        Add(G5, "Mật độ (dpi)", overDpi.Length > 0 ? $"{overDpi}  (gốc {physDpi})" : physDpi);
        var fps = Regex.Matches(s.GetValueOrDefault("fps", ""), @"fps=([\d.]+)")
            .Select(m => (int)Math.Round(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)))
            .Where(f => f > 0).Distinct().OrderBy(f => f).ToList();
        if (fps.Count > 0) Add(G5, "Tần số quét hỗ trợ", string.Join(", ", fps) + " Hz");

        // ---------- Pin ----------
        const string G6 = "Pin";
        var battery = s.GetValueOrDefault("battery", "");
        string B(string key) => Regex.Match(battery, $@"^\s*{key}:\s*(.+)$", RegexOptions.Multiline).Groups[1].Value.Trim();
        if (B("level").Length > 0) Add(G6, "Mức pin", B("level") + "%");
        if (int.TryParse(B("temperature"), out var temp)) Add(G6, "Nhiệt độ pin", $"{temp / 10.0:0.0} °C");
        var charging = B("AC powered") == "true" || B("USB powered") == "true" || B("Wireless powered") == "true";
        Add(G6, "Đang sạc", B("status") == "5" ? "Đầy pin" : charging ? "Có" : "Không");

        // ---------- Mạng ----------
        Add("Mạng", "IP Wi-Fi", Regex.Match(s.GetValueOrDefault("ip", ""), @"inet (\d+\.\d+\.\d+\.\d+)").Groups[1].Value);

        // ---------- Game ----------
        if (package.Length > 0)
        {
            const string G7 = "Game";
            var pkg = s.GetValueOrDefault("pkg", "");
            Add(G7, "Package", package);
            var versionName = Regex.Match(pkg, @"versionName=(\S+)").Groups[1].Value;
            var versionCode = Regex.Match(pkg, @"versionCode=(\d+)").Groups[1].Value;
            if (versionName.Length == 0) Add(G7, "Trạng thái", "Chưa cài trên máy này");
            else
            {
                Add(G7, "Version", $"{versionName}  ({versionCode})");
                Add(G7, "Cài lần đầu", Regex.Match(pkg, @"firstInstallTime=(.+)").Groups[1].Value);
                Add(G7, "Cập nhật lần cuối", Regex.Match(pkg, @"lastUpdateTime=(.+)").Groups[1].Value);
            }
        }
        return rows;
    }

    public static string ToText(string title, IEnumerable<InfoRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(title);
        foreach (var g in rows.GroupBy(r => r.Group))
        {
            sb.AppendLine().AppendLine($"[{g.Key}]");
            foreach (var r in g) sb.AppendLine($"{r.Key}: {r.Value}");
        }
        return sb.ToString();
    }

    private static Dictionary<string, string> Split(string output)
    {
        var result = new Dictionary<string, string>();
        string? current = null;
        var sb = new StringBuilder();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("@@"))
            {
                if (current != null) result[current] = sb.ToString();
                current = line[2..].Trim();
                sb.Clear();
            }
            else sb.Append(line).Append('\n');   // '\n' (không dùng AppendLine = "\r\n") để regex "$" khớp đúng cuối dòng
        }
        if (current != null) result[current] = sb.ToString();
        return result;
    }

    private static Dictionary<string, string> ParseProps(string text)
    {
        var dict = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(text, @"^\[([^\]]+)\]:\s*\[(.*)\]\s*$", RegexOptions.Multiline))
            dict[m.Groups[1].Value] = m.Groups[2].Value;
        return dict;
    }

    private static string Gb(long bytes) => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB";

    private static string Cap(string s) => s.Length > 0 ? char.ToUpper(s[0]) + s[1..] : s;

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => v.Length > 0) ?? "";
}
