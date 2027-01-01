use crate::text::fold_vi;

pub const MAP_DAO_KAME: u16 = 5;
pub const NPC_SANTA_ID: i8 = 39;
pub const ITEM_MONTHLY_GIFT_BOX_ID: i16 = 2011;

pub const STATUS_OK: &str = "ok";
pub const STATUS_USED: &str = "used";
pub const STATUS_INVALID: &str = "invalid";
pub const STATUS_BAG_FULL: &str = "bag_full";
pub const STATUS_ERROR: &str = "error";
pub const STATUS_CHECKING: &str = "checking";
pub const STATUS_RETRY: &str = "retry";
pub const STATUS_IGNORE: &str = "ignore";

/// Trích xuất số giây server yêu cầu chờ từ thông báo (vd "chờ khoảng 23 giây" -> Some(23), "1 phút" -> Some(60)).
pub fn extract_wait_seconds(raw: &str) -> Option<i64> {
    let n = crate::text::extract_first_number(raw)? as i64;
    if n <= 0 {
        return None;
    }
    let f = fold_compact(raw);
    let secs = if f.contains("phut") && !f.contains("giay") {
        n.saturating_mul(60)
    } else {
        n
    };
    Some(secs.clamp(2, 120))
}

/// Tính thời gian nghỉ trước khi gửi lại mã khi gặp STATUS_RETRY (giữ biên an toàn, không spam).
pub fn compute_retry_backoff_ms(raw_msg: &str, attempt: u8) -> i64 {
    if let Some(secs) = extract_wait_seconds(raw_msg) {
        return (secs + 2).clamp(4, 95) * 1000;
    }
    let f = fold_compact(raw_msg);
    if f.contains("quatai") || f.contains("choitphut") {
        return (10 + (attempt as i64) * 5).clamp(10, 35) * 1000;
    }
    (6 + (attempt as i64) * 4).clamp(6, 26) * 1000
}

/// Chuyển chuỗi về chữ thường, bỏ dấu tiếng Việt & bỏ khoảng trắng (khớp 1-1 C# GiftCodeRules.FoldCompact).
pub fn fold_compact(raw: &str) -> String {
    fold_vi(raw).chars().filter(|c| !c.is_whitespace()).collect()
}

/// Tìm mục "Nhập mã quà tặng" trong menu Santa [39].
pub fn find_gift_menu_index(options: &[String]) -> Option<usize> {
    if options.is_empty() {
        return None;
    }
    const HINTS: [&str; 4] = ["nhapmaquatang", "maquatang", "giftcode", "nhapcode"];
    for hint in HINTS {
        for (i, opt) in options.iter().enumerate() {
            if fold_compact(opt).contains(hint) {
                return Some(i);
            }
        }
    }
    None
}

/// Kiểm tra hộp thoại cmd=-125 có phải khung nhập Mã quà tặng không.
pub fn is_gift_code_dialog(title: &str, field0_name: &str, field_count: usize) -> bool {
    if field_count == 0 {
        return false;
    }
    let t = fold_compact(title);
    let f = fold_compact(field0_name);
    t.contains("maquatang")
        || t.contains("giftcode")
        || t.contains("quatang")
        || f.contains("giftcode")
        || f.contains("maqua")
}

/// Nhận diện thông báo lỗi đăng nhập chết (sai pass / khóa acc) đồng bộ 1-1 với C# GiftCodeRules.
pub fn is_fatal_auth_dialog(raw: &str) -> bool {
    let f = fold_compact(raw);
    if f.is_empty() {
        return false;
    }
    f.contains("saitaikhoan")
        || f.contains("saimatkhau")
        || f.contains("khongchinhxac")
        || f.contains("bikhoa")
        || f.contains("khoataikhoan")
        || f.contains("camchoi")
        || f.contains("chuakichhoat")
}

