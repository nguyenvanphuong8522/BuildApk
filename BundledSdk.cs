using System.Reflection;

namespace ApkInstaller;

/// <summary>
/// adb và aapt nhúng sẵn trong exe (thư mục sdk/), cho máy không có Unity / Android SDK. Chỉ giải nén ra khi cần;
/// giữ đúng cấu trúc của Android SDK để Adb.FindAapt tìm được build-tools từ đường dẫn adb.
/// </summary>
internal static class BundledSdk
{
    private const string Prefix = @"sdk\";

    /// <returns>Đường dẫn adb.exe đã giải nén, null nếu không giải nén được.</returns>
    public static string? AdbPath() => Extract(@"sdk\platform-tools\adb.exe");

    public static string? AaptPath() => Extract(@"sdk\build-tools\36.0.0\aapt.exe");

    private static string? Extract(string file)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        foreach (string name in assembly.GetManifestResourceNames())
        {
            if (name.StartsWith(Prefix))
                ExtractFile(assembly, name);
        }

        string? path = Path.Combine(AppData.DataDir, file);
        if (!File.Exists(path))
            path = null;
        return path;
    }

    private static void ExtractFile(Assembly assembly, string name)
    {
        try
        {
            using Stream source = assembly.GetManifestResourceStream(name)!;
            FileInfo target = new FileInfo(Path.Combine(AppData.DataDir, name));
            if (!target.Exists || target.Length != source.Length)
            {
                target.Directory!.Create();
                using FileStream output = target.Create();
                source.CopyTo(output);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // adb đang chạy nên file bị khoá: dùng tiếp bản cũ
        }
    }
}
