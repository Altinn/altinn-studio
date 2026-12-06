package serviceowner

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestParse(t *testing.T) {
	content, err := os.ReadFile(filepath.Join("..", "..", "..", "domain-tests", "service-owner-codes.json"))
	if err != nil {
		t.Fatal(err)
	}
	// The .NET domain model's tests read the same cases.
	var cases sharedNames
	if err := json.Unmarshal(content, &cases); err != nil || len(cases.Valid) == 0 || len(cases.Invalid) == 0 {
		t.Fatalf("read the cases: %v", err)
	}
	for _, value := range cases.Valid {
		code, err := Parse(value)
		if err != nil || code.String() != value {
			t.Errorf("Parse(%q) = %q, %v, want it valid", value, code, err)
		}
	}
	for _, value := range cases.Invalid {
		if code, err := Parse(value); !errors.Is(err, ErrInvalidCode) || !code.IsZero() {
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

// sharedNames is a file of cases in src/common/domain-tests.
type sharedNames struct {
	Valid   []string `json:"valid"`
	Invalid []string `json:"invalid"`
}
