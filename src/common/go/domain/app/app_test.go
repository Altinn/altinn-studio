package app

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestParseName(t *testing.T) {
	cases := sharedCases(t, "app-names.json")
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

// sharedCases reads cases that the .NET domain model's tests read too.
func sharedCases(t *testing.T, name string) sharedNames {
	t.Helper()
	content, err := os.ReadFile(filepath.Join("..", "..", "..", "domain-tests", name))
	if err != nil {
		t.Fatal(err)
	}
	var cases sharedNames
	if err := json.Unmarshal(content, &cases); err != nil {
		t.Fatal(err)
	}
	if len(cases.Valid) == 0 || len(cases.Invalid) == 0 {
		t.Fatalf("%s has no cases", name)
	}
	return cases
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

// sharedNames is a file of cases in src/common/domain-tests.
type sharedNames struct {
	Valid   []string `json:"valid"`
	Invalid []string `json:"invalid"`
}
