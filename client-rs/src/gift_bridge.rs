//! SSOT bridge connecting `nro_game::GameApp` (Up Zin Pure Rust 1-to-1 NRO v250 client)
//! directly to `nro_swarm::bot::fsm::BotFsm` + `ClientHubBridge`.
//! Zero duplicated GiftCode / AutoDrop / Xmap / Captcha logic!

use std::cell::{Cell, RefCell};
use std::collections::VecDeque;
use std::sync::Arc;
use std::time::{Duration, Instant};

use cs_rt::current_time_millis;
use nro_game::gen::{
    mResources, mScreen, Char, Controller, GameCanvas, LoginScr, ServerListScreen, Service,
    SplashScr,
};
use nro_game::platform::{
    send_raw_packet, set_disconnect_tap, set_global_proxy, set_hud_painter, set_packet_tap,
    set_service_tx_filter, set_suppress_zone_panel, GameConfig, ModConfig, ModHost, Session_ME,
    Session_ME2,
};
use nro_swarm::bot::fsm::{BotFsm, GiftState};
use nro_swarm::bot::profile::GiftProfile;
use nro_swarm::bot::rules::is_fatal_auth_dialog;
use nro_swarm::ipc::HubCommand;
use nro_swarm::proto::codec::{Packet, Reader};
use nro_swarm::proto::{rx, tx};
use nro_swarm::proxy::{random_session_id, ProxyConfig};
use nro_swarm::state::{ScreenPhase, SessionState};
use nro_swarm::text::{extract_first_number, fold_vi};
use nro_swarm::world::graph::MapGraph;
use nro_swarm::world::shared::SharedWorld;

use crate::hub_bridge::ClientHubBridge;
use crate::hud::{
    close_client_input_if_open, dismiss_obstructing_popups, fill_client_input_field,
    paint_gift_hud_overlay, pin_bot_visual_position, render_gift_hud_snapshot, reset_hud_overlay,
    submit_client_input_ok, sync_game_visual_for_tx, sync_server_list_selection,
};

thread_local! {
    static RX_TAP_QUEUE: RefCell<VecDeque<(bool, i8, Vec<u8>)>> = const { RefCell::new(VecDeque::new()) };
    static DISCONNECT_TAP_QUEUE: RefCell<VecDeque<bool>> = const { RefCell::new(VecDeque::new()) };
    static BOT_DRIVING_ACTIVE: Cell<bool> = const { Cell::new(false) };
}

const MAX_TAP_QUEUE: usize = 2048;

#[derive(Clone)]
pub struct GiftBridgeConfig {
    pub account_id: String,
    pub username: String,
    pub password: String,
    pub target_server_name: String,
    pub target_host: String,
    pub target_port: u16,
    pub lock_target_server: bool,
    pub hub_port: u16,
    pub base_proxy: ProxyConfig,
    pub privacy_mode: bool,
    pub game_speed: f64,
    pub target_fps: i32,
    pub char_speed: i32,
    pub profile: GiftProfile,
}

struct PendingUiSubmit {
    code: String,
    raw_payload: Vec<u8>,
    typed: bool,
    created_at: Instant,
    submit_at: Option<Instant>,
}

pub struct GiftBridge {
    pub cfg: GiftBridgeConfig,
    pub world: Arc<SharedWorld>,
    pub graph: Arc<MapGraph>,
    pub st: SessionState,
    pub fsm: BotFsm,
    pub hub: Option<ClientHubBridge>,
    pub show_hud: bool,
    pub mask_credentials: bool,
    pub black_screen: bool,
    pub measured_fps: u32,
    pub quit_requested: bool,
    connect_io: bool,

    started_at: Instant,
    last_bot_tick_at: Instant,
    last_tele_at: Instant,
    last_login_hb_at: Instant,
    last_map_id: u16,
    last_zone_id: i8,
    proxy_label: String,
    disconnect_streak: u8,

