package appsecrets_test

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"altinn.studio/common/domain/app"

	"altinn.studio/operator/internal/appsecrets"
	"altinn.studio/operator/internal/fakes"
)

// fixtures specify the file, and a .NET test in src/common/dotnet reads the same ones with the Key Vault configuration
// provider.
const fixtures = "../../../../common/app-contract/testdata/app-secrets"

type secretsCase struct {
	Secrets *app.Secrets    `json:"secrets"`
	App     app.Name        `json:"app"`
	Vault   []fixtureSecret `json:"vault"`
	File    json.RawMessage `json:"file"`
	// Configuration is the keys the app reads from the file, which the .NET test checks.
	Configuration json.RawMessage `json:"configuration"`
	Missing       []string        `json:"missing"`
}

type fixtureSecret struct {
	Enabled   *bool      `json:"enabled"`
	Expires   *time.Time `json:"expires"`
	NotBefore *time.Time `json:"notBefore"`
	Name      string     `json:"name"`
	Value     string     `json:"value"`
	Managed   bool       `json:"managed"`
}

func TestFixtures(t *testing.T) {
	paths, globErr := filepath.Glob(filepath.Join(fixtures, "*.json"))
	if globErr != nil || len(paths) == 0 {
		t.Fatalf("no fixtures in %s: %v", fixtures, globErr)
	}
	for _, path := range paths {
		t.Run(strings.TrimSuffix(filepath.Base(path), ".json"), func(t *testing.T) {
			content, err := os.ReadFile(path)
			if err != nil {
				t.Fatal(err)
			}
			var fixture secretsCase
			decoder := json.NewDecoder(bytes.NewReader(content))
			decoder.DisallowUnknownFields()
			if decodeErr := decoder.Decode(&fixture); decodeErr != nil {
				t.Fatalf("read the fixture: %v", decodeErr)
			}

			vault := fakes.NewFakeKeyVaultClient()
			for _, secret := range fixture.Vault {
				vault.PutSecret(fakes.FakeSecret{
					Name:      secret.Name,
					Value:     secret.Value,
					Disabled:  secret.Enabled != nil && !*secret.Enabled,
					Expires:   secret.Expires,
					NotBefore: secret.NotBefore,
					Managed:   secret.Managed,
				})
			}

			listing, err := appsecrets.NewVault(vault.Client()).List(t.Context())
			if err != nil {
				t.Fatal(err)
			}
			file, err := listing.File(t.Context(), fixture.App, fixture.Secrets)
			if err != nil {
				t.Fatal(err)
			}

			if want := canonical(t, fixture.File); !bytes.Equal(file.Content(), want) {
				t.Errorf("file = %s, want %s", file.Content(), want)
			}
			if !slices.Equal(file.Missing, fixture.Missing) {
				t.Errorf("missing = %v, want %v", file.Missing, fixture.Missing)
			}
		})
	}
}

// canonical writes the fixture's file as the operator writes JSON: keys in order, and nothing escaped for HTML.
func canonical(t *testing.T, file json.RawMessage) []byte {
	t.Helper()
	var value any
	if err := json.Unmarshal(file, &value); err != nil {
		t.Fatal(err)
	}
	var content bytes.Buffer
	encoder := json.NewEncoder(&content)
	encoder.SetEscapeHTML(false)
	if err := encoder.Encode(value); err != nil {
		t.Fatal(err)
	}
	return bytes.TrimSuffix(content.Bytes(), []byte("\n"))
}
