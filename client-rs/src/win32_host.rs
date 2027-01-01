//! Smooth 30.3 FPS Win32 GDI DIB host for `nro-client.exe` (`NroClient250_HostClass`):
//! `timeBeginPeriod(1)` + `PeekMessageW(PM_REMOVE)` + `Instant`-paced 33ms fixed step +
//! coalesced pointer + direct `present_hwnd` + `MsgWaitForMultipleObjectsEx(QS_ALLINPUT)`.
//! Hotkeys: `F2` ẩn/hiện HUD bot, `F3` tạm dừng/chạy auto để chơi tay, `F4` đổi Eco/Blackout.

use std::cell::RefCell;
use std::time::Instant;

use crate::app::{ClientApp, WindowCommand};
use crate::win32_ffi::*;

struct HostState {
    app: ClientApp,
    quit_requested: bool,
    smoke_paint_done: bool,
    mouse_down: bool,
    mouse_x: i32,
    mouse_y: i32,
    pointer_dirty: bool,
    surrogate_high: Option<u16>,
}

thread_local! {
    static HOST_STATE: RefCell<Option<HostState>> = const { RefCell::new(None) };
}

fn with_host<R>(f: impl FnOnce(&mut HostState) -> R) -> Option<R> {
    HOST_STATE.with(|cell| {
        cell.try_borrow_mut()
            .ok()
            .and_then(|mut g| g.as_mut().map(f))
    })
}

#[cfg(windows)]
unsafe fn apply_window_commands(hwnd: isize, cmds: &[WindowCommand]) {
    for cmd in cmds {
        match *cmd {
            WindowCommand::Show => {
                ShowWindow(hwnd, SW_SHOW);
                with_host(|st| st.app.set_visible(true));
            }
            WindowCommand::Hide => {
                ShowWindow(hwnd, SW_HIDE);
                with_host(|st| st.app.set_visible(false));
            }
            WindowCommand::Resize(w, h) => {
                let mut rc = RECT {
                    left: 0,
                    top: 0,
                    right: w.clamp(160, 2560),
                    bottom: h.clamp(120, 1440),
                };
                AdjustWindowRect(&mut rc, WS_OVERLAPPEDWINDOW, 0);
                SetWindowPos(
                    hwnd,
                    0,
                    0,
                    0,
                    rc.right - rc.left,
                    rc.bottom - rc.top,
                    SWP_NOMOVE | SWP_NOZORDER,
                );
            }
            WindowCommand::Quit => {
                with_host(|st| st.quit_requested = true);
                DestroyWindow(hwnd);
            }
        }
    }
}

#[cfg(windows)]
unsafe fn pump_messages() -> bool {
    let mut m = MSG::default();
    while PeekMessageW(&mut m, 0, 0, 0, PM_REMOVE) != 0 {
        if m.message == WM_QUIT {
            return false;
        }
        TranslateMessage(&m);
        DispatchMessageW(&m);
    }
    true
}

