# Tạo ảnh từng trang cho cửa sổ Hướng dẫn trong tool, từ PDF khổ A4 xuất từ tài liệu hướng dẫn.
# Cắt lề hai bên, số trang ở chân và phần trắng cuối trang (tool tự hiện "Trang 1 / 11").
#   powershell -NoProfile -ExecutionPolicy Bypass -File guide\tao-anh.ps1 <file.pdf>
param([Parameter(Mandatory = $true)][string]$Pdf)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Runtime.WindowsRuntime, System.Drawing
$null = [Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime]
$null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class PageTrim
{
    // Dòng cuối cùng có nội dung, tính từ trên xuống, không xét quá "limit"
    public static int LastInkRow(Bitmap b, int limit)
    {
        BitmapData d = b.LockBits(new Rectangle(0, 0, b.Width, limit), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] row = new byte[b.Width * 4];
        int last = 0;
        for (int y = 0; y < limit; y++)
        {
            Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), row, 0, row.Length);
            for (int x = 0; x < row.Length; x += 4)
            {
                if (row[x] < 235 || row[x + 1] < 235 || row[x + 2] < 235)
                    last = y;
            }
        }
        b.UnlockBits(d);
        return last;
    }
}
'@

$methods = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 }
$asOperation = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asAction = ($methods | Where-Object { $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
function Wait-Operation($operation, $type) {
    $task = $asOperation.MakeGenericMethod($type).Invoke($null, @($operation))
    $task.Wait()
    $task.Result
}

$file = Wait-Operation ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Resolve-Path $Pdf).Path)) ([Windows.Storage.StorageFile])
$doc = Wait-Operation ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
Get-ChildItem $PSScriptRoot -Filter 'trang*.png' | Remove-Item -Confirm:$false

$width = 1500
for ($i = 0; $i -lt $doc.PageCount; $i++) {
    $page = $doc.GetPage($i)
    $memory = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
    $options = New-Object Windows.Data.Pdf.PdfPageRenderOptions
    $options.DestinationWidth = $width
    $asAction.Invoke($null, @($page.RenderToStreamAsync($memory, $options))).Wait()
    $image = New-Object System.Drawing.Bitmap ([System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($memory))

    $left = [int]($width * 0.04)
    $top = [int]($width * 0.04)
    $bottom = [PageTrim]::LastInkRow($image, [int]($image.Height * 0.96)) + [int]($width * 0.03)
    $size = New-Object System.Drawing.Rectangle $left, $top, ($width - 2 * $left), ($bottom - $top)
    $trimmed = $image.Clone($size, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $trimmed.Save((Join-Path $PSScriptRoot ('trang{0:00}.png' -f ($i + 1))), [System.Drawing.Imaging.ImageFormat]::Png)
    $trimmed.Dispose()
    $image.Dispose()
}
"Đã tạo $($doc.PageCount) trang trong $PSScriptRoot"
