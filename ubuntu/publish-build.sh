#!/usr/bin/env bash
# Đưa APK vừa build lên thư mục chia sẻ rồi báo cho các máy đang mở APK Installer.
#
#   publish-build.sh <file-apk-vừa-build> <thư-mục-chia-sẻ> [version] [versionCode]
#
# Ví dụ (thư mục BuildSharing đã mount trên Ubuntu):
#   ./publish-build.sh Build/GodRivals.apk /mnt/BuildSharing/GodRivals 1.1.33 145
#
# Thứ tự làm việc (quan trọng):
#   1. Copy ra file tạm .part rồi đổi tên → máy khác không bao giờ thấy file dở dang
#   2. Ghi latest.json (cũng ghi tạm rồi đổi tên)  → tool đọc file này mỗi 15 giây (dự phòng)
#   3. Phát UDP broadcast 3 lần                   → tool nhận ngay lập tức
#
# Biến môi trường tuỳ chọn:
#   APK_NOTIFY_PORT       cổng UDP (mặc định 47800, phải trùng với tool)
#   APK_NOTIFY_BROADCAST  địa chỉ broadcast (mặc định 255.255.255.255; vd. 192.168.1.255 nếu máy có nhiều card mạng)
#   APK_NAME              tên file trên thư mục chia sẻ (mặc định giữ tên file gốc)
set -euo pipefail

SRC="${1:?Thiếu đường dẫn file APK}"
DEST_DIR="${2:?Thiếu thư mục chia sẻ}"
VERSION="${3:-}"
VERSION_CODE="${4:-}"
PORT="${APK_NOTIFY_PORT:-47800}"
BROADCAST="${APK_NOTIFY_BROADCAST:-255.255.255.255}"
NAME="${APK_NAME:-$(basename "$SRC")}"

[ -f "$SRC" ] || { echo "Không thấy file: $SRC" >&2; exit 1; }
mkdir -p "$DEST_DIR"

echo "Copy $SRC -> $DEST_DIR/$NAME"
cp "$SRC" "$DEST_DIR/.$NAME.part"
mv -f "$DEST_DIR/.$NAME.part" "$DEST_DIR/$NAME"

SIZE=$(stat -c %s "$DEST_DIR/$NAME")
SHA=$(sha256sum "$DEST_DIR/$NAME" | cut -d' ' -f1)
TIME=$(date -u +%Y-%m-%dT%H:%M:%SZ)

MSG=$(python3 - "$NAME" "$VERSION" "$VERSION_CODE" "$SIZE" "$SHA" "$TIME" <<'EOF'
import json, sys
name, version, code, size, sha, time = sys.argv[1:]
print(json.dumps({"type": "apk-build", "file": name, "version": version,
                  "versionCode": int(code) if code.isdigit() else None,
                  "size": int(size), "sha256": sha, "time": time}, ensure_ascii=False))
EOF
)

printf '%s\n' "$MSG" > "$DEST_DIR/.latest.json.part"
mv -f "$DEST_DIR/.latest.json.part" "$DEST_DIR/latest.json"
echo "Đã ghi $DEST_DIR/latest.json"

python3 - "$MSG" "$BROADCAST" "$PORT" <<'EOF'
import socket, sys, time
msg, addr, port = sys.argv[1].encode("utf-8"), sys.argv[2], int(sys.argv[3])
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
for _ in range(3):          # UDP có thể rơi gói → gửi 3 lần, tool tự bỏ bản trùng
    s.sendto(msg, (addr, port))
    time.sleep(1)
EOF
echo "Đã báo bản mới qua UDP $BROADCAST:$PORT"
