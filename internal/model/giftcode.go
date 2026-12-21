package model

import (
	"strconv"
	"strings"
)

// NormalizeServerID chuẩn hóa mã server ("7" -> "sv7", "Server 2" -> "sv2", "Super 3" -> "super3").
func NormalizeServerID(raw string) string {
	s := strings.ToLower(strings.TrimSpace(raw))
	s = strings.ReplaceAll(s, " ", "")
	s = strings.ReplaceAll(s, "_", "")
	s = strings.ReplaceAll(s, "-", "")
	if s == "" {
		return "sv1"
	}
	if strings.HasPrefix(s, "server") {
		s = "sv" + strings.TrimPrefix(s, "server")
	} else if strings.HasPrefix(s, "vutru") {
		s = "sv" + strings.TrimPrefix(s, "vutru")
	} else if strings.HasPrefix(s, "s") && len(s) >= 2 && s[1] >= '0' && s[1] <= '9' {
		s = "sv" + s[1:]
	}
	if n, err := strconv.Atoi(s); err == nil && n >= 1 && n <= 15 {
		return "sv" + strconv.Itoa(n)
	}
	if strings.HasPrefix(s, "sv") {
		if n, err := strconv.Atoi(strings.TrimPrefix(s, "sv")); err == nil && n >= 1 && n <= 15 {
			return "sv" + strconv.Itoa(n)
		}
	}
	return s
}

// NormalizeGiftCodeStatus đưa status về đúng tập hằng số SSOT.
func NormalizeGiftCodeStatus(raw string) string {
	switch strings.ToLower(strings.TrimSpace(raw)) {
	case CodeStatusOK:
		return CodeStatusOK
	case CodeStatusUsed:
		return CodeStatusUsed
	case CodeStatusInvalid:
		return CodeStatusInvalid
	case CodeStatusBagFull:
		return CodeStatusBagFull
	case CodeStatusSkipped:
		return CodeStatusSkipped
	case CodeStatusError:
		return CodeStatusError
	default:
		return CodeStatusError
	}
}

// IsTerminalCodeStatus trả true nếu mã đó đã có kết luận dứt điểm trên acc (không cần gửi lại).
func IsTerminalCodeStatus(status string) bool {
	switch strings.ToLower(strings.TrimSpace(status)) {
	case CodeStatusOK, CodeStatusUsed, CodeStatusInvalid, CodeStatusSkipped:
		return true
	default:
		return false
	}
}

// NormalizeGiftCodeRules làm sạch, lọc trùng (không phân biệt hoa/thường) và chuẩn hóa danh sách server.
func NormalizeGiftCodeRules(rules []GiftCodeRule) []GiftCodeRule {
	seen := make(map[string]bool, len(rules))
	out := make([]GiftCodeRule, 0, len(rules))
	for _, r := range rules {
		code := strings.TrimSpace(r.Code)
		if code == "" || len(code) > 64 {
			continue
		}
		key := strings.ToLower(code)
		if seen[key] {
			continue
		}
		seen[key] = true
		var svs []string
		svSeen := make(map[string]bool)
		all := false
		for _, sv := range r.Servers {
			t := strings.ToLower(strings.TrimSpace(sv))
			if t == "" {
				continue
			}
			if t == "all" || t == "*" || t == "toanbo" || t == "tatca" {
				all = true
				break
			}
			norm := NormalizeServerID(t)
			if !svSeen[norm] {
				svSeen[norm] = true
				svs = append(svs, norm)
			}
		}
		if all {
			svs = nil
		}
		out = append(out, GiftCodeRule{
			Code:    code,
			Servers: svs,
			Enabled: r.Enabled,
			Note:    strings.TrimSpace(r.Note),
		})
	}
	return out
}

