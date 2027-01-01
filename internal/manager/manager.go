package manager

import (
	"context"
	"errors"
	"fmt"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"auto-nhap-code/internal/desktop"
	"auto-nhap-code/internal/model"
	"auto-nhap-code/internal/notify"
	"auto-nhap-code/internal/socket"
	"auto-nhap-code/internal/store"
)

const (
	maxLogs            = 400
	maxHomeConcurrent  = 4
	maxBatchFailRounds = 3
	brandTitle         = "MOD X"
	brandTeam          = "H TEAM"
	brandKey           = "HX9#2026!HTEAM@MODX"
)

func ComputeSessionSig(accountID string) string {
	s := fmt.Sprintf("%s:%s:%s:GC:%s", brandTitle, brandTeam, brandKey, strings.TrimSpace(accountID))
	var h uint64 = 14695981039346656037
	for i := 0; i < len(s); i++ {
		h ^= uint64(s[i])
		h *= 1099511628211
	}
	return fmt.Sprintf("%016x", h)
}

// Manager điều phối tiến trình C# .NET 10 / Rust IOCP, Socket IPC và vòng xoay Batch nhập code.
type Manager struct {
	store      *store.Store
	runtimeDir string
	onChange   func()
	telegram   *notify.TelegramClient

	ctx    context.Context
	cancel context.CancelFunc
	hub    *socket.Hub
	swarm  *desktop.SwarmDaemon

	mu                 sync.RWMutex
	runtimes           map[string]*model.AccountRuntime
	desiredRun         map[string]bool
	sessionGen         map[string]uint64
	restarts           map[string]int
	batchCooldownUntil map[string]int64
	batchFailRounds    map[string]int
	lastLaunchByIP     map[string]time.Time
	batchRunning       bool
	batchHeadless      bool
	batchWake          chan struct{}
	manualStartGen     uint64
	logs               []model.LogEntry

	stickyMu       sync.Mutex
	stickySessions map[string]string
	captchaGate    *captchaGateState

	// Hook tùy chọn cho bài test chaos race (nil trên production).
	beforeLaunchHook func(accountID string)
}

func New(st *store.Store, dataDir string, onChange func()) *Manager {
	ctx, cancel := context.WithCancel(context.Background())
	m := &Manager{
		store:      st,
		runtimeDir: filepath.Join(dataDir, "runtime"),
		onChange:   onChange,
		telegram:   notify.NewTelegramClient(),
		ctx:        ctx,
		cancel:     cancel,
		runtimes:           make(map[string]*model.AccountRuntime),
		desiredRun:         make(map[string]bool),
		sessionGen:         make(map[string]uint64),
		restarts:           make(map[string]int),
		batchCooldownUntil: make(map[string]int64),
		batchFailRounds:    make(map[string]int),
		lastLaunchByIP:     make(map[string]time.Time),
		batchWake:          make(chan struct{}, 1),
		stickySessions:     make(map[string]string),
		captchaGate:        newCaptchaGateState(),
	}
	m.swarm = desktop.NewSwarmDaemon(m.onSwarmSessionStopped, m.onSwarmCrash)
	cfg := st.GetSettings()
	m.hub = socket.NewHub(cfg.SocketPort, socket.Handlers{
		CanAcceptHello: m.canAcceptHello,
		OnHello:        m.onHello,
		OnTelemetry:    m.onTelemetry,
		OnCodeResult:   m.onCodeResult,
		OnAccountDone:  m.onAccountDone,
		OnEvent:        m.onEvent,
		OnCaptcha:      m.onCaptcha,
		OnDisconnect:   m.onDisconnect,
	})
	return m
}

func (m *Manager) Start() error {
	if err := m.hub.Start(m.ctx); err != nil {
		return err
	}
	go m.supervisorLoop()
	go m.batchLoop()
	m.addLog("info", "", "", fmt.Sprintf("Socket IPC sẵn sàng tại 127.0.0.1:%d", m.hub.Port()))
	return nil
}

func (m *Manager) Shutdown() {
	m.StopBatch()
	m.StopAll()
	m.cancel()
	if m.hub != nil {
		m.hub.Close()
	}
	if m.swarm != nil {
		m.swarm.Shutdown()
	}
}

