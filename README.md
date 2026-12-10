# BuildApk — APK Installer

Tool Windows (WinForms, .NET 10) cài APK lên nhiều điện thoại Android qua Wi-Fi ADB.

- Lưu danh sách máy và APK; tự tìm cổng Wireless debugging qua mDNS, không phải nhập lại IP/cổng
- Cài song song lên các máy đã tick; tuỳ chọn gỡ bản cũ, cho phép hạ version, tự cấp quyền, mở app sau khi cài
- Xoá data (như mới cài), mở / gỡ app, xem cấu hình máy
- Lấy APK mới nhất từ thư mục build, copy về máy trước khi cài
- Nhận tín hiệu build mới từ máy build (UDP broadcast + `latest.json`), tự copy, tự cài và báo bằng thông báo Windows
- Chạy ngầm ở khay hệ thống, khởi động cùng Windows
- Tự kiểm tra và bật cấu hình Windows để mở thư mục build chia sẻ (Samba guest): cho phép guest, tắt bắt buộc ký SMB (nút ⚙ Cài đặt)
- Logcat kiểu Console của Unity: gom stack trace, Collapse, lọc Log / Warning / Error, chỉ log của app

## Build

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish-standalone
```

Ra file `publish-standalone/ApkInstaller_v<Version>.exe` (chạy được trên máy chưa cài .NET). Bỏ `--self-contained true` và các tuỳ chọn nén để có bản nhỏ cần .NET 10 Desktop Runtime.

## Báo bản build mới

- Unity: `unity/BuildNotifier.cs` — gọi sau khi build APK xong
- Ubuntu / máy build khác: `ubuntu/publish-build.sh <apk> <thư-mục-chia-sẻ> [version] [versionCode]`