// ParseGiftCodeLines phân tích khối text nhiều dòng:
//   - "baohiem200"                       -> áp dụng toàn server
//   - "bunolientuc | super3, sv2, sv15"  -> chỉ áp dụng Super 3, SV2, SV15
//   - "code123 | all | ghi chú"          -> áp dụng toàn server + ghi chú
func ParseGiftCodeLines(raw string) []GiftCodeRule {
	lines := strings.Split(strings.ReplaceAll(raw, "\r\n", "\n"), "\n")
	var parsed []GiftCodeRule
	for _, line := range lines {
		s := strings.TrimSpace(line)
		if s == "" || strings.HasPrefix(s, "#") || strings.HasPrefix(s, "//") {
			continue
		}
		parts := strings.Split(s, "|")
		code := strings.TrimSpace(parts[0])
		if code == "" {
			continue
		}
		var svs []string
		if len(parts) >= 2 {
			svRaw := strings.NewReplacer(";", ",", "/", ",").Replace(parts[1])
			for _, tok := range strings.Split(svRaw, ",") {
				tok = strings.TrimSpace(tok)
				if tok != "" {
					svs = append(svs, tok)
				}
			}
		}
		note := ""
		if len(parts) >= 3 {
			note = strings.TrimSpace(strings.Join(parts[2:], " | "))
		}
		parsed = append(parsed, GiftCodeRule{
			Code:    code,
			Servers: svs,
			Enabled: true,
			Note:    note,
		})
	}
	return NormalizeGiftCodeRules(parsed)
}

// CodeAppliesToServer kiểm tra 1 mã có áp dụng cho máy chủ của tài khoản hay không (SSOT).
func CodeAppliesToServer(rule GiftCodeRule, serverID string) bool {
	if !rule.Enabled || strings.TrimSpace(rule.Code) == "" {
		return false
	}
	if len(rule.Servers) == 0 {
		return true
	}
	target := NormalizeServerID(serverID)
	for _, sv := range rule.Servers {
		if NormalizeServerID(sv) == target {
			return true
		}
	}
	return false
}

// ApplicableCodesForServer trả danh sách mã đang bật áp dụng cho serverID (theo đúng thứ tự cấu hình).
func ApplicableCodesForServer(rules []GiftCodeRule, serverID string) []string {
	var out []string
	for _, r := range rules {
		if CodeAppliesToServer(r, serverID) {
			out = append(out, r.Code)
		}
	}
	return out
}

// PendingCodesForAccount trả danh sách mã còn phải nhập cho acc dựa trên rules + kết quả đã lưu.
func PendingCodesForAccount(rules []GiftCodeRule, acc Account, skipAlreadyHandled bool) []string {
	applicable := ApplicableCodesForServer(rules, acc.Server)
	if !skipAlreadyHandled || len(acc.CodeResults) == 0 {
		return applicable
	}
	out := make([]string, 0, len(applicable))
	for _, code := range applicable {
		res, exists := acc.CodeResults[strings.ToLower(code)]
		if exists && IsTerminalCodeStatus(res.Status) {
			continue
		}
		out = append(out, code)
	}
	return out
}

// SummarizeAccountCodes thống kê tiến độ mã của 1 acc so với danh sách rules hiện tại.
func SummarizeAccountCodes(rules []GiftCodeRule, acc Account, skipAlreadyHandled bool) (applicable, pending, okCnt, usedCnt, failCnt int) {
	codes := ApplicableCodesForServer(rules, acc.Server)
	applicable = len(codes)
	for _, code := range codes {
		res, exists := acc.CodeResults[strings.ToLower(code)]
		if !exists {
			pending++
			continue
		}
		switch res.Status {
		case CodeStatusOK:
			okCnt++
			if !skipAlreadyHandled {
				pending++
			}
		case CodeStatusUsed:
			usedCnt++
			if !skipAlreadyHandled {
				pending++
			}
		case CodeStatusInvalid, CodeStatusSkipped:
			failCnt++
			if !skipAlreadyHandled {
				pending++
			}
		default:
			failCnt++
			pending++
		}
	}
	return
}
