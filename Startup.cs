using Microsoft.Win32;

namespace ApkInstaller;

/// <summary>Khởi động cùng Windows: ghi vào HKCU\...\Run (chỉ user hiện tại, không cần quyền admin), chạy với --tray để ẩn ngay.</summary>
internal static class Startup
{
    public const string TrayArg = "--tray";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "APK Installer";

    // Chạy thử với thư mục dữ liệu riêng (APKINSTALLER_DATA) thì không đụng tới registry thật
    internal static bool IsTestRun => Environment.GetEnvironmentVariable("APKINSTALLER_DATA") is { Length: > 0 };

    private static string Command => $"\"{Environment.ProcessPath}\" {TrayArg}";

    private static string? Current
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    public static bool IsEnabled => Current != null;

    public static void SetEnabled(bool enabled)
    {
        if (IsTestRun) throw new InvalidOperationException("đang chạy thử (APKINSTALLER_DATA), không ghi registry.");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, Command);
        else key.DeleteValue(ValueName, false);
    }

    /// <summary>Bật cho exe vừa cài (bộ cài gọi, nên không phải exe đang chạy).</summary>
    public static void EnableFor(string exe)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, $"\"{exe}\" {TrayArg}");
    }

    /// <summary>Tên exe có số version (ApkInstaller_v1.9.exe) → đã bật thì trỏ lại vào bản đang chạy, để lên bản mới không phải bật lại.</summary>
    public static void RefreshPath()
    {
        try
        {
            if (IsTestRun || Current is not { } current || current == Command) return;
            SetEnabled(true);
        }
        catch { }
    }
}
