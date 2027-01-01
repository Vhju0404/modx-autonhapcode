(() => {
  let state = null;
  const selectedIds = new Set();
  let settingsLoaded = false;

  function applyState(next) {
    state = next;
    Render.renderAll(state, selectedIds, false);
    if (!settingsLoaded) {
      Render.fillSettingsForm(state.settings);
      settingsLoaded = true;
    }
  }

  async function bootstrap() {
    try {
      applyState(await API.get("/api/bootstrap"));
    } catch (e) {
      API.toast("Lỗi tải dữ liệu: " + e.message, true);
    }
  }

  function connectSSE() {
    const es = new EventSource("/api/events");
    es.addEventListener("state", ev => {
      try { applyState(JSON.parse(ev.data)); } catch {}
    });
    es.onerror = () => {
      es.close();
      setTimeout(connectSSE, 2000);
    };
  }

  function fillModalSelects(serverSelId, proxySelId, curSv, curPx) {
    const svEl = document.getElementById(serverSelId);
    svEl.innerHTML = (state?.servers || []).map(s =>
      `<option value="${API.esc(s.id)}">${API.esc(s.name)} (${API.esc(s.id)})</option>`
    ).join("");
    if (curSv) svEl.value = curSv;

    const pxEl = document.getElementById(proxySelId);
    pxEl.innerHTML = `<option value="auto">Tự động (5 acc / 1 IP · tự xoay Sticky)</option>` +
      `<option value="home">Mạng gốc (Home)</option>` +
      (state?.proxies || []).map(p =>
        `<option value="${API.esc(p.id)}">${API.esc(p.raw)} [${API.esc(p.status)}]</option>`
      ).join("");
    pxEl.value = curPx || "auto";
  }

  function openAccModal(acc) {
    document.getElementById("modalAccTitle").textContent = acc ? "Sửa Tài Khoản" : "Thêm Tài Khoản";
    document.getElementById("mAccId").value = acc ? acc.id : "";
    document.getElementById("mAccUser").value = acc ? acc.username : "";
    document.getElementById("mAccPass").value = "";
    document.getElementById("mAccCustomProxy").value = acc ? (acc.custom_proxy || "") : "";
    document.getElementById("mAccNote").value = acc ? (acc.note || "") : "";
    document.getElementById("mAccEnabled").checked = acc ? !!acc.enabled : true;
    fillModalSelects("mAccServer", "mAccProxy", acc ? acc.server : "super3", acc ? acc.proxy_id : "auto");
    document.getElementById("modalAcc").classList.remove("hidden");
  }

  // Tabs
  document.querySelectorAll(".tab-btn").forEach(btn => {
    btn.addEventListener("click", () => {
      document.querySelectorAll(".tab-btn").forEach(b => b.classList.remove("active"));
      document.querySelectorAll(".tab-pane").forEach(p => p.classList.remove("active"));
      btn.classList.add("active");
      document.getElementById("tab-" + btn.dataset.tab).classList.add("active");
      if (btn.dataset.tab === "settings" && state) Render.fillSettingsForm(state.settings);
    });
  });

  // Top actions
  document.getElementById("btnBatchHidden").onclick = async () => {
    try { await API.post("/api/batch/start", { headless: true }); API.toast("Đã bật Batch Chạy Ẩn (Rust)"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnBatchVisible").onclick = async () => {
    try { await API.post("/api/batch/start", { headless: false }); API.toast("Đã bật Batch Chạy Hiện (C#)"); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnBatchStop").onclick = async () => {
    await API.post("/api/batch/stop"); API.toast("Đã dừng xoay vòng Batch");
  };
  document.getElementById("btnStopAll").onclick = async () => {
    await API.post("/api/stop_all"); API.toast("Đã dừng toàn bộ tab");
  };
  document.getElementById("btnArrange").onclick = async () => {
    const r = await API.post("/api/windows/arrange"); API.toast(`Đã xếp ${r.arranged || 0} cửa sổ`);
  };
  document.getElementById("btnPrivacy").onclick = async () => {
    if (!state) return;
    const cfg = { ...state.settings, privacy_mode: !state.settings.privacy_mode };
    await API.post("/api/settings/save", cfg);
  };

  // GiftCodes panel
  document.getElementById("btnSaveCodes").onclick = async () => {
    const raw = document.getElementById("giftCodesInput").value;
    try {
      const r = await API.post("/api/codes/import", { raw_text: raw, replace: true });
      API.toast(`Đã lưu & đồng bộ ${r.count} mã quà tặng`);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnClearCodes").onclick = async () => {
    document.getElementById("giftCodesInput").value = "";
    await API.post("/api/codes/import", { raw_text: "", replace: true });
    API.toast("Đã xóa danh sách mã");
  };
  document.getElementById("codeChips").addEventListener("click", async ev => {
    if (!state) return;
    const t = ev.target.closest("button");
    if (!t) return;
    const rules = (state.settings.gift_codes || []).map(r => ({ ...r }));
    if (t.dataset.codeToggle !== undefined) {
      const i = Number(t.dataset.codeToggle);
      if (rules[i]) rules[i].enabled = !rules[i].enabled;
    } else if (t.dataset.codeDel !== undefined) {
      rules.splice(Number(t.dataset.codeDel), 1);
    } else return;
    await API.post("/api/settings/save", { ...state.settings, gift_codes: rules });
  });

  // Accounts toolbar & table
  document.getElementById("btnAddAcc").onclick = () => openAccModal(null);
  document.getElementById("btnCloseAccModal").onclick = () => document.getElementById("modalAcc").classList.add("hidden");
  document.getElementById("btnSaveAccModal").onclick = async () => {
    try {
      await API.post("/api/accounts/upsert", {
        id: document.getElementById("mAccId").value,
        username: document.getElementById("mAccUser").value,
        password: document.getElementById("mAccPass").value,
        server: document.getElementById("mAccServer").value,
        proxy_id: document.getElementById("mAccProxy").value,
        custom_proxy: document.getElementById("mAccCustomProxy").value,
        note: document.getElementById("mAccNote").value,
        enabled: document.getElementById("mAccEnabled").checked
      });
      document.getElementById("modalAcc").classList.add("hidden");
      API.toast("Đã lưu tài khoản");
    } catch (e) { API.toast(e.message, true); }
  };

  document.getElementById("btnImportAcc").onclick = () => {
    document.getElementById("mImportText").value = "";
    fillModalSelects("mImportServer", "mImportProxy", "super3", "auto");
    document.getElementById("modalImport").classList.remove("hidden");
  };
  document.getElementById("btnCloseImportModal").onclick = () => document.getElementById("modalImport").classList.add("hidden");
  document.getElementById("btnDoImportModal").onclick = async () => {
    try {
      const r = await API.post("/api/accounts/import", {
        raw_text: document.getElementById("mImportText").value,
        default_server: document.getElementById("mImportServer").value,
        default_proxy: document.getElementById("mImportProxy").value
      });
      document.getElementById("modalImport").classList.add("hidden");
      API.toast(`Đã nhập ${r.added} tài khoản`);
    } catch (e) { API.toast(e.message, true); }
  };

  const getSelected = () => Array.from(selectedIds);
  document.getElementById("chkAll").onchange = ev => {
    document.querySelectorAll(".row-chk").forEach(c => {
      c.checked = ev.target.checked;
      if (c.checked) selectedIds.add(c.dataset.id); else selectedIds.delete(c.dataset.id);
    });
  };
  document.getElementById("accTableBody").addEventListener("change", ev => {
    const c = ev.target.closest(".row-chk");
    if (!c) return;
    if (c.checked) selectedIds.add(c.dataset.id); else selectedIds.delete(c.dataset.id);
  });
  document.getElementById("accTableBody").addEventListener("click", async ev => {
    const b = ev.target.closest("button[data-act]");
    if (!b || !state) return;
    const id = b.dataset.id;
    const act = b.dataset.act;
    try {
      if (act === "start-h") await API.post("/api/accounts/start", { ids: [id], headless: true });
      if (act === "start-v") await API.post("/api/accounts/start", { ids: [id], headless: false });
      if (act === "stop") await API.post("/api/accounts/stop", { ids: [id] });
      if (act === "reset") { await API.post("/api/accounts/reset_codes", { ids: [id] }); API.toast("Đã reset trạng thái mã"); }
      if (act === "edit") {
        const row = (state.rows || []).find(x => x.account.id === id);
        if (row) openAccModal(row.account);
      }
    } catch (e) { API.toast(e.message, true); }
  });

  document.getElementById("btnStartSelHidden").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return API.toast("Chưa chọn tài khoản", true);
    try { const r = await API.post("/api/accounts/start", { ids, headless: true }); API.toast(`Đã mở ${r.started} acc ẩn`); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnStartSelVisible").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return API.toast("Chưa chọn tài khoản", true);
    try { const r = await API.post("/api/accounts/start", { ids, headless: false }); API.toast(`Đã mở ${r.started} acc hiện`); }
    catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnStopSel").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    await API.post("/api/accounts/stop", { ids }); API.toast("Đã dừng acc đã chọn");
  };
  document.getElementById("btnResetSel").onclick = async () => {
    const ids = getSelected();
    await API.post("/api/accounts/reset_codes", { ids, all: ids.length === 0 });
    API.toast(ids.length ? `Đã reset ${ids.length} acc` : "Đã reset toàn bộ acc");
  };
  document.getElementById("btnDeleteSel").onclick = async () => {
    const ids = getSelected(); if (!ids.length) return;
    if (!confirm(`Xóa ${ids.length} tài khoản đã chọn?`)) return;
    await API.post("/api/accounts/delete", { ids });
    selectedIds.clear();
    API.toast("Đã xóa tài khoản");
  };

  ["filterServer", "filterStatus", "filterSearch", "histStatusFilter"].forEach(id => {
    document.getElementById(id).addEventListener("input", () => { if (state) Render.renderAll(state, selectedIds, false); });
    document.getElementById(id).addEventListener("change", () => { if (state) Render.renderAll(state, selectedIds, false); });
  });

  // History, Logs, Proxies, Servers, Settings
  document.getElementById("btnClearHistory").onclick = async () => { await API.post("/api/history/clear"); API.toast("Đã xóa lịch sử"); };
  document.getElementById("btnClearLogs").onclick = async () => { await API.post("/api/logs/clear"); };

  async function maybeImportPendingProxies() {
    const el = document.getElementById("proxyImportText");
    const raw = (el?.value || "").trim();
    if (!raw) return 0;
    const r = await API.post("/api/proxies/import", {
      raw_text: raw,
      default_type: document.getElementById("proxyDefaultType").value
    });
    el.value = "";
    return r.added || 0;
  }

  document.getElementById("btnImportProxies").onclick = async () => {
    try {
      const added = await maybeImportPendingProxies();
      if (!added) return API.toast("Chưa nhập dòng proxy mới nào", true);
      API.toast(`Đã thêm ${added} proxy — đang kiểm tra LIVE...`);
      const chk = await API.post("/api/proxies/check");
      API.toast(`Đã thêm ${added} proxy · ${chk.live} LIVE`);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnCheckProxies").onclick = async () => {
    try {
      const added = await maybeImportPendingProxies();
      API.toast(added ? `Đã tự nhập ${added} proxy — đang kiểm tra LIVE...` : "Đang kiểm tra proxy...");
      const r = await API.post("/api/proxies/check");
      API.toast(`Kiểm tra xong: ${r.live} proxy LIVE`, r.live === 0);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnAssignProxies").onclick = async () => {
    try {
      await maybeImportPendingProxies();
      const r = await API.post("/api/proxies/assign", {
        account_ids: getSelected(),
        max_per_proxy: Number(document.getElementById("maxAccPerProxy").value) || 5
      });
      API.toast(`Đã chia proxy cho ${r.updated} tài khoản`);
    } catch (e) { API.toast(e.message, true); }
  };
  document.getElementById("btnDelDieProxies").onclick = async () => {
    const ids = (state?.proxies || []).filter(p => p.status === "die").map(p => p.id);
    if (!ids.length) return API.toast("Không có proxy DIE");
    await API.post("/api/proxies/delete", { ids });
    API.toast(`Đã xóa ${ids.length} proxy DIE`);
  };
  document.getElementById("proxyTableBody").addEventListener("click", async ev => {
    const b = ev.target.closest("button[data-px-del]");
    if (b) await API.post("/api/proxies/delete", { ids: [b.dataset.pxDel] });
  });

  document.getElementById("btnSaveServer").onclick = async () => {
    try {
      await API.post("/api/servers/upsert", {
        id: document.getElementById("svId").value,
        name: document.getElementById("svName").value,
        host: document.getElementById("svHost").value,
        port: Number(document.getElementById("svPort").value) || 14445
      });
      API.toast("Đã lưu máy chủ");
    } catch (e) { API.toast(e.message, true); }
  };

  document.getElementById("btnSaveSettings").onclick = async () => {
    if (!state) return;
    const cfg = {
      ...state.settings,
      max_tabs: Number(document.getElementById("setMaxTabs").value) || 15,
      max_acc_per_proxy: Number(document.getElementById("setMaxAccPerProxy")?.value) || 5,
      auto_rotate_proxy: document.getElementById("setAutoRotateProxy") ? document.getElementById("setAutoRotateProxy").checked : true,
      stagger_ms: Number(document.getElementById("setStaggerMs").value) || 1000,
      delay_between_codes_ms: Number(document.getElementById("setDelayCodes").value) || 1100,
      retry_per_code: Number(document.getElementById("setRetryCode").value) || 0,
      code_reply_timeout_sec: Number(document.getElementById("setReplyTimeout").value) || 6,
      check_lag_sec: Number(document.getElementById("setCheckLag").value) || 45,
      game_speed: Number(document.getElementById("setGameSpeed").value) || 2.0,
      char_speed: Number(document.getElementById("setCharSpeed").value) || 9,
      eco_mode: document.getElementById("setEcoMode").value,
      fps_limit: Number(document.getElementById("setFps").value) || 20,
      window_width: Number(document.getElementById("setWinW").value) || 380,
      window_height: Number(document.getElementById("setWinH").value) || 240,
      auto_stop_when_done: document.getElementById("setAutoStop").checked,
      skip_already_handled: document.getElementById("setSkipHandled").checked,
      auto_arrange_windows: document.getElementById("setAutoArrange").checked,
      black_screen: document.getElementById("setBlackScreen").checked,
      headless: document.getElementById("setHeadlessDefault").checked,
      drop_item_enabled: document.getElementById("setDropItemEnabled") ? document.getElementById("setDropItemEnabled").checked : false,
      drop_item_ids: document.getElementById("setDropItemIds") ? document.getElementById("setDropItemIds").value.trim() : "",
      captcha_auto_solve: document.getElementById("setCaptchaAuto").checked,
      captcha_api_key: document.getElementById("setCaptchaKey").value.trim(),
      captcha_url: document.getElementById("setCaptchaUrl").value.trim(),
      telegram_enabled: document.getElementById("setTgEnabled").checked,
      telegram_token: document.getElementById("setTgToken").value.trim(),
      telegram_chat_id: document.getElementById("setTgChat").value.trim()
    };
    try {
      await API.post("/api/settings/save", cfg);
      API.toast("Đã lưu & đồng bộ cài đặt");
    } catch (e) { API.toast(e.message, true); }
  };

  document.getElementById("btnCheckCaptcha").onclick = async () => {
    try {
      const r = await API.post("/api/captcha/check", {
        url: document.getElementById("setCaptchaUrl").value.trim(),
        api_key: document.getElementById("setCaptchaKey").value.trim()
      });
      const alive = !!(r.alive || r.status === "alive");
      const baseMsg = r.message || r.error || (alive ? "Key hợp lệ" : "Key lỗi");
      const fullMsg = r.detail ? `${baseMsg} · ${r.detail}` : baseMsg;
      API.toast(fullMsg, !alive);
    } catch (e) { API.toast(e.message, true); }
  };

  document.getElementById("btnTestTg").onclick = async () => {
    try {
      await API.post("/api/telegram/test", {
        token: document.getElementById("setTgToken").value.trim(),
        chat_id: document.getElementById("setTgChat").value.trim()
      });
      API.toast("Đã gửi tin nhắn Telegram test!");
    } catch (e) { API.toast(e.message, true); }
  };

  bootstrap();
  connectSSE();
})();
