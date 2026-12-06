package app

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestParseName(t *testing.T) {
	cases := readCases(t, "app-names.json")
	for _, value := range cases.Valid {
		name, err := ParseName(value)
		if err != nil || name.String() != value {
			t.Errorf("ParseName(%q) = %q, %v, want it valid", value, name, err)
		}
	}
	for _, value := range cases.Invalid {
		if _, err := ParseName(value); !errors.Is(err, ErrInvalidName) {
			t.Errorf("ParseName(%q) error = %v, want ErrInvalidName", value, err)
		}
	}
}

func TestParseRelease(t *testing.T) {
	valid := map[string]string{
		"ttd-apps-test": "ttd/apps-test",
		"brg2-abc":      "brg2/abc",
		"ttd-a-b-c":     "ttd/a-b-c",
	}
	for release, want := range valid {
		id, err := ParseRelease(release)
		if err != nil || id.String() != want || id.Release() != release {
			t.Errorf("ParseRelease(%q) = %q, %v, want %q", release, id, err, want)
		}
	}
	for _, release := range []string{"", "ttd", "ttd-", "-app", "TTD-app", "ttd-ab", "ttd-datamodels", "ttd-App"} {
		if id, err := ParseRelease(release); !errors.Is(err, ErrInvalidRelease) {
			t.Errorf("ParseRelease(%q) = %q, %v, want ErrInvalidRelease", release, id, err)
		}
	}
}

func TestMustParse(t *testing.T) {
	if got := MustParseRelease("ttd-apps-test"); got.String() != "ttd/apps-test" {
		t.Errorf("MustParseRelease = %q", got)
	}
	if got := MustParseName("apps-test"); got.String() != "apps-test" {
		t.Errorf("MustParseName = %q", got)
	}
	for _, parse := range []func(){func() { MustParseRelease("ttd") }, func() { MustParseName("A") }} {
		func() {
			defer func() {
				if recover() == nil {
					t.Error("didn't panic")
				}
			}()
			parse()
		}()
	}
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
