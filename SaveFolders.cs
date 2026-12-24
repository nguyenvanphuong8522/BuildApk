namespace ApkInstaller;

/// <summary>Nơi lưu ảnh chụp, video và file lấy từ điện thoại: theo Cài đặt; chưa chọn hoặc thư mục đã chọn không còn thì dùng thư mục mặc định của Windows.</summary>
internal static class SaveFolders
{
    public static string Screenshots(AppData data) =>
        Resolve(data.ScreenshotSaveDir, Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

    public static string Videos(AppData data) =>
        Resolve(data.VideoSaveDir, Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));

    public static string PhoneFiles(AppData data) =>
        Resolve(data.PhoneSaveDir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

    private static string Resolve(string chosen, string defaultParent)
    {
        string dir = chosen;
        if (dir.Length == 0 || !Directory.Exists(dir))
        {
            string parent = defaultParent;
            if (Startup.IsTestRun || parent.Length == 0)
                parent = AppData.DataDir;
            dir = Path.Combine(parent, "ApkInstaller");
        }
        return dir;
    }

    /// <summary>Ghi thử một file rỗng, để biết ngay lúc chọn chứ không phải lúc chụp / quay xong mới báo lỗi.</summary>
    public static bool CanWrite(string dir)
    {
        bool ok = true;
        try
        {
            string file = Path.Combine(dir, $"ApkInstaller_{Guid.NewGuid():N}.tmp");
            using FileStream stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ok = false;
        }
        return ok;
    }
}
