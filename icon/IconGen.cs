using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Vẽ icon APK Installer: nền vuông bo góc xanh lá, điện thoại trắng, mũi tên tải xuống
var outDir = args[0];
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 256];
var frames = new List<(int Size, byte[] Data)>();
foreach (var s in sizes)
{
    using var bmp = Draw(s);
    bmp.Save(Path.Combine(outDir, $"icon_{s}.png"), ImageFormat.Png);
    frames.Add((s, s >= 256 ? Png(bmp) : Dib(bmp)));
}
using (var fs = File.Create(Path.Combine(outDir, "app.ico")))
using (var w = new BinaryWriter(fs))
{
    w.Write((short)0); w.Write((short)1); w.Write((short)frames.Count);
    var offset = 6 + 16 * frames.Count;
    foreach (var (s, data) in frames)
    {
        w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
        w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
        w.Write(data.Length); w.Write(offset); offset += data.Length;
    }
    foreach (var (_, data) in frames) w.Write(data);
}
Console.WriteLine("ok");

static GraphicsPath Rounded(RectangleF r, float rad)
{
    var p = new GraphicsPath(); var d = rad * 2;
    p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
    p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
    p.CloseFigure(); return p;
}

static Bitmap Draw(int s)
{
    var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);
    float u = s / 32f;   // thiết kế trên lưới 32x32

    var bg = new RectangleF(0.5f * u, 0.5f * u, 31f * u, 31f * u);
    using (var path = Rounded(bg, 7f * u))
    using (var brush = new LinearGradientBrush(bg, Color.FromArgb(67, 214, 120), Color.FromArgb(27, 128, 62), 90f))
        g.FillPath(brush, path);

    var white = Color.White;
    var dark = Color.FromArgb(27, 128, 62);
    if (s <= 24)
    {
        // Cỡ nhỏ (khay hệ thống): chỉ mũi tên dày + vạch đáy cho dễ nhìn
        using var b = new SolidBrush(white);
        g.FillRectangle(b, 13f * u, 5f * u, 6f * u, 10f * u);
        g.FillPolygon(b, [new PointF(7f * u, 14f * u), new PointF(25f * u, 14f * u), new PointF(16f * u, 23f * u)]);
        g.FillRectangle(b, 7f * u, 24.5f * u, 18f * u, 3.2f * u);
        return bmp;
    }

    // Điện thoại
    var phone = new RectangleF(9f * u, 4f * u, 14f * u, 24f * u);
    using (var path = Rounded(phone, 3f * u)) using (var b = new SolidBrush(white)) g.FillPath(b, path);
    var screen = new RectangleF(10.8f * u, 7f * u, 10.4f * u, 16.6f * u);
    using (var path = Rounded(screen, 1.2f * u)) using (var b = new SolidBrush(Color.FromArgb(232, 248, 238))) g.FillPath(b, path);
    using (var b = new SolidBrush(Color.FromArgb(180, 200, 188))) g.FillEllipse(b, 15f * u, 24.6f * u, 2f * u, 2f * u);

    // Mũi tên tải xuống trên màn hình
    using (var b = new SolidBrush(dark))
    {
        g.FillRectangle(b, 14.6f * u, 8.6f * u, 2.8f * u, 7.4f * u);
        g.FillPolygon(b, [new PointF(11.8f * u, 15f * u), new PointF(20.2f * u, 15f * u), new PointF(16f * u, 19.6f * u)]);
        g.FillRectangle(b, 12.4f * u, 20.6f * u, 7.2f * u, 1.5f * u);
    }
    return bmp;
}

static byte[] Png(Bitmap bmp) { using var ms = new MemoryStream(); bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }

static byte[] Dib(Bitmap bmp)
{
    int s = bmp.Width, maskStride = ((s + 31) / 32) * 4;
    using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
    w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32); w.Write(0);
    w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
    var data = bmp.LockBits(new Rectangle(0, 0, s, s), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var row = new byte[s * 4];
    for (var y = s - 1; y >= 0; y--)   // DIB lưu từ dưới lên
    {
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
        w.Write(row);
    }
    bmp.UnlockBits(data);
    w.Write(new byte[maskStride * s]);   // AND mask: dùng kênh alpha nên để 0
    return ms.ToArray();
}
