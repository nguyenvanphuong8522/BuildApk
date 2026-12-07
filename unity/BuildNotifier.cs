// Đặt file này trong thư mục Editor của project Unity, vd. Assets/Editor/BuildNotifier.cs
//
// Sau khi build APK thành công, gọi:
//     BuildNotifier.Publish(duongDanApk, "/mnt/BuildSharing/GodRivals");
//
// Việc nó làm (giống ubuntu/publish-build.sh):
//   1. Copy APK lên thư mục chia sẻ (ra file tạm .part rồi đổi tên → máy khác không thấy file dở dang)
//   2. Ghi latest.json (tên file, version, versionCode, dung lượng, sha256)
//   3. Phát UDP broadcast 3 lần tới cổng 47800 → APK Installer trên các máy trong văn phòng tự lấy bản mới
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

public static class BuildNotifier
{
    public const int Port = 47800;                          // phải trùng với APK Installer
    public const string DefaultBroadcast = "255.255.255.255";

    [Serializable]
    private class Notice
    {
        public string type = "apk-build";
        public string file;
        public string version;
        public int versionCode;
        public long size;
        public string sha256;
        public string time;
    }

    /// <param name="apkPath">File APK vừa build.</param>
    /// <param name="shareDir">Thư mục chia sẻ mà APK Installer đang theo dõi ("Thư mục build...").
    /// Nếu APK đã được build thẳng vào thư mục này thì không copy nữa.</param>
    /// <param name="fileName">Tên file trên thư mục chia sẻ; mặc định giữ tên gốc.</param>
    /// <param name="broadcast">Địa chỉ broadcast; máy có nhiều card mạng thì truyền vd. "192.168.1.255".</param>
    public static void Publish(string apkPath, string shareDir, string fileName = null, string broadcast = DefaultBroadcast)
    {
        if (!File.Exists(apkPath)) throw new FileNotFoundException("Không thấy APK", apkPath);
        fileName = string.IsNullOrEmpty(fileName) ? Path.GetFileName(apkPath) : fileName;
        Directory.CreateDirectory(shareDir);
        var dest = Path.Combine(shareDir, fileName);

        // 1. Copy (bỏ qua nếu đã build thẳng vào thư mục chia sẻ)
        if (!SamePath(Path.GetFullPath(apkPath), Path.GetFullPath(dest)))
        {
            Debug.Log($"[BuildNotifier] Copy {apkPath} -> {dest}");
            var part = Path.Combine(shareDir, "." + fileName + ".part");
            File.Copy(apkPath, part, true);
            ReplaceFile(part, dest);
        }

        // 2. latest.json
        var notice = new Notice
        {
            file = fileName,
            version = PlayerSettings.bundleVersion,
            versionCode = PlayerSettings.Android.bundleVersionCode,
            size = new FileInfo(dest).Length,
            sha256 = Sha256Of(dest),
            time = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        };
        var json = JsonUtility.ToJson(notice);
        var jsonPart = Path.Combine(shareDir, ".latest.json.part");
        File.WriteAllText(jsonPart, json + "\n", new UTF8Encoding(false));
        ReplaceFile(jsonPart, Path.Combine(shareDir, "latest.json"));
        Debug.Log($"[BuildNotifier] Đã ghi latest.json: {json}");

        // 3. UDP broadcast (UDP có thể rơi gói → gửi 3 lần, APK Installer tự bỏ bản trùng)
        try
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            using (var udp = new UdpClient())
            {
                udp.EnableBroadcast = true;
                var target = new IPEndPoint(IPAddress.Parse(broadcast), Port);
                for (var i = 0; i < 3; i++)
                {
                    udp.Send(bytes, bytes.Length, target);
                    Thread.Sleep(1000);
                }
            }
            Debug.Log($"[BuildNotifier] Đã báo bản mới qua UDP {broadcast}:{Port}");
        }
        catch (Exception e)
        {
            // Không làm hỏng build vì lỗi mạng: các máy vẫn thấy bản mới qua latest.json (tối đa ~15 giây)
            Debug.LogWarning($"[BuildNotifier] Không gửi được UDP ({e.Message}); các máy vẫn nhận qua latest.json.");
        }
    }

    private static string Sha256Of(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    // File.Move(..., overwrite) không có trong .NET Standard 2.1 của Unity → xoá rồi đổi tên
    private static void ReplaceFile(string source, string dest)
    {
        if (File.Exists(dest)) File.Delete(dest);
        File.Move(source, dest);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, Application.platform == RuntimePlatform.LinuxEditor ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
