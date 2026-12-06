package domaintests_test

import (
	"encoding/json"
	"os"
	"testing"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/serviceowner"
)

func TestAppNames(t *testing.T) {
	check(t, "app-names.json", func(value string) (string, error) {
		name, err := app.ParseName(value)
		return name.String(), err
	})
}

func TestServiceOwnerCodes(t *testing.T) {
	check(t, "service-owner-codes.json", func(value string) (string, error) {
		code, err := serviceowner.Parse(value)
		return code.String(), err
	})
}

// check parses each valid value back to itself, and refuses each invalid one.
func check(t *testing.T, file string, parse func(string) (string, error)) {
	t.Helper()
	content, err := os.ReadFile(file)
	if err != nil {
		t.Fatal(err)
	}
	var cases struct {
		Valid   []string `json:"valid"`
		Invalid []string `json:"invalid"`
	}
	if err := json.Unmarshal(content, &cases); err != nil || len(cases.Valid) == 0 || len(cases.Invalid) == 0 {
		t.Fatalf("read %s: %v", file, err)
	}
	for _, value := range cases.Valid {
		if parsed, err := parse(value); err != nil || parsed != value {
			t.Errorf("%q gives %q, %v, want it valid", value, parsed, err)
		}
	}
	for _, value := range cases.Invalid {
		if _, err := parse(value); err == nil {
			t.Errorf("%q is valid, want it refused", value)
		}
	}
}