#[cfg(windows)]
unsafe extern "system" fn client_wnd_proc(
    hwnd: isize,
    msg: u32,
    wparam: usize,
    lparam: isize,
) -> isize {
    match msg {
        WM_ERASEBKGND => return 1,
        WM_SIZE => {
            if wparam == SIZE_MINIMIZED {
                with_host(|st| st.app.set_visible(false));
            } else {
                let cw = (lparam & 0xFFFF) as i16 as i32;
                let ch = ((lparam >> 16) & 0xFFFF) as i16 as i32;
                with_host(|st| {
                    if cw > 0 && ch > 0 {
                        st.app.set_client_size(cw, ch);
                    }
                    if !st.app.start_hidden {
                        st.app.set_visible(true);
                    }
                    if st.app.presenter.is_ready() {
                        st.app.present_to_hwnd(hwnd);
                    }
                });
            }
            return 0;
        }
        WM_PAINT => {
            let mut ps: PAINTSTRUCT = std::mem::zeroed();
            let hdc = BeginPaint(hwnd, &mut ps);
            if hdc != 0 {
                let mut rc = RECT::default();
                GetClientRect(hwnd, &mut rc);
                let cw = (rc.right - rc.left).max(1);
                let ch = (rc.bottom - rc.top).max(1);
                with_host(|st| {
                    if st.app.presenter.is_ready() && st.app.present_to_hdc(hdc, cw, ch) {
                        st.smoke_paint_done = true;
                    }
                });
            }
            EndPaint(hwnd, &ps);
            return 0;
        }
        WM_LBUTTONDOWN => {
            let mx = (lparam & 0xFFFF) as i16 as i32;
            let my = ((lparam >> 16) & 0xFFFF) as i16 as i32;
            SetCapture(hwnd);
            with_host(|st| {
                st.mouse_down = true;
                st.mouse_x = mx;
                st.mouse_y = my;
                st.pointer_dirty = true;
                st.app.handle_pointer_pressed(mx, my);
            });
            return 0;
        }
        WM_LBUTTONUP => {
            let mx = (lparam & 0xFFFF) as i16 as i32;
            let my = ((lparam >> 16) & 0xFFFF) as i16 as i32;
            ReleaseCapture();
            with_host(|st| {
                st.mouse_down = false;
                st.mouse_x = mx;
                st.mouse_y = my;
                st.pointer_dirty = true;
                st.app.handle_pointer_released(mx, my);
            });
            return 0;
        }
        WM_MOUSEMOVE => {
            let mx = (lparam & 0xFFFF) as i16 as i32;
            let my = ((lparam >> 16) & 0xFFFF) as i16 as i32;
            let btn_down = (wparam & MK_LBUTTON) != 0;
            with_host(|st| {
                if mx != st.mouse_x || my != st.mouse_y || btn_down != st.mouse_down {
                    st.mouse_x = mx;
                    st.mouse_y = my;
                    st.mouse_down = st.mouse_down || btn_down;
                    st.pointer_dirty = true;
                }
            });
            return 0;
        }
        WM_MOUSEWHEEL => {
            let delta = ((wparam >> 16) & 0xFFFF) as i16 as i32;
            with_host(|st| st.app.handle_mouse_wheel(delta));
            return 0;
        }
        WM_KEYDOWN | WM_SYSKEYDOWN => {
            let vk = wparam as u32;
            let is_repeat = (lparam & 0x4000_0000) != 0;
            if !is_repeat {
                if vk == VK_F2 {
                    with_host(|st| st.app.toggle_hud());
                    return 0;
                }
                if vk == VK_F3 {
                    with_host(|st| st.app.toggle_pause());
                    return 0;
                }
                if vk == VK_F4 {
                    with_host(|st| st.app.cycle_eco());
                    return 0;
                }
            }
            let shift = (GetKeyState(VK_SHIFT) as u16 & 0x8000) != 0;
            with_host(|st| st.app.handle_key_down(vk, is_repeat, shift));
            return 0;
        }
        WM_KEYUP | WM_SYSKEYUP => {
            let vk = wparam as u32;
            with_host(|st| st.app.handle_key_up(vk));
            return 0;
        }
        WM_KILLFOCUS => {
            with_host(|st| {
                st.mouse_down = false;
                st.pointer_dirty = false;
                st.app.clear_held_keys();
            });
            return 0;
        }
        WM_CHAR => {
            let code = (wparam & 0xFFFF) as u16;
            with_host(|st| {
                if (0xD800..=0xDBFF).contains(&code) {
                    st.surrogate_high = Some(code);
                } else if (0xDC00..=0xDFFF).contains(&code) {
                    if let Some(hi) = st.surrogate_high.take() {
                        let cp = 0x10000 + (((hi as u32 - 0xD800) << 10) | (code as u32 - 0xDC00));
                        if let Some(ch) = char::from_u32(cp) {
                            st.app.handle_char(ch);
                        }
                    }
                } else {
                    st.surrogate_high = None;
                    if let Some(ch) = char::from_u32(code as u32) {
                        st.app.handle_char(ch);
                    }
                }
            });
            return 0;
        }
        WM_CLOSE => {
            with_host(|st| st.quit_requested = true);
            DestroyWindow(hwnd);
            return 0;
        }
        WM_DESTROY => {
            with_host(|st| {
                st.quit_requested = true;
                st.app.shutdown();
            });
            PostQuitMessage(0);
            return 0;
        }
        _ => {}
    }
    DefWindowProcW(hwnd, msg, wparam, lparam)
}

