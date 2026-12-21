package cmd

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func TestAppBuildOutputPrintText(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	output := appBuildOutput{ImageTag: "example/app:test", Pushed: true}
	if err := output.PrintImage(ui.NewOutput(&out, io.Discard, false)); err != nil {
		t.Fatalf("PrintImage() error = %v", err)
	}
	if err := output.PrintFinal(ui.NewOutput(&out, io.Discard, false)); err != nil {
		t.Fatalf("PrintFinal() error = %v", err)
	}

	got := out.String()
	if !strings.Contains(got, "Image: example/app:test") {
		t.Fatalf("output = %q, want image line", got)
	}
	if !strings.Contains(got, "Pushed: example/app:test") {
		t.Fatalf("output = %q, want pushed line", got)
	}
}

func TestAppBuildOutputPrintJSON(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	output := appBuildOutput{ImageTag: "example/app:test", Pushed: true, JSONOutput: true}
	writer := ui.NewOutput(&out, io.Discard, false)
	if err := output.PrintImage(writer); err != nil {
		t.Fatalf("PrintImage() error = %v", err)
	}
	if err := output.PrintFinal(writer); err != nil {
		t.Fatalf("PrintFinal() error = %v", err)
	}

	var got appBuildOutput
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	if got.ImageTag != output.ImageTag || !got.Pushed {
		t.Fatalf("output = %+v, want image tag and pushed true", got)
	}
}

func TestRunEnvPrintsHarnessEnvironment(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}

	assertEnvCommandValue(t, got, "ASPNETCORE_ENVIRONMENT", "Development")
	assertEnvCommandValue(t, got, "Kestrel__EndPoints__Http__Url", "http://127.0.0.1:0")
	assertEnvCommandValue(t, got, "STUDIOCTL_APP_RUN", "1")
	assertEnvCommandValue(
		t,
		got,
		"PlatformSettings__ApiStorageEndpoint",
		"http://local.altinn.cloud:8000/storage/api/v1/",
	)
}

func TestRunEnvPrintsTextByDefault(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)

	if err := command.runEnv(t.Context(), []string{"-p", appRoot}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	got := out.String()
	if !strings.Contains(got, "ASPNETCORE_ENVIRONMENT=Development") {
		t.Fatalf("output = %q, want ASPNETCORE_ENVIRONMENT line", got)
	}
	if !strings.Contains(got, "STUDIOCTL_APP_RUN=1") {
		t.Fatalf("output = %q, want STUDIOCTL_APP_RUN line", got)
	}
}

// `studioctl app env` is what an app started from an IDE is configured from, so it has to leave behind
// exactly what `app run` would: the secrets directory, and the three variables naming it and its files.
func TestRunEnvNamesAndCreatesTheSecretsDirectory(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	home := t.TempDir()
	cfg := &config.Config{Home: home, DataDir: filepath.Join(home, "data"), Version: config.NewVersion("test-version")}
	var out bytes.Buffer
	command := &AppCommand{
		localRuns: fakeLocalRuns{
			acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
		},
		out:     ui.NewOutput(&out, io.Discard, false),
		cfg:     cfg,
		service: appsvc.NewService(cfg),
	}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}

	wantDir := filepath.Join(home, "apps", "ttd", "test-app", "runtime", "provisioned-secrets")
	assertEnvCommandValue(t, got, "RUNTIME_APP_SECRETS_DIR", wantDir)
	assertEnvCommandValue(t, got, "RUNTIME_APP_SECRETS_MASKINPORTEN_FILENAME", "maskinporten-settings.json")
	assertEnvCommandValue(t, got, "RUNTIME_APP_SECRETS_APPCODES_FILENAME", "app-codes.json")
	if info, err := os.Stat(wantDir); err != nil || !info.IsDir() {
		t.Fatalf("%s is not a directory: %v", wantDir, err)
	}
	// An app started from an IDE reads its callback verification codes from that directory at startup, so
	// printing the environment has to leave them there too.
	if _, err := os.Stat(filepath.Join(wantDir, "app-codes.json")); err != nil {
		t.Fatalf("app codes were not provisioned into %s: %v", wantDir, err)
	}
}

// Nowhere to place the directory is not something `app env` can print its way past: the app would be told
// about a directory that is not there.
func TestRunEnvFailsWhenTheSecretsDirectoryCannotBePlaced(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, _ := newEnvCommandWithoutHome()

	err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"})
	if err == nil {
		t.Fatal("runEnv() error = nil, want an error")
	}
	if !strings.Contains(err.Error(), "build app environment") {
		t.Fatalf("runEnv() error = %v, want it to say the environment could not be built", err)
	}
}

