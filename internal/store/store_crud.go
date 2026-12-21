package store

import (
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"strings"
	"time"

	"auto-nhap-code/internal/model"
)

func newID(prefix string) string {
	b := make([]byte, 4)
	_, _ = rand.Read(b)
	return fmt.Sprintf("%s_%x_%d", prefix, b, time.Now().UnixNano()%100000)
}

func cloneAccount(acc model.Account, includePassword bool) model.Account {
	cp := acc
	if !includePassword {
		cp.Password = ""
		cp.PasswordEnc = ""
	}
	if len(acc.CodeResults) > 0 {
		cp.CodeResults = make(map[string]model.CodeAttemptResult, len(acc.CodeResults))
		for k, v := range acc.CodeResults {
			cp.CodeResults[k] = v
		}
	}
	return cp
}

func (s *Store) GetAccounts() []model.Account {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.Account, len(s.Accounts))
	for i, a := range s.Accounts {
		out[i] = cloneAccount(a, false)
	}
	return out
}

func (s *Store) GetAccountWithPassword(id string) (model.Account, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, a := range s.Accounts {
		if a.ID == id {
			return cloneAccount(a, true), true
		}
	}
	return model.Account{}, false
}

func (s *Store) UpsertAccount(acc model.Account) (model.Account, error) {
	acc = NormalizeAccount(acc)
	if acc.Username == "" {
		return model.Account{}, errors.New("tên tài khoản không được để trống")
	}
	s.mu.Lock()
	defer s.mu.Unlock()

	if acc.ID != "" {
		for i := range s.Accounts {
			if s.Accounts[i].ID == acc.ID {
				prev := s.Accounts[i]
				if acc.Password == "" {
					acc.Password = prev.Password
					acc.PasswordEnc = prev.PasswordEnc
				}
				acc.CreatedAt = prev.CreatedAt
				if acc.CodeResults == nil {
					acc.CodeResults = prev.CodeResults
				}
				if acc.CharID == 0 {
					acc.CharID = prev.CharID
					acc.CharName = prev.CharName
				}
				pending := model.PendingCodesForAccount(s.Settings.GiftCodes, acc, s.Settings.SkipAlreadyHandled)
				app := model.ApplicableCodesForServer(s.Settings.GiftCodes, acc.Server)
				acc.AllCodesDone = len(app) > 0 && len(pending) == 0
				s.Accounts[i] = acc
				if err := s.saveAccountsLocked(); err != nil {
					return model.Account{}, err
				}
				return cloneAccount(acc, false), nil
			}
		}
	}

	if acc.Password == "" {
		return model.Account{}, errors.New("mật khẩu không được để trống")
	}
	for i := range s.Accounts {
		if strings.EqualFold(s.Accounts[i].Username, acc.Username) && strings.EqualFold(s.Accounts[i].Server, acc.Server) {
			s.Accounts[i].Password = acc.Password
			s.Accounts[i].ProxyID = acc.ProxyID
			s.Accounts[i].CustomProxy = acc.CustomProxy
			s.Accounts[i].Tag = acc.Tag
			s.Accounts[i].Note = acc.Note
			s.Accounts[i].Enabled = acc.Enabled
			if err := s.saveAccountsLocked(); err != nil {
				return model.Account{}, err
			}
			return cloneAccount(s.Accounts[i], false), nil
		}
	}

	acc.ID = newID("acc")
	acc.CreatedAt = model.NowMs()
	if acc.CodeResults == nil {
		acc.CodeResults = make(map[string]model.CodeAttemptResult)
	}
	s.Accounts = append(s.Accounts, acc)
	if err := s.saveAccountsLocked(); err != nil {
		return model.Account{}, err
	}
	return cloneAccount(acc, false), nil
}

func (s *Store) DeleteAccounts(ids []string) (int, error) {
	if len(ids) == 0 {
		return 0, nil
	}
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	kept := make([]model.Account, 0, len(s.Accounts))
	removed := 0
	for _, a := range s.Accounts {
		if del[a.ID] {
			removed++
			continue
		}
		kept = append(kept, a)
	}
	s.Accounts = kept
	if err := s.saveAccountsLocked(); err != nil {
		return 0, err
	}
	return removed, nil
}

