package manager

import (
	"fmt"
	"strings"
	"time"

	"auto-nhap-code/internal/desktop"
	"auto-nhap-code/internal/model"
	"auto-nhap-code/internal/notify"
	"auto-nhap-code/internal/socket"
)

func (m *Manager) canAcceptHello(accountID, _ string, _ int, sig string) bool {
	if sig != "" && sig != ComputeSessionSig(accountID) {
		return false
	}
	m.mu.RLock()
	desired := m.desiredRun[accountID]
	m.mu.RUnlock()
	return desired
}

func (m *Manager) onHello(accountID, username string, pid int, _ string) {
	m.mu.Lock()
	if !m.desiredRun[accountID] {
		m.mu.Unlock()
		_ = m.hub.Send(accountID, socket.ServerCmd{Cmd: "exit", Data: map[string]string{"reason": "not_desired"}})
		return
	}
	rt := m.runtimes[accountID]
	if rt == nil {
		rt = &model.AccountRuntime{AccountID: accountID}
		m.runtimes[accountID] = rt
	}
	rt.Running = true
	rt.Connected = true
	if pid > 0 && !rt.Headless {
		rt.PID = pid
		if rt.HWND == 0 {
			rt.HWND = desktop.FindMainWindowByPID(pid)
		}
	}
	hwndForTitle := rt.HWND
	titleForWindow := rt.WindowTitle
	isVisibleTab := !rt.Headless
	rt.LastHeartbeat = model.NowMs()
	rt.StatusText = "Đã kết nối IPC"
	m.restarts[accountID] = 0
	m.mu.Unlock()

	if isVisibleTab && hwndForTitle != 0 && titleForWindow != "" {
		desktop.SetWindowTitle(hwndForTitle, titleForWindow)
	}

	// Đẩy ngay config + danh sách mã chờ nhập cho acc
	if acc, ok := m.store.GetAccountWithPassword(accountID); ok {
		cfg := m.store.GetSettings()
		pending := model.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled)
		_ = m.hub.Send(accountID, socket.ServerCmd{
			Cmd: "config_sync",
			Data: map[string]interface{}{
				"pending_codes": pending,
				"settings":      cfg,
			},
		})
	}
	m.addLog("info", accountID, username, "Client đã kết nối IPC")
	m.notifyUI()
}

func (m *Manager) onTelemetry(accountID string, t socket.TelemetryPayload) {
	m.mu.Lock()
	if !m.desiredRun[accountID] {
		m.mu.Unlock()
		return
	}
	rt := m.runtimes[accountID]
	if rt == nil || !rt.Running {
		m.mu.Unlock()
		return
	}
	rt.Connected = true
	rt.CharID = t.CharID
	rt.CharName = t.CharName
	rt.Gender = t.Gender
	rt.MapID = t.MapID
	rt.MapName = t.MapName
	rt.ZoneID = t.ZoneID
	rt.CX = t.CX
	rt.CY = t.CY
	rt.HP = t.HP
	rt.HPMax = t.HPMax
	rt.BagUsed = t.BagUsed
	rt.BagMax = t.BagMax
	rt.BagFree = t.BagFree
	rt.CurrentCode = t.CurrentCode
	rt.DoneCodes = t.DoneCodes
	if t.TotalCodes > 0 {
		rt.TotalCodes = t.TotalCodes
	}
	rt.FSMState = t.FSMState
	if strings.TrimSpace(t.StatusText) != "" {
		rt.StatusText = t.StatusText
	}
	rt.Paused = t.Paused
	rt.BlackScreen = t.BlackScreen
	if strings.TrimSpace(t.ActiveProxy) != "" {
		rt.ActiveProxy = t.ActiveProxy
	}
	rt.LastHeartbeat = model.NowMs()
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) onCodeResult(accountID string, r socket.CodeResultPayload) {
	acc, ok := m.store.RecordCodeResult(
		accountID, r.CharID, r.CharName,
		r.Code, r.Status, r.Message, r.BagDelta, r.BagFree,
	)
	username := acc.Username
	if !ok {
		username = accountID
	}
	lvl := "info"
	switch model.NormalizeGiftCodeStatus(r.Status) {
	case model.CodeStatusOK:
		lvl = "ok"
	case model.CodeStatusUsed:
		lvl = "warn"
	case model.CodeStatusInvalid, model.CodeStatusBagFull, model.CodeStatusError:
		lvl = "err"
	}
	msg := fmt.Sprintf("Code [%s] -> %s", r.Code, strings.ToUpper(r.Status))
	if strings.TrimSpace(r.Message) != "" {
		msg += " · " + strings.TrimSpace(r.Message)
	}
	if r.BagDelta > 0 {
		msg += fmt.Sprintf(" (+%d vật phẩm)", r.BagDelta)
	}
	m.addLog(lvl, accountID, username, msg)
	m.notifyUI()
}

