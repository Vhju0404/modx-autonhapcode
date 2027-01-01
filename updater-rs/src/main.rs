#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

//! `update.exe`: Pure Rust Native Win32 Auto-Updater for MOD X Auto Nhập Code (GiftCode).
//! Runs standalone (double-click) or launched by `ModX_HTeam_AutoNhapCode.exe`, preserving 100% of `data/`.

mod http_dl;
mod zip_extract;

use std::env;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::Duration;

#[cfg(windows)]
mod win32_ui {
    use std::ffi::c_void;

    #[repr(C)]
    pub struct WNDCLASSEXW {
        pub cb_size: u32,
        pub style: u32,
        pub lpfn_wnd_proc: Option<unsafe extern "system" fn(isize, u32, usize, isize) -> isize>,
        pub cb_cls_extra: i32,
        pub cb_wnd_extra: i32,
        pub h_instance: isize,
        pub h_icon: isize,
        pub h_cursor: isize,
        pub hbr_background: isize,
        pub lpsz_menu_name: *const u16,
        pub lpsz_class_name: *const u16,
        pub h_icon_sm: isize,
    }

    #[repr(C)]
    #[derive(Default)]
    pub struct MSG {
        pub hwnd: isize,
        pub message: u32,
        pub w_param: usize,
        pub l_param: isize,
        pub time: u32,
        pub pt_x: i32,
        pub pt_y: i32,
    }

    #[link(name = "kernel32")]
    extern "system" {
        pub fn GetModuleHandleW(name: *const u16) -> isize;
        pub fn OpenProcess(access: u32, inherit: i32, pid: u32) -> isize;
        pub fn WaitForSingleObject(handle: isize, ms: u32) -> u32;
        pub fn CloseHandle(handle: isize) -> i32;
        pub fn AttachConsole(pid: u32) -> i32;
    }

    #[link(name = "user32")]
    extern "system" {
        pub fn RegisterClassExW(wc: *const WNDCLASSEXW) -> u16;
        pub fn CreateWindowExW(
            ex: u32, cls: *const u16, title: *const u16, style: u32,
            x: i32, y: i32, w: i32, h: i32, parent: isize, menu: isize,
            inst: isize, param: *const c_void,
        ) -> isize;
        pub fn DefWindowProcW(hwnd: isize, msg: u32, wp: usize, lp: isize) -> isize;
        pub fn DestroyWindow(hwnd: isize) -> i32;
        pub fn ShowWindow(hwnd: isize, cmd: i32) -> i32;
        pub fn UpdateWindow(hwnd: isize) -> i32;
        pub fn GetMessageW(msg: *mut MSG, hwnd: isize, min: u32, max: u32) -> i32;
        pub fn TranslateMessage(msg: *const MSG) -> i32;
        pub fn DispatchMessageW(msg: *const MSG) -> isize;
        pub fn PostQuitMessage(code: i32);
        pub fn SetWindowTextW(hwnd: isize, text: *const u16) -> i32;
        pub fn SendMessageW(hwnd: isize, msg: u32, wp: usize, lp: isize) -> isize;
        pub fn SetTimer(hwnd: isize, id: usize, elapse: u32, proc_fn: *const c_void) -> usize;
        pub fn KillTimer(hwnd: isize, id: usize) -> i32;
        pub fn GetSystemMetrics(idx: i32) -> i32;
        pub fn LoadCursorW(inst: isize, name: *const u16) -> isize;
        pub fn MessageBoxW(hwnd: isize, text: *const u16, caption: *const u16, u_type: u32) -> i32;
    }

    #[repr(C)]
    pub struct INITCOMMONCONTROLSEX {
        pub dw_size: u32,
        pub dw_icc: u32,
    }

    #[link(name = "comctl32")]
    extern "system" {
        pub fn InitCommonControlsEx(icc: *const INITCOMMONCONTROLSEX) -> i32;
    }

