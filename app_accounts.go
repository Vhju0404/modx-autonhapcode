package main

import (
	"context"
	"errors"
	"strings"
	"time"

	"auto-nhap-code/internal/model"
	"auto-nhap-code/internal/proxy"
)

// ImportAccountsRequest dữ liệu nhập hàng loạt acc từ Web QLTK.
type ImportAccountsRequest struct {
	RawText       string `json:"raw_text"`
	DefaultServer string `json:"default_server"`
	DefaultProxy  string `json:"default_proxy"`
	DefaultTag    string `json:"default_tag"`
}

// ImportAccounts phân tích từng dòng user|pass|server|proxy (chấp nhận dấu |, :, ;, tab).
func (a *App) ImportAccounts(req ImportAccountsRequest) (int, error) {
	lines := strings.Split(strings.ReplaceAll(req.RawText, "\r\n", "\n"), "\n")
	defSv := model.NormalizeServerID(req.DefaultServer)
	defPx := strings.TrimSpace(req.DefaultProxy)
	if defPx == "" {
		defPx = "auto"
	}
	added := 0
	for _, line := range lines {
		s := strings.TrimSpace(line)
		if s == "" || strings.HasPrefix(s, "#") || strings.HasPrefix(s, "//") {
			continue
		}
		var parts []string
		switch {
		case strings.Contains(s, "|"):
			parts = strings.Split(s, "|")
		case strings.Contains(s, "\t"):
			parts = strings.Split(s, "\t")
		case strings.Contains(s, ";"):
			parts = strings.Split(s, ";")
		default:
			parts = strings.Split(s, ":")
		}
		if len(parts) < 2 {
			continue
		}
		user := strings.TrimSpace(parts[0])
		pass := strings.TrimSpace(parts[1])
		if user == "" || pass == "" {
			continue
		}
		sv := defSv
		if len(parts) >= 3 && strings.TrimSpace(parts[2]) != "" {
			sv = model.NormalizeServerID(parts[2])
		}
		pxID := defPx
		customPx := ""
		if len(parts) >= 4 && strings.TrimSpace(parts[3]) != "" {
			p := strings.TrimSpace(parts[3])
			if !strings.EqualFold(p, "home") && !strings.EqualFold(p, "direct") {
				customPx = p
				pxID = ""
			}
		}
		if _, err := a.store.UpsertAccount(model.Account{
			Username:    user,
			Password:    pass,
			Server:      sv,
			ProxyID:     pxID,
			CustomProxy: customPx,
			Tag:         strings.TrimSpace(req.DefaultTag),
			Enabled:     true,
		}); err == nil {
			added++
		}
	}
	if added == 0 {
		return 0, errors.New("không có dòng tài khoản hợp lệ (định dạng: taikhoan|matkhau hoặc taikhoan|matkhau|server|proxy)")
	}
	a.BroadcastStateChange()
	return added, nil
}

// ImportProxies phân tích danh sách proxy HTTP/SOCKS5.
func (a *App) ImportProxies(rawText, defaultType string) (int, error) {
	lines := strings.Split(strings.ReplaceAll(rawText, "\r\n", "\n"), "\n")
	var items []model.ProxyItem
	for _, line := range lines {
		s := strings.TrimSpace(line)
		if s == "" || strings.HasPrefix(s, "#") {
			continue
		}
		it, err := proxy.ParseLine(s, defaultType)
		if err != nil {
			continue
		}
		items = append(items, it)
	}
	if len(items) == 0 {
		return 0, errors.New("không có dòng proxy hợp lệ (vd: ip:port hoặc ip:port:user:pass)")
	}
	n, err := a.store.AddProxies(items)
	if err != nil {
		return 0, err
	}
	a.BroadcastStateChange()
	return n, nil
}

// CheckAllProxies kiểm tra sống/chết toàn bộ danh sách proxy với server NRO thật.
func (a *App) CheckAllProxies() int {
	list := a.store.GetProxies()
	if len(list) == 0 {
		return 0
	}
	targetHost := "dragon1.teamobi.com"
	targetPort := 14445
	if sv, ok := a.store.ResolveServer("sv1"); ok {
		targetHost = sv.Host
		targetPort = sv.Port
	}
	ctx, cancel := context.WithTimeout(context.Background(), 25*time.Second)
	defer cancel()
	checked := proxy.CheckBatch(ctx, list, targetHost, targetPort, 12)
	live := 0
	for _, p := range checked {
		a.store.UpdateProxyCheck(p.ID, p.Type, p.Status, p.PingMs)
		if p.Status == "live" {
			live++
		}
	}
	a.BroadcastStateChange()
	return live
}
