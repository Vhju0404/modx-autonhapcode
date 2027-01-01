//! Auto Drop Item by ID — 1-to-1 clean port of Mod PC v2.0.5 (`AutoSkhLootFilter` + `AutoDropManager`).
//!
//! Safety guarantees:
//! - Hard-protected essentials NEVER dropped even if user enters their ID:
//!   Magic Beans (`type == 6`), Porata (`454, 921, 1884`), Gold Bar (`457`),
//!   TĐLT (`521, 1523, 1524`), Capsule (`193, 194`).
//! - Equipment (`type 0..=4`):
//!   - NEVER drop SKH (15 sets: opt `127..=135, 233, 237, 241, 245, 254, 268`, opt_type `9/10`, `$`/`Set `/`kích hoạt`).
//!   - NEVER drop upgraded/locked/expiry/seal (`upgrade > 0`, opt `30, 34, 35, 36, 63, 64, 72>0, 93, 252, 264`).
//!   - NEVER drop God items (`template_id >= 555`).
//!   - NEVER drop items with bonus stats (`min_stars == 0` -> plain white only; `min_stars > 0` -> keep `>= min_stars` stars).
//! - Non-equipment (`type < 0 || type > 4`, `upgrade == 0`): allowed to drop by ID (even with `opt 30` / HSD) except essentials.
//! - TeaMobi v250 2-step `cmd=-43` protocol:
//!   Step 1: `tx::use_item(1, 1, slot, -1)` -> server sends `cmd=-43 (item_action, where_loc=1, index=slot)`
//!   Step 2: adaptive confirm hold (`420/1100/2200ms`) -> re-verify bag slot fingerprint ->
//!           `tx::use_item(if item_action == 0 { 3 } else { 2 }, 1, slot, -1)`.

use std::collections::{HashMap, HashSet};

use crate::proto::codec::Packet;
use crate::proto::tx;
use crate::state::{ItemSlot, SessionState};
use crate::text::fold_vi;
use crate::world::shared::SharedWorld;

const OPT_STARS_MAX: i16 = 107;
const OPT_STARS_FILLED: i16 = 102;
const DROP_CONFIRM_TIMEOUT_MS: i64 = 5_000;
const RATE_LIMIT_BACKOFF_MS: i64 = 2_600;
const BLACKLIST_REJECT_TTL_MS: i64 = 300_000;
const BLACKLIST_SAME_ITEM_TTL_MS: i64 = 60_000;
const BLACKLIST_TIMEOUT_TTL_MS: i64 = 12_000;

/// Parsed drop rule (`id` -> `min_stars = 0`, `id:3` -> `min_stars = 3`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct DropRule {
    pub template_id: i16,
    pub min_stars: i32,
}

/// Parse user drop ID string (1-to-1 with Go `ParseDropItemRules` & C# `AutoDropFilter.ParseRules`).
pub fn parse_drop_rules(raw: &str) -> HashMap<i16, i32> {
    let mut out = HashMap::new();
    for tok in raw.split(|c: char| matches!(c, ',' | ';' | ' ' | '\t' | '\r' | '\n' | '|')) {
        let tok = tok.trim();
        if tok.is_empty() {
            continue;
        }
        let (id_part, min_stars) = if let Some((l, r)) = tok.split_once(':') {
            let r = r.trim();
            let s = if r.is_empty() {
                0
            } else {
                match r.parse::<i32>() {
                    Ok(v) => v.clamp(0, 8),
                    Err(_) => continue,
                }
            };
            (l.trim(), s)
        } else {
            (tok, 0)
        };
        let Ok(id_num) = id_part.parse::<i32>() else {
            continue;
        };
        if !(0..=32767).contains(&id_num) {
            continue;
        }
        let tid = id_num as i16;
        out.entry(tid)
            .and_modify(|prev| {
                if min_stars > *prev {
                    *prev = min_stars;
                }
            })
            .or_insert(min_stars);
    }
    out
}

pub fn is_protected_essential(tpl_id: i16, item_type: i8) -> bool {
    item_type == 6 || matches!(tpl_id, 193 | 194 | 454 | 457 | 521 | 921 | 1523 | 1524 | 1884)
}

pub fn is_skh_option_id(opt_id: i16) -> bool {
    matches!(opt_id, 127..=135 | 233 | 237 | 241 | 245 | 254 | 268)
}

