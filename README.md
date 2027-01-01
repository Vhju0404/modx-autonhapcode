# MOD X · H TEAM — Auto Nhập Code (GiftCode) v1.1.0

Bộ công cụ tự động đăng nhập dàn tài khoản **Ngọc Rồng Online v250**, Xmap tốc độ cao (Bỏ tàu 0 ngọc + Capsule + 127 map) ra **Đảo Kamê (Map 5)**, nói chuyện **Santa [39]** → **Nhập mã quà tặng** (`cmd = -125`), tự động nhập lần lượt toàn bộ danh sách mã quà tặng, **Mở Hòm Nạp Đầu Tháng (`ID 2011`)** lấy danh hiệu Fan Cứng, **Auto Vứt Đồ Rác theo ID** chống đầy túi, **Thống Kê Ngọc Xanh & Hồng Ngọc** toàn dàn và tự xoay vòng hàng trăm tài khoản mượt mà.

## Nâng Cấp Lớn Ở `v1.1.0`
- **QLTK Native C# `.NET 10` WinForms (`ModX_HTeam_AutoNhapCode.exe`):** Thay hoàn toàn bản Go cũ nặng RAM, 1 file độc lập không cần mở trình duyệt, hỗ trợ chạy theo dải `Từ acc # → Đến acc #`, tùy chọn số luồng, xoay vòng theo `MaxTabs`, báo rõ từng mã nào nhận được / đã dùng / sai-hết hạn và **Thống Kê Ngọc** toàn dàn (Tổng Ngọc Xanh + Hồng Ngọc).
- **Client Hiện Tab Thuần Rust Up Zin 30 FPS (`game\nro-client.exe`):** Thay thế bản `.NET` cũ bằng engine đồ họa Pure Rust siêu nét 30 FPS (`~20 MB` RAM, sạch ABI Win Server 2012 R2 – Win 11), song song với **Chạy Ẩn Rust IOCP (`game\nro-swarm.exe`, `~0.2–1 MB`/acc)**.
- **Mở Hòm Quà Nạp Đầu Tháng (`ID 2011`) & Tự Bật Danh Hiệu Fan Cứng:** Nút 1-click tự mở hòm nạp đầu tháng trong hành trang để kích hoạt danh hiệu Fan Cứng trước khi nhập mã yêu cầu danh hiệu, tự đọc lại Ngọc Xanh & Hồng Ngọc ngay sau khi mở.
- **Auto Vứt Đồ Rác Theo ID Chuẩn Mod PC:** Tùy chỉnh danh sách ID rác (có sẵn nút nạp nhanh danh sách rác phổ biến), tách nhịp an toàn, bảo vệ cứng đồ SKH / Sao Pha Lê / +cấp / Ngọc Rồng / Thỏi Vàng / TĐLT / Capsule / Porata / Hòm Nạp ĐT (`2011`) chống đầy túi khi nhận code.
- **Tối Ưu Kết Nối Fresh DNS Super 3 & Xử Lý Lỗi Thông Minh:** Tra trực tiếp DNS tươi `1.1.1.1` / `8.8.8.8` (cache `<=15s`, xóa tức thì khi lỗi) đẩy IPv4 tươi qua Proxy HTTP/SOCKS5 fail-closed; mã nào lỗi chỉ bỏ qua riêng mã đó, không hủy cả danh sách; gặp thông báo server yêu cầu chờ tự lùi nhịp thử lại chuẩn xác (không báo sai oan).
- **Tích Hợp `update.exe` Thuần Rust Win32:** Tự kiểm tra báo bản mới khi mở QLTK, bấm 1 chạm tải & cập nhật sạch sẽ, xác thực CRC32 chống ZipSlip và **bảo toàn 100% thư mục `data/`** (tài khoản, proxy, lịch sử, cài đặt).

## Kiến Trúc 3 Tầng Clean-Room
- **QLTK Desktop (`qltk-cs` — C# `.NET 10` WinForms):** `ModX_HTeam_AutoNhapCode.exe` — IPC nội bộ TCP NDJSON `127.0.0.1:20338`, mã hóa mật khẩu cục bộ AES-256-GCM + DPAPI, Proxy HTTP/SOCKS5 Fail-Closed, giải Captcha AI (`antibug.online`), báo Telegram & xuất CSV.
- **Chạy Ẩn Siêu Nhẹ (`swarm-rs` — Pure Rust IOCP Win 2012+):** `game\nro-swarm.exe` (`~0.2–1 MB` RAM/acc, `0%` GPU).
- **Chạy Hiện 30 FPS (`client-rs` — Pure Rust Win 2012+):** `game\nro-client.exe` (Client Up Zin 30 FPS sắc nét).
- **Trình Tự Cập Nhật (`updater-rs` — Pure Rust Win32):** `update.exe` (giữ nguyên 100% `data/`).

> 🔓 **100% MÃ NGUỒN MỞ CLEAN-ROOM — NÓI KHÔNG VỚI KEYLOG:** Toàn bộ mã nguồn C# & Rust đều công khai trên GitHub, không obfuscate, tự build bằng `build.bat`. Mật khẩu mã hóa AES-256-GCM cục bộ trong `data/`.
>
> 📖 **Xem hướng dẫn chi tiết:** **[HDSD.md](HDSD.md)** *(hoặc mở `HDSD.txt` trong bản ZIP tải về)* · Trang tải chính thức: **[antibug.online](https://antibug.online)**