func (m *Manager) notifyUI() {
	if m.onChange != nil {
		m.onChange()
	}
}

func (m *Manager) wakeBatch() {
	select {
	case m.batchWake <- struct{}{}:
	default:
	}
}

func (m *Manager) StartAccount(accountID string, headlessOverride *bool) error {
	acc, ok := m.store.GetAccountWithPassword(accountID)
	if !ok {
		return errors.New("không tìm thấy tài khoản")
	}
	sv, ok := m.store.ResolveServer(acc.Server)
	if !ok {
		return fmt.Errorf("không tìm thấy máy chủ %s", acc.Server)
	}
	cfg := m.store.GetSettings()
	pending := model.PendingCodesForAccount(cfg.GiftCodes, acc, cfg.SkipAlreadyHandled)
	if len(pending) == 0 {
		applicable := model.ApplicableCodesForServer(cfg.GiftCodes, acc.Server)
		if len(applicable) == 0 {
			return fmt.Errorf("chưa có mã quà tặng nào áp dụng cho %s", sv.Name)
		}
		return fmt.Errorf("tài khoản %s đã xử lý hết %d mã (bấm Reset mã nếu muốn chạy lại)", acc.Username, len(applicable))
	}

	pxRaw, pxType, pxLabel, ipBucket, err := m.resolveProxyForAccount(acc)
	if err != nil {
		return err
	}

	headless := cfg.Headless
	if headlessOverride != nil {
		headless = *headlessOverride
	}

	now := model.NowMs()
	m.mu.Lock()
	if cur, exists := m.runtimes[accountID]; exists && cur.Running {
		m.mu.Unlock()
		return nil
	}
	m.sessionGen[accountID]++
	myGen := m.sessionGen[accountID]
	m.desiredRun[accountID] = true
	m.runtimes[accountID] = &model.AccountRuntime{
		AccountID:     accountID,
		Running:       true,
		Headless:      headless,
		Connected:     false,
		FSMState:      "Launching",
		StatusText:    "Đang khởi chạy...",
		TotalCodes:    len(pending),
		ActiveProxy:   pxLabel,
		StartedAt:     now,
		LastHeartbeat: now,
		BlackScreen:   cfg.BlackScreen,
	}
	hook := m.beforeLaunchHook
	m.mu.Unlock()
	m.notifyUI()

	if hook != nil {
		hook(accountID)
	}

	// Giãn nhịp bắt tay login tối thiểu 1200ms trên cùng 1 IP/Proxy (1-1 reg-up-vao-pt)
	if wait := m.reserveSameIPSlot(ipBucket); wait > 0 {
		select {
		case <-m.ctx.Done():
			return nil
		case <-time.After(wait):
		}
	}

	// Kiểm tra lại generation trước khi spawn (chống race khi Stop cắt ngang Start).
	m.mu.RLock()
	stillDesired := m.desiredRun[accountID] && m.sessionGen[accountID] == myGen
	m.mu.RUnlock()
	if !stillDesired {
		return nil
	}

	var pid int
	var hwnd uintptr
	var title string
	if headless {
		req := desktop.SwarmStartReq{
			AccountID:    acc.ID,
			Username:     acc.Username,
			Password:     acc.Password,
			Server:       acc.Server,
			Host:         sv.Host,
			Port:         sv.Port,
			Proxy:        desktop.FormatProxyURI(pxRaw, pxType),
			HubPort:      m.hub.Port(),
			PendingCodes: pending,
			Settings:     cfg,
		}
		pid, err = m.swarm.StartSession(cfg.GameExePath, req)
	} else {
		res, launchErr := desktop.StartGame(desktop.LaunchSpec{
			GameExePath:  cfg.GameExePath,
			RuntimeDir:   m.runtimeDir,
			Account:      acc,
			Server:       sv,
			PendingCodes: pending,
			Settings:     cfg,
			ProxyStr:     pxRaw,
			ProxyType:    pxType,
			SocketPort:   m.hub.Port(),
			WindowWidth:  cfg.WindowWidth,
			WindowHeight: cfg.WindowHeight,
			Headless:     false,
			PrivacyMode:  cfg.PrivacyMode,
			DisplayAlias: m.aliasForAccount(acc.ID),
			TitlePrefix:  "MODX-CODE",
		})
		err = launchErr
		pid = res.PID
		hwnd = res.HWND
		title = res.Title
	}

	m.mu.Lock()
	if !m.desiredRun[accountID] || m.sessionGen[accountID] != myGen {
		m.mu.Unlock()
		if err == nil {
			if headless {
				m.swarm.StopSession(accountID)
			} else if pid > 0 {
				_ = desktop.KillProcess(pid)
			}
		}
		return nil
	}
	rt := m.runtimes[accountID]
	if err != nil {
		m.desiredRun[accountID] = false
		if rt != nil {
			rt.Running = false
			rt.Connected = false
			rt.FSMState = "Error"
			rt.StatusText = err.Error()
			rt.LastError = err.Error()
		}
		m.mu.Unlock()
		m.addLog("err", accountID, acc.Username, "Lỗi mở tab: "+err.Error())
		m.notifyUI()
		return err
	}
	if rt != nil {
		rt.PID = pid
		rt.HWND = hwnd
		rt.WindowTitle = title
		rt.StatusText = "Đang kết nối vào game..."
		rt.LastHeartbeat = model.NowMs()
	}
	m.mu.Unlock()

	modeTxt := "Ẩn Rust"
	if !headless {
		modeTxt = "Hiện C#"
	}
	m.addLog("info", accountID, acc.Username, fmt.Sprintf("Đã mở [%s] (%s · %d mã chờ)", modeTxt, sv.Name, len(pending)))
	if !headless && cfg.AutoArrangeWindows {
		go func() {
			time.Sleep(1200 * time.Millisecond)
			m.ArrangeWindows()
		}()
	}
	m.notifyUI()
	return nil
}

