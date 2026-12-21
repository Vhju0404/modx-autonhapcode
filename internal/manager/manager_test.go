package manager

import (
	"sync"
	"testing"

	"auto-nhap-code/internal/model"
	"auto-nhap-code/internal/socket"
	"auto-nhap-code/internal/store"
)

func TestStopCutsAcrossStartAndLateTelemetryDoesNotResurrect(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.GiftCodes = model.ParseGiftCodeLines("baohiem200")
	cfg.GameExePath = "nonexistent_NroClient250.exe"
	_, _ = st.SaveSettings(cfg)

	acc, err := st.UpsertAccount(model.Account{
		Username: "race_user",
		Password: "pw",
		Server:   "super3",
		Enabled:  true,
	})
	if err != nil {
		t.Fatalf("UpsertAccount: %v", err)
	}

	mgr := New(st, t.TempDir(), nil)
	inHook := make(chan struct{})
	releaseHook := make(chan struct{})
	mgr.beforeLaunchHook = func(accountID string) {
		close(inHook)
		<-releaseHook
	}

	var wg sync.WaitGroup
	wg.Add(1)
	go func() {
		defer wg.Done()
		h := false
		_ = mgr.StartAccount(acc.ID, &h)
	}()

	<-inHook
	mgr.StopAccount(acc.ID, "Dừng cắt ngang")
	close(releaseHook)
	wg.Wait()

	// Late hello & telemetry after stop MUST be rejected and NOT flip Running back to true.
	if mgr.canAcceptHello(acc.ID, acc.Username, 999, ComputeSessionSig(acc.ID)) {
		t.Fatalf("canAcceptHello must reject stopped account")
	}
	mgr.onHello(acc.ID, acc.Username, 999, ComputeSessionSig(acc.ID))
	mgr.onTelemetry(acc.ID, socket.TelemetryPayload{
		CharID:     123,
		CharName:   "Ghost",
		MapID:      5,
		FSMState:   "MoveToSanta",
		StatusText: "Stale telemetry",
	})

	rows := mgr.GetRows()
	if len(rows) != 1 || rows[0].Runtime.Running || rows[0].Runtime.Connected {
		t.Fatalf("stopped account resurrected by late telemetry: %+v", rows[0].Runtime)
	}
}

func TestCodeResultAndAccountDonePersist(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.GiftCodes = model.ParseGiftCodeLines("baohiem200\nbunolientuc | super3")
	cfg.AutoStopWhenDone = false
	_, _ = st.SaveSettings(cfg)

	acc, _ := st.UpsertAccount(model.Account{
		Username: "u1",
		Password: "p1",
		Server:   "super3",
		Enabled:  true,
	})
	mgr := New(st, t.TempDir(), nil)
	mgr.onCodeResult(acc.ID, socket.CodeResultPayload{
		CharID:   42,
		CharName: "TestChar",
		Code:     "baohiem200",
		Status:   model.CodeStatusOK,
		Message:  "Bạn nhận được quà",
		BagDelta: 1,
		BagFree:  19,
	})
	mgr.onCodeResult(acc.ID, socket.CodeResultPayload{
		CharID:   42,
		CharName: "TestChar",
		Code:     "bunolientuc",
		Status:   model.CodeStatusUsed,
		Message:  "Mã quà tặng đã được sử dụng",
		BagFree:  19,
	})

	rows := mgr.GetRows()
	if rows[0].OkCount != 1 || rows[0].UsedCount != 1 || rows[0].PendingCount != 0 {
		t.Fatalf("unexpected counts: ok=%d used=%d pending=%d", rows[0].OkCount, rows[0].UsedCount, rows[0].PendingCount)
	}
}

func TestPrivacyModeWindowTitleMasking(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, _ := st.UpsertAccount(model.Account{
		Username: "demo_user_01",
		Password: "pw",
		Server:   "sv7",
		Enabled:  true,
	})
	sv, _ := st.ResolveServer("sv7")
	mgr := New(st, t.TempDir(), nil)

	masked := mgr.windowTitleForAccount(acc, sv, true)
	if masked != "MODX-CODE | Acc #01 | Vũ trụ 7" {
		t.Fatalf("masked title leaked or mismatch: %q", masked)
	}
	plain := mgr.windowTitleForAccount(acc, sv, false)
	if plain != "MODX-CODE | demo_user_01 | Vũ trụ 7" {
		t.Fatalf("plain title mismatch: %q", plain)
	}
}

