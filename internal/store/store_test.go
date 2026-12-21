package store

import (
	"testing"

	"auto-nhap-code/internal/model"
)

func TestGiftCodeParsingAndServerScope(t *testing.T) {
	raw := `
# comment line
baohiem200
bunolientuc | Super 3, Server 2, sv15 | code den bu
BAOHIEM200
`
	rules := model.ParseGiftCodeLines(raw)
	if len(rules) != 2 {
		t.Fatalf("expected 2 deduplicated rules, got %d: %+v", len(rules), rules)
	}
	if rules[0].Code != "baohiem200" || len(rules[0].Servers) != 0 {
		t.Fatalf("unexpected rule 0: %+v", rules[0])
	}
	if rules[1].Code != "bunolientuc" || len(rules[1].Servers) != 3 {
		t.Fatalf("unexpected rule 1: %+v", rules[1])
	}

	sv7Codes := model.ApplicableCodesForServer(rules, "7")
	if len(sv7Codes) != 1 || sv7Codes[0] != "baohiem200" {
		t.Fatalf("sv7 should only get baohiem200, got %v", sv7Codes)
	}
	s3Codes := model.ApplicableCodesForServer(rules, "Super 3")
	if len(s3Codes) != 2 || s3Codes[0] != "baohiem200" || s3Codes[1] != "bunolientuc" {
		t.Fatalf("super3 should get both codes, got %v", s3Codes)
	}
}

func TestStoreVaultEncryptAndCodeResults(t *testing.T) {
	dir := t.TempDir()
	st, err := New(dir)
	if err != nil {
		t.Fatalf("New store failed: %v", err)
	}
	cfg := st.GetSettings()
	cfg.GiftCodes = model.ParseGiftCodeLines("baohiem200\nbunolientuc | super3, sv2, sv15")
	if _, err := st.SaveSettings(cfg); err != nil {
		t.Fatalf("SaveSettings failed: %v", err)
	}

	saved, err := st.UpsertAccount(model.Account{
		Username: "tester@example.com",
		Password: "secret-password-123",
		Server:   "super3",
		Enabled:  true,
	})
	if err != nil {
		t.Fatalf("UpsertAccount failed: %v", err)
	}
	if saved.Password != "" {
		t.Fatalf("UpsertAccount must not return plaintext password")
	}

	// Reload from disk to confirm AES-256-GCM decrypt round-trip
	st2, err := New(dir)
	if err != nil {
		t.Fatalf("Reload store failed: %v", err)
	}
	withPass, ok := st2.GetAccountWithPassword(saved.ID)
	if !ok || withPass.Password != "secret-password-123" {
		t.Fatalf("password round-trip failed: ok=%v", ok)
	}

	acc1, ok := st2.RecordCodeResult(saved.ID, 1001, "GokuTest", "baohiem200", model.CodeStatusOK, "Nhan qua thanh cong", 2, 18)
	if !ok || acc1.AllCodesDone {
		t.Fatalf("expected not done yet after 1/2 codes: %+v", acc1)
	}
	acc2, ok := st2.RecordCodeResult(saved.ID, 1001, "GokuTest", "bunolientuc", model.CodeStatusUsed, "Ma da duoc su dung", 0, 18)
	if !ok || !acc2.AllCodesDone {
		t.Fatalf("expected AllCodesDone=true after 2/2 codes: %+v", acc2)
	}

	hist := st2.GetHistory(10)
	if len(hist) != 2 || hist[0].Code != "bunolientuc" || hist[1].Code != "baohiem200" {
		t.Fatalf("unexpected history order: %+v", hist)
	}

	if _, err := st2.ResetAccountCodes([]string{saved.ID}, false); err != nil {
		t.Fatalf("ResetAccountCodes failed: %v", err)
	}
	accs := st2.GetAccounts()
	if accs[0].AllCodesDone || len(accs[0].CodeResults) != 0 {
		t.Fatalf("reset failed: %+v", accs[0])
	}
}
