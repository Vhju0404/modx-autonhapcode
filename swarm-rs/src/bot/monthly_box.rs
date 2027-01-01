//! Mở tự động `Hộp quà đầu tháng` (template ID `2011`) qua `tx::use_item(0, 1, slot, -1)`,
//! theo dõi chính xác chênh lệch Ngọc Xanh (`luong`), Hồng Ngọc (`luong_khoa`) và mở khóa danh hiệu Fan cứng.

use crate::bot::profile::GiftProfile;
use crate::bot::rules::{fold_compact, ITEM_MONTHLY_GIFT_BOX_ID};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;

const MAX_OPEN_PER_SESSION: i32 = 20;
const WAIT_AFTER_SENT_MIN_MS: i64 = 750;
const WAIT_AFTER_SENT_TIMEOUT_MS: i64 = 5_000;

pub fn count_monthly_boxes(st: &SessionState) -> i32 {
    st.bag
        .iter()
        .flatten()
        .filter(|it| it.template_id == ITEM_MONTHLY_GIFT_BOX_ID)
        .map(|it| it.quantity.max(1))
        .sum()
}

pub fn find_monthly_box_slot(st: &SessionState) -> Option<usize> {
    st.bag
        .iter()
        .enumerate()
        .find_map(|(i, s)| s.as_ref().filter(|it| it.template_id == ITEM_MONTHLY_GIFT_BOX_ID).map(|_| i))
}

#[derive(Debug, Clone)]
pub struct MonthlyBoxReport {
    pub opened: i32,
    pub green_gain: i32,
    pub pink_gain: i32,
    pub gems_green: i32,
    pub gems_pink: i32,
    pub remaining: i32,
    pub unlocked_fan_cung: bool,
    pub bag_full: bool,
    pub message: String,
}

#[derive(Default)]
pub struct MonthlyBoxOpener {
    pub completed: bool,
    waiting_box: bool,
    sent_at_ms: i64,
    qty_before: i32,
    green_before: i32,
    pink_before: i32,
    opened: i32,
    green_gain: i32,
    pink_gain: i32,
    unlocked_fan_cung: bool,
    bag_full: bool,
    last_reward_msg: String,
}

impl MonthlyBoxOpener {
    pub fn reset(&mut self) {
        *self = Self::default();
    }

    pub fn should_enter(&self, profile: &GiftProfile, st: &SessionState) -> bool {
        if self.completed {
            return false;
        }
        if profile.open_monthly_box_only {
            return true;
        }
        profile.settings.auto_open_monthly_box && count_monthly_boxes(st) > 0
    }

    pub fn on_server_text(&mut self, text: &str) {
        let f = fold_compact(text);
        if f.contains("fancung") && (f.contains("datduoc") || f.contains("danhhieu")) {
            self.unlocked_fan_cung = true;
        }
        if f.contains("hanhtrangday") || f.contains("khongducho") || f.contains("otrong") {
            self.bag_full = true;
        }
        if f.contains("nhanduoc") && (f.contains("ngoc") || f.contains("hongngoc") || f.contains("vang")) {
            self.last_reward_msg = text.trim().to_string();
        }
    }

    /// Trả về `Some(report)` khi hoàn tất mở sạch hòm (hoặc không có hòm / đầy túi).
    pub fn tick(
        &mut self,
        st: &SessionState,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
        status_text: &mut String,
    ) -> Option<MonthlyBoxReport> {
        if self.waiting_box {
            let cur_qty = count_monthly_boxes(st);
            let elapsed = now_ms - self.sent_at_ms;
            let qty_dropped = cur_qty < self.qty_before;
            let gems_changed = st.luong > self.green_before || st.luong_khoa > self.pink_before;
            let done_wait = self.bag_full
                || ((qty_dropped || gems_changed) && elapsed >= WAIT_AFTER_SENT_MIN_MS)
                || elapsed >= WAIT_AFTER_SENT_TIMEOUT_MS;
            if !done_wait {
                return None;
            }
            self.waiting_box = false;
            if qty_dropped || gems_changed {
                let d_opened = (self.qty_before - cur_qty).max(1);
                self.opened += d_opened;
                self.green_gain += (st.luong - self.green_before).max(0);
                self.pink_gain += (st.luong_khoa - self.pink_before).max(0);
            } else {
                // Server không phản hồi hoặc không thể mở -> dừng tránh vòng lặp vô hạn
                return Some(self.finish(st));
            }
            if self.bag_full {
                return Some(self.finish(st));
            }
        }

        if self.opened < MAX_OPEN_PER_SESSION {
            if let Some(slot) = find_monthly_box_slot(st) {
                self.qty_before = count_monthly_boxes(st);
                self.green_before = st.luong;
                self.pink_before = st.luong_khoa;
                self.sent_at_ms = now_ms;
                self.waiting_box = true;
                out_pkts.push(tx::use_item(0, 1, slot as i8, -1));
                *status_text = format!("Đang mở Hòm Nạp ĐT (#{} · còn {})...", self.opened + 1, self.qty_before);
                return None;
            }
        }

        Some(self.finish(st))
    }

