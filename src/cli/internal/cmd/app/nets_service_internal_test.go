package app

import (
	"encoding/json"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/envtopology"
)

// A v9 app reads localtest's Nets fake from a provisioned service file, which ranks above environment variables, so
// the file leaves out what the shell sets.
func TestWriteNetsService(t *testing.T) {
	t.Parallel()

	tests := []struct {
		want  map[string]any
		name  string
		shell []string
	}{
		{
			name:  "localtest's fake",
			shell: nil,
			want: map[string]any{"NetsPaymentSettings": map[string]any{
				"BaseUrl":      "http://local.altinn.cloud:8000/",
				"SecretApiKey": netsFakeSecretAPIKey,
			}},
		},
		{
			name:  "without what the shell sets",
			shell: []string{envNetsSecretAPIKey + "=mine"},
			want: map[string]any{"NetsPaymentSettings": map[string]any{
				"BaseUrl": "http://local.altinn.cloud:8000/",
			}},
		},
		{
			// The developer's key, such as a .NET user secret, then applies.
			name:  "no file when the shell chooses another Nets",
			shell: []string{envNetsBaseURL + "=https://test.api.dibspayment.eu/"},
			want:  nil,
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			dir := t.TempDir()
			path := filepath.Join(dir, netsServiceFile)
			// A file from an earlier run is replaced, or removed.
			if err := os.WriteFile(path, []byte(`{"stale":true}`), 0o600); err != nil {
				t.Fatal(err)
			}

			if err := writeNetsService(dir, tt.shell, envtopology.NewLocal("8000")); err != nil {
				t.Fatalf("writeNetsService() error = %v", err)
			}

			data, err := os.ReadFile(path)
			if tt.want == nil {
				if !os.IsNotExist(err) {
					t.Fatalf("%s exists (%v), want no file", netsServiceFile, err)
				}
				return
			}
			if err != nil {
				t.Fatalf("ReadFile() error = %v", err)
			}
			var got map[string]any
			if err := json.Unmarshal(data, &got); err != nil {
				t.Fatalf("%s is not JSON: %v", netsServiceFile, err)
			}
			if !reflect.DeepEqual(got, tt.want) {
				t.Fatalf("%s = %v, want %v", netsServiceFile, got, tt.want)
			}
		})
	}
}

// An app the shell points at Nets itself gets no payments callback code, so it registers no webhook that Nets could
// not deliver to a local address.
func TestProvisionAppSecrets_LeavesOutThePaymentsCallbackCodeForNetsItself(t *testing.T) {
	t.Parallel()

	for _, tt := range []struct {
		name  string
		shell []string
		want  bool
	}{
		{name: "localtest's fake", shell: nil, want: true},
		{name: "Nets itself", shell: []string{envNetsBaseURL + "=https://test.api.dibspayment.eu/"}, want: false},
	} {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			dir := t.TempDir()
			if err := (&Service{}).provisionAppSecrets(dir, tt.shell); err != nil {
				t.Fatalf("provisionAppSecrets() error = %v", err)
			}
			data, err := os.ReadFile(filepath.Join(dir, "app-codes.json"))
			if err != nil {
				t.Fatalf("ReadFile() error = %v", err)
			}
			if got := strings.Contains(string(data), "PaymentsCallback"); got != tt.want {
				t.Fatalf("PaymentsCallback in app-codes.json = %v, want %v", got, tt.want)
			}
		})
	}
}

// A v8 app gets the fake's settings as environment variables, and none of them when the shell chooses another Nets,
// so that a placeholder key does not replace the developer's own.
func TestPlatformDefaults_NetsFake(t *testing.T) {
	t.Parallel()

	fake := newAppEnv(nil)
	fake.addPlatformDefaults(envtopology.NewLocal("8000"), "")
	if fake.values[envNetsBaseURL] != "http://local.altinn.cloud:8000/" ||
		fake.values[envNetsSecretAPIKey] != netsFakeSecretAPIKey {
		t.Fatalf(
			"Nets settings = %q, %q, want the fake's",
			fake.values[envNetsBaseURL],
			fake.values[envNetsSecretAPIKey],
		)
	}

	nets := newAppEnv([]string{envNetsBaseURL + "=https://test.api.dibspayment.eu/"})
	nets.addPlatformDefaults(envtopology.NewLocal("8000"), "")
	if _, set := nets.values[envNetsSecretAPIKey]; set {
		t.Fatalf("%s is set, want it left to the developer", envNetsSecretAPIKey)
	}
}