pub fn run_win32_window(app: ClientApp, smoke_exit_ms: Option<u64>) -> Result<bool, String> {
    #[cfg(windows)]
    unsafe {
        let _timer_guard = TimerPeriodGuard::enter();
        let h_inst = GetModuleHandleW(std::ptr::null());
        let cls = to_wide_null("NroClient250_HostClass");
        let title_w = to_wide_null(&app.window_title);

        let h_icon = {
            let ic = LoadIconW(h_inst, 1usize as *const u16);
            if ic != 0 { ic } else { LoadIconW(0, IDI_APPLICATION as *const u16) }
        };
        let h_cursor = LoadCursorW(0, IDC_ARROW as *const u16);
        let start_hidden = app.start_hidden || smoke_exit_ms.is_some();
        let w = app.client_w;
        let h = app.client_h;

        HOST_STATE.with(|cell| {
            *cell.borrow_mut() = Some(HostState {
                app,
                quit_requested: false,
                smoke_paint_done: false,
                mouse_down: false,
                mouse_x: 0,
                mouse_y: 0,
                pointer_dirty: false,
                surrogate_high: None,
            });
        });

        let compact_titlebar = w < 280;
        let wc = WNDCLASSEXW {
            cb_size: std::mem::size_of::<WNDCLASSEXW>() as u32,
            style: 0x0023,
            lpfn_wnd_proc: Some(client_wnd_proc),
            cb_cls_extra: 0,
            cb_wnd_extra: 0,
            h_instance: h_inst,
            h_icon,
            h_cursor,
            hbr_background: 0,
            lpsz_menu_name: std::ptr::null(),
            lpsz_class_name: cls.as_ptr(),
            h_icon_sm: if compact_titlebar { 0 } else { h_icon },
        };
        RegisterClassExW(&wc);

        let mut rc = RECT {
            left: 0,
            top: 0,
            right: w.clamp(160, 2560),
            bottom: h.clamp(120, 1440),
        };
        AdjustWindowRect(&mut rc, WS_OVERLAPPEDWINDOW, 0);
        let win_w = rc.right - rc.left;
        let win_h = rc.bottom - rc.top;
        let pos_x = ((GetSystemMetrics(0) - win_w) / 2).max(0);
        let pos_y = ((GetSystemMetrics(1) - win_h) / 2).max(0);

        let ex_style = if compact_titlebar { 0x0000_0001u32 /* WS_EX_DLGMODALFRAME: free ~26px titlebar for STT */ } else { 0 };
        let hwnd = CreateWindowExW(
            ex_style,
            cls.as_ptr(),
            title_w.as_ptr(),
            WS_OVERLAPPEDWINDOW,
            pos_x,
            pos_y,
            win_w,
            win_h,
            0,
            0,
            h_inst,
            std::ptr::null(),
        );
        if hwnd == 0 {
            HOST_STATE.with(|cell| {
                if let Some(mut st) = cell.borrow_mut().take() {
                    st.app.shutdown();
                }
            });
            return Err("CreateWindowExW returned null HWND".to_string());
        }

        ShowWindow(hwnd, if start_hidden { SW_HIDE } else { SW_SHOW });
        if smoke_exit_ms.is_some() {
            with_host(|st| {
                st.app.set_visible(false);
                st.app.step_and_render();
                let dc = st.app.presenter.mem_dc();
                if dc != 0 && st.app.present_to_hdc(dc, st.app.client_w + 16, st.app.client_h + 16) {
                    st.smoke_paint_done = true;
                }
            });
        }
        UpdateWindow(hwnd);

        let perf_log = std::env::var("NRO_PERF_LOG").ok().as_deref() == Some("1");
        let clock = Instant::now();
        let mut next_tick_ms: u64 = 0;
        let mut perf_frames: u32 = 0;
        let mut perf_window_start = Instant::now();
        let mut sum_upd = 0.0f64;
        let mut sum_paint = 0.0f64;
        let mut sum_dib = 0.0f64;
        let mut sum_present = 0.0f64;

        loop {
            if !pump_messages() {
                break;
            }
            let (quit, visible, tick_ms, smoke_done) = HOST_STATE.with(|cell| {
                cell.borrow()
                    .as_ref()
                    .map(|st| (st.quit_requested, st.app.visible, st.app.target_tick_ms(), st.smoke_paint_done))
                    .unwrap_or((true, false, 33, false))
            });
            if quit {
                break;
            }
            let now_ms = clock.elapsed().as_millis() as u64;
            if let Some(limit) = smoke_exit_ms {
                if now_ms >= limit && smoke_done {
                    DestroyWindow(hwnd);
                    let _ = pump_messages();
                    break;
                }
            }
            if now_ms < next_tick_ms {
                let wait_ms = (next_tick_ms - now_ms).min(50) as u32;
                if wait_ms > 0 {
                    MsgWaitForMultipleObjectsEx(0, std::ptr::null(), wait_ms, QS_ALLINPUT, 0);
                }
                continue;
            }
            if next_tick_ms == 0 || now_ms.saturating_sub(next_tick_ms) > 100 {
                next_tick_ms = now_ms;
            }

            let max_steps: u32 = if visible { 3 } else { 2 };
            let mut steps: u32 = 0;
            let upd_t0 = Instant::now();
            while next_tick_ms <= now_ms && steps < max_steps {
                let (cmds, should_stop) = with_host(|st| {
                    if st.quit_requested {
                        return (Vec::new(), true);
                    }
                    if st.pointer_dirty {
                        st.pointer_dirty = false;
                        st.app.handle_pointer_moved(st.mouse_x, st.mouse_y, st.mouse_down);
                    }
                    let c = st.app.step_logic();
                    (c, st.quit_requested)
                })
                .unwrap_or((Vec::new(), true));
                if !cmds.is_empty() {
                    apply_window_commands(hwnd, &cmds);
                }
                if should_stop {
                    break;
                }
                next_tick_ms = next_tick_ms.saturating_add(tick_ms);
                steps += 1;
            }
            let upd_ms = upd_t0.elapsed().as_secs_f64() * 1000.0;

            if visible {
                let (paint_ms, dib_ms, present_ms) = with_host(|st| {
                    if st.quit_requested || !st.app.visible {
                        return (0.0, 0.0, 0.0);
                    }
                    let (pm, dm) = st.app.render_and_copy();
                    let pt0 = Instant::now();
                    if st.app.present_to_hwnd(hwnd) {
                        st.smoke_paint_done = true;
                    }
                    (pm, dm, pt0.elapsed().as_secs_f64() * 1000.0)
                })
                .unwrap_or((0.0, 0.0, 0.0));

                perf_frames += 1;
                sum_upd += upd_ms;
                sum_paint += paint_ms;
                sum_dib += dib_ms;
                sum_present += present_ms;
                let elapsed = perf_window_start.elapsed().as_secs_f64();
                if elapsed >= 1.0 {
                    let fps = ((perf_frames as f64) / elapsed).round().clamp(1.0, 120.0) as u32;
                    with_host(|st| st.app.set_measured_fps(fps));
                    if perf_log {
                        let n = perf_frames.max(1) as f64;
                        println!(
                            "[CLIENT_PERF] fps={} upd={:.2}ms paint={:.2}ms dib={:.2}ms present={:.2}ms total={:.2}ms",
                            fps,
                            sum_upd / n,
                            sum_paint / n,
                            sum_dib / n,
                            sum_present / n,
                            (sum_upd + sum_paint + sum_dib + sum_present) / n
                        );
                    }
                    perf_frames = 0;
                    perf_window_start = Instant::now();
                    sum_upd = 0.0;
                    sum_paint = 0.0;
                    sum_dib = 0.0;
                    sum_present = 0.0;
                }
            }
        }

        let painted = HOST_STATE.with(|cell| {
            let mut guard = cell.borrow_mut();
            let ok = guard.as_ref().map(|s| s.smoke_paint_done).unwrap_or(false);
            *guard = None;
            ok
        });
        Ok(painted)
    }

    #[cfg(not(windows))]
    {
        let _ = (app, smoke_exit_ms);
        Err("Win32 host window is only supported on Windows".to_string())
    }
}