    login_sent: bool,
    login_sent_at: Option<Instant>,
    handshake_ready_at: Option<Instant>,
    next_connect_at: Option<Instant>,
    next_sec_reconnect_at: Option<Instant>,
    kyc_sent_at: Option<Instant>,
    choose_sent: bool,
    done_exit_at: Option<Instant>,
    pending_ui_submit: Option<PendingUiSubmit>,
}

impl GiftBridge {
    pub fn new(
        world: Arc<SharedWorld>,
        cfg: GiftBridgeConfig,
        connect_ipc: bool,
        initial_proxy_label: String,
        black_screen: bool,
    ) -> Self {
        let fsm = BotFsm::new(cfg.profile.clone());

        let hub = if connect_ipc && cfg.hub_port > 0 && !cfg.account_id.is_empty() {
            Some(ClientHubBridge::connect(
                cfg.hub_port,
                cfg.account_id.clone(),
                cfg.username.clone(),
            ))
        } else {
            None
        };

        RX_TAP_QUEUE.with(|q| q.borrow_mut().clear());
        DISCONNECT_TAP_QUEUE.with(|q| q.borrow_mut().clear());
        reset_hud_overlay();

        set_packet_tap(Some(Box::new(|is_main, cmd, data| {
            RX_TAP_QUEUE.with(|q| {
                let mut dq = q.borrow_mut();
                if dq.len() >= MAX_TAP_QUEUE {
                    dq.pop_front();
                }
                dq.push_back((is_main, cmd, data.to_vec()));
            });
        })));

        set_disconnect_tap(Some(Box::new(|is_main| {
            DISCONNECT_TAP_QUEUE.with(|q| {
                let mut dq = q.borrow_mut();
                if dq.len() >= 32 {
                    dq.pop_front();
                }
                dq.push_back(is_main);
            });
        })));

        set_hud_painter(Some(Box::new(paint_gift_hud_overlay)));
        set_suppress_zone_panel(true);
        set_service_tx_filter(Some(Box::new(|cmd| {
            if cmd == 126 {
                return false;
            }
            if cmd == -7 && BOT_DRIVING_ACTIVE.with(|c| c.get()) {
                return false;
            }
            true
        })));

        let mask_credentials = cfg.privacy_mode;
        Self {
            cfg,
            world,
            graph: Arc::new(MapGraph::nro_default()),
            st: SessionState::default(),
            fsm,
            hub,
            show_hud: true,
            mask_credentials,
            black_screen,
            measured_fps: 30,
            quit_requested: false,
            connect_io: connect_ipc,
            started_at: Instant::now(),
            last_bot_tick_at: Instant::now(),
            last_tele_at: Instant::now(),
            last_login_hb_at: Instant::now(),
            last_map_id: u16::MAX,
            last_zone_id: i8::MIN,
            proxy_label: initial_proxy_label,
            disconnect_streak: 0,
            login_sent: false,
            login_sent_at: None,
            handshake_ready_at: None,
            next_connect_at: None,
            next_sec_reconnect_at: None,
            kyc_sent_at: None,
            choose_sent: false,
            done_exit_at: None,
            pending_ui_submit: None,
        }
    }

    fn now_ms(&self) -> i64 {
        self.started_at.elapsed().as_millis() as i64
    }

    fn reset_session_state(&mut self) {
        self.st = SessionState::default();
        LoginScr::set_timeLogin(0);
        self.last_map_id = u16::MAX;
        self.last_zone_id = i8::MIN;
        self.login_sent = false;
        self.login_sent_at = None;
        self.handshake_ready_at = None;
        self.kyc_sent_at = None;
        self.choose_sent = false;
        self.pending_ui_submit = None;
    }

    fn close_main_session(&mut self) {
        Session_ME::close(&Session_ME::gI());
        Session_ME2::close(&Session_ME2::gI());
        self.reset_session_state();
    }

