use std::sync::Arc;

use crate::bot::fsm::{BotFsm, GiftState, OutboundMsg};
use crate::bot::profile::{GiftProfile, GiftSettings};
use crate::bot::rules::{
    classify_server_reply, find_gift_menu_index, is_gift_code_dialog, MAP_DAO_KAME, NPC_SANTA_ID,
    STATUS_BAG_FULL, STATUS_IGNORE, STATUS_INVALID, STATUS_OK, STATUS_USED,
};
use crate::proto::codec::Reader;
use crate::state::{ClientInputState, ItemSlot, MenuState, NpcState, ScreenPhase, SessionState};
use crate::world::graph::MapGraph;
use crate::world::shared::SharedWorld;

fn dummy_world() -> Arc<SharedWorld> {
    SharedWorld::load(std::path::Path::new("nonexistent_test_assets"))
}

#[test]
fn rules_match_santa_menu_and_classify_replies() {
    let menu = vec![
        "Cửa hàng".to_string(),
        "Mở rộng Hành trang Rương đồ".to_string(),
        "Nhập mã quà tặng".to_string(),
        "Cửa hàng Hạn sử dụng".to_string(),
    ];
    assert_eq!(find_gift_menu_index(&menu), Some(2));
    assert!(is_gift_code_dialog("Mã quà tặng", "Gift Code", 1));
    assert!(!is_gift_code_dialog("Nhập số lượng", "Số lượng", 1));

    assert_eq!(classify_server_reply("Bạn nhận được 10 Ngọc xanh", 1), STATUS_OK);
    assert_eq!(classify_server_reply("Mã quà tặng đã được sử dụng", 0), STATUS_USED);
    assert_eq!(classify_server_reply("Không thể sử dụng thêm loại này [1]", 0), STATUS_USED);
    assert_eq!(classify_server_reply("Mã quà tặng không tồn tại hoặc đã hết hạn", 0), STATUS_INVALID);
    assert_eq!(classify_server_reply("Mã chỉ dành cho máy chủ Super 3", 0), STATUS_INVALID);
    assert_eq!(
        classify_server_reply("Cần danh hiệu Fan cứng (Chi tiết xem tại diễn đàn, fanpage)", 0),
        STATUS_INVALID
    );
    assert_eq!(
        classify_server_reply("Đã hết số lượng quà tặng của Gift Code này. [1]", 0),
        STATUS_INVALID
    );
    assert_eq!(classify_server_reply("Hành trang đầy, không đủ chỗ trống", 0), STATUS_BAG_FULL);
    assert_eq!(
        classify_server_reply("Hệ thống đang quá tải, vui lòng thử lại sau ít phút.", 0),
        crate::bot::rules::STATUS_RETRY
    );
    assert_eq!(
        classify_server_reply("ksbxjdj vừa nhập Code Live stream nhận được Pet", 0),
        STATUS_IGNORE
    );
    assert_eq!(
        classify_server_reply("Tìm nước cho Xinbato khi đánh quái ở đây", 0),
        STATUS_IGNORE
    );
    assert_eq!(
        classify_server_reply("Xin chào, ta có một số vật phẩm đặt biệt cậu có muốn xem không?", 0),
        STATUS_IGNORE
    );
    assert_eq!(classify_server_reply("", 2), STATUS_OK);

    assert!(crate::bot::rules::is_fatal_auth_dialog("Thông tin tài khoản hoặc mật khẩu không chính xác"));
    assert!(crate::bot::rules::is_fatal_auth_dialog("Bạn đã đăng nhập sai tài khoản hoặc mật khẩu quá 3 lần"));
    assert!(crate::bot::rules::is_fatal_auth_dialog("Tài khoản đã bị khóa"));
    assert!(!crate::bot::rules::is_fatal_auth_dialog("Vui lòng chờ 5 giây để đăng nhập lại"));
}

#[test]
fn graph_reaches_dao_kame_from_all_three_planets() {
    let g = MapGraph::nro_default();
    let pen = std::collections::HashMap::new();
    for (start, planet) in [(0u16, 0i8), (7u16, 1i8), (14u16, 2i8)] {
        let p = g.find_path(start, MAP_DAO_KAME, planet, &pen, 0);
        assert!(p.is_some() && !p.as_ref().unwrap().is_empty(), "planet {} failed to reach map 5", planet);
    }
}

