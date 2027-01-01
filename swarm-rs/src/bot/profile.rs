use serde::Deserialize;

#[derive(Clone, Debug, Deserialize)]
pub struct GiftSettings {
    #[serde(default = "default_delay_codes")]
    pub delay_between_codes_ms: i64,
    #[serde(default = "default_retry")]
    pub retry_per_code: u8,
    #[serde(default = "default_timeout_sec")]
    pub code_reply_timeout_sec: u64,
    #[serde(default = "default_true")]
    pub auto_stop_when_done: bool,
    #[serde(default)]
    pub drop_item_enabled: bool,
    #[serde(default)]
    pub drop_item_ids: String,
    #[serde(default)]
    pub auto_open_monthly_box: bool,
}

fn default_delay_codes() -> i64 {
    1100
}
fn default_retry() -> u8 {
    2
}
fn default_timeout_sec() -> u64 {
    6
}
fn default_true() -> bool {
    true
}

impl Default for GiftSettings {
    fn default() -> Self {
        Self {
            delay_between_codes_ms: default_delay_codes(),
            retry_per_code: default_retry(),
            code_reply_timeout_sec: default_timeout_sec(),
            auto_stop_when_done: true,
            drop_item_enabled: false,
            drop_item_ids: String::new(),
            auto_open_monthly_box: false,
        }
    }
}

#[derive(Clone, Debug, Default, Deserialize)]
pub struct GiftProfile {
    #[serde(default)]
    pub server: String,
    #[serde(default)]
    pub pending_codes: Vec<String>,
    #[serde(default)]
    pub open_monthly_box_only: bool,
    #[serde(default)]
    pub settings: GiftSettings,
}
