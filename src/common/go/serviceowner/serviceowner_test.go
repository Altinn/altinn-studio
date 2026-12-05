package serviceowner

import (
	"strings"
	"testing"
)

func TestValid(t *testing.T) {
	for value, want := range map[string]bool{
		"ttd":                      true,
		"ikta":                     true,
		"a":                        true,
		"digdir-test2":             true,
		strings.Repeat("a", 63):    true,
		"":                         false,
		strings.Repeat("a", 64):    false,
		"TTD":                      false,
		"-ttd":                     false,
		"ttd-":                     false,
		"t_d":                      false,
		"ttd.apps":                 false,
		" ttd":                     false,
		"ttd\n":                    false,
		"ttå":                      false,
		"ttd,ikta":                 false,
		"ttd; DROP TABLE apps; --": false,
	} {
		if got := Valid(value); got != want {
			t.Errorf("Valid(%q) = %v, want %v", value, got, want)
		}
	}
}
