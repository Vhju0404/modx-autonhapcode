package main

import (
	"bytes"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"

	"auto-nhap-code/internal/store"
)

func TestHTTPBootstrapImportCodesAndAccounts(t *testing.T) {
	dir := t.TempDir()
	st, err := store.New(dir)
	if err != nil {
		t.Fatalf("store.New: %v", err)
	}
	app := NewApp(st, dir, nil)
	h := app.BuildHandler()

	// 1. Import gift codes
	codeBody, _ := json.Marshal(map[string]interface{}{
		"raw_text": "baohiem200\nbunolientuc | super3, sv2, sv15",
		"replace":  true,
	})
	req := httptest.NewRequest(http.MethodPost, "/api/codes/import", bytes.NewReader(codeBody))
	rec := httptest.NewRecorder()
	h.ServeHTTP(rec, req)
	if rec.Code != 200 {
		t.Fatalf("codes/import status=%d body=%s", rec.Code, rec.Body.String())
	}

	// 2. Import accounts
	accBody, _ := json.Marshal(map[string]interface{}{
		"raw_text":       "user1@gmail.com|pass1|super3\nuser2@gmail.com|pass2|sv7",
		"default_server": "sv1",
	})
	req2 := httptest.NewRequest(http.MethodPost, "/api/accounts/import", bytes.NewReader(accBody))
	rec2 := httptest.NewRecorder()
	h.ServeHTTP(rec2, req2)
	if rec2.Code != 200 {
		t.Fatalf("accounts/import status=%d body=%s", rec2.Code, rec2.Body.String())
	}

	// 3. Verify bootstrap computes applicable counts per server
	req3 := httptest.NewRequest(http.MethodGet, "/api/bootstrap", nil)
	rec3 := httptest.NewRecorder()
	h.ServeHTTP(rec3, req3)
	if rec3.Code != 200 {
		t.Fatalf("bootstrap status=%d", rec3.Code)
	}
	var boot BootstrapPayload
	if err := json.Unmarshal(rec3.Body.Bytes(), &boot); err != nil {
		t.Fatalf("decode bootstrap: %v", err)
	}
	if len(boot.Rows) != 2 {
		t.Fatalf("expected 2 rows, got %d", len(boot.Rows))
	}
	if boot.Rows[0].Applicable != 2 || boot.Rows[1].Applicable != 1 {
		t.Fatalf("expected super3=2 applicable, sv7=1 applicable; got %d and %d", boot.Rows[0].Applicable, boot.Rows[1].Applicable)
	}

	// 4. Verify FlashProxy format with hyphens/underscores imports cleanly
	pxBody, _ := json.Marshal(map[string]interface{}{
		"raw_text":     "lite.flashproxy.io:9696:demo000001-country-VN-state-Hai_Phong-city-Haiphong-time-10-session-abcd1234:demopass12",
		"default_type": "http",
	})
	req4 := httptest.NewRequest(http.MethodPost, "/api/proxies/import", bytes.NewReader(pxBody))
	rec4 := httptest.NewRecorder()
	h.ServeHTTP(rec4, req4)
	if rec4.Code != 200 {
		t.Fatalf("proxies/import status=%d body=%s", rec4.Code, rec4.Body.String())
	}
	if len(st.GetProxies()) != 1 {
		t.Fatalf("expected 1 proxy stored, got %d", len(st.GetProxies()))
	}
}
