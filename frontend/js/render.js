window.Render = {
  statusBadge(st) {
    const map = {
      ok: ["b-ok", "OK"],
      used: ["b-used", "ĐÃ DÙNG"],
      invalid: ["b-err", "SAI/HẾT HẠN"],
      bag_full: ["b-err", "ĐẦY TÚI"],
      skipped: ["b-idle", "BỎ QUA"],
      error: ["b-err", "LỖI"]
    };
    const [cls, lbl] = map[st] || ["b-idle", st || "?"];
    return `<span class="badge ${cls}">${lbl}</span>`;
  },

  rulesToText(rules) {
    return (rules || []).map(r => {
      const sv = (r.servers && r.servers.length) ? (" | " + r.servers.join(", ")) : "";
      const note = r.note ? (" | " + r.note) : "";
      return r.code + sv + note;
    }).join("\n");
  },

  renderAll(state, selectedIds, editingCodes) {
    const sum = state.summary || {};
    const cfg = state.settings || {};
    const privacy = !!cfg.privacy_mode;
    const esc = API.esc;

    document.getElementById("appVersion").textContent = state.app_version || "v1.0.0";
    document.getElementById("stTotal").textContent = sum.total_accounts || 0;
    document.getElementById("stRun").textContent = sum.running_accounts || 0;
    document.getElementById("stDone").textContent = sum.done_accounts || 0;
    document.getElementById("stOk").textContent = sum.total_codes_ok || 0;
    document.getElementById("stUsed").textContent = sum.total_codes_used || 0;
    document.getElementById("stFail").textContent = sum.total_codes_fail || 0;
    document.getElementById("stCodes").textContent = sum.active_codes || 0;
    document.getElementById("stSwarm").textContent = sum.swarm_running
      ? `ON (${sum.swarm_ram_mb || 0} MB)` : "Tắt";

    document.getElementById("btnBatchStop").style.display = sum.batch_running ? "inline-flex" : "none";
    const btnPriv = document.getElementById("btnPrivacy");
    btnPriv.textContent = privacy ? "🔒 Đang Che TK" : "👁 Che Tên";
    btnPriv.classList.toggle("btn-privacy-on", privacy);

    // Xây bản đồ bí danh Acc #01, #02... dùng đồng nhất trên Bảng TK, Lịch Sử và Nhật Ký
    const aliasById = {};
    const aliasByUser = {};
    const sensitivePairs = [];
    (state.rows || []).forEach((row, idx) => {
      const a = row.account || {};
      const rt = row.runtime || {};
      const alias = "Acc #" + String(idx + 1).padStart(2, "0");
      const charAlias = "Nhân vật #" + String(idx + 1).padStart(2, "0");
      if (a.id) aliasById[a.id] = alias;
      if (a.username) {
        aliasByUser[a.username] = alias;
        sensitivePairs.push([a.username, alias]);
      }
      const cn = rt.char_name || a.char_name || "";
      if (cn) sensitivePairs.push([cn, charAlias]);
    });
    sensitivePairs.sort((x, y) => y[0].length - x[0].length);

    // GiftCode chips & textarea
    const rules = cfg.gift_codes || [];
    document.getElementById("activeCodeCount").textContent = rules.filter(r => r.enabled).length;
    if (!editingCodes) {
      const ta = document.getElementById("giftCodesInput");
      if (document.activeElement !== ta) {
        ta.value = this.rulesToText(rules);
      }
    }
    const chips = document.getElementById("codeChips");
    chips.innerHTML = rules.length === 0
      ? `<span class="sub-txt">Chưa có mã nào — nhập mã bên trái rồi bấm Lưu &amp; Đồng Bộ.</span>`
      : rules.map((r, i) => `
        <span class="code-chip ${r.enabled ? "" : "off"}">
          <b>${esc(r.code)}</b>
          <span class="sv-tag">${r.servers && r.servers.length ? esc(r.servers.join(",")) : "Mọi SV"}</span>
          <button data-code-toggle="${i}" title="Bật/Tắt">${r.enabled ? "✓" : "○"}</button>
          <button data-code-del="${i}" title="Xóa">✕</button>
        </span>
      `).join("");

    this.renderFilters(state);
    this.renderAccounts(state, selectedIds, privacy, aliasById, sensitivePairs);
    this.renderHistory(state, privacy, aliasById, aliasByUser, sensitivePairs);
    this.renderLogs(state, privacy, aliasById, aliasByUser, sensitivePairs);
    this.renderProxiesAndServers(state);
  },

  renderFilters(state) {
    const sel = document.getElementById("filterServer");
    const cur = sel.value;
    const svs = state.servers || [];
    if (sel.options.length <= 1) {
      sel.innerHTML = `<option value="">Tất cả Server</option>` +
        svs.map(s => `<option value="${API.esc(s.id)}">${API.esc(s.name)} (${API.esc(s.id)})</option>`).join("");
      sel.value = cur;
    }
  },

  renderAccounts(state, selectedIds, privacy, aliasById, sensitivePairs) {
    const fSv = document.getElementById("filterServer").value;
    const fSt = document.getElementById("filterStatus").value;
    const fQ = (document.getElementById("filterSearch").value || "").trim().toLowerCase();
    const svName = {};
    (state.servers || []).forEach(s => { svName[s.id] = s.name; });

    const rows = (state.rows || []).filter(r => {
      if (fSv && r.account.server !== fSv) return false;
      if (fSt === "running" && !r.runtime.running) return false;
      if (fSt === "done" && !(r.applicable > 0 && r.pending_count === 0)) return false;
      if (fSt === "pending" && r.pending_count === 0) return false;
      if (fQ) {
        const hay = `${r.account.username} ${r.account.char_name} ${r.runtime.char_name} ${r.account.note}`.toLowerCase();
        if (!hay.includes(fQ)) return false;
      }
      return true;
    });

    const esc = API.esc;
    const tbody = document.getElementById("accTableBody");
    if (!rows.length) {
      tbody.innerHTML = `<tr><td colspan="7" class="sub-txt" style="text-align:center;padding:24px">Chưa có tài khoản khớp bộ lọc.</td></tr>`;
      return;
    }

    tbody.innerHTML = rows.map(row => {
      const a = row.account;
      const rt = row.runtime;
      const checked = selectedIds.has(a.id) ? "checked" : "";
      const alias = (aliasById && aliasById[a.id]) || "Acc ***";
      const charRaw = rt.char_name || a.char_name || "—";
      const charShow = API.maskChar(charRaw, privacy, alias.replace("Acc", "NV"));
      const mapShow = rt.running ? (rt.map_name ? `${rt.map_name} (M${rt.map_id} K${rt.zone_id})` : `Map ${rt.map_id}`) : "Ngoại tuyến";
      const fsmBadge = rt.running
        ? `<span class="badge b-run">${esc(rt.headless ? "ẨN" : "HIỆN")} · ${esc(rt.fsm_state || "Running")}</span>`
        : (row.applicable > 0 && row.pending_count === 0
          ? `<span class="badge b-ok">XONG (${row.ok_count} OK)</span>`
          : `<span class="badge b-idle">Chờ (${row.pending_count}/${row.applicable})</span>`);

      const codeMap = a.code_results || {};
      const codeBadges = Object.values(codeMap).map(cr =>
        `<span title="${esc(API.scrubSensitive(cr.message || cr.status, privacy, sensitivePairs))}">${this.statusBadge(cr.status)}<code>${esc(cr.code)}</code></span>`
      ).join(" ");

      const statusNote = API.scrubSensitive(rt.status_text || a.last_status_note || "", privacy, sensitivePairs);
      const maxPer = (state.settings && state.settings.max_acc_per_proxy) || 5;
      const pxById = {};
      (state.proxies || []).forEach(p => { pxById[p.id] = `${p.host}:${p.port}`; });
      const maskPx = (raw) => {
        if (!raw) return "";
        const s = String(raw).trim();
        if (s.includes("@")) return s.slice(s.lastIndexOf("@") + 1).replace(/\/.*$/, "");
        if (/^https?:\/\/|^socks5h?:\/\//i.test(s)) return s.replace(/^[a-z0-9]+:\/\//i, "").replace(/\/.*$/, "");
        const parts = s.split(":");
        return parts.length >= 4 ? `${parts[0]}:${parts[1]}` : s;
      };
      const pxShow = maskPx(rt.active_proxy)
        || (a.custom_proxy ? maskPx(a.custom_proxy)
          : (a.proxy_id === "home" ? "Mạng gốc"
            : (!a.proxy_id || a.proxy_id === "auto" ? `Tự động (${maxPer} acc/IP)`
              : (pxById[a.proxy_id] || a.proxy_id))));
      const ramShow = rt.running ? (rt.headless ? "~1 MB" : `${rt.ram_mb || 0} MB`) : "—";

      return `<tr>
        <td><input type="checkbox" class="row-chk" data-id="${esc(a.id)}" ${checked} /></td>
        <td>
          <b>${esc(API.maskUser(a.username, privacy, alias))}</b>
          <div class="sub-txt">${esc(charShow)}${a.bag_free ? ` · Túi trống ${a.bag_free}` : ""}${a.note ? ` · ${esc(API.scrubSensitive(a.note, privacy, sensitivePairs))}` : ""}</div>
        </td>
        <td><b>${esc(svName[a.server] || a.server)}</b><div class="sub-txt">${esc(a.server)}</div></td>
        <td>
          ${fsmBadge}
          <div class="sub-txt">${esc(mapShow)}</div>
          <div class="sub-txt" title="${esc(statusNote)}">${esc(statusNote.slice(0, 64))}</div>
        </td>
        <td>
          <div><b>${row.ok_count}</b> OK · <b>${row.used_count}</b> Đã dùng · <b>${row.pending_count}</b> Chờ</div>
          <div style="margin-top:3px">${codeBadges || `<span class="sub-txt">Chưa nhập mã nào</span>`}</div>
        </td>
        <td><div>${esc(pxShow)}</div><div class="sub-txt">RAM: ${esc(ramShow)}</div></td>
        <td>
          <div class="row-gap">
            ${rt.running
              ? `<button class="btn btn-sm btn-danger" data-act="stop" data-id="${esc(a.id)}">Dừng</button>`
              : `<button class="btn btn-sm btn-primary" data-act="start-h" data-id="${esc(a.id)}" title="Chạy Ẩn Rust">Ẩn</button>
                 <button class="btn btn-sm btn-cyan" data-act="start-v" data-id="${esc(a.id)}" title="Chạy Hiện C#">Hiện</button>`}
            <button class="btn btn-sm btn-ghost" data-act="edit" data-id="${esc(a.id)}">Sửa</button>
            <button class="btn btn-sm btn-ghost" data-act="reset" data-id="${esc(a.id)}" title="Reset trạng thái mã">↺</button>
          </div>
        </td>
      </tr>`;
    }).join("");
  },

  renderHistory(state, privacy, aliasById, aliasByUser, sensitivePairs) {
    const f = document.getElementById("histStatusFilter").value;
    const list = (state.history || []).filter(h => !f || h.status === f);
    const esc = API.esc;
    document.getElementById("histTableBody").innerHTML = list.length === 0
      ? `<tr><td colspan="6" class="sub-txt" style="text-align:center;padding:18px">Chưa có lịch sử nhập mã.</td></tr>`
      : list.map(h => {
          const alias = (aliasById && aliasById[h.account_id]) || (aliasByUser && aliasByUser[h.username]) || "Acc ***";
          const charTxt = h.char_name ? API.maskChar(h.char_name, privacy, alias.replace("Acc", "NV")) : "";
          const msgTxt = API.scrubSensitive(h.message || "", privacy, sensitivePairs);
          return `<tr>
            <td>${API.formatTime(h.timestamp)}</td>
            <td>${esc(h.server)}</td>
            <td><b>${esc(API.maskUser(h.username, privacy, alias))}</b><div class="sub-txt">${esc(charTxt)}</div></td>
            <td><code>${esc(h.code)}</code></td>
            <td>${this.statusBadge(h.status)}</td>
            <td>${esc(msgTxt)}${h.bag_delta > 0 ? ` <b class="c-green">(+${h.bag_delta})</b>` : ""}</td>
          </tr>`;
        }).join("");
  },

  renderLogs(state, privacy, aliasById, aliasByUser, sensitivePairs) {
    const esc = API.esc;
    const logs = state.logs || [];
    document.getElementById("logList").innerHTML = logs.map(l => {
      const alias = (aliasById && aliasById[l.account_id]) || (aliasByUser && aliasByUser[l.username]) || "Acc ***";
      const tag = l.username ? `[${esc(API.maskUser(l.username, privacy, alias))}] ` : "";
      const msg = API.scrubSensitive(l.message || "", privacy, sensitivePairs);
      return `<div class="log-line log-${esc(l.level || "info")}">[${esc(l.time)}] ${tag}${esc(msg)}</div>`;
    }).join("");
  },

  renderProxiesAndServers(state) {
    const esc = API.esc;
    const proxies = state.proxies || [];
    document.getElementById("proxyTableBody").innerHTML = proxies.length === 0
      ? `<tr><td colspan="5" class="sub-txt" style="text-align:center;padding:16px">Chưa có proxy (đang dùng Mạng gốc).</td></tr>`
      : proxies.map(p => `<tr>
          <td>${esc((p.type || "http").toUpperCase())}</td>
          <td>${esc(p.raw)}</td>
          <td>${p.status === "live" ? `<span class="badge b-ok">LIVE</span>` : p.status === "die" ? `<span class="badge b-err">DIE</span>` : `<span class="badge b-idle">?</span>`}</td>
          <td>${p.ping_ms ? p.ping_ms + "ms" : "—"}</td>
          <td><button class="btn btn-sm btn-danger-soft" data-px-del="${esc(p.id)}">✕</button></td>
        </tr>`).join("");

    const svs = state.servers || [];
    document.getElementById("serverTableBody").innerHTML = svs.map(s =>
      `<tr><td><code>${esc(s.id)}</code></td><td>${esc(s.name)}</td><td>${esc(s.host)}:${s.port}</td></tr>`
    ).join("");
  },

  fillSettingsForm(cfg) {
    if (!cfg) return;
    document.getElementById("setMaxTabs").value = cfg.max_tabs || 15;
    if (document.getElementById("setMaxAccPerProxy")) document.getElementById("setMaxAccPerProxy").value = cfg.max_acc_per_proxy || 5;
    if (document.getElementById("maxAccPerProxy")) document.getElementById("maxAccPerProxy").value = cfg.max_acc_per_proxy || 5;
    if (document.getElementById("setAutoRotateProxy")) document.getElementById("setAutoRotateProxy").checked = cfg.auto_rotate_proxy !== false;
    document.getElementById("setStaggerMs").value = cfg.stagger_ms || 1000;
    document.getElementById("setDelayCodes").value = cfg.delay_between_codes_ms || 1100;
    document.getElementById("setRetryCode").value = cfg.retry_per_code ?? 2;
    document.getElementById("setReplyTimeout").value = cfg.code_reply_timeout_sec || 6;
    document.getElementById("setCheckLag").value = cfg.check_lag_sec || 45;
    document.getElementById("setGameSpeed").value = cfg.game_speed || 2.0;
    document.getElementById("setCharSpeed").value = cfg.char_speed || 9;
    document.getElementById("setEcoMode").value = cfg.eco_mode || "maponly";
    document.getElementById("setFps").value = cfg.fps_limit || 20;
    document.getElementById("setWinW").value = cfg.window_width || 380;
    document.getElementById("setWinH").value = cfg.window_height || 240;
    document.getElementById("setAutoStop").checked = !!cfg.auto_stop_when_done;
    document.getElementById("setSkipHandled").checked = !!cfg.skip_already_handled;
    document.getElementById("setAutoArrange").checked = !!cfg.auto_arrange_windows;
    document.getElementById("setBlackScreen").checked = !!cfg.black_screen;
    document.getElementById("setHeadlessDefault").checked = !!cfg.headless;
    if (document.getElementById("setDropItemEnabled")) document.getElementById("setDropItemEnabled").checked = !!cfg.drop_item_enabled;
    if (document.getElementById("setDropItemIds")) document.getElementById("setDropItemIds").value = cfg.drop_item_ids || "";
    document.getElementById("setCaptchaAuto").checked = !!cfg.captcha_auto_solve;
    document.getElementById("setCaptchaKey").value = cfg.captcha_api_key || "";
    document.getElementById("setCaptchaUrl").value = cfg.captcha_url || "";
    document.getElementById("setTgEnabled").checked = !!cfg.telegram_enabled;
    document.getElementById("setTgToken").value = cfg.telegram_token || "";
    document.getElementById("setTgChat").value = cfg.telegram_chat_id || "";
  }
};
