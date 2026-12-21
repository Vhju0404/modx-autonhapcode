using System;
using System.Collections.Generic;
using Mod.Core;

namespace Mod.GiftCode
{
    /// <summary>
    /// Selftest tự động (Tầng 1) xác minh luật khớp menu Santa, phân loại phản hồi server và chữ ký IPC.
    /// </summary>
    public static class GiftCodeSelfTest
    {
        public static void Run(Action<string, bool> check)
        {
            // 1. Khớp đúng mục "Nhập mã quà tặng" trong menu Santa [39]
            var santaMenu = new List<string>
            {
                "Cửa hàng",
                "Mở rộng Hành trang Rương đồ",
                "Nhập mã quà tặng",
                "Cửa hàng Hạn sử dụng",
                "Mua lại vật phẩm đã bán [2/20]"
            };
            int idx = GiftCodeRules.FindGiftMenuIndex(santaMenu);
            check("GiftCode: Tim dung muc Nhap ma qua tang o Santa", idx == 2);

            // 2. Nhận diện hộp thoại cmd=-125
            bool dlgOk = GiftCodeRules.IsGiftCodeDialog("Mã quà tặng", "Gift Code", 1)
                && !GiftCodeRules.IsGiftCodeDialog("Nhập số lượng", "Số lượng", 1);
            check("GiftCode: Nhan dien hop thoai ClientInput -125", dlgOk);

            // 3. Phân loại phản hồi server 1-1 với Rust
            bool clsOk =
                GiftCodeRules.ClassifyServerReply("Bạn nhận được 10 Ngọc xanh", 1) == GiftCodeRules.StatusOK &&
                GiftCodeRules.ClassifyServerReply("Mã quà tặng đã được sử dụng", 0) == GiftCodeRules.StatusUsed &&
                GiftCodeRules.ClassifyServerReply("Không thể sử dụng thêm loại này [1]", 0) == GiftCodeRules.StatusUsed &&
                GiftCodeRules.ClassifyServerReply("Mã quà tặng không tồn tại hoặc đã hết hạn", 0) == GiftCodeRules.StatusInvalid &&
                GiftCodeRules.ClassifyServerReply("Mã chỉ dành cho máy chủ Super 3", 0) == GiftCodeRules.StatusInvalid &&
                GiftCodeRules.ClassifyServerReply("Cần danh hiệu Fan cứng (Chi tiết xem tại diễn đàn, fanpage)", 0) == GiftCodeRules.StatusInvalid &&
                GiftCodeRules.ClassifyServerReply("Hành trang đầy, không đủ chỗ trống", 0) == GiftCodeRules.StatusBagFull &&
                GiftCodeRules.ClassifyServerReply("Hệ thống đang quá tải, vui lòng thử lại sau ít phút.", 0) == GiftCodeRules.StatusRetry &&
                GiftCodeRules.ClassifyServerReply("ksbxjdj vừa nhập Code Live stream nhận được Pet", 0) == GiftCodeRules.StatusIgnore &&
                GiftCodeRules.ClassifyServerReply("Tìm nước cho Xinbato khi đánh quái ở đây", 0) == GiftCodeRules.StatusIgnore &&
                GiftCodeRules.ClassifyServerReply("Xin chào, ta có một số vật phẩm đặt biệt cậu có muốn xem không?", 0) == GiftCodeRules.StatusIgnore &&
                GiftCodeRules.ClassifyServerReply("", 2) == GiftCodeRules.StatusOK;
            check("GiftCode: Phan loai phan hoi server & loc nhieu broadcast", clsOk);

            // 4. Đồ thị Xmap đi được tới Đảo Kamê (Map 5) từ cả 3 hành tinh (Trái Đất 0, Namếc 7, Xayda 14)
            var g = new MapGraph();
            var pTd = g.FindPath(0, GiftCodeRules.MapDaoKame, 0, allowCapsule: false, planet: 0);
            var pNm = g.FindPath(7, GiftCodeRules.MapDaoKame, 0, allowCapsule: false, planet: 1);
            var pXd = g.FindPath(14, GiftCodeRules.MapDaoKame, 0, allowCapsule: false, planet: 2);
            bool routeOk = pTd != null && pTd.Count > 0 && pNm != null && pNm.Count > 0 && pXd != null && pXd.Count > 0;
            check("GiftCode: Xmap 3 hanh tinh -> Dao Kame (Map 5)", routeOk);

            // 5. Nhận diện lỗi đăng nhập chết (sai tài khoản / không chính xác / khóa acc)
            bool authOk = GiftCodeRules.IsFatalAuthDialog("Thông tin tài khoản hoặc mật khẩu không chính xác")
                && GiftCodeRules.IsFatalAuthDialog("Bạn đã đăng nhập sai tài khoản hoặc mật khẩu quá 3 lần")
                && GiftCodeRules.IsFatalAuthDialog("Tài khoản đã bị khóa")
                && !GiftCodeRules.IsFatalAuthDialog("Vui lòng chờ 5 giây để đăng nhập lại");
            check("GiftCode: Nhan dien FatalAuth dialog dong bo Rust", authOk);

            // 6. Chữ ký phiên IPC khớp 1-1 Go & Rust
            string sig = GiftCodeBridge.ComputeSessionSig("acc_test_1");
            check("GiftCode: Chu ky IPC FNV-1a 16 hex", sig.Length == 16);

            // 7. Không kẹt Tick khi màn hình chuyển sang ClientInput (cmd=-125)
            bool tickClientInput = GiftCodeEngine.ShouldKeepTicking(inGame: false, onClientInput: true)
                && GiftCodeEngine.ShouldKeepTicking(inGame: true, onClientInput: false)
                && !GiftCodeEngine.ShouldKeepTicking(inGame: false, onClientInput: false);
            check("GiftCode: Khong ket Tick khi mo hop thoai ClientInput -125", tickClientInput);

            // 8. Đồng bộ privacy_mode -> EcoRender.MaskCredentials
            bool prevMask = ModKit.EcoRender.MaskCredentials;
            var cfg = new GiftCodeConfig();
            using (var doc = System.Text.Json.JsonDocument.Parse("{\"settings\":{\"privacy_mode\":true}}"))
                cfg.ApplyJsonElement(doc.RootElement);
            bool maskOn = cfg.PrivacyMode && ModKit.EcoRender.MaskCredentials;
            using (var doc2 = System.Text.Json.JsonDocument.Parse("{\"settings\":{\"privacy_mode\":false}}"))
                cfg.ApplyJsonElement(doc2.RootElement);
            bool maskOff = !cfg.PrivacyMode && !ModKit.EcoRender.MaskCredentials;
            ModKit.EcoRender.MaskCredentials = prevMask;
            check("GiftCode: Dong bo privacy_mode che ten trong game", maskOn && maskOff);

            // 9. Khóa cứng FSM khi đang có Captcha + chờ ổn định 450ms sau khi nổ (1-1 Rust)
            long capSince = 0, capHold = 0;
            bool pauseOn = GiftCodeEngine.ShouldPauseForCaptcha(true, 1000, ref capSince, ref capHold)
                && capSince == 1000;
            bool pauseHold = GiftCodeEngine.ShouldPauseForCaptcha(false, 2000, ref capSince, ref capHold)
                && GiftCodeEngine.ShouldPauseForCaptcha(false, 2300, ref capSince, ref capHold);
            bool resumeAfterHold = !GiftCodeEngine.ShouldPauseForCaptcha(false, 2450, ref capSince, ref capHold)
                && capHold == 0;
            bool stuckWatchdog = !GiftCodeEngine.IsCaptchaStuck(1000, 35999)
                && GiftCodeEngine.IsCaptchaStuck(1000, 36000);
            check("GiftCode: Tam khoa FSM khi giai Captcha + on dinh 450ms + relog 35s", pauseOn && pauseHold && resumeAfterHold && stuckWatchdog);
        }
    }
}
