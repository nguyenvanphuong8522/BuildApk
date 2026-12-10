using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ApkInstaller;

/// <summary>
/// Cấu hình Windows để mở được thư mục build chia sẻ không cần mật khẩu (Samba guest trên Ubuntu):
///   - Enable insecure guest logons = Enabled
///   - Microsoft network client: Digitally sign communications (always) = Disabled
/// Đọc không cần quyền Admin; bật thì chạy PowerShell với quyền Admin (hộp UAC).
/// </summary>
internal static class SmbSetup
{
    private const string PolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\LanmanWorkstation";
    private const string ParamsKey = @"SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters";

    /// <param name="GuestAllowed">Cho phép đăng nhập guest (null = không đọc được).</param>
    /// <param name="SigningRequired">Bắt buộc ký SMB (null = không đọc được).</param>
    public sealed record Status(bool? GuestAllowed, bool? SigningRequired)
    {
        public bool Ok => GuestAllowed == true && SigningRequired == false;
    }

    public static async Task<Status> CheckAsync()
    {
        // Get-SmbClientConfiguration cho giá trị đang có hiệu lực (kể cả mặc định của Windows 11 24H2: bắt buộc ký)
        bool? psRequire = null, psGuest = null;
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"$c = Get-SmbClientConfiguration; " +
                "[pscustomobject]@{ r = $c.RequireSecuritySignature; g = $c.EnableInsecureGuestLogons } | ConvertTo-Json -Compress\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20));
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            using var doc = JsonDocument.Parse(output.Trim());
            psRequire = Bool(doc.RootElement, "r");
            psGuest = Bool(doc.RootElement, "g");   // không có trên Windows cũ hơn 24H2
        }
        catch { /* không chạy được PowerShell → đoán từ registry */ }

        var policyGuest = ReadDword(PolicyKey, "AllowInsecureGuestAuth");
        var paramGuest = ReadDword(ParamsKey, "AllowInsecureGuestAuth");
        var paramRequire = ReadDword(ParamsKey, "RequireSecuritySignature");

        // Group Policy thắng cấu hình thường
        bool? guest = policyGuest.HasValue ? policyGuest == 1 : psGuest ?? (paramGuest == 1);
        bool? require = psRequire ?? (paramRequire.HasValue ? paramRequire == 1 : Environment.OSVersion.Version.Build >= 26100);
        return new Status(guest, require);

        static bool? Bool(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    }

