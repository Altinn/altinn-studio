package serviceowner

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestParse(t *testing.T) {
	cases := readCases(t, "service-owner-codes.json")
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

// readCases reads cases that the .NET domain model's tests read too, so the two can't drift apart.
func readCases(t *testing.T, name string) cases {
	t.Helper()
	content, err := os.ReadFile(filepath.Join("testdata", name))
	if err != nil {
		t.Fatal(err)
	}
	var read cases
	if err := json.Unmarshal(content, &read); err != nil || len(read.Valid) == 0 || len(read.Invalid) == 0 {
		t.Fatalf("read %s: %v", name, err)
	}
	return read
}

// cases are values a rule accepts and values it refuses.
type cases struct {
	Valid   []string `json:"valid"`
	Invalid []string `json:"invalid"`
}