    fn rotate_sticky_proxy(&mut self) {
        if !self.cfg.base_proxy.is_sticky_template() {
            return;
        }
        let base = if self.disconnect_streak >= 3 {
            self.cfg.base_proxy.strip_sticky_city_filter()
        } else {
            self.cfg.base_proxy.clone()
        };
        let next = base.with_session_id(&random_session_id());
        self.proxy_label = next.masked_label();
        let spec = next.format_uri();
        if !spec.is_empty() {
            set_global_proxy(&spec);
        }
    }

    pub fn tick(&mut self, connected: bool) -> (bool, bool) {
        set_suppress_zone_panel(!self.fsm.paused);
        let now_ms = self.now_ms();
        BOT_DRIVING_ACTIVE.with(|c| c.set(self.st.in_world() && !self.fsm.paused));
        let mut main_disconnected = false;

        // 1. Drain tapped RX packets first so dying-socket alerts aren't lost
        let mut drained = 0usize;
        while drained < 256 {
            let Some((_is_main, cmd, data)) = RX_TAP_QUEUE.with(|q| q.borrow_mut().pop_front()) else {
                break;
            };
            drained += 1;
            let pkt = Packet { cmd, data };
            let _ = rx::handle_packet(&pkt, &mut self.st, &self.world, now_ms);
        }

        // 2. Drain disconnects
        while let Some(is_main) = DISCONNECT_TAP_QUEUE.with(|q| q.borrow_mut().pop_front()) {
            if is_main {
                main_disconnected = true;
                let saved_dlgs = std::mem::take(&mut self.st.pending_dialog_queue);
                let saved_infos = std::mem::take(&mut self.st.pending_info_queue);
                let saved_maint = std::mem::take(&mut self.st.pending_maint_queue);
                self.reset_session_state();
                self.st.pending_dialog_queue = saved_dlgs;
                self.st.pending_info_queue = saved_infos;
                self.st.pending_maint_queue = saved_maint;
                self.disconnect_streak = self.disconnect_streak.saturating_add(1);
                if self.disconnect_streak >= 2 {
                    self.rotate_sticky_proxy();
                }
            } else {
                self.next_sec_reconnect_at = Some(Instant::now() + Duration::from_secs(4));
            }
        }

        // Auto-reconnect secondary asset socket if dropped
        if connected
            && self.st.in_world()
            && GameConfig::get_ConnectSecondary()
            && !GameConfig::get_SecondaryServerIp().as_str().is_empty()
            && GameConfig::get_SecondaryServerPort() > 0
            && !Session_ME2::isConnected(&Session_ME2::gI())
            && !Session_ME2::get_connecting()
        {
            let ready = self.next_sec_reconnect_at.map(|t| Instant::now() >= t).unwrap_or(true);
            if ready {
                self.next_sec_reconnect_at = Some(Instant::now() + Duration::from_secs(8));
                GameCanvas::connect2();
            }
        }

        // 3. Drain Hub IPC commands
        if let Some(ref hub) = self.hub {
            while let Ok(cmd) = hub.in_rx.try_recv() {
                match cmd {
                    HubCommand::ConfigSync(profile) => self.fsm.apply_profile(profile, now_ms),
                    HubCommand::ResetCodes => self.fsm.reset_handled(now_ms),
                    HubCommand::Pause => self.fsm.paused = true,
                    HubCommand::Resume => self.fsm.paused = false,
                    HubCommand::CaptchaAnswer(ans) => self.fsm.enqueue_captcha_answer(&ans),
                    HubCommand::Exit => self.quit_requested = true,
                }
            }
        }

        // 4. Route maintenance / info / dialogs
        while let Some(m) = self.st.pending_maint_queue.pop() {
            self.fsm.report_maintenance_if_detected(&m);
        }

        if self.st.phase != ScreenPhase::InWorld {
            self.drive_preworld(connected, now_ms);
            if self.last_login_hb_at.elapsed() >= Duration::from_secs(8) {
                self.last_login_hb_at = Instant::now();
                if let Some(ref h) = self.hub {
                    h.send_event("login_status", &self.fsm.status_text);
                }
            }
        } else {
            self.disconnect_streak = 0;
            while let Some(info) = self.st.pending_info_queue.pop() {
                self.fsm.on_server_text(&info, &self.st, now_ms);
            }
            while let Some(dlg) = self.st.pending_dialog_queue.pop() {
                self.fsm.on_server_text(&dlg, &self.st, now_ms);
            }

            if self.st.map_id != self.last_map_id || self.st.zone_id != self.last_zone_id {
                if !self.st.is_loading_map {
                    self.last_map_id = self.st.map_id;
                    self.last_zone_id = self.st.zone_id;
                    self.fsm.on_map_loaded(self.st.map_id, self.st.zone_id, now_ms);
                }
            }

            let me = Char::myCharz();
            if !me.is_null() {
                let want_spd = self.cfg.char_speed.clamp(4, 9);
                if me.r().cspeed.get() != want_spd {
                    me.r().cspeed.set(want_spd);
                }
            }

            if !self.fsm.paused {
                let keep_reply = matches!(
                    self.fsm.state,
                    GiftState::WaitServerReply | GiftState::CooldownNext | GiftState::Done
                );
                dismiss_obstructing_popups(keep_reply);
            } else if !me.is_null() {
                self.pending_ui_submit = None;
                let x = me.r().cx.get().clamp(i16::MIN as i32, i16::MAX as i32) as i16;
                let y = me.r().cy.get().clamp(i16::MIN as i32, i16::MAX as i32) as i16;
                self.st.cx = x;
                self.st.cy = y;
                self.st.cx_send = x;
                self.st.cy_send = y;
            }

            if let Some(mut sub) = self.pending_ui_submit.take() {
                let now_inst = Instant::now();
                if !sub.typed {
                    if fill_client_input_field(&sub.code) {
                        sub.typed = true;
                        sub.submit_at = Some(now_inst + Duration::from_millis(350));
                        self.pending_ui_submit = Some(sub);
                    } else if now_inst.duration_since(sub.created_at) >= Duration::from_millis(600) {
                        close_client_input_if_open();
                        send_raw_packet(true, -125, sub.raw_payload);
                    } else {
                        self.pending_ui_submit = Some(sub);
                    }
                } else if sub.submit_at.map(|t| now_inst >= t).unwrap_or(true) {
                    if !submit_client_input_ok() {
                        close_client_input_if_open();
                        send_raw_packet(true, -125, sub.raw_payload);
                    }
                } else {
                    self.pending_ui_submit = Some(sub);
                }
            }

            if self.last_bot_tick_at.elapsed() >= Duration::from_millis(25) {
                self.last_bot_tick_at = Instant::now();
                let mut out_pkts = Vec::new();
                self.fsm.tick(&mut self.st, &self.world, &self.graph, now_ms, &mut out_pkts);
                for p in out_pkts {
                    sync_game_visual_for_tx(p.cmd, &p.data);
                    if p.cmd == -125 {
                        if let Some(code) = decode_first_client_input_field(&p.data) {
                            let now_inst = Instant::now();
                            let typed = fill_client_input_field(&code);
                            self.pending_ui_submit = Some(PendingUiSubmit {
                                code,
                                raw_payload: p.data,
                                typed,
                                created_at: now_inst,
                                submit_at: if typed { Some(now_inst + Duration::from_millis(350)) } else { None },
                            });
                            continue;
                        }
                        close_client_input_if_open();
                    }
                    send_raw_packet(true, p.cmd, p.data);
                }
                if let Some(reconn) = self.fsm.force_reconnect_reason.take() {
                    if let Some(ref h) = self.hub {
                        h.send_event("stuck", &reconn);
                    }
                    self.next_connect_at = Some(Instant::now() + Duration::from_secs(2));
                    self.close_main_session();
                }
            }

            if !self.fsm.paused && !self.st.is_loading_map {
                pin_bot_visual_position(self.st.cx, self.st.cy, self.st.cdir);
            }

            if let Some(ref h) = self.hub {
                h.flush_outbound(&self.st, &mut self.fsm);
                if self.last_tele_at.elapsed() >= Duration::from_millis(1200) {
                    self.last_tele_at = Instant::now();
                    h.send_telemetry(&self.st, &self.fsm, &self.proxy_label, self.black_screen);
                }
            }

            if self.fsm.target_reached && self.fsm.profile.settings.auto_stop_when_done {
                if self.done_exit_at.is_none() {
                    if let Some(ref h) = self.hub {
                        h.flush_outbound(&self.st, &mut self.fsm);
                        h.send_telemetry(&self.st, &self.fsm, &self.proxy_label, self.black_screen);
                    }
                    self.done_exit_at = Some(Instant::now() + Duration::from_millis(450));
                }
            }
        }

        if let Some(at) = self.done_exit_at {
            if Instant::now() >= at {
                self.quit_requested = true;
            }
        }

        render_gift_hud_snapshot(
            self.show_hud,
            self.mask_credentials,
            self.measured_fps,
            &self.fsm,
            &self.st,
        );
        (self.quit_requested, main_disconnected)
    }

