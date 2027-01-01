package manager

import (
	"context"
	"strings"
	"sync"
	"time"

	"auto-nhap-code/internal/captcha"
)

const captchaFeedbackWindow = 45 * time.Second

type pendingCaptchaFb struct {
	SampleID  string
	Predicted string
	ImageB64  string
	APIURL    string
	APIKey    string
	SolvedAt  time.Time
}

var captchaFbStore = struct {
	mu    sync.Mutex
	items map[string]pendingCaptchaFb
}{
	items: make(map[string]pendingCaptchaFb),
}

var sendCaptchaFeedbackFn = captcha.SendFeedback

func (m *Manager) recordCaptchaSolved(accountID, sampleID, answer, imgB64, apiURL, apiKey string) {
	sid := strings.ToLower(strings.TrimSpace(sampleID))
	if !captcha.IsValidSampleID(sid) || strings.TrimSpace(apiKey) == "" {
		return
	}
	captchaFbStore.mu.Lock()
	captchaFbStore.items[accountID] = pendingCaptchaFb{
		SampleID:  sid,
		Predicted: strings.TrimSpace(answer),
		ImageB64:  strings.TrimSpace(imgB64),
		APIURL:    apiURL,
		APIKey:    strings.TrimSpace(apiKey),
		SolvedAt:  time.Now(),
	}
	captchaFbStore.mu.Unlock()
}

func (m *Manager) onNewCaptchaImageForFeedback(accountID, imgB64 string) {
	newHash := captcha.SHA256Base64Bytes(imgB64)
	var stale *pendingCaptchaFb
	captchaFbStore.mu.Lock()
	if cur, ok := captchaFbStore.items[accountID]; ok {
		if time.Since(cur.SolvedAt) > captchaFeedbackWindow {
			delete(captchaFbStore.items, accountID)
		} else if newHash != "" && cur.SampleID != newHash {
			cp := cur
			stale = &cp
			delete(captchaFbStore.items, accountID)
		}
	}
	captchaFbStore.mu.Unlock()
	if stale != nil {
		m.dispatchCaptchaFeedback(*stale, false)
	}
}

func (m *Manager) reportCaptchaOutcome(accountID string, ok bool) {
	var cur *pendingCaptchaFb
	captchaFbStore.mu.Lock()
	if entry, exists := captchaFbStore.items[accountID]; exists {
		delete(captchaFbStore.items, accountID)
		if time.Since(entry.SolvedAt) <= captchaFeedbackWindow {
			cp := entry
			cur = &cp
		}
	}
	captchaFbStore.mu.Unlock()
	if cur != nil {
		m.dispatchCaptchaFeedback(*cur, ok)
	}
}

func (m *Manager) clearCaptchaFeedback(accountID string) {
	captchaFbStore.mu.Lock()
	delete(captchaFbStore.items, accountID)
	captchaFbStore.mu.Unlock()
}

func (m *Manager) dispatchCaptchaFeedback(entry pendingCaptchaFb, ok bool) {
	go func() {
		baseCtx := m.ctx
		if baseCtx == nil {
			baseCtx = context.Background()
		}
		ctx, cancel := context.WithTimeout(baseCtx, 8*time.Second)
		defer cancel()
		_ = sendCaptchaFeedbackFn(ctx, entry.APIURL, entry.APIKey, captcha.FeedbackPayload{
			SampleID:  entry.SampleID,
			OK:        ok,
			Predicted: entry.Predicted,
			ImageB64:  entry.ImageB64,
		})
	}()
}
