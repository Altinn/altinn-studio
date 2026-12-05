package serviceowner

import (
	"errors"
	"strings"
	"testing"
)

func TestParse(t *testing.T) {
	for value, want := range map[string]bool{
		"ttd":                      true,
		"ikta":                     true,
		"a":                        true,
		"brg2":                     true,
		strings.Repeat("a", 40):    true,
		"":                         false,
		strings.Repeat("a", 41):    false,
		"digdir-test":              false,
		"TTD":                      false,
		"t_d":                      false,
		"ttd.apps":                 false,
		" ttd":                     false,
		"ttd\n":                    false,
		"ttå":                      false,
		"ttd,ikta":                 false,
		"ttd; DROP TABLE apps; --": false,
	} {
		code, err := Parse(value)
		if (err == nil) != want {
			t.Errorf("Parse(%q) error = %v, want valid: %v", value, err, want)
			continue
		}
		if want && code.String() != value {
			t.Errorf("Parse(%q) = %q", value, code)
		}
		if !want && (!errors.Is(err, ErrInvalidCode) || !code.IsZero()) {
			t.Errorf("Parse(%q) = %q, %v, want the zero Code and ErrInvalidCode", value, code, err)
		}
	}
}

func TestZeroCode(t *testing.T) {
	var code Code
	if !code.IsZero() || code.String() != "" {
		t.Errorf("the zero Code is %q, IsZero %v", code, code.IsZero())
	}
}

func TestMustParse(t *testing.T) {
	if got := MustParse("ttd"); got.String() != "ttd" {
		t.Errorf("MustParse(ttd) = %q", got)
	}
	defer func() {
		if recover() == nil {
			t.Error("MustParse(TTD) didn't panic")
		}
	}()
	MustParse("TTD")
}
