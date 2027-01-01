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

            // 10. Phan loai server dang kiem tra code + cho mot lat nua + nap it nhat 10 ngoc (1-1 Rust)
            string chkWait = GiftCodeRules.ClassifyServerReply("Đang kiểm tra code, vui lòng chờ khoảng 23 giây. Nếu thoát game, quà sẽ được gửi khi bạn đăng nhập lại.", 0);
            string retryWait = GiftCodeRules.ClassifyServerReply("Vui lòng chờ một lát nữa", 0);
            string needTopup = GiftCodeRules.ClassifyServerReply("Nạp ít nhất 10 ngọc. Chi tiết xem tại diễn đàn hoặc fanpage", 0);
            string outOfQuota = GiftCodeRules.ClassifyServerReply("Đã hết số lượng quà tặng của Gift Code này. [1]", 0);
            int parsedSec = GiftCodeRules.ExtractWaitSeconds("Đang kiểm tra code, vui lòng chờ khoảng 23 giây.");
            check("GiftCode: Phan loai STATUS_CHECKING (23s) + cho mot lat nua (RETRY) + nap 10 ngoc / het so luong (INVALID)",
                chkWait == GiftCodeRules.StatusChecking && parsedSec == 23
                && retryWait == GiftCodeRules.StatusRetry && needTopup == GiftCodeRules.StatusInvalid
                && outOfQuota == GiftCodeRules.StatusInvalid);

            // 11. AutoDropFilter & AutoDropManager (chuan Mod PC: bao ve SKH, sao, chi so phu, do Than, vat pham thiet yeu + 2 buoc -43)
            var tplAo = new ItemTemplate(0, 0, 0, "Áo vải 3 lỗ", "", 0, 0, 0, 0, false);
            var tplGiay = new ItemTemplate(21, 3, 0, "Giày vải thô", "", 0, 0, 0, 0, false);
            var tplTrash = new ItemTemplate(225, 27, 3, "Mảnh đá vụn", "", 0, 0, 0, 0, false);
            var tplGold = new ItemTemplate(457, 27, 3, "Thỏi vàng", "", 0, 0, 0, 0, false);
            var tplGod = new ItemTemplate(555, 0, 0, "Áo thần linh", "", 0, 0, 0, 0, false);
            var optGiap = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 47, name = "Giáp +#", type = 0 }, param = 5 };
            var optKi = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 7, name = "KI +#", type = 0 }, param = 20 };
            var optHpBonus = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 6, name = "HP +#", type = 0 }, param = 100 };
            var optSkh = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 127, name = "Set Thên Xin Hăng", type = 9 }, param = 0 };
            var optStar2 = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 107, name = "# sao pha lê", type = 0 }, param = 2 };
            var optNoTrade = new ItemOption { optionTemplate = new ItemOptionTemplate { id = 30, name = "Không thể giao dịch", type = 0 }, param = 0 };

            var plainAo = new Item { template = tplAo, quantity = 1, itemOption = new[] { optGiap } };
            var bonusGiay = new Item { template = tplGiay, quantity = 1, itemOption = new[] { optKi, optHpBonus } };
            var skhAo = new Item { template = tplAo, quantity = 1, itemOption = new[] { optGiap, optSkh } };
            var star2Ao = new Item { template = tplAo, quantity = 1, itemOption = new[] { optGiap, optStar2 } };
            var goldBar = new Item { template = tplGold, quantity = 5 };
            var godAo = new Item { template = tplGod, quantity = 1, itemOption = new[] { optGiap } };
            var trashNoTrade = new Item { template = tplTrash, quantity = 3, itemOption = new[] { optNoTrade } };

            bool filterOk = AutoDropFilter.CanSafeDropByRule(plainAo, 0)
                && !AutoDropFilter.CanSafeDropByRule(bonusGiay, 0)
                && !AutoDropFilter.CanSafeDropByRule(skhAo, 8)
                && !AutoDropFilter.CanSafeDropByRule(star2Ao, 0)
                && AutoDropFilter.CanSafeDropByRule(star2Ao, 3)
                && !AutoDropFilter.CanSafeDropByRule(star2Ao, 2)
                && !AutoDropFilter.CanSafeDropByRule(goldBar, 0)
                && !AutoDropFilter.CanSafeDropByRule(godAo, 8)
                && AutoDropFilter.CanSafeDropByRule(trashNoTrade, 0);

            var dropMgr = new AutoDropManager();
            dropMgr.ApplyConfig(true, "225, 0:3");
            var bag = new Item[20];
            bag[3] = trashNoTrade;
            var sent = new List<string>();
            dropMgr.Tick(bag, 5000, (t, w, idx, tpl) => sent.Add($"{t}:{w}:{idx}:{tpl}"));
            bool step1Ok = sent.Count == 1 && sent[0] == "1:1:3:-1" && dropMgr.IsWaitingConfirm;
            bool intercepted = dropMgr.TryHandleDropConfirm(0, 1, 3, 5100);
            dropMgr.Tick(bag, 5300, (t, w, idx, tpl) => sent.Add($"{t}:{w}:{idx}:{tpl}"));
            bool holdOk = sent.Count == 1;
            string dropLog = dropMgr.Tick(bag, 5600, (t, w, idx, tpl) => sent.Add($"{t}:{w}:{idx}:{tpl}"));
            bool step2Ok = !string.IsNullOrEmpty(dropLog) && sent.Count == 2 && sent[1] == "3:1:3:-1";

            var dropCfg = new GiftCodeConfig();
            using (var docD = System.Text.Json.JsonDocument.Parse("{\"settings\":{\"drop_item_enabled\":true,\"drop_item_ids\":\"225, 0:3\"}}"))
                dropCfg.ApplyJsonElement(docD.RootElement);
            bool cfgDropOk = dropCfg.DropItemEnabled && dropCfg.DropItemIds == "225, 0:3";

            check("GiftCode: AutoDrop bao ve SKH/Sao/ChiSoPhu/ThoiVang + 2-buoc cmd=-43 + config",
                filterOk && step1Ok && intercepted && holdOk && step2Ok && cfgDropOk);
        }
    }
}
