using System.Globalization;
using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Màn hình của điện thoại, đọc từ "adb shell wm size".</summary>
public sealed class ScreenInfo
{
    public string Serial = "";
    public Size Physical;
    public Size Override;   // rỗng = không bị ép độ phân giải
    public List<string> Cutouts = [];   // các kiểu tai thỏ máy giả lập được: corner, double, hole, tall...
    public string Cutout = "";          // kiểu đang bật, rỗng = tai thỏ thật của máy

    public Size Current
    {
        get
        {
            Size size = Physical;
            if (!Override.IsEmpty)
                size = Override;
            return size;
        }
    }
}

/// <summary>
/// Giả lập tỉ lệ màn hình bằng "adb shell wm size": đọc, đổi, trả về gốc và đổi tỉ lệ người dùng nhập ra pixel.
/// Giả lập tai thỏ bằng overlay có sẵn của Android (mục "Simulate a display with a cutout" trong Developer options).
/// </summary>
public static class ScreenSize
{
    private const int MinPixel = 200;       // giới hạn của Android: cạnh ngắn hơn / dài quá 2 lần màn gốc sẽ bị tự kéo lại
    private const int MaxScale = 2;
    private const double MaxRatio = 4;
    private const string CutoutPackage = "com.android.internal.display.cutout.emulation.";

    private static readonly string[] KnownRatios = ["4:3", "3:2", "16:10", "16:9", "18:9", "19:9", "19.5:9", "20:9", "21:9"];

    public static async Task<ScreenInfo> ReadAsync(string target)
    {
        AdbResult r = await Adb.RunAsync(["-s", target, "shell",
            "wm size; cmd overlay list 2>/dev/null | grep cutout.emulation; echo Serial: $(getprop ro.serialno)"], timeoutMs: 15000);
        ScreenInfo info = new ScreenInfo
        {
            Serial = Regex.Match(r.Output, @"Serial:[ ]*(\S+)").Groups[1].Value,
            Physical = ParseSize(Regex.Match(r.Output, @"Physical size:\s*(\S+)").Groups[1].Value),
            Override = ParseSize(Regex.Match(r.Output, @"Override size:\s*(\S+)").Groups[1].Value),
        };
        if (info.Physical.IsEmpty)
            throw new InvalidOperationException("Không đọc được màn hình của máy: " + r.Output.Trim());

        // Mỗi dòng: "[x] com.android.internal.display.cutout.emulation.tall" ([x] = đang bật, [ ] = tắt, --- = không dùng được)
        foreach (Match m in Regex.Matches(r.Output, @"\[([x ])\]\s+" + Regex.Escape(CutoutPackage) + @"(\w+)"))
        {
            string name = m.Groups[2].Value;
            if (!info.Cutouts.Contains(name))
                info.Cutouts.Add(name);
            if (m.Groups[1].Value == "x")
                info.Cutout = name;
        }
        return info;
    }

    /// <summary>Đổi độ phân giải rồi đọc lại để chắc máy đã nhận.</summary>
    public static async Task<ScreenInfo> SetAsync(string target, Size size)
    {
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", "wm", "size", ToText(size)], timeoutMs: 15000);
        ScreenInfo info = await ReadAsync(target);
        if (info.Current != size)
            throw new InvalidOperationException(Explain(r.Output, "Máy không nhận độ phân giải này."));
        return info;
    }

    public static async Task<ScreenInfo> ResetAsync(string target)
    {
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", "wm", "size", "reset"], timeoutMs: 15000);
        ScreenInfo info = await ReadAsync(target);
        if (!info.Override.IsEmpty)
            throw new InvalidOperationException(Explain(r.Output, "Máy không trả về được độ phân giải gốc."));
        return info;
    }

    /// <summary>Bật một kiểu tai thỏ giả lập (tắt các kiểu khác); cutout rỗng = về tai thỏ thật của máy.</summary>
    public static async Task<ScreenInfo> SetCutoutAsync(string target, ScreenInfo current, string cutout)
    {
        List<string> commands = new List<string>();
        foreach (string name in current.Cutouts)
        {
            if (name != cutout)
                commands.Add($"cmd overlay disable {CutoutPackage}{name}");
        }
        if (cutout.Length > 0)
            commands.Add($"cmd overlay enable {CutoutPackage}{cutout}");

        // Có máy (vd. Samsung Note 10) nhận overlay nhưng chỉ tính lại vùng tai thỏ khi màn hình đổi kích thước
        // → đổi lệch 2 pixel rồi trả lại ngay. Gộp chung một lệnh để rớt Wi-Fi giữa chừng máy vẫn chạy hết.
        commands.Add("sleep 1");
        commands.Add("wm size " + ToText(new Size(current.Current.Width, current.Current.Height - 2)));
        commands.Add("sleep 1");
        if (current.Override.IsEmpty)
            commands.Add("wm size reset");
        else
            commands.Add("wm size " + ToText(current.Override));

        AdbResult r = await Adb.RunAsync(["-s", target, "shell", string.Join("; ", commands)], timeoutMs: 20000);
        ScreenInfo info = await ReadAsync(target);
        if (info.Cutout != cutout || info.Current != current.Current)
            throw new InvalidOperationException(Explain(r.Output, "Máy không nhận kiểu tai thỏ này."));
        return info;
    }