// The app libraries apply whatever `app env --json` prints when an app starts from an IDE. With app-localtest
// running, studioctl's ports are wrong for the app, so the command prints nothing and leaves no secrets behind.
func TestRunEnvFailsWhileLegacyLocaltestIsRunning(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	home := t.TempDir()
	cfg := &config.Config{Home: home, DataDir: filepath.Join(home, "data"), Version: config.NewVersion("test-version")}
	var out bytes.Buffer
	command := &AppCommand{
		localRuns: fakeLocalRuns{
			acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
		},
		out:     ui.NewOutput(&out, io.Discard, false),
		cfg:     cfg,
		service: appsvc.NewService(cfg),
		probeLocaltest: func(context.Context, envtopology.Local) (string, error) {
			return "", envlocaltest.ErrLegacyLocaltestRunning
		},
	}

	err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"})
	if !errors.Is(err, envlocaltest.ErrLegacyLocaltestRunning) {
		t.Fatalf("runEnv() error = %v, want ErrLegacyLocaltestRunning", err)
	}
	if out.Len() != 0 {
		t.Fatalf("output = %q, want none", out.String())
	}
	if _, err := os.Stat(filepath.Join(home, "apps")); !errors.Is(err, os.ErrNotExist) {
		t.Fatalf("app secrets were provisioned under %s: %v", home, err)
	}
}

// An app started from an IDE takes its platform URLs from `app env`, so they follow the port env up last started
// localtest on.
func TestRunEnvUsesTheRecordedPort(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)
	if err := envlocaltest.WriteState(command.cfg, envlocaltest.State{PublicPort: 8100}); err != nil {
		t.Fatalf("WriteState() error = %v", err)
	}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	assertEnvCommandValue(
		t,
		got,
		"PlatformSettings__ApiStorageEndpoint",
		"http://local.altinn.cloud:8100/storage/api/v1/",
	)
}

// An app started from an IDE exports its telemetry to the collector the probe finds at the recorded port.
func TestRunEnvGivesTheAppTheCollectorTheProbeFinds(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)
	if err := envlocaltest.WriteState(command.cfg, envlocaltest.State{PublicPort: 8100}); err != nil {
		t.Fatalf("WriteState() error = %v", err)
	}
	command.probeLocaltest = func(_ context.Context, topology envtopology.Local) (string, error) {
		return topology.OTelURL(), nil
	}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	assertEnvCommandValue(t, got, "OTEL_EXPORTER_OTLP_ENDPOINT", envtopology.NewLocal("8100").OTelURL())
}

func TestRunEnvCanUseStableHostPort(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)

	if err := command.runEnv(
		t.Context(),
		[]string{"--project", filepath.Join(appRoot, "App", "App.csproj"), "--random-host-port=false", "--json"},
	); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}

	assertEnvCommandValue(t, got, "Kestrel__EndPoints__Http__Url", "http://127.0.0.1:5005")
}

func TestParseAppUpgradeFlagsAcceptsSupportedKinds(t *testing.T) {
	t.Parallel()

	command := &AppCommand{}
	for _, kind := range []string{appUpgradeKindFrontendV4, appUpgradeKindBackendV8, appUpgradeKindV9} {
		t.Run(kind, func(t *testing.T) {
			t.Parallel()

			flags, help, err := command.parseAppUpgradeFlags([]string{kind, "-p", "/tmp/app"})
			if err != nil {
				t.Fatalf("parseAppUpgradeFlags() error = %v", err)
			}
			if help {
				t.Fatal("parseAppUpgradeFlags() help = true, want false")
			}
			if flags.kind != kind {
				t.Fatalf("kind = %q, want %q", flags.kind, kind)
			}
			if flags.appPath != "/tmp/app" {
				t.Fatalf("appPath = %q, want /tmp/app", flags.appPath)
			}
		})
	}
}

func TestParseAppUpgradeFlagsLeavesKindForServerToInfer(t *testing.T) {
	t.Parallel()

	flags, help, err := (&AppCommand{}).parseAppUpgradeFlags([]string{"-p", "/tmp/app"})
	if err != nil {
		t.Fatalf("parseAppUpgradeFlags() error = %v", err)
	}
	if help {
		t.Fatal("parseAppUpgradeFlags() help = true, want false")
	}
	if flags.kind != "" {
		t.Fatalf("kind = %q, want no explicit kind", flags.kind)
	}
}