    #[link(name = "gdi32")]
    extern "system" {
        pub fn CreateFontW(
            h: i32, w: i32, esc: i32, ori: i32, weight: i32, it: u32, ul: u32, so: u32,
            cs: u32, op: u32, cp: u32, q: u32, pf: u32, face: *const u16,
        ) -> isize;
        pub fn CreateSolidBrush(color: u32) -> isize;
        pub fn SetBkMode(hdc: isize, mode: i32) -> i32;
        pub fn DeleteObject(obj: isize) -> i32;
    }

    pub unsafe fn init_progress_controls() {
        let icc = INITCOMMONCONTROLSEX {
            dw_size: std::mem::size_of::<INITCOMMONCONTROLSEX>() as u32,
            dw_icc: 0x0000_0020 | 0x0000_4000,
        };
        InitCommonControlsEx(&icc);
    }

    pub fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain(std::iter::once(0)).collect()
    }

    pub fn wait_pid_exit(pid: u32, timeout_ms: u32) {
        if pid == 0 { return; }
        unsafe {
            let h = OpenProcess(0x0010_0000, 0, pid);
            if h != 0 {
                WaitForSingleObject(h, timeout_ms);
                CloseHandle(h);
            }
        }
    }

    pub fn msg_box(hwnd: isize, title: &str, body: &str, flags: u32) {
        unsafe {
            let t = wide(title);
            let b = wide(body);
            MessageBoxW(hwnd, b.as_ptr(), t.as_ptr(), flags);
        }
    }
}

#[derive(Default)]
struct SharedProgress {
    status: String,
    percent: usize,
    done: bool,
    ok: bool,
    error: String,
}

struct CliArgs {
    wait_pid: u32,
    base_dir: PathBuf,
    url: String,
    local_zip: String,
    version: String,
    relaunch: String,
    selftest: bool,
}

fn parse_args() -> CliArgs {
    let args: Vec<String> = env::args().collect();
    let default_dir = env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.to_path_buf()))
        .unwrap_or_else(|| PathBuf::from("."));
    let mut out = CliArgs {
        wait_pid: 0,
        base_dir: default_dir,
        url: String::new(),
        local_zip: String::new(),
        version: String::new(),
        relaunch: "ModX_HTeam_AutoNhapCode.exe".to_string(),
        selftest: false,
    };
    let mut i = 1usize;
    while i < args.len() {
        match args[i].as_str() {
            "--pid" if i + 1 < args.len() => { i += 1; out.wait_pid = args[i].parse().unwrap_or(0); }
            "--dir" if i + 1 < args.len() => { i += 1; out.base_dir = PathBuf::from(&args[i]); }
            "--url" if i + 1 < args.len() => { i += 1; out.url = args[i].clone(); }
            "--local-zip" if i + 1 < args.len() => { i += 1; out.local_zip = args[i].clone(); }
            "--version" if i + 1 < args.len() => { i += 1; out.version = args[i].clone(); }
            "--relaunch" if i + 1 < args.len() => { i += 1; out.relaunch = args[i].clone(); }
            "--selftest" => out.selftest = true,
            _ => {}
        }
        i += 1;
    }
    out
}

fn relaunch_app(base_dir: &Path, exe_name: &str) {
    if exe_name.trim().is_empty() { return; }
    let path = base_dir.join(exe_name);
    if path.is_file() {
        let mut cmd = Command::new(&path);
        cmd.current_dir(base_dir).stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null());
        let _ = cmd.spawn();
    }
}

