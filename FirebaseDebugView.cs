using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Bật / tắt chế độ debug của Firebase Analytics trên điện thoại, để event hiện ngay trong DebugView. Mỗi máy chỉ bật được một game một lúc.</summary>
internal static class FirebaseDebugView
{
    private const string Property = "debug.firebase.analytics.app";
    private const string OffValue = ".none.";

    /// <returns>Package của game đang bật debug, chuỗi rỗng nếu đang tắt, null nếu không đọc được.</returns>
    public static async Task<string?> ReadAsync(string target)
    {
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", $"echo \"@@now=$(getprop {Property})\""], timeoutMs: 5000);
        string? package = null;
        if (r.Output.Contains("@@now="))
            package = Package(r.Output, "now");
        return package;
    }

    /// <summary>Bật cho game và tắt game đi, vì game chỉ đọc cài đặt này lúc khởi động. Lỗi thì ném InvalidOperationException kèm lý do.</summary>
    /// <returns>Giờ điện thoại nhanh hơn giờ máy tính bao nhiêu (âm = chậm hơn); và game cũ vừa bị tắt vì đang chạy ở chế độ debug (rỗng nếu không có).</returns>
    public static async Task<(TimeSpan ClockGap, string Stopped)> EnableAsync(string target, string package)
    {
        string script = $"if pm path {package} >/dev/null 2>&1; then p=$(getprop {Property}); setprop {Property} {package}; " +
                        $"if [ -n \"$p\" ] && [ \"$p\" != {package} ] && pidof \"$p\" >/dev/null; then am force-stop \"$p\"; echo \"@@stopped=$p\"; fi; " +
                        $"am force-stop {package}; " +
                        $"echo \"@@now=$(getprop {Property})\"; echo \"@@time=$(date +%s)\"; else echo @@noapp; fi";
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", script], timeoutMs: 20000);
        if (r.Output.Contains("@@noapp"))
            throw new InvalidOperationException($"Máy chưa cài {package} nên không bật DebugView được.");
        if (Value(r.Output, "now") != package)
            throw new InvalidOperationException("Không bật được DebugView: " + Reason(r.Output));

        TimeSpan clockGap = TimeSpan.Zero;
        if (long.TryParse(Value(r.Output, "time"), out long phoneSeconds))
            clockGap = TimeSpan.FromSeconds(phoneSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return (clockGap, Value(r.Output, "stopped"));
    }

    /// <summary>Tắt cho game đang bật (không cần biết trước là game nào). Game đang chạy thì bị tắt đi, nếu không nó vẫn gửi event kiểu debug tới lần mở sau.</summary>
    /// <returns>Package của game vừa tắt debug, chuỗi rỗng nếu máy không bật gì; và game đó có đang chạy không.</returns>
    public static async Task<(string Package, bool WasRunning)> DisableAsync(string target)
    {
        string script = $"p=$(getprop {Property}); echo \"@@old=$p\"; setprop {Property} {OffValue}; echo \"@@now=$(getprop {Property})\"; " +
                        "if [ -n \"$p\" ] && pidof \"$p\" >/dev/null; then am force-stop \"$p\"; echo @@running; fi";
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", script], timeoutMs: 20000);
        if (Value(r.Output, "now") != OffValue)
            throw new InvalidOperationException("Không tắt được DebugView: " + Reason(r.Output));

        return (Package(r.Output, "old"), r.Output.Contains("@@running"));
    }

    private static string Package(string output, string key)
    {
        string package = Value(output, key);
        if (package == OffValue)
            package = "";
        return package;
    }

    // Bỏ các dòng @@ của chính câu lệnh, chỉ giữ thông báo lỗi của điện thoại
    private static string Reason(string output) => Regex.Replace(output, "@@.*", "").Trim();

    private static string Value(string output, string key) => Regex.Match(output, $@"@@{key}=(\S*)").Groups[1].Value;
}