func (m *Manager) onAccountDone(accountID string, d socket.AccountDonePayload) {
	note := strings.TrimSpace(d.Reason)
	if note == "" {
		note = fmt.Sprintf("Xong: %d OK · %d Đã dùng · %d Lỗi", d.OkCount, d.UsedCount, d.FailCount)
	}
	m.store.MarkAccountDone(accountID, d.CharID, d.CharName, d.BagFull, d.BagFree, note)

	acc, _ := m.store.GetAccountWithPassword(accountID)
	cfg := m.store.GetSettings()
	if d.FailCount > 0 && len(model.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled)) > 0 {
		m.mu.Lock()
		m.batchFailRounds[accountID]++
		m.batchCooldownUntil[accountID] = model.NowMs() + 25_000
		m.mu.Unlock()
	}
	m.addLog("ok", accountID, acc.Username, "Hoàn tất nhập mã — "+note)

	if cfg.AutoStopWhenDone {
		go func(aid, doneNote string) {
			time.Sleep(450 * time.Millisecond)
			m.StopAccount(aid, doneNote)
		}(accountID, note)
	} else {
		m.mu.Lock()
		if rt := m.runtimes[accountID]; rt != nil {
			rt.FSMState = "Done"
			rt.StatusText = note
		}
		m.mu.Unlock()
		m.notifyUI()
	}
}

func (m *Manager) onEvent(accountID string, e socket.EventPayload) {
	acc, _ := m.store.GetAccountWithPassword(accountID)
	m.mu.Lock()
	if rt := m.runtimes[accountID]; rt != nil && m.desiredRun[accountID] {
		rt.LastHeartbeat = model.NowMs()
		if strings.TrimSpace(e.Message) != "" {
			rt.StatusText = e.Message
		}
		if e.Kind == "fatal_error" {
			rt.LastError = e.Message
		}
	}
	m.mu.Unlock()

	switch e.Kind {
	case "captcha_result":
		msg := strings.ToLower(strings.TrimSpace(e.Message))
		if msg == "ok" || msg == "wrong" {
			m.reportCaptchaOutcome(accountID, msg == "ok")
		}
		return
	case "fatal_error":
		m.mu.Lock()
		m.batchFailRounds[accountID] = maxBatchFailRounds
		m.mu.Unlock()
		m.store.SetAccountStatusNote(accountID, "Lỗi đăng nhập: "+e.Message)
		m.addLog("err", accountID, acc.Username, "Lỗi dừng acc: "+e.Message)
		go m.StopAccount(accountID, "Lỗi: "+e.Message)
	case "stuck", "server_maintenance":
		m.addLog("warn", accountID, acc.Username, e.Message)
	default:
		if strings.TrimSpace(e.Message) != "" && e.Kind != "login_heartbeat" {
			m.addLog("info", accountID, acc.Username, e.Message)
		}
	}
	m.notifyUI()
}

func (m *Manager) onCaptcha(accountID string, req socket.CaptchaPayload) {
	m.handleCaptcha(accountID, req)
}

func (m *Manager) onDisconnect(accountID string) {
	m.clearCaptchaFeedback(accountID)
	m.mu.Lock()
	if rt := m.runtimes[accountID]; rt != nil {
		rt.Connected = false
		if !m.desiredRun[accountID] {
			rt.Running = false
		}
	}
	m.mu.Unlock()
	m.notifyUI()
}