// RecordCodeResult lưu kết quả nhập 1 mã cho acc + ghi lịch sử.
func (s *Store) RecordCodeResult(accountID string, charID int, charName, code, status, message string, bagDelta, bagFree int) (model.Account, bool) {
	s.mu.Lock()
	defer s.mu.Unlock()

	code = strings.TrimSpace(code)
	status = model.NormalizeGiftCodeStatus(status)
	now := model.NowMs()

	for i := range s.Accounts {
		if s.Accounts[i].ID != accountID {
			continue
		}
		if charID > 0 {
			s.Accounts[i].CharID = charID
		}
		if strings.TrimSpace(charName) != "" {
			s.Accounts[i].CharName = strings.TrimSpace(charName)
		}
		if bagFree >= 0 {
			s.Accounts[i].BagFree = bagFree
		}
		if s.Accounts[i].CodeResults == nil {
			s.Accounts[i].CodeResults = make(map[string]model.CodeAttemptResult)
		}
		key := strings.ToLower(code)
		if key != "" {
			s.Accounts[i].CodeResults[key] = model.CodeAttemptResult{
				Code:      code,
				Status:    status,
				Message:   strings.TrimSpace(message),
				BagDelta:  bagDelta,
				UpdatedAt: now,
			}
		}
		if status == model.CodeStatusBagFull {
			s.Accounts[i].BagBlockedFull = true
		}
		s.Accounts[i].LastRunAt = now
		if strings.TrimSpace(message) != "" {
			s.Accounts[i].LastStatusNote = fmt.Sprintf("[%s] %s", code, strings.TrimSpace(message))
		} else {
			s.Accounts[i].LastStatusNote = fmt.Sprintf("[%s] %s", code, status)
		}
		pending := model.PendingCodesForAccount(s.Settings.GiftCodes, s.Accounts[i], s.Settings.SkipAlreadyHandled)
		app := model.ApplicableCodesForServer(s.Settings.GiftCodes, s.Accounts[i].Server)
		s.Accounts[i].AllCodesDone = len(app) > 0 && len(pending) == 0

		s.History = append(s.History, model.GiftHistoryRecord{
			ID:        newID("gh"),
			Timestamp: now,
			Server:    s.Accounts[i].Server,
			AccountID: accountID,
			Username:  s.Accounts[i].Username,
			CharID:    s.Accounts[i].CharID,
			CharName:  s.Accounts[i].CharName,
			Code:      code,
			Status:    status,
			Message:   strings.TrimSpace(message),
			BagDelta:  bagDelta,
		})
		_ = s.saveAccountsLocked()
		_ = s.saveHistoryLocked()
		return cloneAccount(s.Accounts[i], false), true
	}
	return model.Account{}, false
}

// SetAccountStatusNote lưu ghi chú lỗi/trạng thái gần nhất cho tài khoản (vd sai mật khẩu / khóa acc).
func (s *Store) SetAccountStatusNote(accountID, note string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID == accountID {
			s.Accounts[i].LastStatusNote = strings.TrimSpace(note)
			s.Accounts[i].LastRunAt = model.NowMs()
			_ = s.saveAccountsLocked()
			return
		}
	}
}

// MarkAccountDone cập nhật trạng thái hoàn tất chu kỳ nhập mã cho acc.
func (s *Store) MarkAccountDone(accountID string, charID int, charName string, bagFull bool, bagFree int, note string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Accounts {
		if s.Accounts[i].ID != accountID {
			continue
		}
		if charID > 0 {
			s.Accounts[i].CharID = charID
		}
		if strings.TrimSpace(charName) != "" {
			s.Accounts[i].CharName = strings.TrimSpace(charName)
		}
		if bagFree >= 0 {
			s.Accounts[i].BagFree = bagFree
		}
		s.Accounts[i].BagBlockedFull = bagFull
		s.Accounts[i].AllCodesDone = !bagFull
		s.Accounts[i].LastRunAt = model.NowMs()
		if strings.TrimSpace(note) != "" {
			s.Accounts[i].LastStatusNote = strings.TrimSpace(note)
		}
		_ = s.saveAccountsLocked()
		return
	}
}