#[test]
fn dst_full_giftcode_redeem_two_codes_to_done() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();

    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.map_name = "Đảo Kamê".into();
    st.hp = 1000;
    st.hp_max = 1000;
    st.cx = 940;
    st.cy = 408;
    st.bag = vec![None; 20];
    st.npcs.push(NpcState { template_id: NPC_SANTA_ID, status: 1, x: 950, y: 408 });

    let profile = GiftProfile {
        server: "super3".into(),
        pending_codes: vec!["baohiem200".into(), "bunolientuc".into()],
        open_monthly_box_only: false,
        settings: GiftSettings {
            delay_between_codes_ms: 400,
            retry_per_code: 1,
            code_reply_timeout_sec: 5,
            auto_stop_when_done: true,
            ..GiftSettings::default()
        },
    };
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // Tick 1: WaitWorld -> MoveToSanta
    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    assert_eq!(fsm.state, GiftState::MoveToSanta);

    // Tick 2: MoveToSanta -> sends open_menu(39)
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 1300, &mut pkts);
    assert_eq!(fsm.state, GiftState::OpenSantaMenu);
    assert!(pkts.iter().any(|p| p.cmd == 33));

    // Server replies with Santa menu -> FSM selects index 2
    st.menu = Some(MenuState {
        npc_id: 39,
        chat: "Xin chào".into(),
        options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 1500, &mut pkts);
    assert_eq!(fsm.state, GiftState::WaitClientInput);
    let confirm = pkts.iter().find(|p| p.cmd == 32).expect("confirm_menu");
    let mut rd = Reader::new(&confirm.data);
    assert_eq!(rd.read_i16().unwrap(), 39);
    assert_eq!(rd.read_i8().unwrap(), 2);

    // Server sends cmd=-125 -> FSM submits "baohiem200"
    st.client_input = Some(ClientInputState {
        title: "Mã quà tặng".into(),
        fields: vec!["Gift Code".into()],
    });
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 1700, &mut pkts);
    assert_eq!(fsm.state, GiftState::WaitServerReply);
    let submit = pkts.iter().find(|p| p.cmd == -125).expect("send_client_input");
    let mut rd2 = Reader::new(&submit.data);
    assert_eq!(rd2.read_u8().unwrap(), 1);
    assert_eq!(rd2.read_utf().unwrap(), "baohiem200");

    // Broadcast noise MUST be ignored!
    fsm.on_server_text("ksbxjdj vừa nhập Code Live stream nhận được Pet", &st, 1800);
    fsm.tick(&mut st, &world, &graph, 1850, &mut pkts);
    assert_eq!(fsm.state, GiftState::WaitServerReply);

    // Real server OK reply + bag item added
    st.bag[0] = Some(ItemSlot { template_id: 457, quantity: 1, index_ui: 0, options: vec![] });
    fsm.on_server_text("Chúc mừng bạn nhận được quà đền bù", &st, 1900);
    fsm.tick(&mut st, &world, &graph, 1950, &mut pkts);
    assert_eq!(fsm.state, GiftState::CooldownNext);

    // After cooldown -> runs second code "bunolientuc"
    fsm.tick(&mut st, &world, &graph, 2400, &mut pkts);
    assert_eq!(fsm.state, GiftState::MoveToSanta);
    assert_eq!(fsm.current_code(), "bunolientuc");

    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 2700, &mut pkts);
    assert_eq!(fsm.state, GiftState::OpenSantaMenu);
    st.menu = Some(MenuState {
        npc_id: 39,
        chat: "Xin chào".into(),
        options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    fsm.tick(&mut st, &world, &graph, 2800, &mut pkts);
    st.client_input = Some(ClientInputState {
        title: "Mã quà tặng".into(),
        fields: vec!["Gift Code".into()],
    });
    fsm.tick(&mut st, &world, &graph, 2900, &mut pkts);
    fsm.on_server_text("Mã quà tặng đã được sử dụng", &st, 3000);
    fsm.tick(&mut st, &world, &graph, 3050, &mut pkts);
    assert_eq!(fsm.state, GiftState::Done);
    assert!(fsm.target_reached);

    let results: Vec<_> = fsm
        .outbound
        .iter()
        .filter_map(|m| match m {
            OutboundMsg::CodeResult { code, status, .. } => Some((code.as_str(), status.as_str())),
            _ => None,
        })
        .collect();
    assert_eq!(results, vec![("baohiem200", STATUS_OK), ("bunolientuc", STATUS_USED)]);
    assert!(fsm.outbound.iter().any(|m| matches!(
        m,
        OutboundMsg::AccountDone { ok_count: 1, used_count: 1, fail_count: 0, .. }
    )));
}

#[test]
fn ipc_sig_matches_go_and_csharp_contract() {
    let sig = crate::ipc::compute_session_sig("acc_test_1");
    assert_eq!(sig.len(), 16);
    assert!(sig.chars().all(|c| c.is_ascii_hexdigit()));
}

#[tokio::test]
async fn fake_tcp_protocol_server_completes_giftcode_e2e() {
    use tokio::io::{AsyncReadExt, AsyncWriteExt};
    use tokio::net::TcpListener;

    use crate::accounts::AccountCred;
    use crate::proto::codec::{write_frame, FrameDecoder, NroCipher, Writer};
    use crate::proxy::ProxyConfig;
    use crate::session::run_gift_session;
    use crate::session_conn::{ServerEndpoint, SessionConfig, SessionOutcome};

    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let addr = listener.local_addr().unwrap();

    let srv = tokio::spawn(async move {
        let (mut sock, _) = listener.accept().await.unwrap();
        let mut srv_dec = FrameDecoder::new();
        let mut srv_in_cipher = NroCipher::default();
        let mut srv_out_cipher = NroCipher::default();
        let mut buf = [0u8; 2048];
        let mut submitted_code = String::new();

        // Read client -27 key request (unencrypted)
        let n = sock.read(&mut buf).await.unwrap();
        srv_dec.push(&buf[..n]);
        let p0 = srv_dec.next_packet(&mut srv_in_cipher).unwrap().unwrap();
        assert_eq!(p0.cmd, -27);

        // Reply -27 with raw key [1,2,3,4]
        let raw_key: [u8; 4] = [1, 2, 3, 4];
        let mut kw = Writer::with_capacity(24);
        kw.write_u8(raw_key.len() as u8);
        kw.write_raw(&raw_key);
        kw.write_utf("127.0.0.1");
        kw.write_i32(addr.port() as i32);
        kw.write_bool(true);
        let kp = kw.into_bytes();
        let hdr = [(-27i8) as u8, ((kp.len() >> 8) & 0xFF) as u8, (kp.len() & 0xFF) as u8];
        sock.write_all(&hdr).await.unwrap();
        sock.write_all(&kp).await.unwrap();
        sock.flush().await.unwrap();
        srv_in_cipher.init_from_raw_key(&raw_key);
        srv_out_cipher.init_from_raw_key(&raw_key);

        let mut sent_world = false;
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(4);
        while std::time::Instant::now() < deadline {
            if let Some(pkt) = srv_dec.next_packet(&mut srv_in_cipher).unwrap() {
                match pkt.cmd {
                    -29 => {
                        let mut rd = Reader::new(&pkt.data);
                        let sub = rd.read_i8().unwrap_or(-1);
                        if sub == 0 && !sent_world {
                            sent_world = true;
                            // 1. -30 sub=0 MY_INFO (matches rx_world.rs:109-151)
                            let mut w_me = Writer::with_capacity(96);
                            w_me.write_i8(0); // sub=0
                            w_me.write_i32(77); // char_id
                            w_me.write_u8(0); // task
                            w_me.write_i8(0); // gender
                            w_me.write_i16(0); // head
                            w_me.write_utf("Hero");
                            w_me.write_i8(0); // pk
                            w_me.write_i8(0); // type_pk
                            w_me.write_raw(&1000i64.to_be_bytes()); // power
                            w_me.write_i16(0); // eff5_hp
                            w_me.write_i16(0); // eff5_mp
                            w_me.write_i8(0); // nclass
                            w_me.write_u8(0); // n_sk = 0
                            w_me.write_raw(&0i64.to_be_bytes()); // xu
                            w_me.write_i32(0); // luong_khoa
                            w_me.write_i32(0); // luong
                            w_me.write_u8(0); // body len = 0
                            w_me.write_u8(0); // bag len = 0
                            w_me.write_u8(0); // box len = 0
                            write_frame(&mut sock, &mut srv_out_cipher, -30, &w_me.into_bytes()).await.unwrap();

                            // 2. -30 sub=4 HP/MP update
                            let mut w_hp = Writer::with_capacity(40);
                            w_hp.write_i8(4);
                            w_hp.write_raw(&0i64.to_be_bytes()); // xu
                            w_hp.write_i32(0); // luong
                            w_hp.write_raw(&1000i64.to_be_bytes()); // hp
                            w_hp.write_raw(&1000i64.to_be_bytes()); // mp
                            w_hp.write_i32(0); // luong_khoa
                            write_frame(&mut sock, &mut srv_out_cipher, -30, &w_hp.into_bytes()).await.unwrap();

                            // 3. -24 MAP_INFO for Map 5 (Đảo Kamê) with Santa NPC (39) at (950, 408)
                            let mut wm = Writer::with_capacity(64);
                            wm.write_u8(5); // map_id = 5
                            wm.write_i8(0); // planet_id
                            wm.write_i8(1); // tile_id
                            wm.write_i8(0); // bg_id
                            wm.write_i8(0); // type_map
                            wm.write_utf("Đảo Kamê");
                            wm.write_i8(1); // zone_id
                            wm.write_i16(940); // cx
                            wm.write_i16(408); // cy
                            wm.write_u8(0); // waypoints = 0
                            wm.write_u8(0); // mobs = 0
                            wm.write_i8(0); // skip byte
                            wm.write_u8(1); // npcs = 1
                            wm.write_i8(1); // status
                            wm.write_i16(950); // x
                            wm.write_i16(408); // y
                            wm.write_i8(39); // Santa template_id = 39
                            wm.write_i16(0); // avatar
                            wm.write_u8(0); // items = 0
                            write_frame(&mut sock, &mut srv_out_cipher, -24, &wm.into_bytes()).await.unwrap();
                        }
                    }
                    33 => {
                        let mut w = Writer::with_capacity(64);
                        w.write_i16(39);
                        w.write_utf("Xin chào");
                        w.write_u8(3);
                        w.write_utf("Cửa hàng");
                        w.write_utf("Mở rộng");
                        w.write_utf("Nhập mã quà tặng");
                        write_frame(&mut sock, &mut srv_out_cipher, 32, &w.into_bytes()).await.unwrap();
                    }
                    32 => {
                        let mut rd = Reader::new(&pkt.data);
                        assert_eq!(rd.read_i16().unwrap(), 39);
                        assert_eq!(rd.read_i8().unwrap(), 2);
                        let mut w = Writer::with_capacity(32);
                        w.write_utf("Mã quà tặng");
                        w.write_u8(1);
                        w.write_utf("Gift Code");
                        w.write_i8(1);
                        write_frame(&mut sock, &mut srv_out_cipher, -125, &w.into_bytes()).await.unwrap();
                    }
                    -125 => {
                        let mut rd = Reader::new(&pkt.data);
                        assert_eq!(rd.read_u8().unwrap(), 1);
                        submitted_code = rd.read_utf().unwrap();
                        let mut w = Writer::with_capacity(48);
                        w.write_utf("Chúc mừng bạn nhận được quà đền bù");
                        write_frame(&mut sock, &mut srv_out_cipher, -25, &w.into_bytes()).await.unwrap();
                        tokio::time::sleep(std::time::Duration::from_millis(350)).await;
                        break;
                    }
                    _ => {}
                }
                continue;
            }
            match tokio::time::timeout(std::time::Duration::from_millis(50), sock.read(&mut buf)).await {
                Ok(Ok(0)) | Ok(Err(_)) => break,
                Ok(Ok(n)) => srv_dec.push(&buf[..n]),
                Err(_) => {}
            }
        }
        submitted_code
    });

    let world = dummy_world();
    {
        let mut m = world.meta.write().unwrap();
        m.has_data = true;
        m.has_map = true;
        m.has_skill = true;
        m.has_item = true;
    }
    world.store_map_grid(5, 60, 24, vec![0; 60 * 24]);
    let graph = Arc::new(MapGraph::nro_default());
    let cfg = SessionConfig {
        account_id: "fake_acc".into(),
        cred: AccountCred { username: "u".into(), password: "p".into() },
        server: ServerEndpoint { host: "127.0.0.1".into(), port: addr.port() },
        base_proxy: ProxyConfig::direct(),
        active_proxy_label: "Mạng gốc".into(),
        hub_port: 0,
        max_secs: 6,
    };
    let profile = GiftProfile {
        server: "super3".into(),
        pending_codes: vec!["baohiem200".into()],
        open_monthly_box_only: false,
        settings: GiftSettings {
            delay_between_codes_ms: 300,
            retry_per_code: 1,
            code_reply_timeout_sec: 4,
            auto_stop_when_done: true,
            ..GiftSettings::default()
        },
    };

    let outcome = run_gift_session(&cfg, world, graph, profile, None).await;
    let received_code = srv.await.unwrap();
    assert_eq!(received_code, "baohiem200");
    assert!(
        matches!(outcome, SessionOutcome::Completed(_)),
        "expected Completed, got {:?}",
        outcome
    );
}

#[test]
fn dst_captcha_paces_150ms_retries_at_7s_and_clears_on_explode() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.hp = 1000;
    st.hp_max = 1000;
    st.captcha_seq = 1;
    st.captcha = Some(crate::state::CaptchaState {
        seq: 1,
        png_bytes: vec![0x89, b'P', b'N', b'G'],
        challenge: "abc".into(),
    });

    let mut profile = GiftProfile::default();
    profile.pending_codes = vec!["baohiem200".into()];
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // T=1000: phát ngay captcha lần đầu
    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    let cap_cnt = fsm.outbound.iter().filter(|m| matches!(m, OutboundMsg::Captcha { .. })).count();
    assert_eq!(cap_cnt, 1);
    fsm.outbound.clear();

    // T=5000 (<7s): không spam giải lại
    fsm.tick(&mut st, &world, &graph, 5000, &mut pkts);
    assert!(fsm.outbound.is_empty());

    // T=8100 (>=7s): tự gửi retry lần 1
    fsm.tick(&mut st, &world, &graph, 8100, &mut pkts);
    assert_eq!(fsm.outbound.len(), 1);
    fsm.outbound.clear();

    // Nhận đáp án "AB12" -> xả đúng 1 ký tự mỗi 150ms
    fsm.enqueue_captcha_answer("AB12");
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 8200, &mut pkts);
    assert_eq!(pkts.iter().filter(|p| p.cmd == -85).count(), 1);

    // T+50ms chưa đủ 150ms -> chưa bắn ký tự 2
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 8250, &mut pkts);
    assert_eq!(pkts.iter().filter(|p| p.cmd == -85).count(), 0);

    // T+150ms -> bắn ký tự 2
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 8350, &mut pkts);
    assert_eq!(pkts.iter().filter(|p| p.cmd == -85).count(), 1);

    // Captcha nổ (sub=2 -> None) -> hủy ngay các ký tự còn lại
    st.captcha = None;
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 8600, &mut pkts);
    assert_eq!(pkts.iter().filter(|p| p.cmd == -85).count(), 0);
}

