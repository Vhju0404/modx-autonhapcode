package captcha

import (
	"context"
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestSolveWithMetaAndSendFeedback(t *testing.T) {
	const sid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
	var got []map[string]interface{}
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/api/solve-text":
			w.Header().Set("X-Sample-Id", sid)
			_, _ = w.Write([]byte("true|13579"))
		case "/api/feedback":
			if r.Header.Get("X-API-Key") != "ab_good" {
				w.WriteHeader(http.StatusForbidden)
				return
			}
			var body map[string]interface{}
			if json.NewDecoder(r.Body).Decode(&body) != nil {
				w.WriteHeader(http.StatusBadRequest)
				return
			}
			got = append(got, body)
			_, _ = w.Write([]byte(`{"ok":true,"recorded":true}`))
		default:
			http.NotFound(w, r)
		}
	}))
	defer srv.Close()

	u := srv.URL + "/api/solve-text"
	res, err := SolveBase64WithMeta(context.Background(), u, "ab_good", "iVBORw0KGgo=")
	if err != nil || res.Answer != "13579" || res.SampleID != sid {
		t.Fatalf("SolveBase64WithMeta mismatch: %+v err=%v", res, err)
	}
	if err := SendFeedback(context.Background(), u, "ab_good", FeedbackPayload{SampleID: sid, OK: true}); err != nil {
		t.Fatalf("SendFeedback ok: %v", err)
	}
	if err := SendFeedback(context.Background(), u, "ab_good", FeedbackPayload{SampleID: sid, OK: false, Predicted: "13579", ImageB64: "iVBORw0KGgo="}); err != nil {
		t.Fatalf("SendFeedback wrong: %v", err)
	}
	if len(got) != 2 || got[0]["ok"] != true || got[1]["ok"] != false || got[1]["predicted"] != "13579" {
		t.Fatalf("unexpected feedback payloads: %+v", got)
	}
}
