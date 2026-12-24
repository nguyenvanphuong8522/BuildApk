# BuildApk — APK Installer

Tool Windows (WinForms, .NET 10) cài APK lên nhiều điện thoại Android qua Wi-Fi ADB.

- Lưu danh sách máy và APK; tự tìm cổng Wireless debugging qua mDNS, không phải nhập lại IP/cổng
- Tạo bộ cài một file exe cho máy tính khác (nút "Tạo bộ cài..."): bấm đúp là cài xong, có sẵn adb, aapt và danh sách máy; không cần Unity hay .NET (vẫn phải ghép nối mỗi điện thoại 1 lần)
- Cài song song lên các máy đã tick; tuỳ chọn gỡ bản cũ, cho phép hạ version, tự cấp quyền, mở app sau khi cài
- Xoá data (như mới cài), mở / gỡ app, xem cấu hình máy
- Giả lập tỉ lệ màn hình trên điện thoại (`wm size`): nhập `4:3`, `2.22` hoặc `2400x1080`, lưu kèm tên để chọn lại cho mọi máy, chọn thêm kiểu tai thỏ, có nút trả về gốc
- Chụp màn hình một máy hoặc mọi máy đã tick cùng lúc: ảnh copy sẵn vào clipboard và lưu ở `Pictures\ApkInstaller` (đổi trong ⚙ Cài đặt)
- Quay video màn hình (tối đa 3 phút mỗi lần), dừng là tự lưu về `Videos\ApkInstaller` trên máy tính (đổi trong ⚙ Cài đặt)
- Duyệt thư mục trên điện thoại (kể cả `Android/data` của game) và lấy file, thư mục về máy tính
- Đo FPS, RAM, nhiệt độ của game khi đang chơi (dùng được với bản release): biểu đồ, % thời gian đạt mốc FPS, copy / xuất CSV
- Bật / tắt Firebase DebugView cho game trên máy đang chọn (chọn trong danh sách package tự nhập), tự mở lại game, hiện máy nào đang bật cho game nào, báo khi giờ điện thoại lệch
- Lấy APK mới nhất từ thư mục build, copy về máy trước khi cài
- Nhận tín hiệu build mới từ máy build (UDP broadcast + `latest.json`), tự copy, tự cài và báo bằng thông báo Windows
- Chạy ngầm ở khay hệ thống, khởi động cùng Windows
- Tự kiểm tra và bật cấu hình Windows để mở thư mục build chia sẻ (Samba guest): cho phép guest, tắt bắt buộc ký SMB (nút ⚙ Cài đặt)
- Hướng dẫn cho người mới có sẵn trong tool: tự mở ở lần đầu, đọc lại bằng nút "? Hướng dẫn" ở góc trên bên phải
- Logcat kiểu Console của Unity: gom stack trace, Collapse, lọc Log / Warning / Error, chỉ log của app

## Build

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o publish-standalone
```

Ra file `publish-standalone/ApkInstaller_v<Version>.exe` (chạy được trên máy chưa cài .NET). Bỏ `--self-contained true` và các tuỳ chọn nén để có bản nhỏ cần .NET 10 Desktop Runtime.

## Hướng dẫn trong tool

Mỗi trang là một ảnh trong `guide/`, nhúng vào exe. Sửa tài liệu xong thì xuất PDF khổ A4 rồi tạo lại ảnh:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File guide\tao-anh.ps1 <file.pdf>
```

## Báo bản build mới

- Unity: `unity/BuildNotifier.cs` — gọi sau khi build APK xong
- Ubuntu / máy build khác: `ubuntu/publish-build.sh <apk> <thư-mục-chia-sẻ> [version] [versionCode]`