func TestProxyAuto5PerIPStickyAndFailClosed(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	_, _ = st.AddProxies([]model.ProxyItem{
		{Raw: "1.1.1.1:8001", Type: "http", Host: "1.1.1.1", Port: 8001, Status: "live"},
		{Raw: "2.2.2.2:8002", Type: "http", Host: "2.2.2.2", Port: 8002, Status: "live"},
	})
	accs := make([]model.Account, 10)
	for i := 0; i < 10; i++ {
		accs[i], _ = st.UpsertAccount(model.Account{
			Username: "u" + string(rune('a'+i)),
			Password: "pw",
			Server:   "super3",
			ProxyID:  "auto",
			Enabled:  true,
		})
	}
	mgr := New(st, t.TempDir(), nil)
	// Acc 0..4 -> Proxy 1, Acc 5..9 -> Proxy 2 (5 acc / 1 IP)
	for i := 0; i < 5; i++ {
		_, _, lbl, bkt, err := mgr.resolveProxyForAccount(accs[i])
		if err != nil || bkt != "1.1.1.1:8001" || lbl != "1.1.1.1:8001" {
			t.Fatalf("acc %d expected 1.1.1.1:8001, got lbl=%q bkt=%q err=%v", i, lbl, bkt, err)
		}
	}
	for i := 5; i < 10; i++ {
		_, _, lbl, bkt, err := mgr.resolveProxyForAccount(accs[i])
		if err != nil || bkt != "2.2.2.2:8002" || lbl != "2.2.2.2:8002" {
			t.Fatalf("acc %d expected 2.2.2.2:8002, got lbl=%q bkt=%q err=%v", i, lbl, bkt, err)
		}
	}

	// Sticky template (FlashProxy -session-...) cấp session riêng từng acc
	st2, _ := store.New(t.TempDir())
	_, _ = st2.AddProxies([]model.ProxyItem{{
		Raw:      "lite.flashproxy.io:9696:user-country-VN-session-old12345:pass",
		Type:     "http",
		Host:     "lite.flashproxy.io",
		Port:     9696,
		Username: "user-country-VN-session-old12345",
		Password: "pass",
		Status:   "live",
	}})
	a1, _ := st2.UpsertAccount(model.Account{Username: "f1", Password: "p", Server: "super3", ProxyID: "auto", Enabled: true})
	a2, _ := st2.UpsertAccount(model.Account{Username: "f2", Password: "p", Server: "super3", ProxyID: "auto", Enabled: true})
	m2 := New(st2, t.TempDir(), nil)
	r1, _, l1, b1, e1 := m2.resolveProxyForAccount(a1)
	r2, _, l2, b2, e2 := m2.resolveProxyForAccount(a2)
	if e1 != nil || e2 != nil || r1 == r2 || b1 == b2 || l1 == l2 {
		t.Fatalf("sticky proxy must allocate distinct sessions per acc: r1=%q r2=%q l1=%q l2=%q", r1, r2, l1, l2)
	}

	// All DIE -> Fail-Closed (cấm rơi về IP thật)
	pxs := st2.GetProxies()
	st2.UpdateProxyCheck(pxs[0].ID, "http", "die", 0)
	if _, _, _, _, err := m2.resolveProxyForAccount(a1); err == nil {
		t.Fatalf("expected fail-closed error when all proxies in pool are DIE")
	}
}

func TestCompletedSwarmStopDoesNotDoubleCountFailRound(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	cfg := st.GetSettings()
	cfg.GiftCodes = model.ParseGiftCodeLines("baohiem200")
	cfg.AutoStopWhenDone = false
	_, _ = st.SaveSettings(cfg)

	acc, _ := st.UpsertAccount(model.Account{Username: "u_done", Password: "p", Server: "super3", Enabled: true})
	mgr := New(st, t.TempDir(), nil)
	mgr.mu.Lock()
	mgr.desiredRun[acc.ID] = true
	mgr.runtimes[acc.ID] = &model.AccountRuntime{AccountID: acc.ID, Running: true, Headless: true}
	mgr.mu.Unlock()

	mgr.onCodeResult(acc.ID, socket.CodeResultPayload{
		Code:    "baohiem200",
		Status:  model.CodeStatusError,
		Message: "Hết thời gian chờ phản hồi server",
	})
	mgr.onAccountDone(acc.ID, socket.AccountDonePayload{
		FailCount: 1,
		Reason:    "Hoàn tất 1 mã (0 OK · 0 đã dùng · 1 lỗi)",
	})
	mgr.onSwarmSessionStopped(acc.ID, `Completed("Hoàn tất 1 mã (0 OK · 0 đã dùng · 1 lỗi)")`)

	mgr.mu.RLock()
	rounds := mgr.batchFailRounds[acc.ID]
	mgr.mu.RUnlock()
	if rounds != 1 {
		t.Fatalf("expected batchFailRounds=1 after Completed stop, got %d", rounds)
	}
}

func TestFatalErrorBlocksBatchRelaunchAndPersistsNote(t *testing.T) {
	st, err := store.New(t.TempDir())
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	acc, _ := st.UpsertAccount(model.Account{Username: "bad_user", Password: "bad", Server: "sv7", Enabled: true})
	mgr := New(st, t.TempDir(), nil)
	mgr.mu.Lock()
	mgr.desiredRun[acc.ID] = true
	mgr.runtimes[acc.ID] = &model.AccountRuntime{AccountID: acc.ID, Running: true}
	mgr.mu.Unlock()

	mgr.onEvent(acc.ID, socket.EventPayload{
		Kind:    "fatal_error",
		Message: "Thông tin tài khoản hoặc mật khẩu không chính xác [4]",
	})

	mgr.mu.RLock()
	rounds := mgr.batchFailRounds[acc.ID]
	mgr.mu.RUnlock()
	if rounds < maxBatchFailRounds {
		t.Fatalf("fatal_error must block batch relaunch (rounds >= %d), got %d", maxBatchFailRounds, rounds)
	}
	saved, ok := st.GetAccountWithPassword(acc.ID)
	if !ok || saved.LastStatusNote == "" {
		t.Fatalf("fatal_error must persist LastStatusNote on account, got %q", saved.LastStatusNote)
	}
}
