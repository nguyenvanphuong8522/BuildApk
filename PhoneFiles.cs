using System.Text.RegularExpressions;

namespace ApkInstaller;

/// <summary>Một file hoặc thư mục trên điện thoại.</summary>
public sealed class PhoneFile
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public bool IsFolder { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
}

/// <summary>Xem và lấy file trên điện thoại qua adb. Chỉ đọc, không sửa hay xoá gì trên máy.</summary>
internal static partial class PhoneFiles
{
    public const string Root = "/sdcard";

    private const int PullTimeoutMs = 60 * 60 * 1000;   // file lớn qua Wi-Fi rất lâu; muốn dừng sớm thì bấm Huỷ

    /// <summary>Đọc nội dung một thư mục. Lỗi thì ném InvalidOperationException kèm lý do.</summary>
    public static async Task<List<PhoneFile>> ListAsync(string target, string folder)
    {
        // find + stat thay vì ls: không bị giới hạn số file, tên có dấu cách / tiếng Việt vẫn tách đúng. -L: lối tắt tới thư mục tính là thư mục
        string script = $"cd {Quote(folder)} && echo @@ok && find . -mindepth 1 -maxdepth 1 -exec stat -L -c '@@%F|%s|%Y|%n' {{}} +";
        AdbResult r = await Adb.RunAsync(["-s", target, "shell", script], timeoutMs: 30000);

        List<PhoneFile> files = new List<PhoneFile>();
        foreach (Match m in EntryRegex().Matches(r.Output))
        {
            string name = m.Groups[4].Value;
            files.Add(new PhoneFile
            {
                Name = name,
                Path = folder.TrimEnd('/') + "/" + name,
                IsFolder = m.Groups[1].Value == "directory",
                Size = long.Parse(m.Groups[2].Value),
                Modified = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[3].Value)).LocalDateTime,
            });
        }

        if (files.Count == 0 && r.Output.Contains("Permission denied"))
            throw new InvalidOperationException($"Android không cho xem thư mục {folder} (cần máy đã root).");
        if (!r.Output.Contains("@@ok"))
        {
            if (r.Output.Contains("No such file") || r.Output.Contains("Not a directory"))
                throw new InvalidOperationException($"Không có thư mục {folder} trên máy này.");
            throw new InvalidOperationException("Không đọc được từ điện thoại: " + r.Output.Trim());
        }
        return files;
    }

    /// <returns>Lý do lỗi, chuỗi rỗng nếu lấy được.</returns>
    public static async Task<string> PullAsync(string target, PhoneFile file, string localPath, CancellationToken cancel)
    {
        AdbResult r = await Adb.RunAsync(["-s", target, "pull", file.Path, localPath], timeoutMs: PullTimeoutMs, cancel: cancel);
        string error = "";
        if (!r.Ok)
        {
            error = r.Output.Trim();
            if (error.Length == 0)
                error = "adb báo lỗi " + r.ExitCode;
            if (!file.IsFolder && File.Exists(localPath))
                File.Delete(localPath);   // file mới lấy được một nửa
        }
        return error;
    }

    /// <summary>Chỗ lưu chưa có ai dùng: lấy lại cùng một file thì thành "tên (2)", không ghi đè bản cũ.</summary>
    public static string UniquePath(string saveDir, PhoneFile file)
    {
        string name = InvalidNameRegex().Replace(file.Name, "_").TrimEnd('.', ' ');
        string stem = name;
        string extension = "";
        if (!file.IsFolder)
        {
            stem = System.IO.Path.GetFileNameWithoutExtension(name);
            extension = System.IO.Path.GetExtension(name);
        }

        string path = System.IO.Path.Combine(saveDir, name);
        int number = 2;
        while (File.Exists(path) || Directory.Exists(path))
        {
            path = System.IO.Path.Combine(saveDir, $"{stem} ({number}){extension}");
            number++;
        }
        return path;
    }

    public static string Normalize(string folder)
    {
        string path = "/" + folder.Trim().Replace('\\', '/').Trim('/');
        return Regex.Replace(path, "/{2,}", "/");
    }

    public static string Parent(string folder)
    {
        string parent = "/";
        int slash = folder.LastIndexOf('/');
        if (slash > 0)
            parent = folder[..slash];
        return parent;
    }

    private static string Quote(string path) => "'" + path.Replace("'", "'\\''") + "'";

    [GeneratedRegex(@"^@@([^|\n]+)\|(\d+)\|(\d+)\|\./(.+?)\r?$", RegexOptions.Multiline)]
    private static partial Regex EntryRegex();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1f]")]
    private static partial Regex InvalidNameRegex();
}