func TestParseAppUpgradeFlagsReadsJSONOutput(t *testing.T) {
	t.Parallel()

	flags, _, err := (&AppCommand{}).parseAppUpgradeFlags([]string{"v9", "--json"})
	if err != nil {
		t.Fatalf("parseAppUpgradeFlags() error = %v", err)
	}
	if !flags.jsonOutput {
		t.Fatal("jsonOutput = false, want true")
	}
}

func TestParseAppUpgradeFlagsRejectsUnsupportedKind(t *testing.T) {
	t.Parallel()

	_, _, err := (&AppCommand{}).parseAppUpgradeFlags([]string{"backend-v9"})
	if err == nil {
		t.Fatal("parseAppUpgradeFlags() error = nil, want error")
	}
}

func TestParseCloneSource(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name     string
		input    string
		wantOrg  string
		wantRepo string
		wantEnv  string
	}{
		{name: "org and repo", input: "ttd/my-app", wantOrg: "ttd", wantRepo: "my-app"},
		{
			name:     "production browser URL",
			input:    "https://altinn.studio/repos/ttd/my-app",
			wantOrg:  "ttd",
			wantRepo: "my-app",
			wantEnv:  "prod",
		},
		{
			name:     "production clone URL",
			input:    "https://altinn.studio/repos/ttd/my-app.git",
			wantOrg:  "ttd",
			wantRepo: "my-app",
			wantEnv:  "prod",
		},
		{
			name:     "development URL",
			input:    "https://dev.altinn.studio/repos/ttd/my-app.git",
			wantOrg:  "ttd",
			wantRepo: "my-app",
			wantEnv:  "dev",
		},
		{
			name:     "staging URL",
			input:    "https://staging.altinn.studio/repos/ttd/my-app",
			wantOrg:  "ttd",
			wantRepo: "my-app",
			wantEnv:  "staging",
		},
		{
			name:     "local URL",
			input:    "http://studio.localhost/repos/ttd/my-app.git",
			wantOrg:  "ttd",
			wantRepo: "my-app",
			wantEnv:  "local",
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			got, err := parseCloneSource(tt.input)
			if err != nil {
				t.Fatalf("parseCloneSource() error = %v", err)
			}
			if got.org != tt.wantOrg || got.repo != tt.wantRepo || got.env != tt.wantEnv {
				t.Errorf(
					"parseCloneSource() = %+v, want org=%q repo=%q env=%q",
					got,
					tt.wantOrg,
					tt.wantRepo,
					tt.wantEnv,
				)
			}
		})
	}
}

func TestParseCloneSourceRejectsInvalidURLs(t *testing.T) {
	t.Parallel()

	inputs := []string{
		"https://example.com/repos/ttd/my-app",
		"http://altinn.studio/repos/ttd/my-app",
		"https://altinn.studio/ttd/my-app",
		"https://altinn.studio/repos/ttd/my-app/extra",
		"https://altinn.studio/repos/ttd/.git",
		"https://altinn.studio/repos/ttd/my-app?ref=main",
		"https://altinn.studio:/repos/ttd/my-app",
	}

	for _, input := range inputs {
		t.Run(input, func(t *testing.T) {
			t.Parallel()

			if _, err := parseCloneSource(input); err == nil {
				t.Errorf("parseCloneSource(%q) error = nil, want error", input)
			}
		})
	}
}

func TestRunCloneRejectsFlagsAfterRepository(t *testing.T) {
	t.Parallel()

	inputs := [][]string{
		{"https://altinn.studio/repos/ttd/my-app", "--env", "prod"},
		{"https://altinn.studio/repos/ttd/my-app", "--env=prod"},
		{"ttd/my-app", "destination", "extra"},
	}

	for _, input := range inputs {
		t.Run(strings.Join(input, " "), func(t *testing.T) {
			t.Parallel()

			err := (&AppCommand{}).runClone(t.Context(), input)
			if !errors.Is(err, ErrInvalidFlagValue) {
				t.Errorf("runClone() error = %v, want ErrInvalidFlagValue", err)
			}
		})
	}
}

func TestIsCloneFlagAllowsHyphenPrefixedDestination(t *testing.T) {
	t.Parallel()

	if isCloneFlag("-scratch") {
		t.Error("isCloneFlag(-scratch) = true, want false")
	}
}