pub fn is_skh(item: &ItemSlot, world: &SharedWorld) -> bool {
    for opt in &item.options {
        if is_skh_option_id(opt.id) {
            return true;
        }
        if let Some((opt_type, name)) = world.item_option_meta(opt.id) {
            if opt_type == 9 || opt_type == 10 {
                return true;
            }
            if !name.is_empty() {
                let low = name.to_lowercase();
                if name.starts_with('$')
                    || low.contains("set ")
                    || low.contains("kích hoạt")
                    || low.contains("kich hoat")
                {
                    return true;
                }
            }
        }
    }
    false
}

pub fn get_stars(item: &ItemSlot) -> i32 {
    let mut stars = 0;
    for opt in &item.options {
        if opt.id == OPT_STARS_MAX || opt.id == OPT_STARS_FILLED {
            stars = stars.max(opt.param);
        }
    }
    stars
}

pub fn item_upgrade_level(item: &ItemSlot) -> i32 {
    for opt in &item.options {
        if opt.id == 72 && opt.param > 0 {
            return opt.param;
        }
    }
    0
}

pub fn has_locked_or_expiry_or_upgrade(item: &ItemSlot) -> bool {
    for opt in &item.options {
        if opt.id == 72 && opt.param > 0 {
            return true;
        }
        if matches!(opt.id, 30 | 34 | 35 | 36 | 63 | 64 | 93 | 252 | 264) {
            return true;
        }
    }
    false
}

fn is_base_stat_for_equip_type(item_type: i8, opt_id: i16) -> bool {
    match item_type {
        0 => opt_id == 47,                // Áo: Giáp
        1 => matches!(opt_id, 6 | 22),    // Quần: HP
        2 => opt_id == 0,                 // Găng: Sức đánh
        3 => matches!(opt_id, 7 | 23),    // Giày: KI
        4 => opt_id == 14,                // Rada: Chí mạng
        _ => false,
    }
}

fn is_harmless_meta_option(opt_id: i16) -> bool {
    matches!(opt_id, 21 | 31 | 73 | 86 | 87)
}

pub fn is_plain_white_equipment(item: &ItemSlot, item_type: i8, world: &SharedWorld, allow_stars: bool) -> bool {
    if !(0..=4).contains(&item_type) {
        return false;
    }
    if is_skh(item, world) || has_locked_or_expiry_or_upgrade(item) {
        return false;
    }
    for opt in &item.options {
        if is_base_stat_for_equip_type(item_type, opt.id) || is_harmless_meta_option(opt.id) {
            continue;
        }
        if allow_stars && (opt.id == OPT_STARS_MAX || opt.id == OPT_STARS_FILLED) {
            continue;
        }
        return false;
    }
    true
}

/// Exact 1-to-1 port of Mod PC `AutoSkhLootFilter.CanSafeDropByRule`.
pub fn can_safe_drop_by_rule(item: &ItemSlot, world: &SharedWorld, min_stars_to_keep: i32) -> bool {
    let item_type = world.item_type(item.template_id);
    if item_type == 99 || is_protected_essential(item.template_id, item_type) {
        return false;
    }
    if !(0..=4).contains(&item_type) {
        return item_upgrade_level(item) <= 0;
    }
    if item.template_id >= 555 || is_skh(item, world) || has_locked_or_expiry_or_upgrade(item) {
        return false;
    }
    if min_stars_to_keep <= 0 {
        return is_plain_white_equipment(item, item_type, world, false);
    }
    if !is_plain_white_equipment(item, item_type, world, true) {
        return false;
    }
    get_stars(item) < min_stars_to_keep
}

pub fn bag_key(item: &ItemSlot, slot_idx: usize) -> String {
    let mut h: u32 = 17;
    for opt in &item.options {
        h = h
            .wrapping_mul(31)
            .wrapping_add(opt.id as u32)
            .wrapping_mul(31)
            .wrapping_add(opt.param as u32);
    }
    format!("{}:{}:{:x}", item.template_id, slot_idx, h)
}

#[derive(Default)]
pub struct AutoDropManager {
    enabled: bool,
    raw_ids: String,
    rules: HashMap<i16, i32>,

    waiting_confirm: bool,
    pending_slot: Option<usize>,
    pending_key: String,
    pending_tpl_id: i16,
    pending_qty_before: i32,
    pending_sent_ms: i64,

    pending_confirm_action: Option<(i8, i8)>,
    pending_confirm_at_ms: i64,

    last_drop_action_ms: i64,
    rate_limit_until_ms: i64,
    rate_limit_strikes: i32,
    scan_cursor: usize,