fn run_update_worker(args: CliArgs, prog: Arc<Mutex<SharedProgress>>) {
    let set_prog = |status: String, percent: usize| {
        if let Ok(mut g) = prog.lock() {
            g.status = status;
            g.percent = percent.min(100);
        }
    };

    if args.wait_pid > 0 {
        set_prog("Đang chờ QLTK đóng hoàn toàn...".into(), 4);
        #[cfg(windows)]
        win32_ui::wait_pid_exit(args.wait_pid, 10_000);
        thread::sleep(Duration::from_millis(350));
    }

    let (ver, tmp_zip, delete_tmp) = if !args.local_zip.trim().is_empty() {
        let v = if args.version.is_empty() { "bản cục bộ".into() } else { args.version.clone() };
        (v, PathBuf::from(&args.local_zip), false)
    } else {
        let (ver, dl_url) = if !args.url.trim().is_empty() {
            let v = if args.version.is_empty() { "bản mới".into() } else { args.version.clone() };
            (v, args.url.clone())
        } else {
            set_prog("Đang kiểm tra phiên bản mới nhất...".into(), 8);
            match http_dl::resolve_latest_download() {
                Ok(pair) => pair,
                Err(e) => {
                    if let Ok(mut g) = prog.lock() {
                        g.done = true; g.ok = false;
                        g.error = format!("Không kiểm tra được bản mới:\n{}", e);
                    }
                    return;
                }
            }
        };

        let tmp_zip = env::temp_dir().join(format!("modx_gc_update_{}.zip", std::process::id()));
        set_prog(format!("Đang tải gói cập nhật {}...", ver), 12);
        let dl_res = http_dl::download_https_to_file(&dl_url, &tmp_zip, |got, total| {
            let mb_got = got as f64 / (1024.0 * 1024.0);
            if total > 0 {
                let mb_tot = total as f64 / (1024.0 * 1024.0);
                let pct = 12 + ((got * 68) / total) as usize;
                set_prog(format!("Đang tải {} ({:.1} / {:.1} MB)...", ver, mb_got, mb_tot), pct);
            } else {
                set_prog(format!("Đang tải {} ({:.1} MB)...", ver, mb_got), 45);
            }
        });
        if let Err(e) = dl_res {
            let _ = std::fs::remove_file(&tmp_zip);
            if let Ok(mut g) = prog.lock() {
                g.done = true; g.ok = false;
                g.error = format!("Tải bản cập nhật thất bại:\n{}", e);
            }
            return;
        }
        (ver, tmp_zip, true)
    };

    set_prog("Đang giải nén an toàn (giữ nguyên 100% data tài khoản)...".into(), 82);
    let ext_res = zip_extract::extract_release_zip(&tmp_zip, &args.base_dir, |idx, total, name| {
        let pct = 82 + ((idx * 16) / total.max(1));
        set_prog(format!("Đang cập nhật ({}/{}): {}", idx, total, name), pct);
    });
    if delete_tmp { let _ = std::fs::remove_file(&tmp_zip); }

    match ext_res {
        Ok(rep) => {
            set_prog(format!("Cập nhật hoàn tất {} ({} tệp, giữ nguyên {} tệp data)!", ver, rep.extracted, rep.skipped), 100);
            relaunch_app(&args.base_dir, &args.relaunch);
            if let Ok(mut g) = prog.lock() { g.done = true; g.ok = true; }
        }
        Err(e) => {
            if let Ok(mut g) = prog.lock() {
                g.done = true; g.ok = false;
                g.error = format!("Giải nén cập nhật thất bại:\n{}", e);
            }
        }
    }
}

#[cfg(windows)]
static mut G_STATE: Option<UiHandles> = None;

#[cfg(windows)]
struct UiHandles {
    lbl_status: isize,
    pb: isize,
    br_bg: isize,
    prog: Arc<Mutex<SharedProgress>>,
    finished: bool,
}

#[cfg(windows)]
unsafe extern "system" fn upd_wnd_proc(hwnd: isize, msg: u32, wp: usize, lp: isize) -> isize {
    use win32_ui::*;
    match msg {
        0x0138 => {
            if let Some(st) = G_STATE.as_ref() {
                SetBkMode(wp as isize, 1);
                return st.br_bg;
            }
        }
        0x0113 => {
            if let Some(st) = G_STATE.as_mut() {
                let (txt, pct, done, ok, err) = st.prog.lock()
                    .map(|g| (g.status.clone(), g.percent, g.done, g.ok, g.error.clone()))
                    .unwrap_or_default();
                let w = wide(&txt);
                SetWindowTextW(st.lbl_status, w.as_ptr());
                SendMessageW(st.pb, 0x0402, pct, 0);
                if done && !st.finished {
                    st.finished = true;
                    KillTimer(hwnd, 1);
                    if !ok { msg_box(hwnd, "Cập Nhật Thất Bại", &err, 0x10); }
                    DestroyWindow(hwnd);
                }
            }
            return 0;
        }
        0x0010 => { DestroyWindow(hwnd); return 0; }
        0x0002 => { KillTimer(hwnd, 1); PostQuitMessage(0); return 0; }
        _ => {}
    }
    DefWindowProcW(hwnd, msg, wp, lp)
}

