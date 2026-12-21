use std::collections::{HashSet, VecDeque};

use crate::bot::profile::GiftProfile;
use crate::bot::rules::{
    classify_server_reply, find_gift_menu_index, is_broadcast_noise, MAP_DAO_KAME, NPC_SANTA_ID,
    STATUS_BAG_FULL, STATUS_ERROR, STATUS_IGNORE, STATUS_OK, STATUS_USED,
};
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;
use crate::world::xmap::{teleport_to, Navigator};

const MAX_CAPTCHA_RECOVERY_RETRIES: u8 = 3;
pub const CAPTCHA_MAX_STUCK_MS: i64 = 35_000;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GiftState {
    WaitWorld,
    Revive,
    NavigateDaoKame,
    MoveToSanta,
    OpenSantaMenu,
    WaitClientInput,
    WaitServerReply,
    CooldownNext,
    Done,
}

#[derive(Debug, Clone)]
pub enum OutboundMsg {
    Event {
        kind: String,
        message: String,
    },
    Captcha {
        request_id: String,
        png_bytes: Vec<u8>,
        hint: String,
    },
    CodeResult {
        code: String,
        status: String,
        message: String,
        bag_delta: i32,
    },
    AccountDone {
        ok_count: i32,
        used_count: i32,
        fail_count: i32,
        bag_full: bool,
        reason: String,
    },
}

pub struct BotFsm {
    pub profile: GiftProfile,
    pub nav: Navigator,
    pub state: GiftState,
    pub fsm_state: String,
    pub status_text: String,
    pub paused: bool,
    pub target_reached: bool,
    pub force_reconnect_reason: Option<String>,
    pub outbound: Vec<OutboundMsg>,

    queue: Vec<String>,
    handled: HashSet<String>,
    code_idx: usize,
    code_attempt: u8,
    menu_retry: u8,
    state_entered_ms: i64,

    ok_count: i32,
    used_count: i32,
    fail_count: i32,
    bag_full_stopped: bool,
    done_emitted: bool,

    bag_qty_before: i32,
    bag_used_before: i32,
    submitted_at_ms: i64,
    cooldown_until_ms: i64,
    got_reply: bool,
    reply_status: String,
    reply_message: String,
    last_raw_message: String,
    last_revive_ms: i64,
    last_move_ms: i64,
    last_npc_ms: i64,
    captcha_sent_seq: u64,
    captcha_sent_at_ms: i64,
    captcha_retries: u8,
    captcha_answer_queue: VecDeque<char>,
    captcha_next_char_ms: i64,
    captcha_active_since_ms: i64,
    captcha_clear_hold_until_ms: i64,
    captcha_interrupted_santa: bool,
    captcha_recovery_retries: u8,
}

impl BotFsm {
    pub fn new(profile: GiftProfile) -> Self {
        let mut fsm = Self {
            profile,
            nav: Navigator::default(),
            state: GiftState::WaitWorld,
            fsm_state: "WaitWorld".into(),
            status_text: "Đang kết nối vào game...".into(),
            paused: false,
            target_reached: false,
            force_reconnect_reason: None,
            outbound: Vec::new(),
            queue: Vec::new(),
            handled: HashSet::new(),
            code_idx: 0,
            code_attempt: 0,
            menu_retry: 0,
            state_entered_ms: 0,
            ok_count: 0,
            used_count: 0,
            fail_count: 0,
            bag_full_stopped: false,
            done_emitted: false,
            bag_qty_before: 0,
            bag_used_before: 0,
            submitted_at_ms: 0,
            cooldown_until_ms: 0,
            got_reply: false,
            reply_status: String::new(),
            reply_message: String::new(),
            last_raw_message: String::new(),
            last_revive_ms: 0,
            last_move_ms: 0,
            last_npc_ms: 0,
            captcha_sent_seq: 0,
            captcha_sent_at_ms: 0,
            captcha_retries: 0,
            captcha_answer_queue: VecDeque::new(),
            captcha_next_char_ms: 0,
            captcha_active_since_ms: 0,
            captcha_clear_hold_until_ms: 0,
            captcha_interrupted_santa: false,
            captcha_recovery_retries: 0,
        };
        fsm.reload_queue(0);
        fsm
    }