    private static int? ReadDword(string key, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(name) is int v ? v : null;
        }
        catch { return null; }
    }

    /// <returns>null nếu thành công, ngược lại là lý do lỗi.</returns>
    public static async Task<string?> EnableAsync()
    {
        if (Startup.IsTestRun) return "Đang chạy thử (APKINSTALLER_DATA) nên không đổi cấu hình Windows.";

        const string script = """
            $ErrorActionPreference = 'Stop'
            try {
                $policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\LanmanWorkstation'
                New-Item -Path $policy -Force | Out-Null
                New-ItemProperty -Path $policy -Name AllowInsecureGuestAuth -Value 1 -PropertyType DWord -Force | Out-Null
                New-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters' -Name AllowInsecureGuestAuth -Value 1 -PropertyType DWord -Force | Out-Null
                Set-SmbClientConfiguration -RequireSecuritySignature $false -Force
                try { Set-SmbClientConfiguration -EnableInsecureGuestLogons $true -Force } catch { }   # chỉ có từ Windows 11 24H2
                exit 0
            } catch { exit 1 }
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand {encoded}")
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2));
            return p.ExitCode == 0 ? null : "PowerShell báo lỗi khi đổi cấu hình (mã " + p.ExitCode + ").";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "Đã huỷ ở hộp xin quyền Admin (UAC).";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public static string? Restart()
    {
        if (Startup.IsTestRun) return "Đang chạy thử (APKINSTALLER_DATA) nên không khởi động lại máy.";
        try
        {
            Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 0") { UseShellExecute = false, CreateNoWindow = true });
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }
}

/// <summary>Popup "Cài đặt": xem và bật cấu hình mở thư mục chia sẻ; sau khi bật thì hỏi khởi động lại máy.</summary>
internal sealed class SmbSetupForm : Form
{
    private static readonly Color Green = Color.FromArgb(0, 128, 0), Red = Color.FromArgb(200, 30, 30);

    private readonly Label _guest = new() { AutoSize = true, Margin = new Padding(3, 4, 3, 2) };
    private readonly Label _signing = new() { AutoSize = true, Margin = new Padding(3, 2, 3, 4) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 8, 3, 3) };
    private readonly Button _enable = new() { Text = "Bật ngay (cần quyền Admin)", AutoSize = true, Height = 32, Padding = new Padding(8, 0, 8, 0) };
    private readonly Button _recheck = new() { Text = "Kiểm tra lại", AutoSize = true, Height = 32 };
    private readonly Button _close = new() { AutoSize = true, Height = 32, DialogResult = DialogResult.Cancel };
    private readonly Action _beforeRestart;

    public SmbSetupForm(bool firstRun, Action beforeRestart, Icon? icon)
    {
        _beforeRestart = beforeRestart;
        Text = "Cài đặt — mở thư mục build chia sẻ";
        Font = new Font("Segoe UI", 9.5f);
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);
        _close.Text = firstRun ? "Để sau" : "Đóng";
        CancelButton = _close;

        var intro = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(3, 0, 3, 10),
            Text = (firstRun ? "Máy này chưa sẵn sàng mở thư mục build chia sẻ trên Ubuntu.\n\n" : "") +
                   "Để mở thư mục build chia sẻ (vd. \\\\192.168.1.144\\BuildSharing) không cần mật khẩu, Windows cần:",
        };
        var note = new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 8, 3, 6),
            Text = "Bấm \"Bật ngay\" → Windows hỏi quyền Admin → bấm Yes. Đổi xong cần khởi động lại máy.\n" +
                   "Chỉ nên bật trong mạng LAN nội bộ: tắt ký SMB làm giảm bảo mật khi kết nối tới thư mục chia sẻ khác.",
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 8, 0, 0) };
        buttons.Controls.AddRange([_enable, _recheck, _close]);

        var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
        layout.Controls.AddRange([intro, _guest, _signing, note, _status, buttons]);
        Controls.Add(layout);
        // Không để sẵn focus ở "Bật ngay": phím Space/Enter dùng để mở popup này có thể "nhả" vào nút đó → bật UAC ngoài ý muốn
        ActiveControl = _recheck;

        _recheck.Click += async (_, _) => await RefreshAsync();
        _enable.Click += async (_, _) => await EnableAsync();
        Shown += async (_, _) => await RefreshAsync();
    }

    /// <summary>Cho lần đầu mở tool: hiện trạng thái đã kiểm tra sẵn, không phải chờ PowerShell lần nữa.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public SmbSetup.Status? Initial { get; init; }

    private void ShowStatus(SmbSetup.Status s)
    {
        Row(_guest, s.GuestAllowed, "Cho phép đăng nhập guest  (Enable insecure guest logons = Enabled)");
        Row(_signing, s.SigningRequired is null ? null : !s.SigningRequired,
            "Không bắt buộc ký SMB  (Digitally sign communications (always) = Disabled)");
        _enable.Enabled = !s.Ok;
        if (s.Ok)
        {
            _status.ForeColor = Green;
            _status.Text = "Đã bật đủ. Nếu vừa đổi mà vẫn chưa mở được thư mục chia sẻ, hãy khởi động lại máy.";
        }

        static void Row(Label label, bool? ok, string text)
        {
            label.Text = (ok switch { true => "✓  ", false => "✗  ", null => "?  " }) + text;
            label.ForeColor = ok switch { true => Green, false => Red, null => Color.DimGray };
        }
    }

    private async Task RefreshAsync()
    {
        if (Initial is { } first && _guest.Text.Length == 0) { ShowStatus(first); return; }
        _recheck.Enabled = _enable.Enabled = false;
        _status.ForeColor = Color.DimGray;
        _status.Text = "Đang kiểm tra...";
        var s = await SmbSetup.CheckAsync();
        if (IsDisposed) return;
        _status.Text = "";
        _recheck.Enabled = true;
        ShowStatus(s);
    }

    private async Task EnableAsync()
    {
        _recheck.Enabled = _enable.Enabled = false;
        _status.ForeColor = Color.DimGray;
        _status.Text = "Đang chờ quyền Admin (bấm Yes ở hộp UAC)...";
        var error = await SmbSetup.EnableAsync();
        if (IsDisposed) return;
        if (error != null)
        {
            _status.ForeColor = Red;
            _status.Text = "Chưa bật được: " + error;
            _recheck.Enabled = _enable.Enabled = true;
            return;
        }

        var s = await SmbSetup.CheckAsync();
        if (IsDisposed) return;
        _recheck.Enabled = true;
        ShowStatus(s);
        if (!s.Ok)
        {
            _status.ForeColor = Red;
            _status.Text = "Đã chạy lệnh nhưng cấu hình vẫn chưa đổi (có thể bị chính sách công ty/domain chặn).";
            _enable.Enabled = true;
            return;
        }

        if (MessageBox.Show(this, "Đã bật xong. Cần khởi động lại máy để Windows áp dụng.\n\nKhởi động lại máy ngay bây giờ?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            _status.ForeColor = Green;
            _status.Text = "Đã bật xong. Nhớ khởi động lại máy trước khi mở thư mục chia sẻ.";
            return;
        }
        _beforeRestart();
        if (SmbSetup.Restart() is { } restartError)
        {
            _status.ForeColor = Red;
            _status.Text = "Không khởi động lại được: " + restartError + ". Hãy tự khởi động lại máy.";
        }
    }
}
