package model

import (
	"strconv"
	"strings"
)

// DropItemRule mô tả 1 luật vứt đồ theo ID chuẩn Mod PC:
//   - "225"   -> MinStars=0 (chỉ vứt đồ trắng tinh / vật phẩm thường đúng ID, giữ sạch SKH & mọi đồ có chỉ số phụ)
//   - "225:3" -> MinStars=3 (giữ đồ >= 3 sao, chỉ vứt đồ sạch < 3 sao)
type DropItemRule struct {
	TemplateID int `json:"template_id"`
	MinStars   int `json:"min_stars"`
}

// ParseDropItemRules phân tích chuỗi ID vứt đồ (hỗ trợ dấu phẩy, chấm phẩy, khoảng trắng, xuống dòng và cú pháp id:minStars).
// Đồng bộ 1-1 với Rust `parse_drop_rules` và C# `AutoDropFilter.ParseRules`.
func ParseDropItemRules(raw string) []DropItemRule {
	if strings.TrimSpace(raw) == "" {
		return nil
	}
	tokens := strings.FieldsFunc(raw, func(r rune) bool {
		return r == ',' || r == ';' || r == ' ' || r == '\t' || r == '\r' || r == '\n' || r == '|'
	})
	order := make([]int, 0, len(tokens))
	byID := make(map[int]int, len(tokens))
	for _, tok := range tokens {
		tok = strings.TrimSpace(tok)
		if tok == "" {
			continue
		}
		idPart := tok
		minStars := 0
		if idx := strings.IndexByte(tok, ':'); idx >= 0 {
			idPart = strings.TrimSpace(tok[:idx])
			starPart := strings.TrimSpace(tok[idx+1:])
			if starPart != "" {
				s, err := strconv.Atoi(starPart)
				if err != nil {
					continue
				}
				if s < 0 {
					s = 0
				}
				if s > 8 {
					s = 8
				}
				minStars = s
			}
		}
		id, err := strconv.Atoi(idPart)
		if err != nil || id < 0 || id > 32767 {
			continue
		}
		if prev, exists := byID[id]; exists {
			if minStars > prev {
				byID[id] = minStars
			}
		} else {
			order = append(order, id)
			byID[id] = minStars
		}
	}
	if len(order) == 0 {
		return nil
	}
	out := make([]DropItemRule, 0, len(order))
	for _, id := range order {
		out = append(out, DropItemRule{TemplateID: id, MinStars: byID[id]})
	}
	return out
}

// NormalizeDropItemIDs chuẩn hóa chuỗi ID vứt đồ thành dạng gọn sạch ("225, 931, 1460" hoặc "225:3").
func NormalizeDropItemIDs(raw string) string {
	rules := ParseDropItemRules(raw)
	if len(rules) == 0 {
		return ""
	}
	parts := make([]string, 0, len(rules))
	for _, r := range rules {
		if r.MinStars > 0 {
			parts = append(parts, strconv.Itoa(r.TemplateID)+":"+strconv.Itoa(r.MinStars))
		} else {
			parts = append(parts, strconv.Itoa(r.TemplateID))
		}
	}
	return strings.Join(parts, ", ")
}
