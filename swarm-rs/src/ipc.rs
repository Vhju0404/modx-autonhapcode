use std::time::Duration;

use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::net::TcpStream;
use tokio::sync::mpsc;
use tokio::time::sleep;

use crate::bot::fsm::{count_bag_free, count_bag_used, BotFsm, OutboundMsg};
use crate::bot::monthly_box::count_monthly_boxes;
use crate::bot::profile::GiftProfile;
use crate::state::SessionState;

const BRAND_TITLE: &str = "MOD X";
const BRAND_TEAM: &str = "H TEAM";
const BRAND_KEY: &str = "HX9#2026!HTEAM@MODX";

pub fn compute_session_sig(account_id: &str) -> String {
    let s = format!("{}:{}:{}:GC:{}", BRAND_TITLE, BRAND_TEAM, BRAND_KEY, account_id.trim());
    let mut h: u64 = 14695981039346656037u64;
    for b in s.as_bytes() {
        h ^= *b as u64;
        h = h.wrapping_mul(1099511628211u64);
    }
    format!("{:016x}", h)
}

#[derive(Debug, Clone)]
pub enum HubCommand {
    ConfigSync(GiftProfile),
    ResetCodes,
    Pause,
    Resume,
    CaptchaAnswer(String),
    Exit,
}

#[derive(Deserialize)]
struct RawServerCmd {
    cmd: String,
    #[serde(default)]
    data: serde_json::Value,
}

#[derive(Serialize)]
struct HelloMsg<'a> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    pid: u32,
    sig: String,
}

#[derive(Serialize)]
struct Envelope<'a, T: Serialize> {
    #[serde(rename = "type")]
    msg_type: &'static str,
    account_id: &'a str,
    username: &'a str,
    payload: T,
}

#[derive(Serialize)]
struct TelemetryBody<'a> {
    char_id: i32,
    char_name: &'a str,
    gender: i8,
    map_id: u16,
    map_name: &'a str,
    zone_id: i8,
    cx: i16,
    cy: i16,
    hp: i64,
    hp_max: i64,
    bag_used: i32,
    bag_max: usize,
    bag_free: i32,
    gems_green: i32,
    gems_pink: i32,
    monthly_box_count: i32,
    current_code: &'a str,
    done_codes: i32,
    total_codes: i32,
    fsm_state: &'a str,
    status_text: &'a str,
    paused: bool,
    black_screen: bool,
    active_proxy: &'a str,
}

#[derive(Serialize)]
struct CodeResultBody<'a> {
    char_id: i32,
    char_name: &'a str,
    code: &'a str,
    status: &'a str,
    message: &'a str,
    bag_delta: i32,
    bag_free: i32,
}

#[derive(Serialize)]
struct MonthlyBoxResultBody<'a> {
    char_id: i32,
    char_name: &'a str,
    opened: i32,
    green_gain: i32,
    pink_gain: i32,
    gems_green: i32,
    gems_pink: i32,
    remaining: i32,
    unlocked_fan_cung: bool,
    bag_free: i32,
    message: &'a str,
}

#[derive(Serialize)]
struct AccountDoneBody<'a> {
    char_id: i32,
    char_name: &'a str,
    ok_count: i32,
    used_count: i32,
    fail_count: i32,
    bag_full: bool,
    bag_free: i32,
    gems_green: i32,
    gems_pink: i32,
    monthly_box_count: i32,
    reason: &'a str,
}

#[derive(Serialize)]
struct EventBody<'a> {
    kind: &'a str,
    message: &'a str,
}

#[derive(Serialize)]
struct CaptchaBody<'a> {
    request_id: &'a str,
    image_b64: String,
    hint: &'a str,
}

pub fn build_hello_json(account_id: &str, username: &str, pid: u32) -> Option<String> {
    let hello = HelloMsg {
        msg_type: "hello",
        account_id,
        username,
        pid,
        sig: compute_session_sig(account_id),
    };
    serde_json::to_string(&hello).ok()
}

