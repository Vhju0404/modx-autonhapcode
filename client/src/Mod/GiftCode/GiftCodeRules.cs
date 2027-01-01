using System;
using System.Collections.Generic;
using System.Text;
using ModKit;

namespace Mod.GiftCode
{
    /// <summary>
    /// Luật phân loại phản hồi server & khớp menu/hộp thoại Mã Quà Tặng (SSOT 1-1 với Rust giftcode_rules.rs).
    /// </summary>
    public static class GiftCodeRules
    {
        public const int MapDaoKame = 5;
        public const int NpcSantaId = 39;

        public const string StatusOK = "ok";
        public const string StatusUsed = "used";
        public const string StatusInvalid = "invalid";
        public const string StatusBagFull = "bag_full";
        public const string StatusError = "error";
        public const string StatusChecking = "checking";
        public const string StatusRetry = "retry";
        public const string StatusIgnore = "ignore";

        /// <summary>Trích xuất số giây server yêu cầu chờ (vd "chờ khoảng 23 giây" -> 23, "1 phút" -> 60).</summary>
        public static int ExtractWaitSeconds(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return 0;
            int val = 0;
            bool inNum = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c >= '0' && c <= '9')
                {
                    inNum = true;
                    val = val * 10 + (c - '0');
                    if (val > 10000) break;
                }
                else if (inNum)
                {
                    break;
                }
            }
            if (!inNum || val <= 0) return 0;
            string f = FoldCompact(raw);
            if (f.Contains("phut", StringComparison.Ordinal) && !f.Contains("giay", StringComparison.Ordinal))
                val *= 60;
            return System.Math.Clamp(val, 2, 120);
        }

        /// <summary>Tính thời gian nghỉ (ms) cho STATUS_RETRY khớp 1-1 với Rust compute_retry_backoff_ms.</summary>
        public static long ComputeRetryBackoffMs(string rawMsg, int attempt)
        {
            int secs = ExtractWaitSeconds(rawMsg);
            if (secs > 0) return System.Math.Clamp(secs + 2, 4, 95) * 1000L;
            string f = FoldCompact(rawMsg);
            if (f.Contains("quatai", StringComparison.Ordinal) || f.Contains("choitphut", StringComparison.Ordinal))
                return System.Math.Clamp(10 + attempt * 5, 10, 35) * 1000L;
            return System.Math.Clamp(6 + attempt * 4, 6, 26) * 1000L;
        }

        /// <summary>Chuyển chuỗi về chữ thường, bỏ dấu tiếng Việt & bỏ khoảng trắng để khớp bền vững.</summary>
        public static string FoldCompact(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            string folded = ModConfig.Fold(raw);
            var sb = new StringBuilder(folded.Length);
            for (int i = 0; i < folded.Length; i++)
            {
                char c = folded[i];
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        /// <summary>Tìm mục "Nhập mã quà tặng" trong menu Santa [39].</summary>
        public static int FindGiftMenuIndex(IReadOnlyList<string> options)
        {
            if (options == null || options.Count == 0) return -1;
            string[] hints = { "nhapmaquatang", "maquatang", "giftcode", "nhapcode" };
            for (int h = 0; h < hints.Length; h++)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (FoldCompact(options[i]).Contains(hints[h], StringComparison.Ordinal))
                        return i;
                }
            }
            return -1;
        }

        /// <summary>Kiểm tra hộp thoại cmd=-125 có phải khung nhập Mã quà tặng không.</summary>
        public static bool IsGiftCodeDialog(string title, string field0Name, int fieldCount)
        {
            if (fieldCount <= 0) return false;
            string t = FoldCompact(title);
            string f = FoldCompact(field0Name);
            return t.Contains("maquatang", StringComparison.Ordinal)
                || t.Contains("giftcode", StringComparison.Ordinal)
                || t.Contains("quatang", StringComparison.Ordinal)
                || f.Contains("giftcode", StringComparison.Ordinal)
                || f.Contains("maqua", StringComparison.Ordinal);
        }

        /// <summary>Nhận diện thông báo lỗi đăng nhập chết (sai pass / khóa acc) đồng bộ 1-1 với Rust.</summary>
        public static bool IsFatalAuthDialog(string rawText)
        {
            string f = FoldCompact(rawText);
            if (f.Length == 0) return false;
            return f.Contains("saitaikhoan", StringComparison.Ordinal)
                || f.Contains("saimatkhau", StringComparison.Ordinal)
                || f.Contains("khongchinhxac", StringComparison.Ordinal)
                || f.Contains("bikhoa", StringComparison.Ordinal)
                || f.Contains("khoataikhoan", StringComparison.Ordinal)
                || f.Contains("camchoi", StringComparison.Ordinal)
                || f.Contains("chuakichhoat", StringComparison.Ordinal);
        }

        /// <summary>Bỏ qua thông báo toàn server / người chơi khác lọt vào info1 khi đang chờ phản hồi giftcode.</summary>
        public static bool IsBroadcastNoise(string raw)
        {
            string s = FoldCompact(raw);
            if (s.Length == 0) return true;
            return s.Contains("vuanhapcode", StringComparison.Ordinal)
                || s.Contains("vuadanhquai", StringComparison.Ordinal)
                || s.Contains("bossxuat", StringComparison.Ordinal)
                || s.Contains("muongiaodich", StringComparison.Ordinal)
                || s.Contains("maymannhanduoc", StringComparison.Ordinal)
                || s.Contains("timnuocchoxinbato", StringComparison.Ordinal)
                || s.Contains("tacomotsovatpham", StringComparison.Ordinal)
                || s.Contains("cocomuonxemkhong", StringComparison.Ordinal)
                || s.Contains("chaomungbandenvoi", StringComparison.Ordinal)
                || s.Contains("[ht]", StringComparison.Ordinal);
        }

        /// <summary>
        /// Phân loại phản hồi server sau khi gửi cmd=-125 (1-1 với Rust classify_server_reply).
        /// Trả StatusIgnore nếu là tin nhiễu không liên quan để FSM tiếp tục chờ phản hồi thật.
        /// </summary>
        public static string ClassifyServerReply(string rawText, int bagDelta)
        {
            if (!string.IsNullOrWhiteSpace(rawText))
            {
                if (IsBroadcastNoise(rawText))
                    return bagDelta > 0 ? StatusOK : StatusIgnore;

                string s = FoldCompact(rawText);

                if (s.Contains("hanhtrangday", StringComparison.Ordinal)
                    || s.Contains("khongducho", StringComparison.Ordinal)
                    || s.Contains("otrong", StringComparison.Ordinal)
                    || s.Contains("dayhanhtrang", StringComparison.Ordinal)
                    || s.Contains("dayruong", StringComparison.Ordinal))
                    return StatusBagFull;

                if (s.Contains("dangkiemtracode", StringComparison.Ordinal)
                    || s.Contains("quaseduocguikhi", StringComparison.Ordinal)
                    || (s.Contains("kiemtracode", StringComparison.Ordinal)
                        && (s.Contains("vuilongcho", StringComparison.Ordinal)
                            || s.Contains("khoang", StringComparison.Ordinal)
                            || s.Contains("giay", StringComparison.Ordinal))))
                    return StatusChecking;

                if (s.Contains("hethongdangquatai", StringComparison.Ordinal)
                    || s.Contains("quatai", StringComparison.Ordinal)
                    || s.Contains("vuilongthulai", StringComparison.Ordinal)
                    || s.Contains("thaotacquanhanh", StringComparison.Ordinal)
                    || s.Contains("quanhanh", StringComparison.Ordinal)
                    || s.Contains("choitphut", StringComparison.Ordinal)
                    || s.Contains("chomotlat", StringComparison.Ordinal)
                    || s.Contains("chomotchut", StringComparison.Ordinal)
                    || s.Contains("vuilongcho", StringComparison.Ordinal)
                    || s.Contains("vuilongdoi", StringComparison.Ordinal)
                    || s.Contains("thulaichut", StringComparison.Ordinal)
                    || s.Contains("thulasau", StringComparison.Ordinal)
                    || s.Contains("dangxuly", StringComparison.Ordinal)
                    || s.Contains("tutu", StringComparison.Ordinal))
                    return StatusRetry;

                if (s.Contains("daduocsudung", StringComparison.Ordinal)
                    || s.Contains("dasudung", StringComparison.Ordinal)
                    || s.Contains("khongthesudungthem", StringComparison.Ordinal)
                    || s.Contains("sudungthemloainay", StringComparison.Ordinal)
                    || s.Contains("danhapma", StringComparison.Ordinal)
                    || s.Contains("danhanma", StringComparison.Ordinal)
                    || s.Contains("danhanqua", StringComparison.Ordinal)
                    || s.Contains("chisudung1lan", StringComparison.Ordinal)
                    || s.Contains("chinhan1lan", StringComparison.Ordinal)
                    || s.Contains("moitaikhoan", StringComparison.Ordinal)
                    || s.Contains("danhanduocqua", StringComparison.Ordinal))
                    return StatusUsed;

                if (s.Contains("khongtontai", StringComparison.Ordinal)
                    || s.Contains("khonghople", StringComparison.Ordinal)
                    || s.Contains("hethan", StringComparison.Ordinal)
                    || s.Contains("saima", StringComparison.Ordinal)
                    || s.Contains("khongdung", StringComparison.Ordinal)
                    || s.Contains("khongapdung", StringComparison.Ordinal)
                    || s.Contains("khongdanhcho", StringComparison.Ordinal)
                    || s.Contains("candanhhieu", StringComparison.Ordinal)
                    || s.Contains("fancung", StringComparison.Ordinal)
                    || s.Contains("napitnhat", StringComparison.Ordinal)
                    || s.Contains("cannap", StringComparison.Ordinal)
                    || s.Contains("chuadunap", StringComparison.Ordinal)
                    || s.Contains("yeucaunap", StringComparison.Ordinal)
                    || s.Contains("cankichhoat", StringComparison.Ordinal)
                    || s.Contains("chuakichhoat", StringComparison.Ordinal)
                    || s.Contains("khongdudieukien", StringComparison.Ordinal)
                    || s.Contains("chuadudieukien", StringComparison.Ordinal)
                    || s.Contains("chuadusucmanh", StringComparison.Ordinal)
                    || s.Contains("canhoanthanhnhiemvu", StringComparison.Ordinal)
                    || s.Contains("chidanhcho", StringComparison.Ordinal)
                    || s.Contains("khongthuocmaychu", StringComparison.Ordinal)
                    || s.Contains("khongthesudung", StringComparison.Ordinal)
                    || s.Contains("hetluot", StringComparison.Ordinal)
                    || s.Contains("hetsoluong", StringComparison.Ordinal)
                    || s.Contains("hetquatang", StringComparison.Ordinal)
                    || s.Contains("chuamo", StringComparison.Ordinal)
                    || s.Contains("quahan", StringComparison.Ordinal)
                    || s.Contains("sai", StringComparison.Ordinal) && s.Contains("ma", StringComparison.Ordinal))
                    return StatusInvalid;

                if (s.Contains("nhanduoc", StringComparison.Ordinal)
                    || s.Contains("chucmung", StringComparison.Ordinal)
                    || s.Contains("thanhcong", StringComparison.Ordinal)
                    || s.Contains("guivaohanhtrang", StringComparison.Ordinal)
                    || s.Contains("doiqua", StringComparison.Ordinal))
                    return StatusOK;
            }

            if (bagDelta > 0) return StatusOK;
            return StatusIgnore;
        }
    }
}