    pub fn enqueue_captcha_answer(&mut self, ans: &str) {
        self.captcha_answer_queue.clear();
        for ch in ans.trim().chars().take(12) {
            self.captcha_answer_queue.push_back(ch);
        }
        self.captcha_next_char_ms = 0;
    }

    pub fn current_code(&self) -> &str {
        self.queue.get(self.code_idx).map(|s| s.as_str()).unwrap_or("")
    }

    pub fn done_codes(&self) -> i32 {
        self.ok_count + self.used_count + self.fail_count
    }

    pub fn total_codes(&self) -> i32 {
        self.queue.len() as i32
    }

    pub fn apply_profile(&mut self, next: GiftProfile, now_ms: i64) {
        self.profile = next;
        self.reload_queue(now_ms);
    }

    pub fn reset_handled(&mut self, now_ms: i64) {
        self.handled.clear();
        self.ok_count = 0;
        self.used_count = 0;
        self.fail_count = 0;
        self.code_idx = 0;
        self.code_attempt = 0;
        self.captcha_interrupted_santa = false;
        self.captcha_recovery_retries = 0;
        self.bag_full_stopped = false;
        self.done_emitted = false;
        self.target_reached = false;
        self.reload_queue(now_ms);
        if !self.queue.is_empty() {
            let n = self.queue.len();
            self.transition(GiftState::WaitWorld, now_ms, format!("Đã reset — chạy lại {} mã", n));
        }
    }

    fn reload_queue(&mut self, now_ms: i64) {
        self.queue.clear();
        for c in &self.profile.pending_codes {
            let t = c.trim();
            if !t.is_empty() && !self.handled.contains(&t.to_ascii_lowercase()) {
                self.queue.push(t.to_string());
            }
        }
        if !self.queue.is_empty() && self.state == GiftState::Done {
            self.done_emitted = false;
            self.target_reached = false;
            self.bag_full_stopped = false;
            self.code_idx = 0;
            self.code_attempt = 0;
            self.transition(GiftState::WaitWorld, now_ms, format!("Có {} mã mới", self.queue.len()));
        }
    }

    pub fn on_map_loaded(&mut self, map_id: u16, _zone_id: i8, now_ms: i64) {
        self.nav.on_map_loaded(map_id, now_ms);
    }

    pub fn on_server_text(&mut self, text: &str, st: &SessionState, _now_ms: i64) {
        let trimmed = text.trim();
        if trimmed.is_empty() {
            return;
        }
        if self.state != GiftState::WaitServerReply || self.got_reply {
            return;
        }
        let bag_delta = self.compute_bag_delta(st);
        let cls = classify_server_reply(trimmed, bag_delta);
        if cls == STATUS_IGNORE {
            if !is_broadcast_noise(trimmed) && self.last_raw_message.is_empty() {
                self.last_raw_message = trimmed.to_string();
            }
            return;
        }
        self.got_reply = true;
        self.reply_status = cls.to_string();
        self.reply_message = trimmed.to_string();
    }

