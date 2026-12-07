using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ApkInstaller;

/// <summary>
/// Tín hiệu "có bản build mới" do publish-build.sh trên máy build gửi
/// (UDP broadcast và file latest.json trong thư mục build có cùng nội dung JSON).
/// </summary>
public sealed record BuildNotice(string File, string Version, long? VersionCode, long Size, string Sha256)
{
    /// <summary>Dùng để bỏ tín hiệu trùng (UDP gửi 3 lần + latest.json).</summary>
    public string Key => $"{File}|{Size}|{Sha256}";

    public static BuildNotice? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Str(root, "type") is { Length: > 0 } type && type != "apk-build") return null;

            // Chỉ lấy tên file: không cho tín hiệu trỏ ra ngoài thư mục build
            var file = Path.GetFileName(Str(root, "file"));
            if (file.Length == 0 || !file.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) return null;

            return new BuildNotice(file, Str(root, "version"), Num(root, "versionCode"), Num(root, "size") ?? 0,
                Str(root, "sha256").ToLowerInvariant());
        }
        catch (JsonException)
        {
            return null;
        }

        static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

        static long? Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;
    }

    public static string Sha256Of(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}

/// <summary>Nghe UDP broadcast trong LAN. Sự kiện Received chạy trên thread nền.</summary>
internal sealed class UdpBuildListener : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private UdpClient? _client;

    public event Action<BuildNotice, IPEndPoint>? Received;

    /// <returns>null nếu mở cổng thành công, ngược lại là thông báo lỗi.</returns>
    public string? Start(int port)
    {
        try
        {
            _client = new UdpClient(AddressFamily.InterNetwork);
            // Cho phép mở nhiều cửa sổ tool cùng lúc trên một máy
            _client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        catch (SocketException ex)
        {
            _client?.Dispose();
            _client = null;
            return ex.Message;
        }
        _ = LoopAsync(_client);
        return null;
    }

    private async Task LoopAsync(UdpClient client)
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var r = await client.ReceiveAsync(_cts.Token);
                if (r.Buffer.Length > 64 * 1024) continue;
                var notice = BuildNotice.Parse(Encoding.UTF8.GetString(r.Buffer));
                if (notice != null) Received?.Invoke(notice, r.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { /* gói ICMP lỗi... bỏ qua, nghe tiếp */ }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _client?.Dispose();
    }
}