    public static string CutoutText(string cutout)
    {
        string text;
        switch (cutout)
        {
            case "":
                text = "Theo máy (không giả lập)";
                break;
            case "corner":
                text = "Tai thỏ ở góc";
                break;
            case "double":
                text = "Tai thỏ hai đầu";
                break;
            case "hole":
                text = "Lỗ camera tròn";
                break;
            case "tall":
                text = "Tai thỏ sâu";
                break;
            case "narrow":
                text = "Tai thỏ hẹp";
                break;
            case "wide":
                text = "Tai thỏ rộng";
                break;
            case "waterfall":
                text = "Cạnh cong hai bên";
                break;
            default:
                text = cutout;   // kiểu riêng của hãng: hiện tên gốc
                break;
        }
        return text;
    }

    /// <summary>
    /// "20:9", "2.22" → kích thước lớn nhất có tỉ lệ đó mà vẫn nằm trong màn gốc; "2400x1080" → đúng số pixel đó.
    /// Nhập ngang hay dọc đều được, kết quả luôn theo chiều của màn gốc.
    /// </summary>
    /// <returns>null nếu hợp lệ, ngược lại là thông báo lỗi.</returns>
    public static string? Compute(string input, Size original, Size physical, out Size size)
    {
        string? error = null;
        size = Size.Empty;

        double longSide = Math.Max(original.Width, original.Height);
        double shortSide = Math.Min(original.Width, original.Height);
        string text = WithoutNote(input).Replace(',', '.');
        Match pair = Regex.Match(text, @"^([0-9]+(?:\.[0-9]+)?)\s*[:/xX×*]\s*([0-9]+(?:\.[0-9]+)?)$");
        Match single = Regex.Match(text, @"^[0-9]+(?:\.[0-9]+)?$");

        if (!pair.Success && !single.Success)
            error = "Nhập tỉ lệ như 20:9, 2.22 hoặc độ phân giải như 2400x1080.";
        else
        {
            double a = ParseNumber(single.Value);
            double b = 1;
            if (pair.Success)
            {
                a = ParseNumber(pair.Groups[1].Value);
                b = ParseNumber(pair.Groups[2].Value);
            }
            double big = Math.Max(a, b);
            double small = Math.Min(a, b);

            if (pair.Success && small >= 100)
            {
                double maxLong = Math.Max(physical.Width, physical.Height) * MaxScale;
                double maxShort = Math.Min(physical.Width, physical.Height) * MaxScale;
                if (small < MinPixel || small > maxShort || big > maxLong)
                    error = $"Máy này chỉ nhận cạnh ngắn {MinPixel}–{maxShort:0} và cạnh dài tối đa {maxLong:0}.";
                else
                {
                    longSide = big;
                    shortSide = small;
                }
            }
            else if (small <= 0 || big / small > MaxRatio)
                error = $"Tỉ lệ phải từ 1:1 đến {MaxRatio:0}:1.";
            else
            {
                double ratio = big / small;
                if (ratio <= longSide / shortSide)
                    longSide = RoundEven(shortSide * ratio);
                else
                    shortSide = RoundEven(longSide / ratio);
            }
        }

        if (error == null)
        {
            if (original.Height >= original.Width)
                size = new Size((int)shortSide, (int)longSide);
            else
                size = new Size((int)longSide, (int)shortSide);
        }
        return error;
    }

    /// <summary>"4:3 (iPad)" → "4:3". Tên tự đặt có thể chứa sẵn ngoặc nên bỏ từ "(" đầu tiên tới ")" cuối cùng.</summary>
    public static string WithoutNote(string input) => Regex.Replace(input, @"\(.*\)", "").Trim();

    public static double Ratio(Size size) => Math.Max(size.Width, size.Height) / (double)Math.Min(size.Width, size.Height);

    /// <summary>1080x2400 → "20:9"; tỉ lệ lạ → "2.11:1".</summary>
    public static string RatioText(Size size)
    {
        double ratio = Ratio(size);
        string text = ratio.ToString("0.00", CultureInfo.InvariantCulture) + ":1";
        foreach (string known in KnownRatios)
        {
            string[] parts = known.Split(':');
            if (Math.Abs(ParseNumber(parts[0]) / ParseNumber(parts[1]) - ratio) < 0.01)
                text = known;
        }
        return text;
    }

    public static string ToText(Size size) => $"{size.Width}x{size.Height}";

    public static Size ParseSize(string text)
    {
        Size size = Size.Empty;
        Match m = Regex.Match(text, @"^([0-9]{1,5})x([0-9]{1,5})$");
        if (m.Success)
            size = new Size(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        return size;
    }

    private static double ParseNumber(string text)
    {
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
        return value;
    }

    private static double RoundEven(double value) => Math.Round(value / 2) * 2;

    private static string Explain(string output, string fallback)
    {
        string message;
        if (output.Contains("SecurityException") || output.Contains("WRITE_SECURE_SETTINGS") || output.Contains("Permission"))
            message = "Máy chặn lệnh đổi màn hình. Trong Tùy chọn nhà phát triển bật thêm \"Gỡ lỗi USB (Cài đặt bảo mật)\" " +
                      "(Xiaomi / Redmi / POCO) rồi thử lại.";
        else if (output.Trim().Length > 0)
            message = "Máy không đổi được màn hình: " + output.Trim();
        else
            message = fallback;
        return message;
    }
}