    fn drive_preworld(&mut self, connected: bool, now_ms: i64) {
        if self.cfg.lock_target_server {
            sync_server_list_selection(
                &self.cfg.target_server_name,
                &self.cfg.target_host,
                self.cfg.target_port,
            );
        }

        let notices: Vec<String> = self
            .st
            .pending_dialog_queue
            .drain(..)
            .chain(self.st.pending_info_queue.drain(..))
            .collect();
        for notice in notices {
            let f = fold_vi(&notice);
            if is_fatal_auth_dialog(&notice) {
                self.fsm.fsm_state = "Error".into();
                self.fsm.status_text = notice.clone();
                if let Some(ref h) = self.hub {
                    h.send_event("fatal_error", &notice);
                }
                self.done_exit_at = Some(Instant::now() + Duration::from_millis(400));
                return;
            }
            if f.contains("xincho")
                || f.contains("vuilongdoi")
                || f.contains("vuilongcho")
                || f.contains("quatai")
                || f.contains("dangdangnhap")
            {
                let wait_s = extract_first_number(&notice).unwrap_or(8).clamp(3, 45) as u64;
                self.fsm.fsm_state = "Cooldown".into();
                self.fsm.status_text = format!("Chờ server {}s: {}", wait_s, notice.trim());
                self.next_connect_at = Some(Instant::now() + Duration::from_secs(wait_s + 1));
                if f.contains("quatai") {
                    self.rotate_sticky_proxy();
                }
                self.close_main_session();
                if let Some(ref h) = self.hub {
                    h.send_event("login_status", &self.fsm.status_text);
                }
                continue;
            }
        }

        if connected
            && LoginScr::get_isUpdateAll()
            && !LoginScr::get_isUpdateData()
            && !LoginScr::get_isUpdateItem()
            && !LoginScr::get_isUpdateMap()
            && !LoginScr::get_isUpdateSkill()
        {
            LoginScr::set_isUpdateAll(false);
            Service::finishUpdate_a0(&Service::gI());
        }

        let has_creds = !self.cfg.username.is_empty() && !self.cfg.password.is_empty();
        if self.connect_io && has_creds && self.fsm.fsm_state != "Error" {
            ModConfig::set_OverrideLoginTimer(true);
            ServerListScreen::set_isAutoConect(false);
            ServerListScreen::set_isAutoLogin(false);
            GameCanvas::set_lastTimePress(current_time_millis());
            let cur = GameCanvas::get_currentScreen();
            if !cur.is_null() && !SplashScr::is_instance(&cur) {
                if !connected && !Session_ME::get_connecting() {
                    let ready = self.next_connect_at.map(|t| Instant::now() >= t).unwrap_or(true);
                    if ready {
                        self.next_connect_at = Some(Instant::now() + Duration::from_secs(4));
                        self.reset_session_state();
                        GameCanvas::endDlg();
                        ModHost::ApplyTargetServer();
                        sync_server_list_selection(
                            &self.cfg.target_server_name,
                            &self.cfg.target_host,
                            self.cfg.target_port,
                        );
                        Controller::set_isConnectOK(false);
                        ServerListScreen::set_loadScreen(true);
                        if GameConfig::get_Language() != (mResources::get_language() as i32) {
                            mResources::loadLanguague_a1(GameConfig::get_Language() as i8);
                        }
                        GameCanvas::connect();
                        self.fsm.fsm_state = "Login".into();
                        self.fsm.status_text = "Đang kết nối máy chủ...".into();
                    }
                } else if connected
                    && !self.login_sent
                    && Session_ME::get_HandshakeComplete()
                    && !Controller::get_isConnectOK()
                {
                    let hs_at = *self.handshake_ready_at.get_or_insert_with(Instant::now);
                    let info_ready = Controller::get_isGet_CLIENT_INFO() && self.st.client_info_ok;
                    if info_ready || hs_at.elapsed() >= Duration::from_secs(5) {
                        if GameCanvas::get_loginScr().is_null() {
                            GameCanvas::set_loginScr(LoginScr::new_0());
                        }
                        let ls = GameCanvas::get_loginScr();
                        if !ls.is_null() {
                            LoginScr::f(&ls).isLogin2.set(false);
                            if ServerListScreen::is_instance(&cur) {
                                mScreen::switchToMe(&ls);
                            }
                        }
                        GameCanvas::startWaitDlg_a0();
                        self.login_sent = true;
                        self.login_sent_at = Some(Instant::now());
                        let pkt = tx::login(&self.cfg.username, &self.cfg.password);
                        send_raw_packet(true, pkt.cmd, pkt.data);
                        self.fsm.fsm_state = "Login".into();
                        self.fsm.status_text = "Đang đăng nhập vào game...".into();
                    }
                } else if self.login_sent
                    && self.st.phase != ScreenPhase::RegisterKyc
                    && self.st.phase != ScreenPhase::ChooseChar
                    && self
                        .login_sent_at
                        .map(|t| t.elapsed() >= Duration::from_secs(20))
                        .unwrap_or(false)
                {
                    self.disconnect_streak = self.disconnect_streak.saturating_add(1);
                    if self.disconnect_streak >= 2 {
                        self.rotate_sticky_proxy();
                    }
                    self.next_connect_at = Some(Instant::now() + Duration::from_secs(3));
                    self.close_main_session();
                }
            }
        }

        match self.st.phase {
            ScreenPhase::RegisterKyc => {
                if self.kyc_sent_at.is_none() {
                    self.kyc_sent_at = Some(Instant::now());
                    let pkt = tx::kyc_char_info();
                    send_raw_packet(true, pkt.cmd, pkt.data);
                    self.fsm.status_text = "Đang khai báo 18+...".into();
                }
            }
            ScreenPhase::ChooseChar => {
                if !self.choose_sent && !self.st.choose_chars.is_empty() {
                    self.choose_sent = true;
                    let pid = self.st.choose_chars[0].0;
                    let pkt = tx::finish_update_char(pid);
                    send_raw_packet(true, pkt.cmd, pkt.data);
                    self.fsm.status_text = "Đang chọn nhân vật...".into();
                }
            }
            _ => {
                let _ = now_ms;
            }
        }
    }

    pub fn shutdown(&mut self) {
        BOT_DRIVING_ACTIVE.with(|c| c.set(false));
        set_packet_tap(None);
        set_disconnect_tap(None);
        set_service_tx_filter(None);
        set_hud_painter(None);
        if let Some(ref h) = self.hub {
            h.stop();
        }
    }
}

fn decode_first_client_input_field(payload: &[u8]) -> Option<String> {
    let mut rd = Reader::new(payload);
    let n = rd.read_u8().ok()?;
    if n == 0 {
        return None;
    }
    rd.read_utf().ok()
}
