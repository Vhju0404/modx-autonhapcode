//! Pure-std background TCP NDJSON bridge connecting `nro-client.exe` to QLTK Hub
//! (`127.0.0.1:<hub_port>`), reusing 100% SSOT serialization from `nro_swarm::ipc`.

use std::io::{BufRead, BufReader, Write};
use std::net::{Shutdown, SocketAddr, TcpStream};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc;
use std::sync::{Arc, Condvar, Mutex};
use std::time::{Duration, Instant};

use nro_swarm::bot::fsm::BotFsm;
use nro_swarm::ipc::{
    build_event_json, build_hello_json, build_outbound_json, build_telemetry_json,
    parse_server_cmd_line, HubCommand,
};
use nro_swarm::state::SessionState;

pub struct ClientHubBridge {
    account_id: String,
    username: String,
    out_tx: mpsc::SyncSender<String>,
    pub in_rx: mpsc::Receiver<HubCommand>,
    stop_flag: Arc<AtomicBool>,
    flushed: Arc<(Mutex<bool>, Condvar)>,
}

impl ClientHubBridge {
    pub fn connect(port: u16, account_id: String, username: String) -> Self {
        let (out_tx, out_rx) = mpsc::sync_channel::<String>(96);
        let (in_tx, in_rx) = mpsc::sync_channel::<HubCommand>(64);
        let stop_flag = Arc::new(AtomicBool::new(false));
        let flushed = Arc::new((Mutex::new(false), Condvar::new()));

        let acc = account_id.clone();
        let usr = username.clone();
        let stop_bg = Arc::clone(&stop_flag);
        let flush_bg = Arc::clone(&flushed);

        let _ = std::thread::Builder::new()
            .name("gift-client-hub-ipc".into())
            .spawn(move || {
                hub_io_loop(port, acc, usr, out_rx, in_tx, stop_bg, flush_bg);
            });

        Self {
            account_id,
            username,
            out_tx,
            in_rx,
            stop_flag,
            flushed,
        }
    }

    pub fn send_event(&self, kind: &str, message: &str) {
        if let Some(line) = build_event_json(&self.account_id, &self.username, kind, message) {
            let _ = self.out_tx.try_send(line);
        }
    }

    pub fn send_telemetry(
        &self,
        st: &SessionState,
        fsm: &BotFsm,
        proxy_label: &str,
        black_screen: bool,
    ) {
        if let Some(line) = build_telemetry_json(
            &self.account_id,
            &self.username,
            st,
            fsm,
            proxy_label,
            black_screen,
        ) {
            let _ = self.out_tx.try_send(line);
        }
    }

    pub fn flush_outbound(&self, st: &SessionState, fsm: &mut BotFsm) {
        let items = std::mem::take(&mut fsm.outbound);
        for item in &items {
            if let Some(line) = build_outbound_json(&self.account_id, &self.username, st, item) {
                let _ = self.out_tx.try_send(line);
            }
        }
    }

    pub fn stop(&self) {
        self.stop_flag.store(true, Ordering::SeqCst);
        let (lk, cv) = &*self.flushed;
        if let Ok(mut done) = lk.lock() {
            let deadline = Instant::now() + Duration::from_millis(400);
            while !*done {
                let rem = deadline.saturating_duration_since(Instant::now());
                if rem.is_zero() {
                    break;
                }
                match cv.wait_timeout(done, rem) {
                    Ok((g, _)) => done = g,
                    Err(_) => break,
                }
            }
        }
    }
}

impl Drop for ClientHubBridge {
    fn drop(&mut self) {
        self.stop();
    }
}

fn drain_outbound(out_rx: &mpsc::Receiver<String>, writer: &mut TcpStream) -> bool {
    loop {
        match out_rx.try_recv() {
            Ok(msg) => {
                if writeln!(writer, "{}", msg).is_err() || writer.flush().is_err() {
                    return false;
                }
            }
            Err(mpsc::TryRecvError::Empty) => return true,
            Err(mpsc::TryRecvError::Disconnected) => return false,
        }
    }
}

fn hub_io_loop(
    port: u16,
    account_id: String,
    username: String,
    out_rx: mpsc::Receiver<String>,
    in_tx: mpsc::SyncSender<HubCommand>,
    stop_flag: Arc<AtomicBool>,
    flushed: Arc<(Mutex<bool>, Condvar)>,
) {
    let addr = SocketAddr::from(([127, 0, 0, 1], port));
    while !stop_flag.load(Ordering::Relaxed) {
        let stream = match TcpStream::connect_timeout(&addr, Duration::from_millis(500)) {
            Ok(s) => s,
            Err(_) => {
                if stop_flag.load(Ordering::Relaxed) {
                    break;
                }
                std::thread::sleep(Duration::from_millis(250));
                continue;
            }
        };
        let _ = stream.set_nodelay(true);
        let _ = stream.set_read_timeout(Some(Duration::from_millis(25)));
        let mut writer = match stream.try_clone() {
            Ok(w) => w,
            Err(_) => {
                std::thread::sleep(Duration::from_millis(250));
                continue;
            }
        };

        if let Some(hello) = build_hello_json(&account_id, &username, std::process::id()) {
            if writeln!(writer, "{}", hello).is_err() || writer.flush().is_err() {
                std::thread::sleep(Duration::from_millis(250));
                continue;
            }
        }

        let mut reader = BufReader::with_capacity(8 * 1024, stream);
        let mut line = String::new();
        let mut last_tx = Instant::now();
        let mut disconnected = false;

        while !stop_flag.load(Ordering::Relaxed) {
            loop {
                match out_rx.try_recv() {
                    Ok(msg) => {
                        if writeln!(writer, "{}", msg).is_err() || writer.flush().is_err() {
                            disconnected = true;
                            break;
                        }
                        last_tx = Instant::now();
                    }
                    Err(mpsc::TryRecvError::Empty) => break,
                    Err(mpsc::TryRecvError::Disconnected) => {
                        disconnected = true;
                        break;
                    }
                }
            }
            if disconnected {
                break;
            }

            if last_tx.elapsed() >= Duration::from_secs(20) {
                if let Some(hb) = build_event_json(&account_id, &username, "login_status", "") {
                    if writeln!(writer, "{}", hb).is_err() || writer.flush().is_err() {
                        break;
                    }
                    last_tx = Instant::now();
                }
            }

            match reader.read_line(&mut line) {
                Ok(0) => break,
                Ok(_) => {
                    let trimmed = line.trim();
                    if !trimmed.is_empty() {
                        if let Some(cmd) = parse_server_cmd_line(trimmed) {
                            let _ = in_tx.try_send(cmd);
                        }
                    }
                    line.clear();
                }
                Err(ref e)
                    if e.kind() == std::io::ErrorKind::WouldBlock
                        || e.kind() == std::io::ErrorKind::TimedOut => {}
                Err(_) => break,
            }
        }

        if stop_flag.load(Ordering::Relaxed) {
            let _ = drain_outbound(&out_rx, &mut writer);
            let _ = writer.shutdown(Shutdown::Both);
            break;
        }
        let _ = writer.shutdown(Shutdown::Both);
        std::thread::sleep(Duration::from_millis(350));
    }

    let (lk, cv) = &*flushed;
    if let Ok(mut done) = lk.lock() {
        *done = true;
        cv.notify_all();
    }
}