    pub fn report_maintenance_if_detected(&mut self, text: &str) {
        let f = crate::text::fold_vi(text);
        if f.contains("baotri") {
            self.outbound.push(OutboundMsg::Event {
                kind: "server_maintenance".into(),
                message: text.to_string(),
            });
        }
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        world: &SharedWorld,
        graph: &MapGraph,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) {
        if self.paused {
            self.status_text = "Đang tạm dừng".into();
            return;
        }

        // Xử lý Bỏ tàu 0 ngọc (TransportScr) giống hệt auto-up-sm-pro
        if st.transport_pending {
            if !st.transport_sent && now_ms >= st.transport_ready_at_ms {
                st.transport_sent = true;
                out_pkts.push(tx::transport_now());
            } else if now_ms >= st.transport_expire_at_ms {
                st.transport_pending = false;
            }
            self.fsm_state = "Transport".into();
            self.status_text = "Đang đi tàu vũ trụ -> Đảo Kamê".into();
            return;
        }

        if self.state == GiftState::Done {
            self.emit_done_if_needed();
            return;
        }

        if self.queue.is_empty() || self.code_idx >= self.queue.len() {
            self.transition(GiftState::Done, now_ms, "Đã xử lý xong toàn bộ mã".into());
            self.emit_done_if_needed();
            return;
        }

        if !st.in_world() {
            if st.captcha.is_none() {
                self.captcha_sent_seq = 0;
                self.captcha_sent_at_ms = 0;
                self.captcha_retries = 0;
                self.captcha_answer_queue.clear();
            }
            if self.state != GiftState::WaitWorld {
                self.transition(GiftState::WaitWorld, now_ms, "Đang tải map / chờ vào game".into());
            }
            return;
        }

        if st.is_die || st.hp <= 0 {
            self.nav.cancel();
            if self.state != GiftState::Revive {
                self.transition(GiftState::Revive, now_ms, "Nhân vật chết — hồi sinh về nhà".into());
            }
            if now_ms - self.last_revive_ms >= 2000 {
                self.last_revive_ms = now_ms;
                out_pkts.push(tx::return_town_from_dead());
            }
            return;
        }

        // Giải Captcha chuẩn 1-1 reg-up-vao-pt: khóa cứng toàn bộ Xmap/Santa/timeout khi đang có Captcha + chờ ổn định 450ms sau khi nổ
        if let Some(cap) = st.captcha.as_ref() {
            if self.captcha_active_since_ms == 0 {
                self.captcha_active_since_ms = now_ms;
            }
            if now_ms - self.captcha_active_since_ms >= CAPTCHA_MAX_STUCK_MS {
                self.captcha_active_since_ms = 0;
                self.captcha_clear_hold_until_ms = 0;
                self.captcha_interrupted_santa = false;
                self.captcha_answer_queue.clear();
                let msg = "Captcha kẹt quá 35s — tự kết nối lại lấy ảnh mới".to_string();
                self.fsm_state = "Reconnect".into();
                self.status_text = msg.clone();
                self.force_reconnect_reason = Some(msg);
                return;
            }
            if matches!(
                self.state,
                GiftState::OpenSantaMenu | GiftState::WaitClientInput | GiftState::WaitServerReply
            ) && !self.got_reply
                && self.compute_bag_delta(st) <= 0
            {
                self.captcha_interrupted_santa = true;
            }
            if self.state == GiftState::WaitServerReply {
                self.submitted_at_ms = now_ms;
            }
            if !self.captcha_answer_queue.is_empty() {
                if now_ms >= self.captcha_next_char_ms {
                    if let Some(ch) = self.captcha_answer_queue.pop_front() {
                        out_pkts.push(tx::mob_captcha_char(ch));
                        self.captcha_next_char_ms = now_ms + 150;
                    }
                }
            } else {
                let is_new = cap.seq != self.captcha_sent_seq;
                let should_retry = !is_new
                    && self.captcha_retries < 4
                    && self.captcha_sent_at_ms > 0
                    && now_ms - self.captcha_sent_at_ms >= 7_000;
                if is_new || should_retry {
                    if is_new {
                        self.captcha_sent_seq = cap.seq;
                        self.captcha_retries = 0;
                    } else {
                        self.captcha_retries += 1;
                    }
                    self.captcha_sent_at_ms = now_ms;
                    self.outbound.push(OutboundMsg::Captcha {
                        request_id: format!("cap_{}_{}", cap.seq, self.captcha_retries),
                        png_bytes: cap.png_bytes.clone(),
                        hint: cap.challenge.clone(),
                    });
                }
            }
            self.fsm_state = "Captcha".into();
            self.status_text = "Đang giải Captcha — tạm khóa nhập mã...".into();
            return;
        }
        self.captcha_sent_seq = 0;
        self.captcha_sent_at_ms = 0;
        self.captcha_retries = 0;
        self.captcha_answer_queue.clear();

        if self.captcha_active_since_ms > 0 {
            self.captcha_active_since_ms = 0;
            self.captcha_clear_hold_until_ms = now_ms + 450;
            if self.state == GiftState::WaitServerReply {
                self.submitted_at_ms = now_ms;
            }
        }
        if self.captcha_clear_hold_until_ms > 0 && now_ms < self.captcha_clear_hold_until_ms {
            self.fsm_state = "Captcha".into();
            self.status_text = "Captcha đã giải — chờ ổn định...".into();
            return;
        }
        self.captcha_clear_hold_until_ms = 0;

        if self.captcha_interrupted_santa {
            self.captcha_interrupted_santa = false;
            match self.state {
                GiftState::WaitServerReply => {
                    if !self.got_reply
                        && self.compute_bag_delta(st) <= 0
                        && self.captcha_recovery_retries < MAX_CAPTCHA_RECOVERY_RETRIES
                    {
                        self.captcha_recovery_retries += 1;
                        st.menu = None;
                        st.client_input = None;
                        let cur = self.current_code().to_string();
                        self.transition(
                            GiftState::MoveToSanta,
                            now_ms,
                            format!("Captcha đã giải — gửi lại mã [{}]", cur),
                        );
                    }
                }
                GiftState::OpenSantaMenu | GiftState::WaitClientInput => {
                    st.menu = None;
                    st.client_input = None;
                    self.transition(GiftState::MoveToSanta, now_ms, "Captcha đã giải — mở lại Santa".into());
                }
                _ => {}
            }
        }

        match self.state {
            GiftState::WaitWorld | GiftState::Revive => {
                if st.map_id == MAP_DAO_KAME {
                    self.transition(GiftState::MoveToSanta, now_ms, "Đã ở Đảo Kamê — tìm Santa".into());
                } else {
                    self.transition(
                        GiftState::NavigateDaoKame,
                        now_ms,
                        format!("Xmap Đảo Kamê (Map 5) từ Map {}", st.map_id),
                    );
                }
            }
            GiftState::NavigateDaoKame => {
                if st.map_id == MAP_DAO_KAME {
                    self.nav.cancel();
                    self.transition(GiftState::MoveToSanta, now_ms, "Đã tới Đảo Kamê — tới gần Santa".into());
                    return;
                }
                if !self.nav.is_busy() {
                    self.nav.goto(MAP_DAO_KAME, st.map_id);
                }
                let pkts = self.nav.tick(st, graph, world, now_ms);
                out_pkts.extend(pkts);
                self.status_text = format!("Xmap Đảo Kamê ({} -> Map 5)", st.map_name);
            }
            GiftState::MoveToSanta => self.tick_move_to_santa(st, now_ms, out_pkts),
            GiftState::OpenSantaMenu => self.tick_open_santa_menu(st, now_ms, out_pkts),
            GiftState::WaitClientInput => self.tick_wait_client_input(st, now_ms, out_pkts),
            GiftState::WaitServerReply => self.tick_wait_server_reply(st, now_ms),
            GiftState::CooldownNext => {
                if now_ms >= self.cooldown_until_ms {
                    let cur = self.current_code().to_string();
                    self.transition(GiftState::MoveToSanta, now_ms, format!("Chuẩn bị nhập mã [{}]", cur));
                }
            }
            GiftState::Done => self.emit_done_if_needed(),
        }
    }