// ResetAccountCodes xóa kết quả đã nhập mã để chạy lại từ đầu.
func (s *Store) ResetAccountCodes(ids []string, all bool) (int, error) {
	idSet := make(map[string]bool, len(ids))
	for _, id := range ids {
		idSet[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	n := 0
	for i := range s.Accounts {
		if !all && !idSet[s.Accounts[i].ID] {
			continue
		}
		s.Accounts[i].CodeResults = make(map[string]model.CodeAttemptResult)
		s.Accounts[i].AllCodesDone = false
		s.Accounts[i].BagBlockedFull = false
		s.Accounts[i].LastStatusNote = ""
		n++
	}
	if err := s.saveAccountsLocked(); err != nil {
		return 0, err
	}
	return n, nil
}

// --- Servers & Proxies ---

func (s *Store) GetServers() []model.ServerConfig {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ServerConfig, len(s.Servers))
	copy(out, s.Servers)
	return out
}

func (s *Store) ResolveServer(id string) (model.ServerConfig, bool) {
	norm := model.NormalizeServerID(id)
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, sv := range s.Servers {
		if strings.EqualFold(sv.ID, norm) || strings.EqualFold(sv.ID, id) {
			return sv, true
		}
	}
	return model.ServerConfig{}, false
}

func (s *Store) UpsertServer(sv model.ServerConfig) (model.ServerConfig, error) {
	sv.ID = strings.ToLower(strings.TrimSpace(sv.ID))
	sv.Name = strings.TrimSpace(sv.Name)
	sv.Host = strings.TrimSpace(sv.Host)
	if sv.ID == "" || sv.Host == "" || sv.Port <= 0 || sv.Port > 65535 {
		return model.ServerConfig{}, errors.New("thông tin máy chủ không hợp lệ")
	}
	if sv.Name == "" {
		sv.Name = sv.ID
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	found := false
	for i := range s.Servers {
		if strings.EqualFold(s.Servers[i].ID, sv.ID) {
			s.Servers[i] = sv
			found = true
			break
		}
	}
	if !found {
		s.Servers = append(s.Servers, sv)
	}
	return sv, s.saveServersLocked()
}

func (s *Store) GetProxies() []model.ProxyItem {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ProxyItem, len(s.Proxies))
	copy(out, s.Proxies)
	return out
}

func (s *Store) AddProxies(items []model.ProxyItem) (int, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	seen := make(map[string]bool, len(s.Proxies))
	for _, p := range s.Proxies {
		seen[strings.ToLower(p.Raw)] = true
	}
	added := 0
	for _, it := range items {
		raw := strings.TrimSpace(it.Raw)
		if raw == "" || seen[strings.ToLower(raw)] {
			continue
		}
		seen[strings.ToLower(raw)] = true
		if it.ID == "" {
			it.ID = newID("px")
		}
		if it.Type == "" {
			it.Type = "http"
		}
		if it.Status == "" {
			it.Status = "unknown"
		}
		s.Proxies = append(s.Proxies, it)
		added++
	}
	if err := s.saveProxiesLocked(); err != nil {
		return 0, err
	}
	return added, nil
}

func (s *Store) UpdateProxyCheck(id, pType, status string, pingMs int64) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.Proxies {
		if s.Proxies[i].ID == id {
			if pType == "http" || pType == "socks5" {
				s.Proxies[i].Type = pType
			}
			s.Proxies[i].Status = status
			s.Proxies[i].PingMs = pingMs
			s.Proxies[i].LastCheckAt = model.NowMs()
			_ = s.saveProxiesLocked()
			return
		}
	}
}

func (s *Store) DeleteProxies(ids []string) (int, error) {
	del := make(map[string]bool, len(ids))
	for _, id := range ids {
		del[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	kept := make([]model.ProxyItem, 0, len(s.Proxies))
	removed := 0
	for _, p := range s.Proxies {
		if del[p.ID] {
			removed++
			continue
		}
		kept = append(kept, p)
	}
	s.Proxies = kept
	return removed, s.saveProxiesLocked()
}

func (s *Store) FindProxy(id string) (model.ProxyItem, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, p := range s.Proxies {
		if p.ID == id {
			return p, true
		}
	}
	return model.ProxyItem{}, false
}

// AssignProxiesRoundRobin gán proxy vòng tròn cho danh sách tài khoản (bỏ qua proxy die nếu có live).
func (s *Store) AssignProxiesRoundRobin(accountIDs []string, maxPerProxy int) (int, error) {
	if maxPerProxy < 1 {
		maxPerProxy = 5
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	var pool []model.ProxyItem
	for _, p := range s.Proxies {
		if p.Status != "die" {
			pool = append(pool, p)
		}
	}
	if len(pool) == 0 {
		return 0, errors.New("chưa có proxy khả dụng trong danh sách")
	}
	target := make(map[string]bool, len(accountIDs))
	for _, id := range accountIDs {
		target[id] = true
	}
	updated := 0
	idx := 0
	for i := range s.Accounts {
		if len(target) > 0 && !target[s.Accounts[i].ID] {
			continue
		}
		s.Accounts[i].ProxyID = pool[(idx/maxPerProxy)%len(pool)].ID
		s.Accounts[i].CustomProxy = ""
		idx++
		updated++
	}
	return updated, s.saveAccountsLocked()
}

func hexRand(n int) string {
	b := make([]byte, n)
	_, _ = rand.Read(b)
	return hex.EncodeToString(b)
}
