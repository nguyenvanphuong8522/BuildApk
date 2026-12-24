using System.Text.Encodings.Web;
using System.Text.Json;

namespace ApkInstaller;

/// <summary>Một máy trong file danh sách gửi cho máy tính khác: chỉ có thông tin để nhận ra điện thoại, không có cài đặt riêng.</summary>
public sealed class SharedDevice
{
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public string Serial { get; set; } = "";
    public string Model { get; set; } = "";
}

/// <summary>
/// Danh sách máy gửi kèm bộ cài (Setup.cs): lúc cài được ghi ra "DanhSachMay.json" cạnh exe, tool ở máy tính khác tự nạp lúc mở.
/// Ghép nối thì mỗi máy tính vẫn phải tự làm một lần (Android cấp quyền theo từng máy tính).
/// </summary>
public static class DeviceList
{
    public const string FileName = "DanhSachMay.json";

    private const int FixedPort = 5555;   // cổng khác là của Wireless debugging, đổi liên tục nên không gửi đi

    private static readonly JsonSerializerOptions JsonOptions =
        new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>File danh sách nằm cạnh exe (do bộ cài copy vào).</summary>
    public static string BundledPath => Path.Combine(AppContext.BaseDirectory, FileName);

    public static string ToJson(List<SavedDevice> devices)
    {
        List<SharedDevice> list = new List<SharedDevice>();
        foreach (SavedDevice d in devices)
        {
            SharedDevice shared = new SharedDevice { Name = d.Name, Host = d.Host, Serial = d.Serial, Model = d.Model };
            if (d.Port == FixedPort)
                shared.Port = d.Port;
            list.Add(shared);
        }
        return JsonSerializer.Serialize(list, JsonOptions);
    }

    /// <summary>
    /// Nạp file cạnh exe vào danh sách, bỏ qua máy đã có. Mỗi file chỉ nạp một lần, để máy đã xoá khỏi danh sách không hiện lại.
    /// </summary>
    /// <returns>Số máy vừa thêm.</returns>
    public static int ImportBundled(AppData data)
    {
        int added = 0;
        if (File.Exists(BundledPath))
        {
            DateTime writeTime = File.GetLastWriteTimeUtc(BundledPath);
            if (writeTime != data.DeviceListImported)
            {
                List<SharedDevice> list = JsonSerializer.Deserialize<List<SharedDevice>>(File.ReadAllText(BundledPath)) ?? [];
                foreach (SharedDevice shared in list)
                {
                    if (!Contains(data.Devices, shared))
                    {
                        // Không tick sẵn cột "Cài": người dùng tự chọn máy sẽ cài
                        data.Devices.Add(new SavedDevice
                        {
                            Name = shared.Name, Host = shared.Host, Port = shared.Port, Serial = shared.Serial, Model = shared.Model,
                        });
                        added++;
                    }
                }
                data.DeviceListImported = writeTime;
            }
        }
        return added;
    }

    private static bool Contains(List<SavedDevice> devices, SharedDevice shared)
    {
        bool found = false;
        foreach (SavedDevice d in devices)
        {
            if (shared.Serial.Length > 0 && d.Serial.Length > 0)
                found |= d.Serial == shared.Serial;
            else
                found |= d.Host == shared.Host;   // máy thêm tay, chưa kết nối lần nào nên chưa biết serial
        }
        return found;
    }
}