func (m *Manager) StopAccount(accountID, reason string) {
	m.mu.Lock()
	m.desiredRun[accountID] = false
	m.sessionGen[accountID]++
	rt := m.runtimes[accountID]
	var pid int
	var headless bool
	if rt != nil {
		pid = rt.PID
		headless = rt.Headless
		rt.Running = false
		rt.Connected = false
		rt.Paused = false
		rt.PID = 0
		rt.HWND = 0
		rt.FSMState = "Stopped"
		if strings.TrimSpace(reason) != "" {
			rt.StatusText = reason
		} else {
			rt.StatusText = "Đã dừng"
		}
	}
	m.mu.Unlock()

	_ = m.hub.Send(accountID, socket.ServerCmd{Cmd: "exit", Data: map[string]string{"reason": reason}})
	if headless {
		m.swarm.StopSession(accountID)
	} else if pid > 0 {
		go func(targetPID int) {
			time.Sleep(350 * time.Millisecond)
			if desktop.IsProcessAlive(targetPID) {
				_ = desktop.KillProcess(targetPID)
			}
		}(pid)
	}
	m.wakeBatch()
	m.notifyUI()
}

func (m *Manager) StopAll() {
	m.StopBatch()
	m.mu.Lock()
	m.manualStartGen++
	ids := make([]string, 0, len(m.runtimes))
	for id, rt := range m.runtimes {
		if rt.Running || m.desiredRun[id] {
			ids = append(ids, id)
		}
	}
	m.mu.Unlock()
	for _, id := range ids {
		m.StopAccount(id, "Dừng toàn bộ")
	}
}

// StartAccountsStaggered mở danh sách acc giãn theo StaggerMs nhưng tự hủy tức thì khi StopAll được gọi.
func (m *Manager) StartAccountsStaggered(ids []string, headless *bool) (int, string) {
	if len(ids) == 0 {
		return 0, ""
	}
	if len(ids) == 1 {
		if err := m.StartAccount(ids[0], headless); err != nil {
			return 0, err.Error()
		}
		return 1, ""
	}
	m.mu.Lock()
	m.manualStartGen++
	myGen := m.manualStartGen
	m.mu.Unlock()

	started := 0
	var lastErr string
	firstIdx := -1
	for idx, id := range ids {
		if err := m.StartAccount(id, headless); err != nil {
			lastErr = err.Error()
		} else {
			started++
			firstIdx = idx
			break
		}
	}
	if firstIdx >= 0 && firstIdx+1 < len(ids) {
		rest := append([]string(nil), ids[firstIdx+1:]...)
		stagger := m.store.GetSettings().StaggerMs
		if stagger < 800 {
			stagger = 800
		}
		hl := headless
		go func() {
			for _, id := range rest {
				select {
				case <-m.ctx.Done():
					return
				case <-time.After(time.Duration(stagger) * time.Millisecond):
				}
				m.mu.RLock()
				stillActive := m.manualStartGen == myGen
				m.mu.RUnlock()
				if !stillActive {
					return
				}
				_ = m.StartAccount(id, hl)
			}
		}()
		started += len(rest)
	}
	return started, lastErr
}

