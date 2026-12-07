namespace ApkInstaller;

/// <summary>
/// Bản copy APK trên ổ máy này (%LocalAppData%\ApkInstaller\cache), để cài không phải đọc từ ổ mạng chậm.
/// Bản copy giữ nguyên tên file và giờ sửa của file gốc → so tên + dung lượng + giờ sửa là biết đã copy chưa.
/// </summary>
internal static class ApkCache
{
    public const int KeepCount = 3;   // giữ 3 bản mới nhất, xoá bản cũ hơn

    public static string Dir { get; } = Path.Combine(AppData.DataDir, "cache");

    public static string PathFor(FileInfo source) => Path.Combine(Dir, source.Name);

    public static bool IsInCache(string path) =>
        Path.GetFullPath(path).StartsWith(Dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public static bool IsCached(FileInfo source)
    {
        var local = new FileInfo(PathFor(source));
        return local.Exists && local.Length == source.Length && local.LastWriteTimeUtc == source.LastWriteTimeUtc;
    }

    /// <summary>Copy về cache (ghi ra .part rồi đổi tên, nên file dở dang không bao giờ bị đem đi cài).</summary>
    public static async Task<string> CopyAsync(FileInfo source, IProgress<double>? progress)
    {
        Directory.CreateDirectory(Dir);
        var drive = new DriveInfo(Path.GetPathRoot(Dir)!);
        if (drive.AvailableFreeSpace < source.Length + (200L << 20))
            throw new IOException($"Ổ {drive.Name} không đủ chỗ trống để copy {source.Name}.");

        var dest = PathFor(source);
        var part = dest + ".part";
        long total = source.Length, done = 0;
        var lastPercent = -1;

        await using (var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read,
                         FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.Asynchronous))
        {
            var buffer = new byte[4 << 20];
            int n;
            while ((n = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                var percent = total > 0 ? (int)(done * 100 / total) : 100;
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress?.Report(percent / 100.0);
                }
            }
        }

        source.Refresh();
        if (done != source.Length)
        {
            File.Delete(part);
            throw new IOException("File gốc thay đổi trong lúc copy (vẫn đang được ghi?). Thử lại sau.");
        }
        File.SetLastWriteTimeUtc(part, source.LastWriteTimeUtc);
        File.Move(part, dest, true);
        return dest;
    }

    /// <summary>Xoá bản copy cũ (giữ KeepCount bản mới nhất) và file .part bỏ dở. Trả về các file đã xoá.</summary>
    public static List<string> Cleanup(ICollection<string> inUse)
    {
        var deleted = new List<string>();
        if (!Directory.Exists(Dir)) return deleted;
        var old = new DirectoryInfo(Dir).GetFiles("*.apk")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Skip(KeepCount)
            .Concat(new DirectoryInfo(Dir).GetFiles("*.part").Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1)));
        foreach (var f in old)
        {
            if (inUse.Contains(f.FullName, StringComparer.OrdinalIgnoreCase)) continue;
            try
            {
                f.Delete();
                deleted.Add(f.FullName);
            }
            catch { }   // đang bị mở → lần sau xoá
        }
        return deleted;
    }
}