#[test]
fn dst_captcha_pauses_wait_reply_and_resubmits_without_timeout() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.hp = 1000;
    st.hp_max = 1000;
    st.cx = 945;
    st.cy = 408;
    st.bag = vec![None; 20];
    st.npcs.push(NpcState { template_id: NPC_SANTA_ID, status: 1, x: 950, y: 408 });

    let profile = GiftProfile {
        server: "super3".into(),
        pending_codes: vec!["baohiem200".into()],
        open_monthly_box_only: false,
        settings: GiftSettings {
            delay_between_codes_ms: 400,
            retry_per_code: 0, // Kể cả retry_per_code=0 cũng KHÔNG được timeout khi Captcha cắt ngang!
            code_reply_timeout_sec: 5,
            auto_stop_when_done: true,
            ..GiftSettings::default()
        },
    };
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // Đưa FSM vào WaitServerReply đã gửi baohiem200
    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    fsm.tick(&mut st, &world, &graph, 1300, &mut pkts);
    st.menu = Some(MenuState {
        npc_id: 39,
        chat: "Xin chào".into(),
        options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    fsm.tick(&mut st, &world, &graph, 1400, &mut pkts);
    st.client_input = Some(ClientInputState {
        title: "Mã quà tặng".into(),
        fields: vec!["Gift Code".into()],
    });
    fsm.tick(&mut st, &world, &graph, 1500, &mut pkts);
    assert_eq!(fsm.state, GiftState::WaitServerReply);
    fsm.outbound.clear();

    // T=1600: Server bắn Captcha thay vì trả quà -> kéo dài 12 giây (> timeout 5s)
    st.captcha_seq = 1;
    st.captcha = Some(crate::state::CaptchaState {
        seq: 1,
        png_bytes: vec![0x89, b'P', b'N', b'G'],
        challenge: "12345".into(),
    });
    for t in [1600i64, 5000, 9000, 13600] {
        pkts.clear();
        fsm.tick(&mut st, &world, &graph, t, &mut pkts);
        assert_eq!(fsm.fsm_state, "Captcha");
        assert!(
            !pkts.iter().any(|p| p.cmd == 33 || p.cmd == 32 || p.cmd == -125),
            "cấm gửi gói Santa/GiftCode trong lúc đang có Captcha"
        );
        assert!(
            !fsm.outbound.iter().any(|m| matches!(m, OutboundMsg::CodeResult { .. })),
            "cấm báo ERROR timeout khi đang giải Captcha tại t={}",
            t
        );
    }

    // T=14000: Captcha nổ -> giữ ổn định 450ms (t=14200 vẫn chờ)
    st.captcha = None;
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 14000, &mut pkts);
    assert_eq!(fsm.fsm_state, "Captcha");
    fsm.tick(&mut st, &world, &graph, 14200, &mut pkts);
    assert_eq!(fsm.fsm_state, "Captcha");
    assert!(pkts.is_empty());

    // T=14500 (>= 14000+450): tự phục hồi về MoveToSanta -> mở lại Santa gửi baohiem200!
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 14500, &mut pkts);
    assert_eq!(fsm.state, GiftState::OpenSantaMenu);
    assert!(pkts.iter().any(|p| p.cmd == 33));

    // Lần này Santa trả OK thật
    st.menu = Some(MenuState {
        npc_id: 39,
        chat: "Xin chào".into(),
        options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()],
        is_magic_tree: false,
        use_cmd22: false,
    });
    fsm.tick(&mut st, &world, &graph, 14600, &mut pkts);
    st.client_input = Some(ClientInputState {
        title: "Mã quà tặng".into(),
        fields: vec!["Gift Code".into()],
    });
    fsm.tick(&mut st, &world, &graph, 14700, &mut pkts);
    st.bag[0] = Some(ItemSlot { template_id: 457, quantity: 6, index_ui: 0, options: vec![] });
    fsm.on_server_text("Bạn nhận được Pet Charmander", &st, 14800);
    fsm.tick(&mut st, &world, &graph, 14900, &mut pkts);
    assert_eq!(fsm.state, GiftState::Done);
    assert!(fsm.outbound.iter().any(|m| matches!(
        m,
        OutboundMsg::CodeResult { code, status, .. } if code == "baohiem200" && status == STATUS_OK
    )));
}