pub fn build_telemetry_json(
    account_id: &str,
    username: &str,
    st: &SessionState,
    fsm: &BotFsm,
    active_proxy: &str,
    black_screen: bool,
) -> Option<String> {
    let body = TelemetryBody {
        char_id: st.char_id,
        char_name: &st.char_name,
        gender: st.gender,
        map_id: st.map_id,
        map_name: &st.map_name,
        zone_id: st.zone_id,
        cx: st.cx,
        cy: st.cy,
        hp: st.hp,
        hp_max: st.hp_max,
        bag_used: count_bag_used(st),
        bag_max: st.bag.len(),
        bag_free: count_bag_free(st),
        gems_green: st.luong,
        gems_pink: st.luong_khoa,
        monthly_box_count: count_monthly_boxes(st),
        current_code: fsm.current_code(),
        done_codes: fsm.done_codes(),
        total_codes: fsm.total_codes(),
        fsm_state: &fsm.fsm_state,
        status_text: &fsm.status_text,
        paused: fsm.paused,
        black_screen,
        active_proxy,
    };
    let env = Envelope { msg_type: "telemetry", account_id, username, payload: body };
    serde_json::to_string(&env).ok()
}

pub fn build_event_json(account_id: &str, username: &str, kind: &str, message: &str) -> Option<String> {
    let env = Envelope {
        msg_type: "event",
        account_id,
        username,
        payload: EventBody { kind, message },
    };
    serde_json::to_string(&env).ok()
}

pub fn build_outbound_json(
    account_id: &str,
    username: &str,
    st: &SessionState,
    item: &OutboundMsg,
) -> Option<String> {
    let bag_free = count_bag_free(st);
    match item {
        OutboundMsg::Event { kind, message } => build_event_json(account_id, username, kind, message),
        OutboundMsg::Captcha { request_id, png_bytes, hint } => {
            let env = Envelope {
                msg_type: "captcha_request",
                account_id,
                username,
                payload: CaptchaBody { request_id, image_b64: encode_base64(png_bytes), hint },
            };
            serde_json::to_string(&env).ok()
        }
        OutboundMsg::CodeResult { code, status, message, bag_delta } => {
            let env = Envelope {
                msg_type: "code_result",
                account_id,
                username,
                payload: CodeResultBody {
                    char_id: st.char_id,
                    char_name: &st.char_name,
                    code,
                    status,
                    message,
                    bag_delta: *bag_delta,
                    bag_free,
                },
            };
            serde_json::to_string(&env).ok()
        }
        OutboundMsg::MonthlyBoxResult {
            opened,
            green_gain,
            pink_gain,
            gems_green,
            gems_pink,
            remaining,
            unlocked_fan_cung,
            message,
        } => {
            let env = Envelope {
                msg_type: "monthly_box_result",
                account_id,
                username,
                payload: MonthlyBoxResultBody {
                    char_id: st.char_id,
                    char_name: &st.char_name,
                    opened: *opened,
                    green_gain: *green_gain,
                    pink_gain: *pink_gain,
                    gems_green: *gems_green,
                    gems_pink: *gems_pink,
                    remaining: *remaining,
                    unlocked_fan_cung: *unlocked_fan_cung,
                    bag_free,
                    message,
                },
            };
            serde_json::to_string(&env).ok()
        }
        OutboundMsg::AccountDone { ok_count, used_count, fail_count, bag_full, reason } => {
            let env = Envelope {
                msg_type: "account_done",
                account_id,
                username,
                payload: AccountDoneBody {
                    char_id: st.char_id,
                    char_name: &st.char_name,
                    ok_count: *ok_count,
                    used_count: *used_count,
                    fail_count: *fail_count,
                    bag_full: *bag_full,
                    bag_free,
                    gems_green: st.luong,
                    gems_pink: st.luong_khoa,
                    monthly_box_count: count_monthly_boxes(st),
                    reason,
                },
            };
            serde_json::to_string(&env).ok()
        }
    }
}

pub fn parse_server_cmd_line(line: &str) -> Option<HubCommand> {
    serde_json::from_str::<RawServerCmd>(line).ok().and_then(parse_hub_cmd)
}

pub struct HubBridge {
    account_id: String,
    username: String,
    active_proxy: String,
    tx_out: mpsc::UnboundedSender<String>,
    rx_in: mpsc::UnboundedReceiver<HubCommand>,
}