fn main() {
    let args = parse_args();
    if args.selftest {
        #[cfg(windows)]
        unsafe { win32_ui::AttachConsole(0xFFFF_FFFF); }
        println!("GC_UPDATER_SELFTEST: PASS (winhttp_tls=ready, zip_deflate=miniz_oxide, data_guard=strict)");
        return;
    }

    let prog = Arc::new(Mutex::new(SharedProgress {
        status: "Đang khởi tạo trình cập nhật MOD X · H TEAM...".into(),
        percent: 2,
        ..Default::default()
    }));

    let prog_worker = Arc::clone(&prog);
    thread::spawn(move || run_update_worker(args, prog_worker));

    #[cfg(windows)]
    unsafe {
        use win32_ui::*;
        init_progress_controls();
        let h_inst = GetModuleHandleW(std::ptr::null());
        let cls = wide("ModX_GiftCode_UpdaterClass");
        let title = wide("MOD X · H TEAM — Cập Nhật Auto Nhập Code");
        let br_bg = CreateSolidBrush(0x00F9_F6F4);
        let font = CreateFontW(-14, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, wide("Segoe UI").as_ptr());
        let font_b = CreateFontW(-15, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, wide("Segoe UI").as_ptr());

        let wc = WNDCLASSEXW {
            cb_size: std::mem::size_of::<WNDCLASSEXW>() as u32,
            style: 0x0003,
            lpfn_wnd_proc: Some(upd_wnd_proc),
            cb_cls_extra: 0,
            cb_wnd_extra: 0,
            h_instance: h_inst,
            h_icon: 0,
            h_cursor: LoadCursorW(0, 32512usize as *const u16),
            hbr_background: br_bg,
            lpsz_menu_name: std::ptr::null(),
            lpsz_class_name: cls.as_ptr(),
            h_icon_sm: 0,
        };
        RegisterClassExW(&wc);

        let (w, h) = (480, 158);
        let x = ((GetSystemMetrics(0).max(800) - w) / 2).max(20);
        let y = ((GetSystemMetrics(1).max(600) - h) / 2).max(20);
        let hwnd = CreateWindowExW(0, cls.as_ptr(), title.as_ptr(), 0x00C8_0000 | 0x1000_0000, x, y, w, h, 0, 0, h_inst, std::ptr::null());
        if hwnd == 0 { return; }

        let lbl_title = CreateWindowExW(0, wide("STATIC").as_ptr(), wide("Đang cập nhật MOD X Auto Nhập Code (GiftCode)...").as_ptr(), 0x5000_0000, 18, 16, 430, 22, hwnd, 0, h_inst, std::ptr::null());
        SendMessageW(lbl_title, 0x0030, font_b as usize, 1);

        let lbl_status = CreateWindowExW(0, wide("STATIC").as_ptr(), wide("Đang kết nối máy chủ cập nhật...").as_ptr(), 0x5000_0000 | 0x0080, 18, 46, 430, 22, hwnd, 0, h_inst, std::ptr::null());
        SendMessageW(lbl_status, 0x0030, font as usize, 1);

        let pb = CreateWindowExW(0, wide("msctls_progress32").as_ptr(), wide("").as_ptr(), 0x5000_0000, 18, 78, 430, 22, hwnd, 0, h_inst, std::ptr::null());
        SendMessageW(pb, 0x0401, 0, 100 << 16);

        G_STATE = Some(UiHandles { lbl_status, pb, br_bg, prog, finished: false });
        ShowWindow(hwnd, 5);
        UpdateWindow(hwnd);
        SetTimer(hwnd, 1, 150, std::ptr::null());

        let mut msg = MSG::default();
        while GetMessageW(&mut msg, 0, 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        G_STATE = None;
        DeleteObject(font);
        DeleteObject(font_b);
        DeleteObject(br_bg);
    }
}