    drop_blacklist_until: HashMap<String, i64>,
    drop_timeout_counts: HashMap<String, i32>,
    last_drop_key: String,
    last_drop_slot: Option<usize>,
    last_drop_qty: i32,
    last_drop_same_count: i32,
    last_drop_sent_ms: i64,
}

impl AutoDropManager {
    pub fn apply_config(&mut self, enabled: bool, ids: &str) {
        let trimmed = ids.trim();
        if self.enabled == enabled && self.raw_ids == trimmed {
            return;
        }
        self.enabled = enabled;
        self.raw_ids = trimmed.to_string();
        self.rules = if enabled {
            parse_drop_rules(trimmed)
        } else {
            HashMap::new()
        };
        if !enabled || self.rules.is_empty() {
            self.reset_pending();
        }
    }

    pub fn is_active(&self) -> bool {
        self.enabled && !self.rules.is_empty()
    }

    pub fn is_waiting_confirm(&self) -> bool {
        self.waiting_confirm
    }

    pub fn reset_pending(&mut self) {
        self.waiting_confirm = false;
        self.pending_slot = None;
        self.pending_key.clear();
        self.pending_tpl_id = -1;
        self.pending_qty_before = 0;
        self.pending_sent_ms = 0;
        self.pending_confirm_action = None;
        self.pending_confirm_at_ms = 0;
    }

    pub fn on_server_info(&mut self, raw: &str, now_ms: i64) {
        if raw.trim().is_empty() {
            return;
        }
        let f = fold_vi(raw);
        let compact: String = f.chars().filter(|c| !c.is_whitespace()).collect();
        if compact.contains("khongthebo") || compact.contains("khongthevut") {
            if !self.last_drop_key.is_empty() && now_ms - self.last_drop_sent_ms <= 4_500 {
                self.drop_blacklist_until
                    .insert(self.last_drop_key.clone(), now_ms + BLACKLIST_REJECT_TTL_MS);
            }
            self.reset_pending();
        }
        if compact.contains("tutu") || compact.contains("quanhanh") {
            self.rate_limit_strikes = (self.rate_limit_strikes + 1).min(4);
            self.rate_limit_until_ms = self.rate_limit_until_ms.max(now_ms + RATE_LIMIT_BACKOFF_MS);
            self.reset_pending();
        }
    }

    fn current_drop_gap_ms(&self) -> i64 {
        match self.rate_limit_strikes {
            0 => 1_800,
            1 => 2_600,
            2 => 3_800,
            _ => 5_200,
        }
    }

    fn current_confirm_hold_ms(&self) -> i64 {
        match self.rate_limit_strikes {
            0 => 420,
            1 => 1_100,
            _ => 2_200,
        }
    }

    fn is_blacklisted(&mut self, key: &str, now_ms: i64) -> bool {
        if let Some(&until) = self.drop_blacklist_until.get(key) {
            if now_ms < until {
                return true;
            }
            self.drop_blacklist_until.remove(key);
        }
        false
    }

    fn prune_stale(&mut self, st: &SessionState, now_ms: i64) {
        let mut alive = HashSet::new();
        for (i, slot) in st.bag.iter().enumerate() {
            if let Some(it) = slot {
                alive.insert(bag_key(it, i));
            }
        }
        self.drop_timeout_counts.retain(|k, _| alive.contains(k));
        self.drop_blacklist_until
            .retain(|k, &mut until| alive.contains(k) && now_ms < until);
    }

    pub fn has_droppable_item(&mut self, st: &SessionState, world: &SharedWorld, now_ms: i64) -> bool {
        if !self.is_active() {
            return false;
        }
        for (i, slot) in st.bag.iter().enumerate() {
            let Some(it) = slot else { continue };
            let Some(&min_stars) = self.rules.get(&it.template_id) else {
                continue;
            };
            if !can_safe_drop_by_rule(it, world, min_stars) {
                continue;
            }
            let k = bag_key(it, i);
            if !self.is_blacklisted(&k, now_ms) {
                return true;
            }
        }
        false
    }