    fn tick_move_to_santa(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) {
        if st.map_id != MAP_DAO_KAME {
            self.transition(GiftState::NavigateDaoKame, now_ms, "Lệch map — Xmap lại Đảo Kamê".into());
            return;
        }
        let Some(santa) = st.npcs.iter().find(|n| n.template_id == NPC_SANTA_ID).cloned() else {
            if now_ms - self.state_entered_ms > 6000 {
                self.transition(GiftState::NavigateDaoKame, now_ms, "Chưa thấy Santa — chờ tải NPC".into());
            }
            return;
        };

        let dist = (st.cx as i32 - santa.x as i32).abs() + (st.cy as i32 - santa.y as i32).abs();
        if dist > 55 {
            if now_ms - self.last_move_ms >= 140 {
                self.last_move_ms = now_ms;
                let _ = teleport_to(st, santa.x, santa.y, true, out_pkts);
            }
            self.status_text = format!("Đang tới Santa ({}px)", dist);
            return;
        }

        if now_ms - self.last_npc_ms < 250 {
            return;
        }
        self.last_npc_ms = now_ms;
        st.menu = None;
        st.client_input = None;
        self.menu_retry = 0;
        out_pkts.push(tx::open_menu(NPC_SANTA_ID as i16));
        let cur = self.current_code().to_string();
        self.transition(GiftState::OpenSantaMenu, now_ms, format!("Mở menu Santa cho mã [{}]", cur));
    }

