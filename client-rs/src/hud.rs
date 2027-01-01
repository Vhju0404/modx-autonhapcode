//! In-world MOD X GiftCode HUD overlay painter & visual coordinate/menu sync for `nro-client.exe`.

use std::cell::RefCell;

use cs_rt::{CsArr, CsObj, CsRef, CsStr};
use nro_game::gen::{
    mResources, mScreen, Char, ChatPopup, ClientInput, GameCanvas, GameScr, LoginScr, Menu, MsgDlg,
    ServerListScreen, TField,
};
use nro_game::platform::{
    mFont, mGraphics, set_eco_mode, set_grid_map, GameConfig, GameViewport, SettingsStore,
};
use nro_modkit::EcoMode;
use nro_swarm::bot::fsm::{count_bag_free, BotFsm};
use nro_swarm::proto::codec::Reader;
use nro_swarm::state::SessionState;

#[derive(Default, Clone)]
pub struct HudOverlayState {
    pub show: bool,
    pub stt_tag: String,
    pub line1: String,
    pub line2: String,
    pub line3: String,
    pub line4: String,
}

thread_local! {
    static HUD_OVERLAY: RefCell<HudOverlayState> = const { RefCell::new(HudOverlayState {
        show: true,
        stt_tag: String::new(),
        line1: String::new(),
        line2: String::new(),
        line3: String::new(),
        line4: String::new(),
    }) };
}

pub fn extract_stt_tag_from_title(title: &str) -> String {
    let digits: String = title.trim_start().chars().take_while(|c| c.is_ascii_digit()).collect();
    if digits.is_empty() {
        String::new()
    } else {
        format!("#{}", digits)
    }
}

pub fn set_hud_window_meta(title: &str) {
    let tag = extract_stt_tag_from_title(title);
    HUD_OVERLAY.with(|h| {
        h.borrow_mut().stt_tag = tag;
    });
}

pub fn reset_hud_overlay() {
    HUD_OVERLAY.with(|h| {
        let mut b = h.borrow_mut();
        b.show = true;
        b.line1.clear();
        b.line2.clear();
        b.line3.clear();
        b.line4.clear();
    });
}

pub fn set_hud_overlay(show: bool, line1: String, line2: String, line3: String, line4: String) {
    HUD_OVERLAY.with(|h| {
        let mut b = h.borrow_mut();
        b.show = show;
        if show {
            b.line1 = line1;
            b.line2 = line2;
            b.line3 = line3;
            b.line4 = line4;
        }
    });
}

pub fn paint_gift_hud_overlay(g: CsRef<mGraphics>) {
    HUD_OVERLAY.with(|h| {
        let b = h.borrow();
        if !b.show || b.line1.is_empty() {
            mGraphics::reset(&g);
            return;
        }
        let lw = GameViewport::get_LogicalWidth();
        let box_w = 270i32.min((lw - 110).max(150));
        let box_x = (lw - box_w - 6).max(4);
        let box_y = 4i32;
        let box_h = if b.line4.is_empty() { 39i32 } else { 51i32 };

        mGraphics::reset(&g);
        mGraphics::fillRect_color(&g, box_x, box_y, box_w, box_h, 0x090F1E, 225);
        mGraphics::setColor(&g, 0x38BDF8);
        mGraphics::drawRect(&g, box_x, box_y, box_w, box_h);

        mGraphics::setClip(&g, box_x + 3, box_y + 2, box_w - 6, box_h - 4);
        let f_yel = mFont::get_tahoma_7b_yellowSmall();
        let f_wht = mFont::get_tahoma_7_whiteSmall();
        let f_st = mFont::get_tahoma_7_white();
        if !f_yel.is_null() {
            mFont::drawString(&f_yel, g.clone(), CsStr::from(b.line1.as_str()), box_x + 4, box_y + 2, 0);
        }
        if !f_wht.is_null() {
            mFont::drawString(&f_wht, g.clone(), CsStr::from(b.line2.as_str()), box_x + 4, box_y + 14, 0);
        }
        if !f_st.is_null() && !b.line3.is_empty() {
            mFont::drawString(&f_st, g.clone(), CsStr::from(b.line3.as_str()), box_x + 4, box_y + 26, 0);
        }
        if !f_yel.is_null() && !b.line4.is_empty() {
            mFont::drawString(&f_yel, g.clone(), CsStr::from(b.line4.as_str()), box_x + 4, box_y + 38, 0);
        }
        mGraphics::reset(&g);
    });
}