    /// Tick auto-drop FSM. Returns `Some(log_msg)` when a drop confirm packet is dispatched.
    pub fn tick(
        &mut self,
        st: &mut SessionState,
        world: &SharedWorld,
        now_ms: i64,
        out_pkts: &mut Vec<Packet>,
    ) -> Option<String> {
        if !self.is_active() {
            return None;
        }

        // Consume incoming server cmd=-43 confirmation if it matches our active drop
        if let Some((item_action, where_loc, index)) = st.pending_drop_confirm {
            if self.waiting_confirm && where_loc == 1 && (item_action == 0 || item_action == 1) {
                if let Some(pslot) = self.pending_slot {
                    if pslot == index as usize {
                        st.pending_drop_confirm = None;
                        self.pending_confirm_action = Some((item_action, index));
                        self.pending_confirm_at_ms = now_ms + self.current_confirm_hold_ms();
                    }
                }
            }
        }

        // Step 2: send confirmation after adaptive hold
        if let Some((item_action, idx_i8)) = self.pending_confirm_action {
            if now_ms < self.pending_confirm_at_ms || now_ms < self.rate_limit_until_ms {
                return None;
            }
            let slot_idx = idx_i8 as usize;
            let expected_key = self.pending_key.clone();
            let expected_tpl = self.pending_tpl_id;
            self.pending_confirm_action = None;
            self.pending_confirm_at_ms = 0;

            let valid = st
                .bag
                .get(slot_idx)
                .and_then(|s| s.as_ref())
                .map(|it| bag_key(it, slot_idx) == expected_key && it.template_id == expected_tpl)
                .unwrap_or(false);
            if !valid {
                self.reset_pending();
                return None;
            }

            let confirm_type: i8 = if item_action == 0 { 3 } else { 2 };
            out_pkts.push(tx::use_item(confirm_type, 1, idx_i8, -1));
            self.last_drop_action_ms = now_ms;
            self.last_drop_sent_ms = now_ms;
            if let Some(it) = st.bag.get(slot_idx).and_then(|s| s.as_ref()) {
                self.record_drop_attempt(it, slot_idx, now_ms);
            }
            self.drop_timeout_counts.remove(&expected_key);
            if self.rate_limit_strikes > 0 {
                self.rate_limit_strikes -= 1;
            }
            let name = world.item_name(expected_tpl);
            let label = if name.is_empty() {
                format!("ID {}", expected_tpl)
            } else {
                format!("{} [ID {}]", name, expected_tpl)
            };
            self.reset_pending();
            return Some(format!("Đã vứt {} (ô {})", label, slot_idx));
        }

        // Wait for cmd=-43 or detect bag already changed / timeout
        if self.waiting_confirm {
            let mut still_same = false;
            if let Some(pslot) = self.pending_slot {
                if let Some(Some(cur)) = st.bag.get(pslot) {
                    if bag_key(cur, pslot) == self.pending_key && cur.quantity >= self.pending_qty_before {
                        still_same = true;
                    }
                }
            }
            if !still_same {
                let k = self.pending_key.clone();
                self.drop_timeout_counts.remove(&k);
                self.reset_pending();
                return None;
            }
            if now_ms - self.pending_sent_ms >= DROP_CONFIRM_TIMEOUT_MS {
                let k = self.pending_key.clone();
                let fails = self.drop_timeout_counts.get(&k).copied().unwrap_or(0) + 1;
                if fails >= 4 {
                    self.drop_blacklist_until.insert(k.clone(), now_ms + BLACKLIST_TIMEOUT_TTL_MS);
                    self.drop_timeout_counts.remove(&k);
                } else {
                    self.drop_timeout_counts.insert(k, fails);
                }
                self.reset_pending();
            }
            return None;
        }

        if now_ms < self.rate_limit_until_ms || now_ms - self.last_drop_action_ms < self.current_drop_gap_ms() {
            return None;
        }

        self.prune_stale(st, now_ms);
        let len = st.bag.len();
        if len == 0 {
            return None;
        }

        let start = self.scan_cursor % len;
        let mut chosen: Option<(usize, i16, i32, String)> = None;
        for step in 0..len {
            let i = (start + step) % len;
            let Some(it) = st.bag[i].as_ref() else { continue };
            let Some(&min_stars) = self.rules.get(&it.template_id) else {
                continue;
            };
            if !can_safe_drop_by_rule(it, world, min_stars) {
                continue;
            }
            let k = bag_key(it, i);
            if self.is_blacklisted(&k, now_ms) {
                continue;
            }
            chosen = Some((i, it.template_id, it.quantity, k));
            break;
        }

        let Some((slot_idx, tpl_id, qty, key)) = chosen else {
            return None;
        };

        self.scan_cursor = (slot_idx + 1) % len;
        self.waiting_confirm = true;
        self.pending_slot = Some(slot_idx);
        self.pending_key = key.clone();
        self.pending_tpl_id = tpl_id;
        self.pending_qty_before = qty;
        self.pending_sent_ms = now_ms;
        self.last_drop_action_ms = now_ms;
        self.last_drop_key = key;
        self.last_drop_sent_ms = now_ms;

        // Step 1: request drop (use_type=1, where=1 bag, index=slot, template=-1)
        out_pkts.push(tx::use_item(1, 1, slot_idx as i8, -1));
        None
    }

