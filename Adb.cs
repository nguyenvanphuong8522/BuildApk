using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ApkInstaller;

public sealed record AdbResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Một dòng của "adb devices -l". State: device / offline / unauthorized ...</summary>
public sealed record AdbDevice(string Serial, string State, string Model)
{
    public bool IsReady => State == "device";
    public bool IsWireless => Serial.Contains(':') || Serial.Contains("._adb-tls-connect");
}

/// <summary>Một dịch vụ "adb mdns services" (điện thoại đang bật Wireless debugging trong mạng LAN).</summary>
public sealed partial record MdnsService(string Instance, bool IsPairing, string Host, int Port)
{
    public string Address => $"{Host}:{Port}";

    /// <summary>Tên dịch vụ có dạng adb-&lt;serial&gt;-&lt;6 ký tự&gt; → lấy serial để nhận ra máy.</summary>
    public string SerialHint => SerialRegex().Match(Instance) is { Success: true } m ? m.Groups[1].Value : "";

    [GeneratedRegex(@"^adb-(.+)-[A-Za-z0-9]{6}$")]
    private static partial Regex SerialRegex();
}

public sealed record ApkInfo(string PackageName, string VersionName, string VersionCode, string Label);

public static partial class Adb
{
    public static string AdbPath { get; set; } = "";

    public static bool IsValid => File.Exists(AdbPath);

    // ---------- Tìm adb.exe / aapt.exe ----------