impl HubBridge {
    pub fn connect(port: u16, account_id: String, username: String, active_proxy: String) -> Self {
        let (tx_out, mut rx_out) = mpsc::unbounded_channel::<String>();
        let (tx_in, rx_in) = mpsc::unbounded_channel::<HubCommand>();
        let aid = account_id.clone();
        let usr = username.clone();

        tokio::spawn(async move {
            loop {
                if rx_out.is_closed() {
                    return;
                }
                let addr = format!("127.0.0.1:{}", port);
                let Ok(stream) = TcpStream::connect(&addr).await else {
                    sleep(Duration::from_secs(2)).await;
                    continue;
                };
                let _ = stream.set_nodelay(true);
                let (r_half, mut w_half) = stream.into_split();

                let hello = HelloMsg {
                    msg_type: "hello",
                    account_id: &aid,
                    username: &usr,
                    pid: std::process::id(),
                    sig: compute_session_sig(&aid),
                };
                if let Ok(mut line) = serde_json::to_string(&hello) {
                    line.push('\n');
                    if w_half.write_all(line.as_bytes()).await.is_err() {
                        sleep(Duration::from_secs(2)).await;
                        continue;
                    }
                }

                let mut lines = BufReader::new(r_half).lines();
                loop {
                    tokio::select! {
                        out_opt = rx_out.recv() => {
                            let Some(mut msg) = out_opt else { return; };
                            msg.push('\n');
                            if w_half.write_all(msg.as_bytes()).await.is_err() { break; }
                        }
                        in_res = lines.next_line() => {
                            match in_res {
                                Ok(Some(line)) => {
                                    if let Ok(raw) = serde_json::from_str::<RawServerCmd>(&line) {
                                        if let Some(cmd) = parse_hub_cmd(raw) {
                                            let _ = tx_in.send(cmd);
                                        }
                                    }
                                }
                                _ => break,
                            }
                        }
                    }
                }
                sleep(Duration::from_secs(1)).await;
            }
        });

        Self { account_id, username, active_proxy, tx_out, rx_in }
    }

    pub fn set_active_proxy(&mut self, label: String) {
        self.active_proxy = label;
    }

    pub fn try_recv(&mut self) -> Option<HubCommand> {
        self.rx_in.try_recv().ok()
    }

    pub fn send_telemetry(&self, st: &SessionState, fsm: &BotFsm) {
        if let Some(line) = build_telemetry_json(
            &self.account_id,
            &self.username,
            st,
            fsm,
            &self.active_proxy,
            true,
        ) {
            let _ = self.tx_out.send(line);
        }
    }

    pub fn send_event(&self, kind: &str, message: &str) {
        if let Some(line) = build_event_json(&self.account_id, &self.username, kind, message) {
            let _ = self.tx_out.send(line);
        }
    }

    pub fn flush_outbound(&self, st: &SessionState, fsm: &mut BotFsm) {
        let items = std::mem::take(&mut fsm.outbound);
        for item in &items {
            if let Some(line) = build_outbound_json(&self.account_id, &self.username, st, item) {
                let _ = self.tx_out.send(line);
            }
        }
    }
}

fn encode_base64(input: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(((input.len() + 2) / 3) * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = if chunk.len() > 1 { chunk[1] as u32 } else { 0 };
        let b2 = if chunk.len() > 2 { chunk[2] as u32 } else { 0 };
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(if chunk.len() > 1 { TABLE[((n >> 6) & 63) as usize] as char } else { '=' });
        out.push(if chunk.len() > 2 { TABLE[(n & 63) as usize] as char } else { '=' });
    }
    out
}

fn parse_hub_cmd(raw: RawServerCmd) -> Option<HubCommand> {
    match raw.cmd.as_str() {
        "config_sync" => serde_json::from_value::<GiftProfile>(raw.data).ok().map(HubCommand::ConfigSync),
        "reset_codes" => Some(HubCommand::ResetCodes),
        "pause" => Some(HubCommand::Pause),
        "resume" => Some(HubCommand::Resume),
        "captcha_answer" => raw
            .data
            .get("answer")
            .and_then(|v| v.as_str())
            .map(|s| HubCommand::CaptchaAnswer(s.to_string())),
        "exit" => Some(HubCommand::Exit),
        _ => None,
    }
}
