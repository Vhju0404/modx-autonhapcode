package captcha

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"net/url"
	"regexp"
	"strings"
	"time"
)

const (
	feedbackTimeout       = 6 * time.Second
	maxFeedbackImageBytes = 64 * 1024
)

var reSha256Hex = regexp.MustCompile(`^[0-9a-fA-F]{64}$`)

type SolveResult struct {
	Answer    string
	SampleID  string
	LatencyMs int64
}

type FeedbackPayload struct {
	SampleID  string
	OK        bool
	Predicted string
	ImageB64  string
}

func IsValidSampleID(id string) bool {
	return reSha256Hex.MatchString(strings.TrimSpace(id))
}

func SHA256Base64Bytes(rawB64 string) string {
	s := strings.TrimSpace(rawB64)
	if s == "" {
		return ""
	}
	if strings.HasPrefix(s, "data:") {
		if idx := strings.IndexByte(s, ','); idx >= 0 {
			s = s[idx+1:]
		}
	}
	s = strings.ReplaceAll(strings.ReplaceAll(strings.ReplaceAll(s, "\r", ""), "\n", ""), " ", "")
	decoded, err := base64.StdEncoding.DecodeString(s)
	if err != nil {
		decoded, err = base64.RawStdEncoding.DecodeString(s)
		if err != nil || len(decoded) == 0 {
			return ""
		}
	}
	sum := sha256.Sum256(decoded)
	return hex.EncodeToString(sum[:])
}

func FeedbackURL(rawSolveURL string) string {
	target := EffectiveURL(rawSolveURL)
	u, err := url.Parse(target)
	if err != nil || (u.Scheme != "http" && u.Scheme != "https") || strings.TrimSpace(u.Host) == "" {
		return ""
	}
	return u.Scheme + "://" + u.Host + "/api/feedback"
}

func SendFeedback(ctx context.Context, rawSolveURL, apiKey string, fb FeedbackPayload) error {
	sid := strings.ToLower(strings.TrimSpace(fb.SampleID))
	key := strings.TrimSpace(apiKey)
	if !IsValidSampleID(sid) || key == "" {
		return nil
	}
	fbURL := FeedbackURL(rawSolveURL)
	if fbURL == "" {
		return errors.New("URL phản hồi Captcha không hợp lệ")
	}
	if ctx == nil {
		ctx = context.Background()
	}

	bodyMap := map[string]interface{}{
		"sample_id": sid,
		"ok":        fb.OK,
	}
	if !fb.OK {
		if pred := strings.TrimSpace(fb.Predicted); pred != "" {
			bodyMap["predicted"] = pred
		}
		if img := strings.TrimSpace(fb.ImageB64); img != "" && len(img) <= (maxFeedbackImageBytes*4/3)+64 {
			bodyMap["image_base64"] = img
		}
	}
	rawBody, err := json.Marshal(bodyMap)
	if err != nil {
		return err
	}

	req, err := http.NewRequestWithContext(ctx, http.MethodPost, fbURL, bytes.NewReader(rawBody))
	if err != nil {
		return err
	}
	req.Header.Set("Content-Type", "application/json")
	req.Header.Set("User-Agent", clientUserAgent)
	req.Header.Set("X-API-Key", key)

	client := &http.Client{Timeout: feedbackTimeout}
	resp, err := client.Do(req)
	if err != nil {
		return err
	}
	defer resp.Body.Close()
	_, _ = io.Copy(io.Discard, io.LimitReader(resp.Body, 4096))
	if resp.StatusCode >= 400 {
		return errors.New(http.StatusText(resp.StatusCode))
	}
	return nil
}