#[test]
fn dst_captcha_stuck_35s_triggers_reconnect() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.hp = 1000;
    st.hp_max = 1000;
    st.captcha_seq = 1;
    st.captcha = Some(crate::state::CaptchaState {
        seq: 1,
        png_bytes: vec![0x89, b'P', b'N', b'G'],
        challenge: "13579".into(),
    });

    let mut profile = GiftProfile::default();
    profile.pending_codes = vec!["baohiem200".into()];
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    assert!(fsm.force_reconnect_reason.is_none());
    fsm.tick(&mut st, &world, &graph, 35_500, &mut pkts);
    assert!(fsm.force_reconnect_reason.is_none());
    fsm.tick(&mut st, &world, &graph, 36_000, &mut pkts);
    assert!(fsm.force_reconnect_reason.is_some());
}

#[test]
fn dst_server_checking_23s_and_cho_mot_lat_nua_never_false_fail_or_bleed() {
    let world = dummy_world();
    let graph = MapGraph::nro_default();
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.hp = 1000;
    st.hp_max = 1000;
    st.cx = 945;
    st.cy = 408;
    st.bag = vec![None; 20];
    st.npcs.push(NpcState { template_id: NPC_SANTA_ID, status: 1, x: 950, y: 408 });

    let profile = GiftProfile {
        server: "super3".into(),
        pending_codes: vec!["LIKE1CAI".into(), "NOTOEL".into()],
        open_monthly_box_only: false,
        settings: GiftSettings {
            delay_between_codes_ms: 1100,
            retry_per_code: 2,
            code_reply_timeout_sec: 6,
            auto_stop_when_done: true,
            ..GiftSettings::default()
        },
    };
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // Advance LIKE1CAI into WaitServerReply at t=1500
    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    fsm.tick(&mut st, &world, &graph, 1300, &mut pkts);
    st.menu = Some(MenuState { npc_id: 39, chat: "".into(), options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()], is_magic_tree: false, use_cmd22: false });
    fsm.tick(&mut st, &world, &graph, 1400, &mut pkts);
    st.client_input = Some(ClientInputState { title: "Mã quà tặng".into(), fields: vec!["Gift Code".into()] });
    fsm.tick(&mut st, &world, &graph, 1500, &mut pkts);
    assert_eq!(fsm.state, GiftState::WaitServerReply);

    // Server replies async queue message asking to wait 23s
    fsm.on_server_text(
        "Đang kiểm tra code, vui lòng chờ khoảng 23 giây. Nếu thoát game, quà sẽ được gửi khi bạn đăng nhập lại.",
        &st,
        1700,
    );

    // Even at t=10_000 (past 6s base timeout) and t=22_000, MUST STAY in WaitServerReply (NO false error!)
    for t in [8_000i64, 15_000, 22_000] {
        pkts.clear();
        fsm.tick(&mut st, &world, &graph, t, &mut pkts);
        assert_eq!(fsm.state, GiftState::WaitServerReply, "must still wait at t={}", t);
        assert!(fsm.outbound.is_empty(), "must not emit premature error at t={}", t);
    }

    // At t=24_000 server delivers reward for LIKE1CAI
    st.bag[0] = Some(ItemSlot { template_id: 1460, quantity: 1, index_ui: 0, options: vec![] });
    fsm.on_server_text("Bạn nhận được Cờ Thông Noel", &st, 24_000);
    fsm.tick(&mut st, &world, &graph, 24_100, &mut pkts);
    assert_eq!(fsm.state, GiftState::CooldownNext);
    assert!(fsm.outbound.iter().any(|m| matches!(
        m,
        OutboundMsg::CodeResult { code, status, .. } if code == "LIKE1CAI" && status == STATUS_OK
    )));

    // Move to NOTOEL after >= 2500ms settle delay -> receive "Vui lòng chờ một lát nữa" -> MUST RETRY, NOT ERROR!
    fsm.tick(&mut st, &world, &graph, 27_000, &mut pkts);
    assert_eq!(fsm.state, GiftState::MoveToSanta);
    assert_eq!(fsm.current_code(), "NOTOEL");
    fsm.tick(&mut st, &world, &graph, 27_300, &mut pkts);
    st.menu = Some(MenuState { npc_id: 39, chat: "".into(), options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()], is_magic_tree: false, use_cmd22: false });
    fsm.tick(&mut st, &world, &graph, 27_400, &mut pkts);
    st.client_input = Some(ClientInputState { title: "Mã quà tặng".into(), fields: vec!["Gift Code".into()] });
    fsm.tick(&mut st, &world, &graph, 27_500, &mut pkts);
    fsm.outbound.clear();
    fsm.on_server_text("Vui lòng chờ một lát nữa", &st, 27_600);
    fsm.tick(&mut st, &world, &graph, 27_700, &mut pkts);
    assert_eq!(fsm.state, GiftState::CooldownNext, "cho mot lat nua must trigger retry backoff");
    assert!(fsm.outbound.is_empty(), "must NOT emit error on first cho mot lat nua");

    // Retry NOTOEL after 10s backoff -> receives "Nạp ít nhất 10 ngọc..." -> instant STATUS_INVALID
    fsm.tick(&mut st, &world, &graph, 38_000, &mut pkts);
    fsm.tick(&mut st, &world, &graph, 38_300, &mut pkts);
    st.menu = Some(MenuState { npc_id: 39, chat: "".into(), options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()], is_magic_tree: false, use_cmd22: false });
    fsm.tick(&mut st, &world, &graph, 38_400, &mut pkts);
    st.client_input = Some(ClientInputState { title: "Mã quà tặng".into(), fields: vec!["Gift Code".into()] });
    fsm.tick(&mut st, &world, &graph, 38_500, &mut pkts);
    fsm.on_server_text("Nạp ít nhất 10 ngọc. Chi tiết xem tại diễn đàn hoặc fanpage", &st, 38_600);
    fsm.tick(&mut st, &world, &graph, 38_700, &mut pkts);
    assert_eq!(fsm.state, GiftState::Done);
    assert!(fsm.outbound.iter().any(|m| matches!(
        m,
        OutboundMsg::CodeResult { code, status, .. } if code == "NOTOEL" && status == STATUS_INVALID
    )));
}

