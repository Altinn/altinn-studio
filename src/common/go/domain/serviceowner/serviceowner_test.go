package serviceowner

import (
	"errors"
	"testing"
)

// The cases of the rule itself are in src/common/domain-tests, which checks the .NET model against them too.
func TestParseRefusesWithErrInvalidCodeAndTheZeroCode(t *testing.T) {
	if code, err := Parse("TTD"); !errors.Is(err, ErrInvalidCode) || !code.IsZero() {
		t.Errorf("Parse(TTD) = %q, %v, want the zero Code and ErrInvalidCode", code, err)
	}
	if code, err := Parse("ttd"); err != nil || code.String() != "ttd" {
		t.Errorf("Parse(ttd) = %q, %v", code, err)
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