    fn finish(&mut self, st: &SessionState) -> MonthlyBoxReport {
        self.completed = true;
        let rem = count_monthly_boxes(st);
        let msg = if self.bag_full {
            format!("Đầy túi khi mở Hòm ĐT (đã mở {} · +{} Hồng · {} X / {} H)", self.opened, self.pink_gain, st.luong, st.luong_khoa)
        } else if self.opened > 0 {
            let fc = if self.unlocked_fan_cung { " · Mở Fan cứng!" } else { "" };
            let gain_g = if self.green_gain > 0 { format!("+{} Xanh, ", self.green_gain) } else { String::new() };
            format!("Mở {} Hòm ĐT ({}+{} Hồng{}) · Kho: {} X / {} H", self.opened, gain_g, self.pink_gain, fc, st.luong, st.luong_khoa)
        } else {
            format!("Không có Hòm Nạp ĐT · Kho: {} Ngọc Xanh / {} Hồng Ngọc", st.luong, st.luong_khoa)
        };
        MonthlyBoxReport {
            opened: self.opened,
            green_gain: self.green_gain,
            pink_gain: self.pink_gain,
            gems_green: st.luong,
            gems_pink: st.luong_khoa,
            remaining: rem,
            unlocked_fan_cung: self.unlocked_fan_cung,
            bag_full: self.bag_full,
            message: msg,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bot::fsm::{BotFsm, GiftState, OutboundMsg};
    use crate::bot::profile::{GiftProfile, GiftSettings};
    use crate::state::{ItemSlot, NpcState, ScreenPhase, SessionState};
    use crate::world::graph::MapGraph;
    use crate::world::shared::SharedWorld;
    use std::path::Path;

    #[test]
    fn dst_open_monthly_box_2011_tracks_pink_gems_and_unlocks_fan_cung() {
        let world = SharedWorld::load(Path::new("nonexistent_dir_ok"));
        let graph = MapGraph::nro_default();
        let profile = GiftProfile {
            server: "super3".into(),
            pending_codes: vec![],
            open_monthly_box_only: true,
            settings: GiftSettings::default(),
        };
        let mut fsm = BotFsm::new(profile);
        let mut st = SessionState::default();
        st.phase = ScreenPhase::InWorld;
        st.char_id = 101;
        st.char_name = "TestHero".into();
        st.map_id = 15; // Không ở Đảo Kamê — vẫn mở trực tiếp không cần Xmap!
        st.hp = 1000;
        st.hp_max = 1000;
        st.luong = 13;
        st.luong_khoa = 46;
        st.bag = vec![None; 20];
        st.bag[9] = Some(ItemSlot { template_id: ITEM_MONTHLY_GIFT_BOX_ID, quantity: 1, index_ui: 9, options: vec![] });

        let mut pkts = Vec::new();
        fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
        assert_eq!(fsm.state, GiftState::OpenMonthlyBox);

        pkts.clear();
        fsm.tick(&mut st, &world, &graph, 1050, &mut pkts);
        assert!(pkts.iter().any(|p| p.cmd == -43 && p.data == vec![0, 1, 9]), "must send use_item(0, 1, 9, -1)");

        // Giả lập server Super 3 cộng 186 hồng ngọc + mở khóa Fan cứng + xóa hộp 2011
        st.bag[9] = None;
        st.luong_khoa = 232;
        fsm.on_server_text("Bạn nhận được 186 hồng ngọc", &st, 1200);
        fsm.on_server_text("Bạn vừa đạt được danh hiệu Fan cứng", &st, 1350);

        pkts.clear();
        fsm.tick(&mut st, &world, &graph, 1900, &mut pkts);
        assert_eq!(fsm.state, GiftState::Done);

        let mb = fsm.outbound.iter().find_map(|m| match m {
            OutboundMsg::MonthlyBoxResult { opened, pink_gain, gems_green, gems_pink, remaining, unlocked_fan_cung, .. } => {
                Some((*opened, *pink_gain, *gems_green, *gems_pink, *remaining, *unlocked_fan_cung))
            }
            _ => None,
        });
        assert_eq!(mb, Some((1, 186, 13, 232, 0, true)));
    }

    #[test]
    fn dst_auto_open_monthly_box_before_giftcode_redeem() {
        let world = SharedWorld::load(Path::new("nonexistent_dir_ok"));
        let graph = MapGraph::nro_default();
        let mut settings = GiftSettings::default();
        settings.auto_open_monthly_box = true;
        let profile = GiftProfile {
            server: "super3".into(),
            pending_codes: vec!["chucmung2027nr".into()],
            open_monthly_box_only: false,
            settings,
        };
        let mut fsm = BotFsm::new(profile);
        let mut st = SessionState::default();
        st.phase = ScreenPhase::InWorld;
        st.char_id = 101;
        st.char_name = "TestHero".into();
        st.map_id = 5;
        st.hp = 1000;
        st.hp_max = 1000;
        st.cx = 980;
        st.cy = 411;
        st.luong = 13;
        st.luong_khoa = 46;
        st.npcs.push(NpcState { template_id: 39, status: 1, x: 984, y: 411 });
        st.bag = vec![None; 20];
        st.bag[3] = Some(ItemSlot { template_id: ITEM_MONTHLY_GIFT_BOX_ID, quantity: 1, index_ui: 3, options: vec![] });

        let mut pkts = Vec::new();
        fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
        assert_eq!(fsm.state, GiftState::OpenMonthlyBox);
        fsm.tick(&mut st, &world, &graph, 1050, &mut pkts);
        st.bag[3] = None;
        st.luong_khoa = 232;
        fsm.on_server_text("Bạn vừa đạt được danh hiệu Fan cứng", &st, 1200);
        fsm.tick(&mut st, &world, &graph, 1900, &mut pkts);
        assert_eq!(fsm.state, GiftState::MoveToSanta, "after opening monthly box, must continue straight to Santa GiftCode");
    }
}