func (m *Manager) StartBatch(headless bool) error {
	cfg := m.store.GetSettings()
	if len(cfg.GiftCodes) == 0 {
		return errors.New("chưa nhập mã quà tặng nào ở mục Danh Sách Mã Quà Tặng")
	}
	accs := m.store.GetAccounts()
	pendingTotal := 0
	for _, a := range accs {
		if !a.Enabled {
			continue
		}
		if len(model.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled)) > 0 {
			pendingTotal++
		}
	}
	if pendingTotal == 0 {
		return errors.New("không có tài khoản nào còn mã chờ nhập (kiểm tra bật acc hoặc bấm Reset mã)")
	}
	m.mu.Lock()
	m.batchRunning = true
	m.batchHeadless = headless
	m.batchCooldownUntil = make(map[string]int64)
	m.batchFailRounds = make(map[string]int)
	m.mu.Unlock()
	mode := "Chạy Ẩn Rust"
	if !headless {
		mode = "Chạy Hiện C#"
	}
	m.addLog("ok", "", "", fmt.Sprintf("Bắt đầu xoay vòng %d acc (%s · tối đa %d tab)", pendingTotal, mode, cfg.MaxTabs))
	m.wakeBatch()
	m.notifyUI()
	return nil
}

func (m *Manager) StopBatch() {
	m.mu.Lock()
	was := m.batchRunning
	m.batchRunning = false
	m.mu.Unlock()
	if was {
		m.addLog("warn", "", "", "Đã tắt chế độ xoay vòng Batch")
		m.notifyUI()
	}
}

func (m *Manager) BroadcastConfig() {
	cfg := m.store.GetSettings()
	accs := m.store.GetAccounts()
	for _, a := range accs {
		if !m.hub.IsConnected(a.ID) {
			continue
		}
		pending := model.PendingCodesForAccount(cfg.GiftCodes, a, cfg.SkipAlreadyHandled)
		_ = m.hub.Send(a.ID, socket.ServerCmd{
			Cmd: "config_sync",
			Data: map[string]interface{}{
				"pending_codes": pending,
				"settings":      cfg,
			},
		})
	}
}

func (m *Manager) NotifyResetCodes(ids []string, all bool) {
	m.mu.Lock()
	if all {
		m.batchCooldownUntil = make(map[string]int64)
		m.batchFailRounds = make(map[string]int)
	} else {
		for _, id := range ids {
			delete(m.batchCooldownUntil, id)
			delete(m.batchFailRounds, id)
		}
	}
	m.mu.Unlock()
	if all {
		m.hub.Broadcast(socket.ServerCmd{Cmd: "reset_codes"})
		return
	}
	for _, id := range ids {
		_ = m.hub.Send(id, socket.ServerCmd{Cmd: "reset_codes"})
	}
}

func (m *Manager) ArrangeWindows() int {
	cfg := m.store.GetSettings()
	m.mu.RLock()
	var hwnds []uintptr
	for _, rt := range m.runtimes {
		if !rt.Running || rt.Headless {
			continue
		}
		h := rt.HWND
		if h == 0 && rt.PID > 0 {
			h = desktop.FindMainWindowByPID(rt.PID)
		}
		if h != 0 {
			hwnds = append(hwnds, h)
		}
	}
	m.mu.RUnlock()
	if len(hwnds) == 0 {
		return 0
	}
	desktop.ArrangeGrid(hwnds, cfg.WindowWidth, cfg.WindowHeight)
	return len(hwnds)
}
