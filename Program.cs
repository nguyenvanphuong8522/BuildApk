using System.Security.Cryptography;
using System.Text;

namespace ApkInstaller;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (Setup.IsSetupFile())
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new SetupForm());
        }
        else
            RunTool(args);
    }

    private static void RunTool(string[] args)
    {
        // Chỉ chạy 1 bản (theo thư mục dữ liệu): mở lại exe khi tool đang chạy ngầm → hiện cửa sổ bản đang chạy
        var key = "ApkInstaller_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppData.DataDir.ToLowerInvariant())))[..16];
        using var mutex = new Mutex(true, @"Local\" + key, out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + key + "_show");
        if (!first)
        {
            show.Set();
            return;
        }

        ApplicationConfiguration.Initialize();
        var form = new MainForm(startHidden: args.Contains(Startup.TrayArg));
        new Thread(() =>
        {
            while (show.WaitOne())
            {
                try { form.BeginInvoke(form.RestoreWindow); }
                catch { return; }   // form đã đóng
            }
        }) { IsBackground = true }.Start();

        Startup.RefreshPath();
        Application.Run(form);
        GC.KeepAlive(mutex);
    }
}
