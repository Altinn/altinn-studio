package domaintests_test

import (
	"encoding/json"
	"os"
	"strings"
	"testing"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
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

// Each valid name parses, with production's two names to one environment, and each invalid one is refused.
func TestEnvironmentNames(t *testing.T) {
	content, err := os.ReadFile("environment-names.json")
	if err != nil {
		t.Fatal(err)
	}
	var cases struct {
		Names map[string]struct {
			Name         string `json:"name"`
			RegistryName string `json:"registryName"`
		} `json:"names"`
		Valid   []string `json:"valid"`
		Invalid []string `json:"invalid"`
	}
	if err := json.Unmarshal(content, &cases); err != nil || len(cases.Valid) == 0 || len(cases.Names) == 0 {
		t.Fatalf("read environment-names.json: %v", err)
	}
	for _, value := range cases.Valid {
		if _, err := environment.Parse(value); err != nil {
			t.Errorf("%q is refused: %v", value, err)
		}
	}
	for _, value := range cases.Invalid {
		if _, err := environment.Parse(value); err == nil {
			t.Errorf("%q is valid, want it refused", value)
		}
	}
	for value, want := range cases.Names {
		parsed, err := environment.Parse(value)
		if err != nil || parsed.Name() != want.Name || parsed.RegistryName() != want.RegistryName {
			t.Errorf("%q gives %q and %q, %v, want %+v", value, parsed.Name(), parsed.RegistryName(), err, want)
		}
	}
}

// Only the repositories with apps give an app's ID.
func TestRepositoryKinds(t *testing.T) {
	content, err := os.ReadFile("repository-kinds.json")
	if err != nil {
		t.Fatal(err)
	}
	var kinds map[string][]string
	if err := json.Unmarshal(content, &kinds); err != nil || len(kinds["app"]) == 0 || len(kinds) != 4 {
		t.Fatalf("read repository-kinds.json: %v", err)
	}
	for kind, repositories := range kinds {
		for _, repository := range repositories {
			owner, name, _ := strings.Cut(repository, "/")
			id, err := app.NewID(serviceowner.MustParse(owner), app.MustParseName(name))
			if isApp := err == nil; isApp != (kind == "app") {
				t.Errorf("%q gives %q, %v, want an app: %t", repository, id, err, kind == "app")
			}
		}
	}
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