func (m *Manager) onSwarmSessionStopped(accountID, reason string) {
	m.mu.Lock()
	wasDesired := m.desiredRun[accountID]
	m.desiredRun[accountID] = false
	if rt := m.runtimes[accountID]; rt != nil && rt.Headless {
		rt.Running = false
		rt.Connected = false
		rt.PID = 0
		if strings.TrimSpace(reason) != "" {
			rt.StatusText = reason
		}
	}
	completedCleanly := strings.HasPrefix(strings.TrimSpace(reason), "Completed(")
	fatalAuth := strings.HasPrefix(strings.TrimSpace(reason), "FatalAuth(")
	if fatalAuth {
		m.batchFailRounds[accountID] = maxBatchFailRounds
	} else if wasDesired && !completedCleanly {
		m.batchFailRounds[accountID]++
		cd := model.NowMs() + 15_000
		if cd > m.batchCooldownUntil[accountID] {
			m.batchCooldownUntil[accountID] = cd
		}
	}
	m.mu.Unlock()
	if fatalAuth && strings.TrimSpace(reason) != "" {
		m.store.SetAccountStatusNote(accountID, "Lỗi đăng nhập: "+reason)
	}
	if wasDesired && strings.TrimSpace(reason) != "" {
		acc, _ := m.store.GetAccountWithPassword(accountID)
		m.addLog("warn", accountID, acc.Username, "Phiên ẩn dừng: "+reason)
	}
	m.wakeBatch()
	m.notifyUI()
}

func (m *Manager) onSwarmCrash(reason string) {
	m.mu.Lock()
	var affected []string
	for id, rt := range m.runtimes {
		if rt.Running && rt.Headless {
			rt.Running = false
			rt.Connected = false
			rt.PID = 0
			rt.StatusText = reason
			m.desiredRun[id] = false
			affected = append(affected, id)
		}
	}
	m.mu.Unlock()
	if len(affected) > 0 {
		m.addLog("err", "", "", fmt.Sprintf("%s (ảnh hưởng %d acc ẩn)", reason, len(affected)))
		m.wakeBatch()
		m.notifyUI()
	}
}

func (m *Manager) supervisorLoop() {
	tk := time.NewTicker(3 * time.Second)
	defer tk.Stop()
	for {
		select {
		case <-m.ctx.Done():
			return
		case <-tk.C:
			m.sweepRuntimes()
		}
	}
}

func (m *Manager) sweepRuntimes() {
	cfg := m.store.GetSettings()
	lagMs := int64(cfg.CheckLagSec) * 1000
	now := model.NowMs()

	var deadIDs []string
	var stuckIDs []string
	changed := false

	m.mu.Lock()
	for id, rt := range m.runtimes {
		if !rt.Running {
			continue
		}
		if rt.Headless {
			if !m.swarm.IsAlive() {
				deadIDs = append(deadIDs, id)
				continue
			}
			if !rt.Connected && now-rt.StartedAt > 25_000 {
				stuckIDs = append(stuckIDs, id)
				continue
			}
		} else {
			if rt.PID > 0 && !desktop.IsProcessAlive(rt.PID) {
				deadIDs = append(deadIDs, id)
				continue
			}
			if rt.PID > 0 {
				ram := desktop.GetProcessMemoryMB(rt.PID)
				if ram != rt.RamMB {
					rt.RamMB = ram
					changed = true
				}
				if rt.HWND == 0 {
					rt.HWND = desktop.FindMainWindowByPID(rt.PID)
					if rt.HWND != 0 && rt.WindowTitle != "" {
						desktop.SetWindowTitle(rt.HWND, rt.WindowTitle)
					}
				}
			}
		}
		if lagMs > 0 && rt.LastHeartbeat > 0 && now-rt.LastHeartbeat > lagMs {
			stuckIDs = append(stuckIDs, id)
		}
	}
	m.mu.Unlock()

	for _, id := range deadIDs {
		m.StopAccount(id, "Tiến trình đã thoát")
	}
	for _, id := range stuckIDs {
		acc, _ := m.store.GetAccountWithPassword(id)
		m.addLog("warn", id, acc.Username, fmt.Sprintf("Không có nhịp phản hồi quá %ds — tự tắt", cfg.CheckLagSec))
		m.StopAccount(id, "Timeout không phản hồi")
	}
	if changed {
		m.notifyUI()
	}
}