    fn record_drop_attempt(&mut self, item: &ItemSlot, slot_idx: usize, now_ms: i64) {
        let key = bag_key(item, slot_idx);
        if self.last_drop_slot == Some(slot_idx)
            && self.last_drop_key == key
            && now_ms - self.last_drop_sent_ms <= 15_000
        {
            if item.quantity == self.last_drop_qty {
                self.last_drop_same_count += 1;
                if self.last_drop_same_count >= 4 {
                    self.drop_blacklist_until
                        .insert(key.clone(), now_ms + BLACKLIST_SAME_ITEM_TTL_MS);
                    self.last_drop_same_count = 0;
                }
            } else {
                self.last_drop_qty = item.quantity;
                self.last_drop_same_count = 1;
            }
        } else {
            self.last_drop_slot = Some(slot_idx);
            self.last_drop_qty = item.quantity;
            self.last_drop_same_count = 1;
        }
        self.last_drop_key = key;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::state::ItemOption;
    use crate::world::shared::{ItemOptionTemplateMeta, ItemTemplateMeta};
    use std::path::Path;

    fn test_world() -> SharedWorld {
        let w = SharedWorld::load(Path::new("nonexistent_drop_test"));
        {
            let mut m = w.meta.write().unwrap();
            m.items.insert(0, ItemTemplateMeta { id: 0, item_type: 0, gender: 0, name: "Áo vải 3 lỗ".into(), str_require: 0, icon_id: 0 });
            m.items.insert(21, ItemTemplateMeta { id: 21, item_type: 3, gender: 0, name: "Giày vải thô".into(), str_require: 0, icon_id: 0 });
            m.items.insert(225, ItemTemplateMeta { id: 225, item_type: 27, gender: 3, name: "Mảnh đá vụn".into(), str_require: 0, icon_id: 0 });
            m.items.insert(457, ItemTemplateMeta { id: 457, item_type: 27, gender: 3, name: "Thỏi vàng".into(), str_require: 0, icon_id: 0 });
            m.items.insert(13, ItemTemplateMeta { id: 13, item_type: 6, gender: 3, name: "Đậu thần".into(), str_require: 0, icon_id: 0 });
            m.items.insert(555, ItemTemplateMeta { id: 555, item_type: 0, gender: 0, name: "Áo thần linh".into(), str_require: 0, icon_id: 0 });
            m.item_options.insert(47, ItemOptionTemplateMeta { id: 47, name: "Giáp +#".into(), opt_type: 0 });
            m.item_options.insert(127, ItemOptionTemplateMeta { id: 127, name: "Set Thên Xin Hăng".into(), opt_type: 9 });
            m.item_options.insert(240, ItemOptionTemplateMeta { id: 240, name: "$Set mới".into(), opt_type: 9 });
        }
        Arc::try_unwrap(w).ok().unwrap()
    }

    use std::sync::Arc;

    #[test]
    fn safe_drop_protects_skh_stars_bonus_god_and_essentials() {
        let w = test_world();

        // 1. Plain white Ao (type 0, only opt 47 Giap) -> DROPPABLE when min_stars=0
        let plain_ao = ItemSlot { template_id: 0, quantity: 1, index_ui: 0, options: vec![ItemOption { id: 47, param: 5 }] };
        assert!(can_safe_drop_by_rule(&plain_ao, &w, 0));

        // 2. Giay with bonus HP stat (opt 6 on type 3) -> MUST KEEP (bonus stat!)
        let bonus_giay = ItemSlot {
            template_id: 21,
            quantity: 1,
            index_ui: 0,
            options: vec![ItemOption { id: 7, param: 20 }, ItemOption { id: 6, param: 100 }],
        };
        assert!(!can_safe_drop_by_rule(&bonus_giay, &w, 0));
        assert!(!can_safe_drop_by_rule(&bonus_giay, &w, 3));

        // 3. SKH item (opt 127 or opt_type=9) -> NEVER DROP
        let skh_ao = ItemSlot {
            template_id: 0,
            quantity: 1,
            index_ui: 0,
            options: vec![ItemOption { id: 47, param: 5 }, ItemOption { id: 127, param: 0 }],
        };
        assert!(!can_safe_drop_by_rule(&skh_ao, &w, 0));
        assert!(!can_safe_drop_by_rule(&skh_ao, &w, 8));

        // 4. 2-star clean Ao: min_stars=0 -> KEEP; min_stars=3 -> DROP; min_stars=2 -> KEEP
        let star2_ao = ItemSlot {
            template_id: 0,
            quantity: 1,
            index_ui: 0,
            options: vec![ItemOption { id: 47, param: 5 }, ItemOption { id: 107, param: 2 }],
        };
        assert!(!can_safe_drop_by_rule(&star2_ao, &w, 0));
        assert!(can_safe_drop_by_rule(&star2_ao, &w, 3));
        assert!(!can_safe_drop_by_rule(&star2_ao, &w, 2));

        // 5. God item (>=555), Gold Bar (457), Bean (type 6) -> NEVER DROP even if listed!
        let god = ItemSlot { template_id: 555, quantity: 1, index_ui: 0, options: vec![ItemOption { id: 47, param: 500 }] };
        let gold_bar = ItemSlot { template_id: 457, quantity: 10, index_ui: 0, options: vec![] };
        let bean = ItemSlot { template_id: 13, quantity: 10, index_ui: 0, options: vec![] };
        assert!(!can_safe_drop_by_rule(&god, &w, 8));
        assert!(!can_safe_drop_by_rule(&gold_bar, &w, 0));
        assert!(!can_safe_drop_by_rule(&bean, &w, 0));

        // 6. Non-equipment trash with opt 30 (không thể GD) / opt 93 (HSD) -> ALLOWED by ID
        let trash = ItemSlot {
            template_id: 225,
            quantity: 5,
            index_ui: 0,
            options: vec![ItemOption { id: 30, param: 0 }, ItemOption { id: 93, param: 7 }],
        };
        assert!(can_safe_drop_by_rule(&trash, &w, 0));
    }

    #[test]
    fn two_step_drop_fsm_and_rate_limit_backoff() {
        let w = test_world();
        let mut st = SessionState::default();
        st.bag = vec![None; 20];
        st.bag[3] = Some(ItemSlot { template_id: 225, quantity: 1, index_ui: 3, options: vec![] });

        let mut mgr = AutoDropManager::default();
        mgr.apply_config(true, "225, 0:3");
        let mut pkts = Vec::new();

        // Step 1: request drop slot 3
        assert!(mgr.tick(&mut st, &w, 5000, &mut pkts).is_none());
        assert_eq!(pkts.len(), 1);
        assert_eq!(pkts[0].cmd, -43);
        assert_eq!(pkts[0].data, vec![1u8, 1u8, 3u8]);
        assert!(mgr.is_waiting_confirm());

        // Server sends cmd=-43 (item_action=0, where=1, index=3)
        st.pending_drop_confirm = Some((0, 1, 3));
        pkts.clear();
        // Hold 420ms before confirm
        assert!(mgr.tick(&mut st, &w, 5100, &mut pkts).is_none());
        assert!(pkts.is_empty());
        assert!(mgr.tick(&mut st, &w, 5400, &mut pkts).is_none());
        assert!(pkts.is_empty());

        // At 5550ms (>= 5100 + 420) -> sends confirm use_item(3, 1, 3, -1)
        let log = mgr.tick(&mut st, &w, 5550, &mut pkts);
        assert!(log.is_some());
        assert_eq!(pkts.len(), 1);
        assert_eq!(pkts[0].cmd, -43);
        assert_eq!(pkts[0].data, vec![3u8, 1u8, 3u8]);
        st.bag[3] = None; // server removed slot 3

        // Test "không thể bỏ" blacklists slot 5 and skips it on next tick
        st.bag[5] = Some(ItemSlot { template_id: 225, quantity: 1, index_ui: 5, options: vec![] });
        pkts.clear();
        mgr.tick(&mut st, &w, 8000, &mut pkts);
        assert_eq!(pkts.len(), 1);
        assert_eq!(pkts[0].data, vec![1u8, 1u8, 5u8]);
        mgr.on_server_info("Vật phẩm không thể bỏ", 8200);
        pkts.clear();
        mgr.tick(&mut st, &w, 12000, &mut pkts);
        assert!(pkts.is_empty(), "blacklisted slot must not be retried immediately");
    }
}