    fn tick_open_santa_menu(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) {
        if st.client_input.is_some() {
            self.submit_active_code(st, now_ms, out_pkts);
            return;
        }
        if let Some(menu) = st.menu.take() {
            let idx = find_gift_menu_index(&menu.options)
                .or_else(|| if menu.options.len() >= 3 { Some(2) } else { None });
            if let Some(sel) = idx {
                st.client_input = None;
                out_pkts.push(tx::confirm_menu(menu.npc_id, sel as i8));
                self.transition(
                    GiftState::WaitClientInput,
                    now_ms,
                    "Đã chọn Nhập mã quà tặng -> chờ hộp thoại".into(),
                );
                return;
            }
            self.finish_current_code(
                STATUS_ERROR,
                "Không tìm thấy mục Nhập mã quà tặng ở Santa".into(),
                0,
                now_ms,
            );
            return;
        }

        if now_ms - self.state_entered_ms > 3500 {
            self.menu_retry += 1;
            if self.menu_retry >= 3 {
                self.transition(GiftState::MoveToSanta, now_ms, "Mở menu Santa quá hạn — thử lại".into());
            } else {
                self.state_entered_ms = now_ms;
                out_pkts.push(tx::open_menu(NPC_SANTA_ID as i16));
            }
        }
    }

    fn tick_wait_client_input(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) {
        if st.client_input.is_some() {
            self.submit_active_code(st, now_ms, out_pkts);
            return;
        }
        if now_ms - self.state_entered_ms > 4000 {
            self.transition(GiftState::MoveToSanta, now_ms, "Chưa thấy hộp thoại nhập mã — mở lại Santa".into());
        }
    }

    fn submit_active_code(&mut self, st: &mut SessionState, now_ms: i64, out_pkts: &mut Vec<Packet>) {
        let ci = st.client_input.take();
        let code = self.current_code().to_string();
        if code.is_empty() || ci.as_ref().map(|c| c.fields.is_empty()).unwrap_or(true) {
            self.transition(GiftState::MoveToSanta, now_ms, "Hộp thoại nhập mã rỗng — thử lại".into());
            return;
        }

        self.bag_qty_before = count_bag_qty(st);
        self.bag_used_before = count_bag_used(st);
        self.got_reply = false;
        self.reply_status.clear();
        self.reply_message.clear();
        self.last_raw_message.clear();
        self.submitted_at_ms = now_ms;
        st.pending_info_queue.clear();
        st.pending_dialog_queue.clear();

        out_pkts.push(tx::send_client_input(&[&code]));
        self.transition(
            GiftState::WaitServerReply,
            now_ms,
            format!("Đã gửi mã [{}] — chờ server phản hồi...", code),
        );
    }

