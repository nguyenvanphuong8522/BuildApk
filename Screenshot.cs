using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Chụp màn hình điện thoại ("adb shell screencap") và lưu ảnh PNG về máy tính.</summary>
internal static class Screenshot
{
    private const string RemoteFile = "/data/local/tmp/ApkInstaller_shot.png";   // không nằm trong thư viện ảnh của điện thoại

    /// <returns>Đường dẫn ảnh đã lưu. Lỗi thì ném InvalidOperationException kèm lý do.</returns>
    public static async Task<string> CaptureAsync(string target, string deviceName, string saveDir)
    {
        AdbResult shot = await Adb.RunAsync(["-s", target, "shell", $"screencap -p {RemoteFile} && echo @@ok"], timeoutMs: 20000);
        if (!shot.Output.Contains("@@ok"))
            throw new InvalidOperationException("Không chụp được: " + shot.Output.Trim());

        string path = ReservePath(saveDir, deviceName);
        AdbResult pull = await Adb.RunAsync(["-s", target, "pull", RemoteFile, path], timeoutMs: 60000);
        await Adb.RunAsync(["-s", target, "shell", $"rm -f {RemoteFile}"], timeoutMs: 10000);
        if (!pull.Ok || new FileInfo(path).Length == 0)
        {
            File.Delete(path);
            throw new InvalidOperationException("Chụp xong nhưng không lấy được ảnh về: " + pull.Output.Trim());
        }
        return path;
    }

    /// <summary>Tạo sẵn file rỗng để giữ tên: chụp nhiều máy cùng lúc, hai máy trùng tên cũng không ghi đè nhau.</summary>
    private static string ReservePath(string saveDir, string deviceName)
    {
        Directory.CreateDirectory(saveDir);
        string name = $"{Regex.Replace(deviceName, @"[^\w\-]+", "_").Trim('_')}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
        string path = Path.Combine(saveDir, name + ".png");
        int number = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(saveDir, $"{name}_{number}.png");
            number++;
        }
        File.Create(path).Dispose();
        return path;
    }
}