pub fn render_gift_hud_snapshot(
    show_hud: bool,
    mask_credentials: bool,
    measured_fps: u32,
    fsm: &BotFsm,
    st: &SessionState,
) {
    if !show_hud || !st.in_world() {
        set_hud_overlay(false, String::new(), String::new(), String::new(), String::new());
        return;
    }
    let name = if mask_credentials {
        "***".to_string()
    } else {
        st.char_name.clone()
    };
    let mode_tag = if fsm.paused { " [TAY]" } else { "" };
    let l1 = format!(
        "{} - M{} K{} - {}FPS{}",
        name, st.map_id, st.zone_id, measured_fps, mode_tag
    );
    let cur_code = if fsm.current_code().is_empty() { "-" } else { fsm.current_code() };
    let l2 = format!(
        "Code: {} ({}/{}) | Trống: {}",
        cur_code,
        fsm.done_codes(),
        fsm.total_codes(),
        count_bag_free(st)
    );
    let l3 = fsm.status_text.replace('—', "-");
    let l4 = fsm.last_result_note.replace('—', "-");
    set_hud_overlay(true, l1, l2, l3, l4);
}

pub fn dismiss_obstructing_popups(keep_server_reply: bool) {
    let cur = GameCanvas::get_currentScreen();
    if cur.is_null() || !GameScr::is_instance(&cur) {
        return;
    }
    if !keep_server_reply {
        let srv_pop = ChatPopup::get_serverChatPopUp();
        if !srv_pop.is_null() {
            ChatPopup::perform(&srv_pop, 1001, CsObj::Null);
        }
    }
    let ch_pop = Char::get_chatPopup();
    if !ch_pop.is_null() {
        ChatPopup::perform(&ch_pop, 1001, CsObj::Null);
    }
    let curr_pop = ChatPopup::get_currChatPopup();
    if !curr_pop.is_null() {
        ChatPopup::set_performDelay(0);
        ChatPopup::perform(&curr_pop, 8000, CsObj::Null);
    }
    if !keep_server_reply {
        let dlg = GameCanvas::get_currentDialog();
        if !dlg.is_null() && MsgDlg::is_instance(&dlg) && !MsgDlg::f(&dlg).isWait.get() {
            GameCanvas::endDlg();
        }
    }
}

/// Điền trực tiếp mã GiftCode vào ô TField[0] của hộp thoại ClientInput đang mở trên màn hình
/// và ẩn bong bóng chào của Santa để người xem nhìn rõ mã đã nhập.
pub fn fill_client_input_field(code: &str) -> bool {
    let ch_pop = Char::get_chatPopup();
    if !ch_pop.is_null() {
        ChatPopup::perform(&ch_pop, 1001, CsObj::Null);
    }
    let curr_pop = ChatPopup::get_currChatPopup();
    if !curr_pop.is_null() {
        ChatPopup::set_performDelay(0);
        ChatPopup::perform(&curr_pop, 8000, CsObj::Null);
    }
    let cur = GameCanvas::get_currentScreen();
    if cur.is_null() || !ClientInput::is_instance(&cur) {
        return false;
    }
    let tfs = ClientInput::f(&cur).tf.get();
    if tfs.is_null() || tfs.len() <= 0 {
        return false;
    }
    let tf0 = tfs.get(0);
    if tf0.is_null() {
        return false;
    }
    TField::setText(&tf0, CsStr::from(code));
    true
}

/// Bấm đúng nút OK (idAction=2) của ClientInput gốc: gọi Service.sendClientInput(tf) và đóng hộp thoại về GameScr.
pub fn submit_client_input_ok() -> bool {
    let cur = GameCanvas::get_currentScreen();
    if cur.is_null() || !ClientInput::is_instance(&cur) {
        return false;
    }
    ClientInput::perform(&cur, 2, CsObj::Null);
    true
}

pub fn close_client_input_if_open() {
    let cur = GameCanvas::get_currentScreen();
    if !cur.is_null() && ClientInput::is_instance(&cur) {
        let gs = GameScr::get_instance();
        if !gs.is_null() {
            mScreen::switchToMe(&gs);
        }
    }
}

pub fn sync_game_visual_for_tx(cmd: i8, payload: &[u8]) {
    if cmd == -7 {
        let mut rd = Reader::new(payload);
        if rd.read_u8().is_ok() {
            if let Ok(x) = rd.read_i16() {
                let me = Char::myCharz();
                if !me.is_null() {
                    let mr = me.r();
                    let prev_x = mr.cx.get();
                    let prev_y = mr.cy.get();
                    if (x as i32) != prev_x {
                        mr.cdir.set(if (x as i32) > prev_x { 1 } else { -1 });
                    }
                    mr.cx.set(x as i32);
                    mr.cxSend.set(x as i32);
                    let mut ny = prev_y;
                    if let Ok(y) = rd.read_i16() {
                        ny = y as i32;
                        mr.cy.set(ny);
                        mr.cySend.set(ny);
                    }
                    mr.cvx.set(0);
                    mr.cvy.set(0);
                    if (ny - prev_y).abs() > 6 {
                        mr.statusMe.set(3);
                    } else if (x as i32 - prev_x).abs() > 4 {
                        mr.statusMe.set(2);
                    } else {
                        mr.statusMe.set(1);
                    }
                }
            }
        }
    } else if cmd == 32 || cmd == 38 || cmd == 22 || cmd == -125 {
        let menu = GameCanvas::get_menu();
        if !menu.is_null() && menu.r().showMenu.get() {
            Menu::doCloseMenu(&menu);
        }
    }
}

