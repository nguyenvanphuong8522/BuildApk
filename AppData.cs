using System.Text.Json;
using System.Text.Json.Serialization;

namespace ApkInstaller;

/// <summary>Thiết bị đã lưu. Cổng Wireless debugging đổi mỗi lần bật lại → tool tự tìm cổng mới qua mDNS theo Serial.</summary>
public sealed class SavedDevice
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Serial { get; set; } = "";   // ro.serialno, dùng để nhận ra máy khi IP/cổng đổi
    public string Model { get; set; } = "";
    public DateTime? LastConnected { get; set; }

    [JsonIgnore] public string Address => Port > 0 ? $"{Host}:{Port}" : Host;
}

public sealed class SavedApk
{
    public string FilePath { get; set; } = "";
    public string Label { get; set; } = "";          // tên app (application-label)
    public string PackageName { get; set; } = "";
    public string VersionName { get; set; } = "";
    public string VersionCode { get; set; } = "";
    public DateTime InfoForWriteTime { get; set; }   // thời điểm sửa file lúc đọc thông tin; file đổi → đọc lại
    public bool IsNew { get; set; }                  // bản build mới tự về, chưa cài lần nào → tô "MỚI"
}

/// <summary>Kích thước màn hình người dùng tự lưu trong cửa sổ "Tỉ lệ màn hình".</summary>
public sealed class SavedScreenSize
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";   // đúng như đã gõ: "1536x2048", "20:9", "2.22"
}

public sealed class AppData
{
    public string AdbPath { get; set; } = "";
    public List<SavedDevice> Devices { get; set; } = [];
    public List<SavedApk> Apks { get; set; } = [];
    public List<string> CheckedDeviceIds { get; set; } = [];
    public bool OptDowngrade { get; set; }
    public bool OptGrant { get; set; }
    public bool OptLaunch { get; set; }
    public bool OptClean { get; set; }   // gỡ bản cũ (mất dữ liệu) trước khi cài
    public string LastFolder { get; set; } = "";
    public string BuildFolder { get; set; } = "";   // nút "Lấy APK mới nhất" lấy file .apk mới nhất trong thư mục này (kể cả thư mục con)
    public bool AutoPrefetch { get; set; } = true;  // định kỳ copy sẵn bản mới nhất trong BuildFolder về máy
    public bool AutoInstall { get; set; }           // copy bản mới xong → tự cài lên các máy đang tick (gỡ bản cũ hay không: theo OptClean)
    public bool GuideShown { get; set; }            // đã tự mở hướng dẫn lần đầu mở tool
    public bool SmbPromptShown { get; set; }        // đã kiểm tra cấu hình mở thư mục chia sẻ (guest + ký SMB) lần đầu mở tool
    public bool TrayHintShown { get; set; }         // đã báo "tool vẫn chạy ngầm ở khay hệ thống" lần đầu bấm X
    public int NotifyPort { get; set; } = 47800;    // cổng UDP nhận tín hiệu "build mới" từ máy build
    public Dictionary<string, string> ScreenOriginals { get; set; } = new();   // ro.serialno → màn hình trước khi giả lập tỉ lệ, để trả về đúng
    public List<SavedScreenSize> ScreenSizes { get; set; } = [];   // kích thước tự lưu, dùng chung cho mọi máy
    public int PerfTargetFps { get; set; } = 55;    // mốc FPS trong cửa sổ "Đo hiệu năng"
    public string PhoneFolder { get; set; } = "";     // thư mục trên điện thoại xem lần trước (cửa sổ "File trên máy")
    public string ScreenshotSaveDir { get; set; } = "";   // nơi lưu ảnh chụp màn hình; trống = Pictures\ApkInstaller
    public string VideoSaveDir { get; set; } = "";        // nơi lưu video quay màn hình; trống = Videos\ApkInstaller
    public string PhoneSaveDir { get; set; } = "";    // nơi lưu file lấy từ điện thoại; trống = Downloads\ApkInstaller
    public List<string> DebugPackages { get; set; } = [];   // các game người dùng nhập để bật Firebase DebugView
    public string LastDebugPackage { get; set; } = "";      // game bật DebugView lần trước, để chọn sẵn
    public List<string> OpenButtonGroups { get; set; } = ["connect"];   // các nhóm nút bên Thiết bị đang mở
    public DateTime DeviceListImported { get; set; }   // thời điểm sửa của file DanhSachMay.json đã nạp; file khác → nạp tiếp

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // APKINSTALLER_DATA: chạy thử với thư mục dữ liệu riêng, không đụng dữ liệu thật
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("APKINSTALLER_DATA") is { Length: > 0 } custom ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApkInstaller");

    private static string DataFile => Path.Combine(DataDir, "data.json");

    public static AppData Load()
    {
        try
        {
            if (File.Exists(DataFile))
                return JsonSerializer.Deserialize<AppData>(File.ReadAllText(DataFile)) ?? new AppData();
        }
        catch
        {
            // file hỏng: giữ lại bản cũ để không mất hẳn, bắt đầu lại từ đầu
            try { File.Copy(DataFile, DataFile + ".bad", true); } catch { }
        }
        return new AppData();
    }

    /// <summary>Tên game theo APK trong danh sách, chuỗi rỗng nếu chưa có APK nào của package này.</summary>
    public string GameName(string package)
    {
        string name = "";
        foreach (SavedApk apk in Apks)
        {
            if (apk.PackageName == package && apk.Label.Length > 0)
                name = apk.Label;
        }
        return name;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        var tmp = DataFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, DataFile, true);
    }
}