func TestResolveCloneEnvironment(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name        string
		flagEnv     string
		inferredEnv string
		want        string
		envSet      bool
		wantErr     bool
	}{
		{name: "default", flagEnv: "prod", want: "prod"},
		{name: "inferred", flagEnv: "prod", inferredEnv: "dev", want: "dev"},
		{name: "matching explicit", flagEnv: "dev", inferredEnv: "dev", envSet: true, want: "dev"},
		{name: "conflicting explicit", flagEnv: "prod", inferredEnv: "dev", envSet: true, wantErr: true},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			got, err := resolveCloneEnvironment(tt.flagEnv, tt.envSet, tt.inferredEnv)
			if (err != nil) != tt.wantErr {
				t.Fatalf("resolveCloneEnvironment() error = %v, wantErr %v", err, tt.wantErr)
			}
			if got != tt.want {
				t.Errorf("resolveCloneEnvironment() = %q, want %q", got, tt.want)
			}
		})
	}
}

// newEnvCommand builds the command with a studioctl home, because `app env` names the app's secrets
// directory and creates it: without somewhere to place it, the command fails rather than print an
// environment the app cannot use. newEnvCommandWithoutHome is that case.
func TestRunEnvGivesAnAppOnARuntimeVersionOnlyThatVersionsSetup(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)
	command.localRuns = fakeLocalRuns{acceptance: studioctlserver.LocalRunAcceptance{
		Setup:          studioctlserver.LocalRunOnRuntimeVersion,
		RuntimeVersion: 9,
	}}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	assertEnvCommandValue(t, got, "ALTINN_ENVIRONMENT", "local")
	assertEnvCommandValue(t, got, "ALTINN_APP_VERSION", "local")
	assertEnvCommandValue(t, got, "OTEL_SERVICE_NAME", "test-app")
	assertEnvCommandValue(
		t,
		got,
		"OTEL_RESOURCE_ATTRIBUTES",
		"altinn.service_owner=ttd,altinn.app=test-app,service.version=local,altinn.app_runtime.version=9",
	)
	for _, name := range []string{"ALTINN_RUNTIME_DIRECTORY", "ALTINN_KEYS_DIRECTORY"} {
		if got[name] == "" {
			t.Errorf("%s is not set", name)
		}
	}
	for name := range got {
		if strings.HasPrefix(name, "PlatformSettings__") || strings.HasPrefix(name, "RUNTIME_APP_SECRETS") ||
			strings.HasPrefix(name, "AppSettings__UseOpenTelemetry") {
			t.Errorf("%s is set, which only the setup of v8 apps has", name)
		}
	}
}

func TestRunEnvGivesAV8AppNoRuntimeDirectory(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	var got map[string]string
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	for _, name := range []string{"ALTINN_RUNTIME_DIRECTORY", "ALTINN_ENVIRONMENT", "ALTINN_APP_VERSION"} {
		if value, ok := got[name]; ok {
			t.Errorf("%s = %q, which only an app on a runtime version gets", name, value)
		}
	}
	if got["RUNTIME_APP_SECRETS_DIR"] == "" {
		t.Error("RUNTIME_APP_SECRETS_DIR is not set")
	}
}

func TestRunEnvPassesTheRuntimeVersionTheDeveloperNamesToStudioctlServer(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, out := newEnvCommand(t)
	var asked studioctlserver.LocalRun
	command.localRuns = fakeLocalRuns{
		asked: &asked,
		acceptance: studioctlserver.LocalRunAcceptance{
			Setup:          studioctlserver.LocalRunOnRuntimeVersion,
			RuntimeVersion: 9,
		},
	}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--runtime-version", "9", "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	if asked.RuntimeVersion != 9 || asked.AppRoot == "" {
		t.Errorf("studioctl-server was asked for %+v, want runtime version 9 for the app", asked)
	}
	if !strings.Contains(out.String(), "ALTINN_RUNTIME_DIRECTORY") {
		t.Errorf("output = %q, want runtime version 9's setup", out.String())
	}
}

func TestRunEnvAsksStudioctlServerWithoutARuntimeVersionWhenNoneIsNamed(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, _ := newEnvCommand(t)
	var asked studioctlserver.LocalRun
	command.localRuns = fakeLocalRuns{
		asked:      &asked,
		acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
	}

	if err := command.runEnv(t.Context(), []string{"-p", appRoot, "--json"}); err != nil {
		t.Fatalf("runEnv() error = %v", err)
	}

	if asked.RuntimeVersion != 0 {
		t.Errorf("studioctl-server was asked with runtime version %d, want none", asked.RuntimeVersion)
	}
}

func TestRunEnvRefusesARuntimeVersionThatIsNotAWholeNumber(t *testing.T) {
	t.Parallel()

	for _, value := range []string{"0", "-1", "9.0", "nine"} {
		t.Run(value, func(t *testing.T) {
			t.Parallel()

			appRoot := writeEnvCommandApp(t)
			command, _ := newEnvCommand(t)

			err := command.runEnv(t.Context(), []string{"-p", appRoot, "--runtime-version", value})
			if err == nil || !strings.Contains(err.Error(), "-runtime-version: must be a positive whole number") {
				t.Fatalf("runEnv() error = %v, want the flag's error", err)
			}
		})
	}
}

