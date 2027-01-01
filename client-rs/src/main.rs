#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

//! `nro-client.exe`: 100% Pure Rust Full NRO v250 Interactive Client (`nro-game` 1-to-1 `src lite`)
//! ported from Up Zin, integrated directly with SSOT `nro-swarm` Auto GiftCode Bot + QLTK Hub IPC.
//! Zero .NET, zero Unity, pure Win32 GDI DIB 30.3 FPS, Win Server 2012 R2 -> Win 11.

mod app;
mod gift_bridge;
mod hub_bridge;
mod hud;
mod rms_cache;
mod win32_ffi;
mod win32_host;

use std::env;

use app::{run_selftest, ClientApp, ClientCliOptions};
use win32_host::run_win32_window;

#[cfg(windows)]
#[link(name = "kernel32")]
extern "system" {
    fn AttachConsole(dw_process_id: u32) -> i32;
}

#[cfg(windows)]
fn attach_parent_console_if_cli(args: &[String]) {
    let want_console = args.iter().any(|a| {
        matches!(
            a.as_str(),
            "--help" | "-h" | "--selftest" | "--smoke-window-ms"
        )
    }) || env::var("NRO_PERF_LOG").ok().as_deref() == Some("1");
    if want_console {
        unsafe {
            let _ = AttachConsole(0xFFFF_FFFF);
        }
    }
}

fn main() {
    cs_rt::install_silent_try_panic_hook();
    let args: Vec<String> = env::args().collect();
    #[cfg(windows)]
    attach_parent_console_if_cli(&args);

    if args.iter().any(|a| a == "--help" || a == "-h") {
        println!("nro-client v1.1.0 (MOD X · H TEAM — Pure Rust NRO v250 Client + Auto Nhập Code)");
        println!("  --stdin-launch          Read secret launch JSON config from STDIN");
        println!("  --server <id>           Select server (sv1..sv15, super1..super3)");
        println!("  --host <ip> --port <p>  Custom server endpoint");
        println!("  --assets <dir>          Path to game\\assets");
        println!("  --width <px> --height <px>  Window client size (default 540x360)");
        println!("  --zoom <1..4>           Override zoom (auto 1 for <720x480, else 2)");
        println!("  --eco <mode>            full | grid | lite | blackout");
        println!("  --hub-port <port>       QLTK Hub TCP port on 127.0.0.1");
        println!("  --selftest              Run offline 1-to-1 client render self-test");
        println!("  --smoke-window-ms <ms>  Verify Win32 DIB paint window for <ms>");
        return;
    }

    let opts = ClientCliOptions::parse(&args);

    if opts.selftest {
        match run_selftest(&opts) {
            Ok(msg) => println!("{}", msg),
            Err(err) => {
                eprintln!("NRO_CLIENT_SELFTEST: FAIL - {}", err);
                std::process::exit(1);
            }
        }
        if opts.smoke_window_ms.is_none() {
            return;
        }
    }

    let connect_io = opts.smoke_window_ms.is_none();
    let app = match ClientApp::new(&opts, connect_io) {
        Ok(a) => a,
        Err(err) => {
            eprintln!("nro-client boot error: {}", err);
            std::process::exit(1);
        }
    };
    match run_win32_window(app, opts.smoke_window_ms) {
        Ok(painted) => {
            if let Some(ms) = opts.smoke_window_ms {
                if !painted {
                    eprintln!("NRO_CLIENT_SMOKE_WINDOW: FAIL (no DIB blit occurred)");
                    std::process::exit(1);
                }
                println!("NRO_CLIENT_SMOKE_WINDOW: PASS ({}ms)", ms);
            }
        }
        Err(err) => {
            eprintln!("nro-client error: {}", err);
            std::process::exit(1);
        }
    }
}
