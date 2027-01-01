//! Zero-external-zip-crate safe ZIP extractor (Store + Deflate via `miniz_oxide`, CRC32 verify,
//! anti-ZipSlip, anti-ZipBomb, strict preservation of user `data/` vault & accounts).

use std::fs;
use std::path::{Component, Path, PathBuf};
use std::thread;
use std::time::Duration;

const SIG_EOCD: u32 = 0x0605_4B50;
const SIG_CDH: u32 = 0x0201_4B50;
const SIG_LFH: u32 = 0x0403_4B50;
const MAX_ENTRIES: usize = 5_000;
const MAX_TOTAL_UNCOMPRESSED: u64 = 400 * 1024 * 1024;

#[derive(Debug, Clone)]
pub struct ExtractReport {
    pub extracted: usize,
    pub skipped: usize,
}

fn read_u16(buf: &[u8], off: usize) -> Option<u16> {
    let b = buf.get(off..off + 2)?;
    Some(u16::from_le_bytes([b[0], b[1]]))
}

fn read_u32(buf: &[u8], off: usize) -> Option<u32> {
    let b = buf.get(off..off + 4)?;
    Some(u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
}

pub fn crc32(data: &[u8]) -> u32 {
    let mut crc: u32 = 0xFFFF_FFFF;
    for &b in data {
        crc ^= b as u32;
        for _ in 0..8 {
            let mask = (crc & 1).wrapping_neg();
            crc = (crc >> 1) ^ (0xEDB8_8320 & mask);
        }
    }
    !crc
}

/// Returns `true` for user-owned files that MUST NEVER be overwritten during an update.
pub fn is_protected_rel_path(rel_slash: &str) -> bool {
    let low = rel_slash.trim_start_matches('/').to_ascii_lowercase();
    if low == "update.exe" {
        return true;
    }
    if low.starts_with("data/") {
        if low.starts_with("data/shared/") {
            return false;
        }
        return true;
    }
    false
}

pub fn sanitize_rel_path(raw: &str) -> Option<(String, PathBuf)> {
    let norm = raw.replace('\\', "/");
    let trimmed = norm.trim_start_matches("./");
    if trimmed.is_empty() || trimmed.starts_with('/') || trimmed.contains(':') {
        return None;
    }
    let mut out = PathBuf::new();
    let mut parts = Vec::new();
    for comp in Path::new(trimmed).components() {
        match comp {
            Component::Normal(s) => {
                let s_str = s.to_str()?;
                if s_str.is_empty() { continue; }
                out.push(s_str);
                parts.push(s_str.to_string());
            }
            Component::CurDir => {}
            Component::ParentDir | Component::RootDir | Component::Prefix(_) => return None,
        }
    }
    if parts.is_empty() { return None; }
    Some((parts.join("/"), out))
}

fn find_eocd(data: &[u8]) -> Option<usize> {
    if data.len() < 22 { return None; }
    let min_pos = data.len().saturating_sub(22 + 65_535);
    let mut pos = data.len() - 22;
    loop {
        if read_u32(data, pos) == Some(SIG_EOCD) {
            let comment_len = read_u16(data, pos + 20)? as usize;
            if pos + 22 + comment_len == data.len() { return Some(pos); }
        }
        if pos == min_pos { break; }
        pos -= 1;
    }
    None
}

fn detect_common_root(names: &[String]) -> Option<String> {
    let first_seg = names.iter().filter(|n| !n.is_empty()).next()?.split('/').next()?.to_string();
    if first_seg.is_empty() { return None; }
    let prefix = format!("{}/", first_seg);
    let all_under = names.iter().all(|n| n == &first_seg || n.starts_with(&prefix));
    let has_exe = names.iter().any(|n| n.eq_ignore_ascii_case(&format!("{}ModX_HTeam_AutoNhapCode.exe", prefix)));
    if all_under && has_exe { Some(prefix) } else { None }
}

fn write_atomic_with_retry(dst: &Path, bytes: &[u8]) -> Result<(), String> {
    if let Some(parent) = dst.parent() {
        fs::create_dir_all(parent).map_err(|e| format!("Tạo thư mục lỗi: {}", e))?;
    }
    let tmp = dst.with_extension("upd_tmp");
    fs::write(&tmp, bytes).map_err(|e| format!("Ghi file tạm lỗi ({}): {}", dst.display(), e))?;
    let mut last_err = String::new();
    for attempt in 0..8 {
        if dst.exists() { let _ = fs::remove_file(dst); }
        match fs::rename(&tmp, dst) {
            Ok(()) => return Ok(()),
            Err(e) => {
                last_err = format!("Không thay thế được {}: {}", dst.display(), e);
                if attempt + 1 < 8 { thread::sleep(Duration::from_millis(300)); }
            }
        }
    }
    let _ = fs::remove_file(&tmp);
    Err(last_err)
}

pub fn extract_release_zip<F>(zip_path: &Path, dest_dir: &Path, mut on_progress: F) -> Result<ExtractReport, String>
where
    F: FnMut(usize, usize, &str),
{
    let data = fs::read(zip_path).map_err(|e| format!("Không đọc được file ZIP: {}", e))?;
    let eocd_off = find_eocd(&data).ok_or_else(|| "File ZIP không hợp lệ (thiếu EOCD)".to_string())?;
    let cd_entries = read_u16(&data, eocd_off + 10).ok_or("EOCD lỗi")? as usize;
    let cd_size = read_u32(&data, eocd_off + 12).ok_or("EOCD lỗi")? as usize;
    let cd_off = read_u32(&data, eocd_off + 16).ok_or("EOCD lỗi")? as usize;

    if cd_entries == 0 || cd_entries > MAX_ENTRIES {
        return Err(format!("Số tệp trong ZIP bất thường: {}", cd_entries));
    }
    if cd_off.saturating_add(cd_size) > data.len() {
        return Err("Central Directory ZIP bị hỏng".into());
    }

    struct CdEntry {
        raw_name: String,
        method: u16,
        expected_crc: u32,
        comp_size: usize,
        uncomp_size: usize,
        lfh_off: usize,
        is_dir: bool,
    }

    let mut entries = Vec::with_capacity(cd_entries);
    let mut pos = cd_off;
    for _ in 0..cd_entries {
        if read_u32(&data, pos) != Some(SIG_CDH) {
            return Err("Sai chữ ký Central Directory Header".into());
        }
        let method = read_u16(&data, pos + 10).ok_or("CDH lỗi")?;
        let expected_crc = read_u32(&data, pos + 16).ok_or("CDH lỗi")?;
        let comp_size = read_u32(&data, pos + 20).ok_or("CDH lỗi")? as usize;
        let uncomp_size = read_u32(&data, pos + 24).ok_or("CDH lỗi")? as usize;
        let name_len = read_u16(&data, pos + 28).ok_or("CDH lỗi")? as usize;
        let extra_len = read_u16(&data, pos + 30).ok_or("CDH lỗi")? as usize;
        let comment_len = read_u16(&data, pos + 32).ok_or("CDH lỗi")? as usize;
        let lfh_off = read_u32(&data, pos + 42).ok_or("CDH lỗi")? as usize;
        let name_start = pos + 46;
        let name_end = name_start + name_len;
        if name_end > data.len() { return Err("Tên file trong ZIP bị cắt cụt".into()); }
        let raw_name = String::from_utf8_lossy(&data[name_start..name_end]).replace('\\', "/");
        let is_dir = raw_name.ends_with('/');
        entries.push(CdEntry { raw_name, method, expected_crc, comp_size, uncomp_size, lfh_off, is_dir });
        pos = name_end + extra_len + comment_len;
    }

    let names: Vec<String> = entries.iter().map(|e| e.raw_name.trim_end_matches('/').to_string()).collect();
    let strip_prefix = detect_common_root(&names);

    let mut extracted = 0usize;
    let mut skipped = 0usize;
    let mut total_bytes: u64 = 0;
    let total_entries = entries.len();

    for (idx, e) in entries.iter().enumerate() {
        let trimmed = match strip_prefix.as_deref() {
            Some(pfx) => e.raw_name.strip_prefix(pfx).unwrap_or(&e.raw_name),
            None => &e.raw_name,
        };
        if trimmed.is_empty() || e.is_dir { continue; }
        let (rel_slash, rel_path) = sanitize_rel_path(trimmed)
            .ok_or_else(|| format!("Chặn đường dẫn không an toàn (ZipSlip): {}", trimmed))?;
        if is_protected_rel_path(&rel_slash) {
            skipped += 1;
            continue;
        }
        on_progress(idx + 1, total_entries, &rel_slash);

        if read_u32(&data, e.lfh_off) != Some(SIG_LFH) {
            return Err(format!("Local File Header hỏng tại {}", rel_slash));
        }
        let l_name_len = read_u16(&data, e.lfh_off + 26).ok_or("LFH lỗi")? as usize;
        let l_extra_len = read_u16(&data, e.lfh_off + 28).ok_or("LFH lỗi")? as usize;
        let payload_start = e.lfh_off + 30 + l_name_len + l_extra_len;
        let payload_end = payload_start.saturating_add(e.comp_size);
        if payload_end > data.len() { return Err(format!("Dữ liệu nén bị cắt cụt tại {}", rel_slash)); }
        let comp = &data[payload_start..payload_end];
        let plain = match e.method {
            0 => comp.to_vec(),
            8 => miniz_oxide::inflate::decompress_to_vec(comp)
                .map_err(|err| format!("Giải nén Deflate lỗi ({}): {:?}", rel_slash, err))?,
            other => return Err(format!("Phương thức nén ZIP {} không hỗ trợ ({})", other, rel_slash)),
        };
        if plain.len() != e.uncomp_size { return Err(format!("Sai kích thước giải nén tại {}", rel_slash)); }
        if crc32(&plain) != e.expected_crc { return Err(format!("Sai mã kiểm tra CRC32 tại {}", rel_slash)); }
        total_bytes = total_bytes.saturating_add(plain.len() as u64);
        if total_bytes > MAX_TOTAL_UNCOMPRESSED {
            return Err("Tổng dung lượng giải nén vượt giới hạn an toàn 400 MB".into());
        }

        let dst = dest_dir.join(rel_path);
        write_atomic_with_retry(&dst, &plain)?;
        extracted += 1;
    }

    Ok(ExtractReport { extracted, skipped })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn build_stored_zip(files: &[(&str, &[u8])]) -> Vec<u8> {
        let mut out = Vec::new();
        let mut cds = Vec::new();
        for &(name, body) in files {
            let lfh_off = out.len() as u32;
            let c = crc32(body);
            let nb = name.as_bytes();
            out.extend_from_slice(&SIG_LFH.to_le_bytes());
            out.extend_from_slice(&20u16.to_le_bytes());
            out.extend_from_slice(&0u16.to_le_bytes());
            out.extend_from_slice(&0u16.to_le_bytes());
            out.extend_from_slice(&0u16.to_le_bytes());
            out.extend_from_slice(&0u16.to_le_bytes());
            out.extend_from_slice(&c.to_le_bytes());
            out.extend_from_slice(&(body.len() as u32).to_le_bytes());
            out.extend_from_slice(&(body.len() as u32).to_le_bytes());
            out.extend_from_slice(&(nb.len() as u16).to_le_bytes());
            out.extend_from_slice(&0u16.to_le_bytes());
            out.extend_from_slice(nb);
            out.extend_from_slice(body);

            cds.extend_from_slice(&SIG_CDH.to_le_bytes());
            cds.extend_from_slice(&20u16.to_le_bytes());
            cds.extend_from_slice(&20u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&c.to_le_bytes());
            cds.extend_from_slice(&(body.len() as u32).to_le_bytes());
            cds.extend_from_slice(&(body.len() as u32).to_le_bytes());
            cds.extend_from_slice(&(nb.len() as u16).to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u16.to_le_bytes());
            cds.extend_from_slice(&0u32.to_le_bytes());
            cds.extend_from_slice(&lfh_off.to_le_bytes());
            cds.extend_from_slice(nb);
        }
        let cd_off = out.len() as u32;
        let cd_sz = cds.len() as u32;
        out.extend_from_slice(&cds);
        out.extend_from_slice(&SIG_EOCD.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(&(files.len() as u16).to_le_bytes());
        out.extend_from_slice(&(files.len() as u16).to_le_bytes());
        out.extend_from_slice(&cd_sz.to_le_bytes());
        out.extend_from_slice(&cd_off.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out
    }

    #[test]
    fn extract_preserves_user_data_and_blocks_zipslip() {
        let dir = std::env::temp_dir().join(format!("gc_upd_zip_test_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(dir.join("data")).unwrap();
        fs::write(dir.join("data/accounts.json"), b"KEEP_MY_199_ACCOUNTS").unwrap();
        fs::write(dir.join("data/.vault.key"), b"KEEP_MY_KEY").unwrap();

        let zip_path = dir.join("test_ok.zip");
        let zip_bytes = build_stored_zip(&[
            ("ModX_HTeam_AutoNhapCode.exe", b"NEW_EXE"),
            ("data/accounts.json", b"OVERWRITE_ATTEMPT"),
            ("data/.vault.key", b"OVERWRITE_KEY"),
            ("update.exe", b"SELF_SKIP"),
        ]);
        fs::write(&zip_path, zip_bytes).unwrap();

        let rep = extract_release_zip(&zip_path, &dir, |_, _, _| {}).unwrap();
        assert_eq!(rep.extracted, 1);
        assert_eq!(rep.skipped, 3);
        assert_eq!(fs::read(dir.join("data/accounts.json")).unwrap(), b"KEEP_MY_199_ACCOUNTS");
        assert_eq!(fs::read(dir.join("data/.vault.key")).unwrap(), b"KEEP_MY_KEY");

        let bad_zip = dir.join("bad_slip.zip");
        fs::write(&bad_zip, build_stored_zip(&[("../evil.exe", b"nope")])).unwrap();
        assert!(extract_release_zip(&bad_zip, &dir, |_, _, _| {}).is_err());
        let _ = fs::remove_dir_all(&dir);
    }
}