/// Lọc bỏ thông báo toàn server / người chơi khác lọt vào info1 khi đang chờ phản hồi giftcode.
pub fn is_broadcast_noise(raw: &str) -> bool {
    let s = fold_compact(raw);
    if s.is_empty() {
        return true;
    }
    s.contains("vuanhapcode")
        || s.contains("vuadanhquai")
        || s.contains("bossxuat")
        || s.contains("muongiaodich")
        || s.contains("maymannhanduoc")
        || s.contains("timnuocchoxinbato")
        || s.contains("tacomotsovatpham")
        || s.contains("cocomuonxemkhong")
        || s.contains("chaomungbandenvoi")
        || s.contains("banbilayvirus")
        || s.contains("thoigiantimsetkichhoat")
        || s.contains("nhanchuongtrinh")
        || s.contains("[ht]")
}

/// Phân loại phản hồi server sau khi gửi cmd=-125 (SSOT 1-1 với C# GiftCodeRules.ClassifyServerReply).
pub fn classify_server_reply(raw_text: &str, bag_delta: i32) -> &'static str {
    let trimmed = raw_text.trim();
    if !trimmed.is_empty() {
        if is_broadcast_noise(trimmed) {
            return if bag_delta > 0 { STATUS_OK } else { STATUS_IGNORE };
        }
        let s = fold_compact(trimmed);

        if s.contains("hanhtrangday")
            || s.contains("khongducho")
            || s.contains("otrong")
            || s.contains("dayhanhtrang")
            || s.contains("dayruong")
        {
            return STATUS_BAG_FULL;
        }

        // Server báo đang xếp hàng kiểm tra code bất đồng bộ ("Đang kiểm tra code, vui lòng chờ khoảng X giây...")
        // -> KHÔNG báo lỗi, giữ nguyên WaitServerReply và gia hạn thời gian chờ đúng số giây server yêu cầu!
        if s.contains("dangkiemtracode")
            || s.contains("quaseduocguikhi")
            || (s.contains("kiemtracode") && (s.contains("vuilongcho") || s.contains("khoang") || s.contains("giay")))
        {
            return STATUS_CHECKING;
        }

        if s.contains("hethongdangquatai")
            || s.contains("quatai")
            || s.contains("vuilongthulai")
            || s.contains("thaotacquanhanh")
            || s.contains("quanhanh")
            || s.contains("choitphut")
            || s.contains("chomotlat")
            || s.contains("chomotchut")
            || s.contains("vuilongcho")
            || s.contains("vuilongdoi")
            || s.contains("thulaichut")
            || s.contains("thulasau")
            || s.contains("dangxuly")
            || s.contains("tutu")
        {
            return STATUS_RETRY;
        }

        if s.contains("daduocsudung")
            || s.contains("dasudung")
            || s.contains("khongthesudungthem")
            || s.contains("sudungthemloainay")
            || s.contains("danhapma")
            || s.contains("danhanma")
            || s.contains("danhanqua")
            || s.contains("chisudung1lan")
            || s.contains("chinhan1lan")
            || s.contains("moitaikhoan")
            || s.contains("danhanduocqua")
        {
            return STATUS_USED;
        }

        if s.contains("khongtontai")
            || s.contains("khonghople")
            || s.contains("hethan")
            || s.contains("saima")
            || s.contains("khongdung")
            || s.contains("khongapdung")
            || s.contains("khongdanhcho")
            || s.contains("candanhhieu")
            || s.contains("fancung")
            || s.contains("napitnhat")
            || s.contains("cannap")
            || s.contains("chuadunap")
            || s.contains("yeucaunap")
            || s.contains("cankichhoat")
            || s.contains("chuakichhoat")
            || s.contains("khongdudieukien")
            || s.contains("chuadudieukien")
            || s.contains("chuadusucmanh")
            || s.contains("canhoanthanhnhiemvu")
            || s.contains("chidanhcho")
            || s.contains("khongthuocmaychu")
            || s.contains("khongthesudung")
            || s.contains("hetluot")
            || s.contains("hetsoluong")
            || s.contains("hetquatang")
            || s.contains("chuamo")
            || s.contains("quahan")
            || (s.contains("sai") && s.contains("ma"))
        {
            return STATUS_INVALID;
        }

        if s.contains("nhanduoc")
            || s.contains("chucmung")
            || s.contains("thanhcong")
            || s.contains("guivaohanhtrang")
            || s.contains("doiqua")
        {
            return STATUS_OK;
        }
    }

    if bag_delta > 0 {
        return STATUS_OK;
    }
    STATUS_IGNORE
}