    fn tick_wait_server_reply(&mut self, st: &SessionState, now_ms: i64) {
        let bag_delta = self.compute_bag_delta(st);
        if self.got_reply {
            let status = self.reply_status.clone();
            let msg = self.reply_message.clone();
            if status == crate::bot::rules::STATUS_RETRY {
                self.code_attempt += 1;
                if self.code_attempt <= self.profile.settings.retry_per_code {
                    let wait_ms = 3500 + (self.code_attempt as i64) * 1500;
                    self.cooldown_until_ms = now_ms + wait_ms;
                    let cur = self.current_code().to_string();
                    let att = self.code_attempt;
                    let max_att = self.profile.settings.retry_per_code;
                    self.transition(
                        GiftState::CooldownNext,
                        now_ms,
                        format!("Server quá tải [{}] — nghỉ {}s thử lại ({}/{})", cur, wait_ms / 1000, att, max_att),
                    );
                    return;
                }
                self.finish_current_code(STATUS_ERROR, msg, bag_delta, now_ms);
                return;
            }
            self.finish_current_code(&status, msg, bag_delta, now_ms);
            return;
        }
        if bag_delta > 0 && now_ms - self.submitted_at_ms >= 900 {
            let msg = if self.last_raw_message.is_empty() {
                format!("Nhận quà thành công (+{} vật phẩm)", bag_delta)
            } else {
                self.last_raw_message.clone()
            };
            self.finish_current_code(STATUS_OK, msg, bag_delta, now_ms);
            return;
        }

        let timeout_ms = (self.profile.settings.code_reply_timeout_sec.max(2) as i64) * 1000;
        if now_ms - self.submitted_at_ms >= timeout_ms {
            if !self.last_raw_message.is_empty() {
                let raw = self.last_raw_message.clone();
                self.finish_current_code(STATUS_ERROR, raw, bag_delta, now_ms);
                return;
            }
            self.code_attempt += 1;
            if self.code_attempt <= self.profile.settings.retry_per_code {
                let cur = self.current_code().to_string();
                let att = self.code_attempt;
                let max_att = self.profile.settings.retry_per_code;
                self.transition(
                    GiftState::MoveToSanta,
                    now_ms,
                    format!("Quá hạn phản hồi [{}] — thử lại ({}/{})", cur, att, max_att),
                );
            } else {
                self.finish_current_code(STATUS_ERROR, "Hết thời gian chờ phản hồi server".into(), 0, now_ms);
            }
        }
    }

    fn finish_current_code(&mut self, status: &str, message: String, bag_delta: i32, now_ms: i64) {
        let code = self.current_code().to_string();
        self.handled.insert(code.to_ascii_lowercase());
        self.outbound.push(OutboundMsg::CodeResult {
            code: code.clone(),
            status: status.to_string(),
            message,
            bag_delta,
        });

        match status {
            STATUS_OK => self.ok_count += 1,
            STATUS_USED => self.used_count += 1,
            _ => self.fail_count += 1,
        }
        self.code_attempt = 0;
        self.captcha_interrupted_santa = false;
        self.captcha_recovery_retries = 0;

        if status == STATUS_BAG_FULL {
            self.bag_full_stopped = true;
            self.transition(GiftState::Done, now_ms, "Hành trang đầy — dừng nhập mã kế".into());
            self.emit_done_if_needed();
            return;
        }

        self.code_idx += 1;
        if self.code_idx >= self.queue.len() {
            let summary = format!(
                "Hoàn tất {} mã ({} OK · {} đã dùng · {} lỗi)",
                self.queue.len(),
                self.ok_count,
                self.used_count,
                self.fail_count
            );
            self.transition(GiftState::Done, now_ms, summary);
            self.emit_done_if_needed();
            return;
        }

        let delay = self.profile.settings.delay_between_codes_ms.max(300);
        self.cooldown_until_ms = now_ms + delay;
        self.transition(GiftState::CooldownNext, now_ms, format!("Xong [{}] ({}) — chờ mã kế...", code, status));
    }

    fn emit_done_if_needed(&mut self) {
        if self.done_emitted {
            return;
        }
        self.done_emitted = true;
        self.target_reached = true;
        self.outbound.push(OutboundMsg::AccountDone {
            ok_count: self.ok_count,
            used_count: self.used_count,
            fail_count: self.fail_count,
            bag_full: self.bag_full_stopped,
            reason: self.status_text.clone(),
        });
    }

    fn transition(&mut self, next: GiftState, now_ms: i64, status: String) {
        self.state = next;
        self.state_entered_ms = now_ms;
        self.fsm_state = format!("{:?}", next);
        self.status_text = status;
    }

    fn compute_bag_delta(&self, st: &SessionState) -> i32 {
        let q = count_bag_qty(st) - self.bag_qty_before;
        let u = count_bag_used(st) - self.bag_used_before;
        q.max(u)
    }
}

pub fn count_bag_qty(st: &SessionState) -> i32 {
    st.bag
        .iter()
        .flatten()
        .map(|it| it.quantity.max(1))
        .sum()
}

pub fn count_bag_used(st: &SessionState) -> i32 {
    st.bag.iter().filter(|s| s.is_some()).count() as i32
}

pub fn count_bag_free(st: &SessionState) -> i32 {
    st.bag.iter().filter(|s| s.is_none()).count() as i32
}