pub fn pin_bot_visual_position(cx: i16, cy: i16, cdir: i8) {
    if cx <= 0 || cy <= 0 {
        return;
    }
    let me = Char::myCharz();
    if me.is_null() {
        return;
    }
    let mr = me.r();
    mr.cx.set(cx as i32);
    mr.cy.set(cy as i32);
    mr.cxSend.set(cx as i32);
    mr.cySend.set(cy as i32);
    mr.cvx.set(0);
    mr.cvy.set(0);
    if cdir != 0 {
        mr.cdir.set(if cdir < 0 { -1 } else { 1 });
    }
    if matches!(mr.statusMe.get(), 4 | 10) {
        mr.statusMe.set(1);
    }
}

pub fn apply_gift_visuals(eco_mode: EcoMode, blackout: bool) {
    let is_blackout = blackout || eco_mode == EcoMode::Blackout;
    let is_grid = matches!(eco_mode, EcoMode::Grid | EcoMode::Lite);
    set_eco_mode(is_blackout, true, true, true, !is_grid);
    set_grid_map(is_grid);
    Char::set_isPaintAura(!is_grid);
    Char::set_isPaintAura2(!is_grid);
}

pub fn resolve_server_display_name(server_id: &str, explicit_name: &str, host: &str, port: u16) -> String {
    let trimmed = explicit_name.trim();
    if !trimmed.is_empty() {
        return trimmed.to_string();
    }
    if let Some(entry) = nro_state::ServerList::find_by_id(server_id) {
        return entry.name.to_string();
    }
    if let Some(entry) = nro_state::SERVERS
        .iter()
        .find(|s| s.host.eq_ignore_ascii_case(host) && s.port == port)
    {
        return entry.name.to_string();
    }
    if !server_id.trim().is_empty() {
        server_id.trim().to_string()
    } else {
        format!("{}:{}", host, port)
    }
}

pub fn sync_server_list_selection(target_name: &str, target_host: &str, target_port: u16) {
    let host = target_host.trim();
    if host.is_empty() || target_port == 0 {
        return;
    }
    let port_i32 = target_port as i32;
    GameConfig::set_ServerIp(CsStr::from(host));
    GameConfig::set_ServerPort(port_i32);

    let find_match = || -> Option<(i32, String)> {
        let names = ServerListScreen::get_nameServer();
        let addrs = ServerListScreen::get_address();
        let ports = ServerListScreen::get_port();
        if names.is_null() || addrs.is_null() || ports.is_null() {
            return None;
        }
        let n = names.len().min(addrs.len()).min(ports.len());
        for i in 0..n {
            if addrs.get(i).as_str().eq_ignore_ascii_case(host) && (ports.get(i) as i32) == port_i32 {
                return Some((i, names.get(i).as_str().to_string()));
            }
        }
        None
    };

    let (idx, display_name) = match find_match() {
        Some(hit) => hit,
        None => {
            let safe_name = target_name.replace([':', ','], " ").trim().to_string();
            let label = if safe_name.is_empty() { host.to_string() } else { safe_name };
            ServerListScreen::set_nameServer(CsArr::from_vec(vec![CsStr::from(label.as_str())]));
            ServerListScreen::set_address(CsArr::from_vec(vec![CsStr::from(host)]));
            ServerListScreen::set_port(CsArr::from_vec(vec![target_port as i16]));
            ServerListScreen::set_language(CsArr::from_vec(vec![0i8]));
            ServerListScreen::set_typeSv(CsArr::from_vec(vec![0i8]));
            ServerListScreen::set_isNew(CsArr::from_vec(vec![0i8]));
            ServerListScreen::set_hasConnected(CsArr::from_vec(vec![false, false]));
            (0i32, label)
        }
    };

    if ServerListScreen::get_ipSelect() != idx {
        ServerListScreen::set_ipSelect(idx);
        SettingsStore::SaveServerIndex(idx);
    }
    LoginScr::set_serverName(CsStr::from(display_name.as_str()));

    let ss = GameCanvas::get_serverScreen();
    if !ss.is_null() {
        let cmds = ServerListScreen::f(&ss).cmd.get();
        let btn_idx = 2 + ServerListScreen::f(&ss).nCmdPlay.get();
        if !cmds.is_null() && btn_idx >= 0 && btn_idx < cmds.len() {
            let cmd = cmds.get(btn_idx);
            if !cmd.is_null() {
                let prefix = mResources::get_server();
                let prefix_str = if prefix.is_null() || prefix.as_str().is_empty() {
                    "Máy chủ"
                } else {
                    prefix.as_str()
                };
                let want = format!("{}: {}", prefix_str, display_name);
                if cmd.r().caption.get().as_str() != want {
                    cmd.r().caption.set(CsStr::from(want.as_str()));
                }
            }
        }
    }
}