func (m *Manager) batchLoop() {
	tk := time.NewTicker(1500 * time.Millisecond)
	defer tk.Stop()
	for {
		select {
		case <-m.ctx.Done():
			return
		case <-m.batchWake:
			m.tickBatch()
		case <-tk.C:
			m.tickBatch()
		}
	}
}

func (m *Manager) tickBatch() {
	now := model.NowMs()
	cfg := m.store.GetSettings()
	accs := m.store.GetAccounts()
	accByID := make(map[string]model.Account, len(accs))
	for _, a := range accs {
		accByID[a.ID] = a
	}

	m.mu.RLock()
	running := m.batchRunning
	headless := m.batchHeadless
	activeCount := 0
	runningByIP := make(map[string]int)
	runningMap := make(map[string]bool, len(m.runtimes))
	for id, rt := range m.runtimes {
		if rt.Running {
			activeCount++
			runningMap[id] = true
			if a, ok := accByID[id]; ok {
				bkt := m.ipBucketForBatch(a, cfg)
				runningByIP[bkt]++
			}
		}
	}
	cooldownSnap := make(map[string]int64, len(m.batchCooldownUntil))
	for id, until := range m.batchCooldownUntil {
		cooldownSnap[id] = until
	}
	failRoundsSnap := make(map[string]int, len(m.batchFailRounds))
	for id, cnt := range m.batchFailRounds {
		failRoundsSnap[id] = cnt
	}
	m.mu.RUnlock()
	if !running {
		return
	}

	maxPerIP := cfg.MaxAccPerProxy
	if maxPerIP <= 0 {
		maxPerIP = 5
	}
	homeCap := maxHomeConcurrent
	if maxPerIP < homeCap {
		homeCap = maxPerIP
	}

	var nextIDs []string
	pendingTotal := 0
	queuedByIP := make(map[string]int)
	for _, a := range accs {
		if !a.Enabled {
			continue
		}
		if len(model.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled)) == 0 {
			continue
		}
		if failRoundsSnap[a.ID] >= maxBatchFailRounds {
			continue
		}
		pendingTotal++
		if runningMap[a.ID] {
			continue
		}
		if until := cooldownSnap[a.ID]; until > now {
			continue
		}
		if activeCount+len(nextIDs) >= cfg.MaxTabs {
			continue
		}
		bkt := m.ipBucketForBatch(a, cfg)
		if bkt == "home" {
			if runningByIP[bkt]+queuedByIP[bkt] >= homeCap {
				continue
			}
		} else if !strings.HasPrefix(bkt, "sticky:") {
			if runningByIP[bkt]+queuedByIP[bkt] >= maxPerIP {
				continue
			}
		}
		queuedByIP[bkt]++
		nextIDs = append(nextIDs, a.ID)
	}

	if pendingTotal == 0 && activeCount == 0 {
		m.mu.Lock()
		m.batchRunning = false
		m.mu.Unlock()
		sum := m.GetSummary()
		doneMsg := fmt.Sprintf("Hoàn tất Batch Nhập Code: %d OK · %d Đã dùng · %d Lỗi (%d/%d acc xong)",
			sum.TotalCodesOK, sum.TotalCodesUsed, sum.TotalCodesFail, sum.DoneAccounts, sum.TotalAccounts)
		m.addLog("ok", "", "", doneMsg)
		if cfg.TelegramEnabled && cfg.TelegramToken != "" && cfg.TelegramChatID != "" {
			go func(tok, chat, txt string) {
				_ = m.telegram.Send(tok, chat, "", 0, notify.FormatAlert("DONE", "Auto Nhập Code hoàn tất", txt))
			}(cfg.TelegramToken, cfg.TelegramChatID, doneMsg)
		}
		m.notifyUI()
		return
	}

	for i, id := range nextIDs {
		m.mu.RLock()
		still := m.batchRunning
		m.mu.RUnlock()
		if !still {
			return
		}
		h := headless
		if err := m.StartAccount(id, &h); err != nil {
			m.addLog("warn", id, "", "Bỏ qua trong batch: "+err.Error())
		}
		if i+1 < len(nextIDs) {
			select {
			case <-m.ctx.Done():
				return
			case <-time.After(time.Duration(cfg.StaggerMs) * time.Millisecond):
			}
		}
	}
}
