# Spec: MOD X · H TEAM — Auto Nhập Code (GiftCode) v1.0.0

- **Trạng thái:** `da-chot`
- **Thư mục đích:** `C:/Users/hieun/OneDrive/Desktop/auto-nhap-code`
- **Kiến trúc Clean-Room (3 tầng 1-1):**
  - **Control Plane (Go 1.20 Web QLTK):** `ModX_HTeam_AutoNhapCode.exe` — HTTP UI `127.0.0.1:20339`, IPC TCP NDJSON `127.0.0.1:20338`, lưu tài khoản AES-256-GCM, truyền thông số kín qua `--stdin-launch`, Proxy fail-closed (HTTP/SOCKS5), Captcha tự giải, Batch xoay vòng `MaxTabs`, thông báo Telegram.
  - **Visible Client (C# .NET 10 Win32Host):** `game/NroClient250.exe` — dùng nguyên cụm Xmap nhanh nhất từ `auto-up-sm-pro` (`MapRouter`, `MapGraph` 127+ map, `MapCapsule`, `TransportScr` bỏ tàu 0 ngọc, `Teleport.SkipSpaceship`) + plugin `Mod/GiftCode/*`.
  - **Headless Engine (Rust 1.77.2 Win32 IOCP ~1MB/tab):** `game/nro-swarm.exe` — dùng nguyên cụm Xmap + `proto` từ `auto-up-sm-pro` + `bot/giftcode*.rs`.
  - **Clean-Room & 0 rò rỉ:** 0 mã nguồn bên thứ ba, 0 file `data/` trong gói release, 0 dấu vết máy dev trong binary.

## 1. Bảng Đối Chiếu Giao Thức & Callee Thật (Đã xác minh live trên Mod PC `z7thamlam` SV7 + Source v250)

| Mốc | Nguồn đối chiếu thật | Chi tiết giao thức |
|---|---|---|
| Map đích | Live `ModX_1` + `MapGraph.cs:202` | `Map ID = 5` (`Đảo Kamê`), đi được từ cả 3 hành tinh qua Trạm tàu (`24/25/26`) hoặc Capsule (`193/194`). |
| NPC đích | Live `ModX_1` (`Santa [39]`) | `npcTemplateId = 39` (`Santa`). Gửi `openMenu(39)` (`cmd = 33`). |
| Chọn menu | Live `ModX_1` (`cmd = 32`) | Khớp chuỗi chuẩn hóa không dấu: `nhapmaquatang` / `maquatang` / `giftcode` (trên live là index `2` trong 7 mục của Santa). Gửi `confirmMenu(39, idx)` (`cmd = 32`). |
| Hộp thoại nhập mã | `Controller2.cs:775-799` + Live `ModX_1` | Server gửi `cmd = -125` (`CLIENT_INPUT`): `title = readUTF()` (`"Mã quà tặng"`), `nTf = readByte()` (`1`), từng ô `name = readUTF()` (`"Gift Code"`) + `inputType = readByte()`. |
| Gửi mã quà tặng | `Service.cs:213-226`, `ClientInput.cs:196` | Client gửi `cmd = -125`: `writeByte(1)` + `writeUTF(code)`. Trên C# đóng ngay `ClientInput` (`GameScr.instance.switchToMe(); clearScreen()`). |
| Phản hồi server | `Controller.cs:2711,2761,2765,2749,3406` | Đọc đồng bộ qua 4 kênh: `info1` (`cmd = -25 / 94 / 92`), `ChatPopup` (`cmd = 38`), `MsgDlg` (`cmd = -26`), biến động túi (`cmd = -36`). Tự ẩn popup chặn (`serverChatPopUp`, `currChatPopup`, `MsgDlg`). |

## 2. Hợp Đồng 4 Tầng (Web JS ↔ Go QLTK ↔ C# Client ↔ Rust Swarm)

- **Cổng:** `SocketPort = 20338`, `WebPort = 20339`, Mutex `Local\ModX_HTeam_AutoNhapCode_SingleInstance`.
- **Danh sách mã (`GiftCodeRule`):** mỗi mục gồm `{ code, servers, enabled, note }`.
  - Hỗ trợ nhập nhanh 1 dòng/mã: `baohiem200` (toàn máy chủ) hoặc `bunolientuc | super3, sv2, sv15` (lọc theo server).
- **Lệnh IPC (`Go -> Client`):** `config_sync`, `reset_codes`, `pause`, `resume`, `captcha_answer`, `exit`.
- **Sự kiện IPC (`Client -> Go`):** `hello`, `telemetry`, `code_result` (`code, status, message, bag_delta`), `account_done` (`ok_count, used_count, failed_count, skipped_count, reason`), `event`, `captcha_req`.
- **Trạng thái từng mã (SSOT 1-1 Go/C#/Rust):** `ok` (Đã nhận) · `used` (Đã dùng) · `invalid` (Sai mã / Sai SV / Hết hạn) · `bag_full` (Đầy túi) · `skipped` (Khác SV) · `error` (Lỗi / Timeout).

## 3. State Machine & Phòng Thủ 8 Ca Biên

- **Tầng `ControlLease`:** `Survival=20` > `Nav(MapRouter)=50` > `Task(GiftCode)=80`.
- **Luồng FSM:**
  `WaitWorld` → (nếu chết: `Revive` `returnTownFromDead`) → `NavigateDaoKame (Map 5)` → `MoveToSanta (NPC 39, <= 50px)` → `OpenSantaMenu (cmd=33)` → `ConfirmGiftMenu (cmd=32)` → `WaitClientInput (cmd=-125)` → `SubmitCode (cmd=-125)` → `WaitServerReply (info1/ChatPopup/MsgDlg/BagDelta, max 5.5s)` → `Cooldown (DelayBetweenCodesMs)` → lặp mã kế → `Done` (`AutoStopWhenDone` tắt tab xoay vòng acc kế).
- **8 ca biên:**
  1. Chết giữa đường → hồi sinh về nhà rồi Xmap lại Map 5.
  2. Kẹt map / tàu vũ trụ → `Bỏ tàu 0 ngọc` + `MapRouter` + Capsule + stuck watchdog `15s`.
  3. Popup thông báo khẩn che `info1` → tự bấm đóng `serverChatPopUp` / `MsgDlg` trước & sau mỗi mã.
  4. Mã đã nhập trước đó trên acc → đọc `CompletedCodes` từ QLTK bỏ qua (trừ khi bấm Reset).
  5. Mất mạng / bảo trì / sai pass → `SessionGuard` / `session.rs` tự relog có backoff, `FatalAuth` dừng sạch.
  6. Proxy chết → fail-closed tuyệt đối, không rơi về IP thật.
  7. Hành trang đầy (`bag_full`) → ghi rõ kết quả, dừng các mã kế trên acc đó tránh phí lượt.
  8. Đa tab / xoay vòng → `MaxTabs` + `StaggerMs` + `sessionGen` chống race Start/Stop.

## 4. Tiêu Chí Hội Tụ 3 Tầng

- **Tầng 1 (Pure/Unit/DST):** `go test -race -count=1 ./...` PASS, `cargo +1.77.2 test` PASS (gồm Fake TCP Server E2E), `NroClient250.exe --selftest` ALL PASS, `node --check` PASS, `checksize.exe .` 0 FAIL.
- **Tầng 2 (Build & Clean-Room):** Build sạch `ModX_HTeam_AutoNhapCode.exe` + `game/NroClient250.exe` + `game/nro-swarm.exe`, quét binary leak = `[]`.
- **Tầng 3 (Live Server Thật):** Chạy live thật trên server Teamobi cả **Rust Headless** lẫn **C# Visible**: Xmap tự động ra Map 5 Đảo Kamê → gặp Santa `[39]` → mở `Nhập mã quà tặng` → nhận `cmd=-125` → gửi mã → ghi nhận đúng thông báo server thật → tự dừng xoay acc.
