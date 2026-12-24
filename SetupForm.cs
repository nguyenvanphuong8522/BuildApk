using System.Diagnostics;

namespace ApkInstaller;

/// <summary>Cửa sổ "Đang cài đặt": không hỏi gì, cài xong thì mở tool rồi tự đóng.</summary>
internal sealed class SetupForm : Form
{
    private const int MaxWaitMs = 20000;   // lần mở đầu tool phải tự giải nén nên hơi lâu

    private string _exe = "";

    public SetupForm()
    {
        Text = $"Cài đặt APK Installer v{Setup.VersionText}";
        Font = new Font("Segoe UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(380, 90);
        ControlBox = false;
        Controls.Add(new Label { Text = "Đang cài đặt, tool sẽ tự mở khi xong...", Dock = DockStyle.Top, Height = 44, TextAlign = ContentAlignment.MiddleCenter });
        Controls.Add(new ProgressBar { Style = ProgressBarStyle.Marquee, Bounds = new Rectangle(20, 50, 340, 18) });
        Shown += OnShown;
    }

    private async void OnShown(object? sender, EventArgs e)
    {
        try
        {
            if (WaitToolClosed())
            {
                _exe = await Task.Run(Setup.InstallFiles);
                Setup.Register(_exe);
                await Task.Run(OpenTool);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Cài đặt không thành công: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        Close();
    }

    /// <returns>false nếu người dùng bấm Cancel.</returns>
    private bool WaitToolClosed()
    {
        bool ready = !Setup.IsToolRunning();
        bool cancelled = false;
        while (!ready && !cancelled)
        {
            DialogResult answer = MessageBox.Show(this,
                "APK Installer đang chạy.\n\nChuột phải icon của nó ở khay hệ thống (góc phải dưới màn hình) → Thoát, rồi bấm Retry.",
                Text, MessageBoxButtons.RetryCancel, MessageBoxIcon.Information);
            cancelled = answer != DialogResult.Retry;
            ready = !Setup.IsToolRunning();
        }
        return ready && !cancelled;
    }

    private void OpenTool()
    {
        ProcessStartInfo info = new ProcessStartInfo(_exe) { WorkingDirectory = Path.GetDirectoryName(_exe), UseShellExecute = false };
        using Process? tool = Process.Start(info);
        tool?.WaitForInputIdle(MaxWaitMs);
    }
}
