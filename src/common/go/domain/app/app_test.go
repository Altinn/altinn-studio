package app

import (
	"encoding/json"
	"errors"
	"testing"
)

// The cases of the rule itself are in src/common/domain-tests, which checks the .NET model against them too.
func TestParseNameRefusesWithErrInvalidName(t *testing.T) {
	if _, err := ParseName("App"); !errors.Is(err, ErrInvalidName) {
		t.Errorf("ParseName(App) error = %v, want ErrInvalidName", err)
	}
	if name, err := ParseName("apps-test"); err != nil || name.String() != "apps-test" {
		t.Errorf("ParseName(apps-test) = %q, %v", name, err)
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
	for _, release := range []string{"", "ttd", "ttd-", "-app", "TTD-app", "ttd-ab", "ttd-datamodels", "ttd-App", "ttd-ttd-content"} {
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

// JSON holds a name as a string, and reading one refuses what ParseName refuses.
func TestNameAsText(t *testing.T) {
	data, err := json.Marshal(struct {
		App Name `json:"app"`
	}{MustParseName("apps-test")})
	if err != nil || string(data) != `{"app":"apps-test"}` {
		t.Errorf("marshal: %s, %v", data, err)
	}
	var read struct {
		App Name `json:"app"`
	}
	if err := json.Unmarshal(data, &read); err != nil || read.App != MustParseName("apps-test") {
		t.Errorf("unmarshal: %v, %v", read.App, err)
	}
	if err := json.Unmarshal([]byte(`{"app":"datamodels"}`), &read); !errors.Is(err, ErrInvalidName) {
		t.Errorf("unmarshal datamodels: %v", err)
	}
}