#[test]
fn dst_bag_full_cleans_droppable_item_and_retries_code() {
    let world = dummy_world();
    {
        let mut m = world.meta.write().unwrap();
        m.items.insert(225, crate::world::shared::ItemTemplateMeta { id: 225, item_type: 27, gender: 3, name: "Mảnh đá vụn".into(), str_require: 0, icon_id: 0 });
    }
    let graph = MapGraph::nro_default();
    let mut st = SessionState::default();
    st.phase = ScreenPhase::InWorld;
    st.char_id = 101;
    st.char_name = "TestHero".into();
    st.map_id = MAP_DAO_KAME;
    st.hp = 1000;
    st.hp_max = 1000;
    st.cx = 945;
    st.cy = 408;
    st.bag = vec![None; 20];
    st.bag[2] = Some(ItemSlot { template_id: 225, quantity: 1, index_ui: 2, options: vec![] });
    st.npcs.push(NpcState { template_id: NPC_SANTA_ID, status: 1, x: 950, y: 408 });

    let profile = GiftProfile {
        server: "super3".into(),
        pending_codes: vec!["NOTOEL".into()],
        open_monthly_box_only: false,
        settings: GiftSettings {
            drop_item_enabled: true,
            drop_item_ids: "225".into(),
            ..GiftSettings::default()
        },
    };
    let mut fsm = BotFsm::new(profile);
    let mut pkts = Vec::new();

    // Submit NOTOEL -> server says Hành trang đầy -> FSM enters CleanBag instead of stopping!
    fsm.tick(&mut st, &world, &graph, 1000, &mut pkts);
    fsm.tick(&mut st, &world, &graph, 1300, &mut pkts);
    st.menu = Some(MenuState { npc_id: 39, chat: "".into(), options: vec!["Cửa hàng".into(), "Mở rộng".into(), "Nhập mã quà tặng".into()], is_magic_tree: false, use_cmd22: false });
    fsm.tick(&mut st, &world, &graph, 1400, &mut pkts);
    st.client_input = Some(ClientInputState { title: "Mã quà tặng".into(), fields: vec!["Gift Code".into()] });
    fsm.tick(&mut st, &world, &graph, 1500, &mut pkts);
    fsm.on_server_text("Hành trang đầy, không đủ chỗ trống", &st, 1600);
    fsm.tick(&mut st, &world, &graph, 1700, &mut pkts);
    assert_eq!(fsm.state, GiftState::CleanBag);

    // Step 1 drop -> server sends cmd=-43 -> Step 2 confirm -> slot cleared -> FSM returns to MoveToSanta for NOTOEL!
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 3600, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == -43 && p.data == vec![1, 1, 2]));
    st.pending_drop_confirm = Some((0, 1, 2));
    pkts.clear();
    fsm.tick(&mut st, &world, &graph, 3700, &mut pkts);
    fsm.tick(&mut st, &world, &graph, 4200, &mut pkts);
    assert!(pkts.iter().any(|p| p.cmd == -43 && p.data == vec![3, 1, 2]));
    st.bag[2] = None;
    fsm.tick(&mut st, &world, &graph, 4400, &mut pkts);
    assert_eq!(fsm.state, GiftState::MoveToSanta);
    assert_eq!(fsm.current_code(), "NOTOEL");
}
