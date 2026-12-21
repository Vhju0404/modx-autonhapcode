# MOD X · H TEAM — Auto Nhập Code (GiftCode) v1.0.0

Tool tự động đăng nhập dàn tài khoản Ngọc Rồng Online v250, Xmap tốc độ cao (Bỏ tàu 0 ngọc + Capsule + 127 map) ra **Đảo Kamê (Map 5)**, nói chuyện **Santa [39]** → **Nhập mã quà tặng** (`cmd = -125`), tự động nhập lần lượt toàn bộ danh sách mã cấu hình trên Web QLTK, ghi nhận nguyên văn phản hồi server và tự tắt xoay vòng sang tài khoản kế tiếp.

## Kiến trúc 3 tầng Clean-Room
- **Web QLTK (Go 1.20):** `ModX_HTeam_AutoNhapCode.exe` — HTTP `127.0.0.1:20339`, Socket IPC `127.0.0.1:20338`, mã hóa mật khẩu AES-256-GCM, Proxy fail-closed (HTTP/SOCKS5), Captcha, Telegram, Batch xoay vòng.
- **Chạy Hiện (.NET 10 C# Win32):** `game/NroClient250.exe`.
- **Chạy Ẩn Siêu Nhẹ (Rust 1.77.2 Win32 IOCP ~1MB/tab):** `game/nro-swarm.exe`.