    public static List<string> CandidatePaths()
    {
        var list = new List<string>();
        void Sdk(string? sdkDir)
        {
            if (!string.IsNullOrWhiteSpace(sdkDir))
                list.Add(Path.Combine(sdkDir, "platform-tools", "adb.exe"));
        }

        Sdk(Environment.GetEnvironmentVariable("ANDROID_HOME"));
        Sdk(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"));
        Sdk(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk"));

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { list.Add(Path.Combine(dir.Trim().Trim('"'), "adb.exe")); } catch { }
        }

        // SDK đi kèm Unity (Hub → Installs → Add modules → Android Build Support)
        var hubRoots = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor"),
        };
        try
        {
            // Hub cài editor ở thư mục khác: %AppData%\UnityHub\secondaryInstallPath.json chứa đường dẫn đó
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UnityHub", "secondaryInstallPath.json");
            if (File.Exists(f) && JsonSerializer.Deserialize<string>(File.ReadAllText(f)) is { Length: > 0 } p)
                hubRoots.Add(p);
        }
        catch { }

        foreach (var root in hubRoots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (var editor in Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                list.Add(Path.Combine(editor, "Editor", "Data", "PlaybackEngines", "AndroidPlayer", "SDK", "platform-tools", "adb.exe"));
        }
        return list;
    }

    public static string? DetectAdb() => CandidatePaths().FirstOrDefault(File.Exists) ?? BundledSdk.AdbPath();

    /// <summary>aapt dùng để đọc package name / version của APK; SDK của máy không có build-tools thì dùng bản nhúng sẵn.</summary>
    public static string? FindAapt() => FindSdkAapt() ?? BundledSdk.AaptPath();

    /// <summary>aapt nằm trong build-tools cạnh platform-tools.</summary>
    private static string? FindSdkAapt()
    {
        try
        {
            var sdk = Path.GetDirectoryName(Path.GetDirectoryName(AdbPath));
            if (sdk == null) return null;
            var bt = Path.Combine(sdk, "build-tools");
            if (!Directory.Exists(bt)) return null;
            foreach (var dir in Directory.GetDirectories(bt).OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version()))
            {
                foreach (var exe in new[] { "aapt.exe", "aapt2.exe" })
                {
                    var p = Path.Combine(dir, exe);
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    // ---------- Chạy lệnh ----------

    /// <summary>Chạy adb (hoặc exe khác) và gom stdout + stderr. onLine được gọi trên thread nền.</summary>
    public static async Task<AdbResult> RunAsync(IEnumerable<string> args, Action<string>? onLine = null,
        int timeoutMs = 30000, string? exe = null, CancellationToken cancel = default)
    {
        var psi = new ProcessStartInfo(exe ?? AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var sb = new StringBuilder();
        var gate = new object();
        void Add(string line)
        {
            lock (gate) sb.AppendLine(line);
            onLine?.Invoke(line);
        }
        string Text() { lock (gate) return sb.ToString(); }

        var outDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data == null) outDone.TrySetResult(); else Add(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data == null) errDone.TrySetResult(); else Add(e.Data); };
        p.Exited += (_, _) => exited.TrySetResult();

        try
        {
            p.Start();
        }
        catch (Exception ex)
        {
            return new AdbResult(-1, $"Không chạy được \"{psi.FileName}\": {ex.Message}");
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        var timeout = Task.Delay(timeoutMs > 0 ? timeoutMs : Timeout.Infinite, cancel);   // huỷ cũng dừng lệnh như hết giờ
        if (await Task.WhenAny(exited.Task, timeout) != exited.Task)
        {
            // Không kill cả cây: lệnh đầu tiên có thể là cha của adb server
            try { p.Kill(); } catch { }
            await Task.WhenAny(exited.Task, Task.Delay(2000));   // tắt hẳn rồi mới nhả file đang ghi dở
            Add("(quá thời gian chờ, đã dừng lệnh)");
            return new AdbResult(-2, Text());
        }

        // Đọc nốt output; không chờ mãi vì adb server mới khởi động có thể giữ pipe
        await Task.WhenAny(Task.WhenAll(outDone.Task, errDone.Task), Task.Delay(1500));
        int code;
        try { code = p.ExitCode; } catch { code = -1; }
        return new AdbResult(code, Text());
    }

    // ---------- Lệnh hay dùng ----------

    public static async Task<List<AdbDevice>> GetDevicesAsync()
    {
        var r = await RunAsync(["devices", "-l"], timeoutMs: 15000);
        var list = new List<AdbDevice>();
        if (!r.Ok) return list;
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices") || line.StartsWith('*')) continue;
            var parts = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var model = parts.FirstOrDefault(x => x.StartsWith("model:"))?[6..].Replace('_', ' ') ?? "";
            list.Add(new AdbDevice(parts[0], parts[1], model));
        }
        return list;
    }

    public static async Task<List<MdnsService>> GetMdnsAsync()
    {
        var r = await RunAsync(["mdns", "services"], timeoutMs: 8000);
        var list = new List<MdnsService>();
        foreach (Match m in MdnsRegex().Matches(r.Output))
            list.Add(new MdnsService(m.Groups[1].Value, m.Groups[2].Value == "pairing", m.Groups[3].Value, int.Parse(m.Groups[4].Value)));
        return list;
    }

    [GeneratedRegex(@"^(\S+)\s+_adb-tls-(connect|pairing)\._tcp\.?\s+(\d{1,3}(?:\.\d{1,3}){3}):(\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex MdnsRegex();

    public static async Task<ApkInfo?> ReadApkInfoAsync(string apkPath)
    {
        var aapt = FindAapt();
        if (aapt == null) return null;
        var r = await RunAsync(["dump", "badging", apkPath], timeoutMs: 30000, exe: aapt);
        var pkg = Regex.Match(r.Output, @"package: name='([^']*)'");
        if (!pkg.Success) return null;
        string Get(string pattern) => Regex.Match(r.Output, pattern) is { Success: true } m ? m.Groups[1].Value : "";
        return new ApkInfo(pkg.Groups[1].Value,
            Get(@"versionName='([^']*)'"),
            Get(@"versionCode='([^']*)'"),
            Get(@"application-label:'([^']*)'"));
    }

    public static bool TryParseHostPort(string text, out string host, out int port)
    {
        host = "";
        port = 0;
        text = text.Trim();
        var i = text.LastIndexOf(':');
        if (i <= 0) return false;
        host = text[..i].Trim();
        return int.TryParse(text[(i + 1)..].Trim(), out port) && port is > 0 and < 65536 && host.Length > 0;
    }
}
