package app

import (
	"errors"
	"strings"
	"testing"
)

func TestParseName(t *testing.T) {
	for value, want := range map[string]bool{
		"apps-test":                   true,
		"abc":                         true,
		"a1-b2":                       true,
		"a" + strings.Repeat("b", 29): true,
		"ab":                          false,
		"a" + strings.Repeat("b", 30): false,
		"datamodels":                  false,
		"1app":                        false,
		"-app":                        false,
		"app-":                        false,
		"App":                         false,
		"ap_p":                        false,
		"app.x":                       false,
		"":                            false,
	} {
		name, err := ParseName(value)
		if (err == nil) != want {
			t.Errorf("ParseName(%q) error = %v, want valid: %v", value, err, want)
		}
		if want && name.String() != value {
			t.Errorf("ParseName(%q) = %q", value, name)
		}
		if !want && !errors.Is(err, ErrInvalidName) {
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
