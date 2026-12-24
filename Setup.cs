using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace ApkInstaller;

/// <summary>
/// Bộ cài một file: chính là exe của tool, nối thêm danh sách máy vào cuối. Mở file đó thì tool tự cài thay vì chạy.
/// Cấu trúc phần nối thêm: [danh sách máy (json)] [thời điểm tạo] [độ dài json] [Magic].
/// </summary>
internal static class Setup
{
    private const int FooterSize = 24;                    // 3 số/chuỗi 8 byte ở cuối file
    private const long MinStandaloneSize = 30L << 20;     // bản nhỏ hơn là bản cần cài .NET, gửi đi sẽ không chạy

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("APKSETUP");

    public static string VersionText
    {
        get
        {
            Version? version = Assembly.GetExecutingAssembly().GetName().Version;
            return $"{version?.Major}.{version?.Minor}";
        }
    }

    public static string DefaultFileName => $"CaiDat_ApkInstaller_v{VersionText}.exe";

    /// <summary>Exe này chạy được trên máy chưa cài .NET (mới dùng làm bộ cài được).</summary>
    public static bool IsStandalone(string exe) => new FileInfo(exe).Length > MinStandaloneSize;

    // Chạy thử (APKINSTALLER_DATA) thì cài vào thư mục dữ liệu riêng, không đụng bản thật
    private static string InstallDir
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ApkInstaller");
            if (Startup.IsTestRun)
                dir = Path.Combine(AppData.DataDir, "Programs");
            return dir;
        }
    }

    // ---------- Tạo bộ cài ----------

    public static void Create(string sourceExe, List<SavedDevice> devices, string output)
    {
        byte[] list = Encoding.UTF8.GetBytes(DeviceList.ToJson(devices));
        using FileStream target = File.Create(output);
        CopyExe(sourceExe, target);
        target.Write(list);
        target.Write(BitConverter.GetBytes(DateTime.UtcNow.Ticks));
        target.Write(BitConverter.GetBytes((long)list.Length));
        target.Write(Magic);
    }

    /// <summary>Copy phần exe gốc, bỏ phần nối thêm (nếu có).</summary>
    private static void CopyExe(string sourceExe, Stream target)
    {
        using FileStream source = File.OpenRead(sourceExe);
        long left = source.Length;
        if (ReadFooter(source, out long listLength, out _))
            left -= listLength + FooterSize;

        source.Position = 0;
        byte[] buffer = new byte[1 << 20];
        while (left > 0)
        {
            int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
            if (read == 0)
                throw new EndOfStreamException("File cài đặt bị thiếu dữ liệu, hãy tải lại.");
            target.Write(buffer, 0, read);
            left -= read;
        }
    }

    private static bool ReadFooter(FileStream file, out long listLength, out DateTime createdUtc)
    {
        bool found = false;
        listLength = 0;
        createdUtc = default;
        if (file.Length > FooterSize)
        {
            byte[] footer = new byte[FooterSize];
            file.Position = file.Length - FooterSize;
            file.ReadExactly(footer);
            if (footer.AsSpan(16).SequenceEqual(Magic))
            {
                createdUtc = new DateTime(BitConverter.ToInt64(footer, 0), DateTimeKind.Utc);
                listLength = BitConverter.ToInt64(footer, 8);
                found = true;
            }
        }
        return found;
    }

    // ---------- Cài đặt ----------

    /// <summary>File đang chạy là bộ cài (có phần nối thêm).</summary>
    public static bool IsSetupFile()
    {
        bool found = false;
        try
        {
            using FileStream file = File.OpenRead(Environment.ProcessPath!);
            found = ReadFooter(file, out _, out _);
        }
        catch (IOException)
        {
            // không đọc được chính mình: cứ mở tool như bình thường
        }
        return found;
    }

    /// <summary>Có bản APK Installer nào đang chạy không (file exe bị khoá, và mở bản mới sẽ chỉ hiện lại bản cũ).</summary>
    public static bool IsToolRunning()
    {
        bool running = false;
        foreach (Process p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id != Environment.ProcessId && p.ProcessName.StartsWith("ApkInstaller", StringComparison.OrdinalIgnoreCase))
                    running |= !Startup.IsTestRun || IsInInstallDir(p);
            }
        }
        return running;
    }

    private static bool IsInInstallDir(Process p)
    {
        bool inside = false;
        try
        {
            inside = p.MainModule!.FileName.StartsWith(InstallDir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // process vừa tắt hoặc không có quyền xem
        }
        return inside;
    }

    /// <summary>Copy tool và danh sách máy vào thư mục cài đặt.</summary>
    /// <returns>Đường dẫn exe đã cài.</returns>
    public static string InstallFiles()
    {
        Directory.CreateDirectory(InstallDir);
        string setup = Environment.ProcessPath!;
        string exe = Path.Combine(InstallDir, $"ApkInstaller_v{VersionText}.exe");
        using (FileStream target = File.Create(exe))
            CopyExe(setup, target);

        using FileStream source = File.OpenRead(setup);
        if (ReadFooter(source, out long listLength, out DateTime createdUtc))
        {
            byte[] list = new byte[listLength];
            source.Position = source.Length - FooterSize - listLength;
            source.ReadExactly(list);
            string listFile = Path.Combine(InstallDir, DeviceList.FileName);
            File.WriteAllBytes(listFile, list);
            File.SetLastWriteTimeUtc(listFile, createdUtc);   // chạy lại cùng bộ cài thì tool không nạp lại danh sách
        }
        return exe;
    }

    /// <summary>Lối tắt Start Menu + Desktop, khởi động cùng Windows.</summary>
    public static void Register(string exe)
    {
        string menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Startup.IsTestRun)
        {
            menu = Path.Combine(AppData.DataDir, "Menu");
            desktop = Path.Combine(AppData.DataDir, "Desktop");
        }
        else
            Startup.EnableFor(exe);

        // Tên không kèm số phiên bản: cài bản mới thì ghi đè, không thừa lối tắt cũ
        Shortcut.Create(Path.Combine(menu, "APK Installer.lnk"), exe);
        Shortcut.Create(Path.Combine(desktop, "APK Installer.lnk"), exe);
    }
}