// fakeLocalRuns answers for studioctl-server with a setup a test chooses, and keeps what it was asked.
type fakeLocalRuns struct {
	asked      *studioctlserver.LocalRun
	acceptance studioctlserver.LocalRunAcceptance
}

func (f fakeLocalRuns) AcceptLocalRun(
	_ context.Context,
	run studioctlserver.LocalRun,
) (studioctlserver.LocalRunAcceptance, error) {
	if f.asked != nil {
		*f.asked = run
	}
	return f.acceptance, nil
}

func newEnvCommand(t *testing.T) (*AppCommand, *bytes.Buffer) {
	t.Helper()

	home := t.TempDir()
	cfg := &config.Config{Home: home, DataDir: filepath.Join(home, "data"), Version: config.NewVersion("test-version")}
	var out bytes.Buffer
	return &AppCommand{
		out:     ui.NewOutput(&out, io.Discard, false),
		cfg:     cfg,
		service: appsvc.NewService(cfg),
		localRuns: fakeLocalRuns{
			acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
		},
	}, &out
}

func newEnvCommandWithoutHome() (*AppCommand, *bytes.Buffer) {
	cfg := &config.Config{Version: config.NewVersion("test-version")}
	var out bytes.Buffer
	return &AppCommand{
		out:     ui.NewOutput(&out, io.Discard, false),
		cfg:     cfg,
		service: appsvc.NewService(cfg),
		localRuns: fakeLocalRuns{
			acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
		},
	}, &out
}

func writeEnvCommandApp(t *testing.T) string {
	t.Helper()

	appRoot := t.TempDir()
	configDir := filepath.Join(appRoot, "App", "config")
	if err := os.MkdirAll(configDir, 0o755); err != nil {
		t.Fatalf("MkdirAll() error = %v", err)
	}
	if err := os.WriteFile(
		filepath.Join(configDir, "applicationmetadata.json"),
		[]byte(`{"id":"ttd/test-app"}`),
		0o600,
	); err != nil {
		t.Fatalf("WriteFile(applicationmetadata.json) error = %v", err)
	}
	project := `<Project Sdk="Microsoft.NET.Sdk.Web"><ItemGroup><PackageReference Include="Altinn.App.Core" Version="9.0.0" /></ItemGroup></Project>`
	if err := os.WriteFile(filepath.Join(appRoot, "App", "App.csproj"), []byte(project), 0o600); err != nil {
		t.Fatalf("WriteFile(App.csproj) error = %v", err)
	}
	return appRoot
}

func assertEnvCommandValue(t *testing.T, values map[string]string, key, want string) {
	t.Helper()

	if got := values[key]; got != want {
		t.Fatalf("%s = %q, want %q", key, got, want)
	}
}

func TestUpgradeSummaryJSON(t *testing.T) {
	t.Parallel()
	flags, _, err := (&AppCommand{}).parseAppUpgradeFlags([]string{"--dry-run", "--json", "--summary", "v9"})
	if err != nil || !flags.dryRun || !flags.jsonOutput || !flags.summary || flags.kind != "v9" {
		t.Fatalf("unexpected flags %+v, %v", flags, err)
	}
	if _, _, err := (&AppCommand{}).parseAppUpgradeFlags([]string{"--summary"}); !errors.Is(err, ErrInvalidFlagValue) {
		t.Errorf("summary without JSON returned %v", err)
	}
	result := studioctlserver.AppUpgradeResult{
		ExitCode: 1, Report: &studioctlserver.AppUpgradeReport{Outcome: "Refused", DryRun: true},
		Steps: []studioctlserver.AppUpgradeStep{{Name: "Example"}},
	}
	for _, summary := range []bool{false, true} {
		var output bytes.Buffer
		if err := printUpgradeJSON(ui.NewOutput(&output, io.Discard, false), result, summary); err != nil {
			t.Fatal(err)
		}
		var got studioctlserver.AppUpgradeResult
		if err := json.Unmarshal(output.Bytes(), &got); err != nil {
			t.Fatal(err)
		}
		if (got.Steps == nil) != summary || got.Report == nil || got.Report.Outcome != "Refused" ||
			!got.Report.DryRun || got.ExitCode != 1 {
			t.Errorf("summary=%v, unexpected output %s", summary, output.String())
		}
	}
}
