package model

import "testing"

func TestNormalizeAndParseDropItemIDs(t *testing.T) {
	got := NormalizeDropItemIDs(" 225, 931; 1460\n225:3  abc -1 99999 555:12 ")
	want := "225:3, 931, 1460, 555:8"
	if got != want {
		t.Fatalf("NormalizeDropItemIDs = %q, want %q", got, want)
	}
	rules := ParseDropItemRules(got)
	if len(rules) != 4 || rules[0].TemplateID != 225 || rules[0].MinStars != 3 || rules[3].MinStars != 8 {
		t.Fatalf("unexpected parsed rules: %+v", rules)
	}
	if NormalizeDropItemIDs("   ,,, ;; ") != "" {
		t.Fatalf("expected empty string for blank input")
	}
}
