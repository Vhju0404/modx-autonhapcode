use std::collections::VecDeque;

use crate::bot::fsm::OutboundMsg;
use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::SessionState;

pub const MAX_CAPTCHA_RECOVERY_RETRIES: u8 = 3;
pub const CAPTCHA_MAX_STUCK_MS: i64 = 35_000;

pub enum CaptchaTickOutcome {
    Idle,
    Holding(&'static str),
    StuckReconnect(String),
    RecoveredFromInterrupt,
}

#[derive(Default)]
pub struct CaptchaController {
    sent_seq: u64,
    sent_at_ms: i64,
    retries: u8,
    answer_queue: VecDeque<char>,
    next_char_ms: i64,
    active_since_ms: i64,
    clear_hold_until_ms: i64,
    interrupted_santa: bool,
    pub recovery_retries: u8,
    fb: (bool, bool),
}

impl CaptchaController {
    pub fn enqueue_answer(&mut self, ans: &str) {
        self.answer_queue.clear();
        for ch in ans.trim().chars().take(12) {
            self.answer_queue.push_back(ch);
        }
        self.next_char_ms = 0;
        if !self.answer_queue.is_empty() {
            self.fb = (true, false);
        }
    }

    pub fn reset_interrupt(&mut self) {
        self.interrupted_santa = false;
        self.recovery_retries = 0;
    }

    pub fn on_out_of_world(&mut self, has_captcha: bool) {
        if !has_captcha {
            self.sent_seq = 0;
            self.sent_at_ms = 0;
            self.retries = 0;
            self.answer_queue.clear();
        }
    }

    pub fn tick(
        &mut self,
        st: &mut SessionState,
        is_santa_busy: bool,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
        outbound: &mut Vec<OutboundMsg>,
    ) -> CaptchaTickOutcome {
        if let Some(ev_sub) = st.captcha_feedback_event.take() {
            if ev_sub == 2 && self.fb.0 {
                self.fb = (false, false);
                outbound.push(OutboundMsg::Event {
                    kind: "captcha_result".into(),
                    message: "ok".into(),
                });
            } else if ev_sub == 1 && self.fb.1 {
                self.fb = (false, false);
                outbound.push(OutboundMsg::Event {
                    kind: "captcha_result".into(),
                    message: "wrong".into(),
                });
            }
        }

        if let Some(cap) = st.captcha.as_ref() {
            if self.active_since_ms == 0 {
                self.active_since_ms = now_ms;
            }
            if now_ms - self.active_since_ms >= CAPTCHA_MAX_STUCK_MS {
                self.active_since_ms = 0;
                self.clear_hold_until_ms = 0;
                self.interrupted_santa = false;
                self.answer_queue.clear();
                return CaptchaTickOutcome::StuckReconnect(
                    "Captcha kẹt quá 35s — tự kết nối lại lấy ảnh mới".into(),
                );
            }
            if is_santa_busy {
                self.interrupted_santa = true;
            }
            if !self.answer_queue.is_empty() {
                if now_ms >= self.next_char_ms {
                    if let Some(ch) = self.answer_queue.pop_front() {
                        out_pkts.push(tx::mob_captcha_char(ch));
                        self.next_char_ms = now_ms + 150;
                        if self.answer_queue.is_empty() {
                            self.fb.1 = true;
                        }
                    }
                }
            } else {
                let is_new = cap.seq != self.sent_seq;
                let should_retry = !is_new
                    && self.retries < 4
                    && self.sent_at_ms > 0
                    && now_ms - self.sent_at_ms >= 7_000;
                if is_new || should_retry {
                    if is_new {
                        self.sent_seq = cap.seq;
                        self.retries = 0;
                    } else {
                        self.retries += 1;
                    }
                    self.sent_at_ms = now_ms;
                    outbound.push(OutboundMsg::Captcha {
                        request_id: format!("cap_{}_{}", cap.seq, self.retries),
                        png_bytes: cap.png_bytes.clone(),
                        hint: cap.challenge.clone(),
                    });
                }
            }
            return CaptchaTickOutcome::Holding("Đang giải Captcha — tạm khóa nhập mã...");
        }

        self.sent_seq = 0;
        self.sent_at_ms = 0;
        self.retries = 0;
        self.answer_queue.clear();

        if self.active_since_ms > 0 {
            self.active_since_ms = 0;
            self.clear_hold_until_ms = now_ms + 450;
        }
        if self.clear_hold_until_ms > 0 && now_ms < self.clear_hold_until_ms {
            return CaptchaTickOutcome::Holding("Captcha đã giải — chờ ổn định...");
        }
        self.clear_hold_until_ms = 0;

        if self.interrupted_santa {
            self.interrupted_santa = false;
            return CaptchaTickOutcome::RecoveredFromInterrupt;
        }
        CaptchaTickOutcome::Idle
    }
}
