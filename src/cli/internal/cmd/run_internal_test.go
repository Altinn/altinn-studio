package cmd

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	containermock "altinn.studio/devenv/pkg/container/mock"
	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/studioctl/internal/appsecrets"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	appsupport "altinn.studio/studioctl/internal/cmd/apps"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var (
	errRemoveFailed          = errors.New("remove failed")
	errStatusUnavailable     = errors.New("status unavailable")
	errUnexpectedRegisterApp = errors.New("unexpected RegisterApp call")
	errUnexpectedStatus      = errors.New("unexpected Status call")
)

func TestFollowContainer_ContextCancelledReturnsRunStopped(t *testing.T) {
	ctx, cancel := context.WithCancel(t.Context())
	cancel()

	client := containermock.New()
	client.ContainerLogsFunc = func(context.Context, string, bool, string) (io.ReadCloser, error) {
		return io.NopCloser(strings.NewReader("")), nil
	}
	client.ContainerWaitFunc = func(context.Context, string) (int, error) {
		return 0, fmt.Errorf("context cancelled while waiting for container: %w", ctx.Err())
	}

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	err := cmd.followContainer(ctx, client, "app-container")
	if !errors.Is(err, errAppRunStopped) {
		t.Fatalf("followContainer() error = %v, want errAppRunStopped", err)
	}
}

func TestRemoveForegroundContainer_ReturnsRemoveError(t *testing.T) {
	client := containermock.New()
	client.ContainerRemoveFunc = func(context.Context, string, bool) error {
		return errRemoveFailed
	}

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	err := cmd.removeForegroundContainer(t.Context(), client, "app-container")
	if err == nil {
		t.Fatal("removeForegroundContainer() error = nil, want error")
	}
	if !strings.Contains(err.Error(), "remove app container") {
		t.Fatalf("removeForegroundContainer() error = %v, want remove context", err)
	}
}

func TestStartupOperationError_ContextCancelledReturnsRunStopped(t *testing.T) {
	t.Parallel()

	ctx, cancel := context.WithCancel(t.Context())
	cancel()

	err := startupOperationError(ctx, "start studioctl-server", context.Canceled)
	if !errors.Is(err, errAppRunStopped) {
		t.Fatalf("startupOperationError() error = %v, want errAppRunStopped", err)
	}
}

func TestStartupMonitorError_ContextCancelledReturnsRunStopped(t *testing.T) {
	t.Parallel()

	ctx, cancel := context.WithCancel(t.Context())
	cancel()

	err := startupMonitorError(
		ctx,
		t.Context(),
		appStartupClientStub{},
		studioctlserver.AppRegistration{},
		context.Canceled,
		errAppStartupTimedOut,
	)
	if !errors.Is(err, errAppRunStopped) {
		t.Fatalf("startupMonitorError() error = %v, want errAppRunStopped", err)
	}
}

func TestRegisterAppWithStartupMonitor_MonitorDeadlineReportsDiscoveryStatus(t *testing.T) {
	t.Parallel()

	statusCalled := false
	client := appStartupClientStub{
		statusFunc: func(context.Context) (*studioctlserver.Status, error) {
			statusCalled = true
			return &studioctlserver.Status{}, nil
		},
	}
	registration := studioctlserver.AppRegistration{AppID: "ttd/app", ProcessID: 42}
	timeoutErr := processAppRegistrationTimeoutError("ttd/app", 42, 10*time.Millisecond)
	monitor := func(ctx context.Context) error {
		<-ctx.Done()
		return ctx.Err()
	}

	_, err := registerAppWithStartupMonitor(
		t.Context(),
		client,
		registration,
		monitor,
		10*time.Millisecond,
		timeoutErr,
	)

	if !statusCalled {
		t.Fatal("Status() was not called after monitor reached the startup deadline")
	}
	if !errors.Is(err, errAppStartupTimedOut) {
		t.Fatalf("registerAppWithStartupMonitor() error = %v, want errAppStartupTimedOut", err)
	}
	if !strings.Contains(err.Error(), "no matching app metadata endpoint was discovered") {
		t.Fatalf("registerAppWithStartupMonitor() error = %v, want missing endpoint detail", err)
	}
}

// An app that started while the environment is down must not be reported ready: run fails and names the command
// that starts the environment.
func TestRegisterAppWithStartupMonitor_UnreachableLocaltestNamesEnvUp(t *testing.T) {
	t.Parallel()

	client := appStartupClientStub{
		registerAppFunc: func(context.Context, studioctlserver.AppRegistration) (string, error) {
			return "", studioctlserver.ErrLocaltestUnavailable
		},
	}
	registration := studioctlserver.AppRegistration{AppID: "ttd/app", HostPort: 5005}
	monitor := func(context.Context) error { return nil }

	baseURL, err := registerAppWithStartupMonitor(
		t.Context(),
		client,
		registration,
		monitor,
		time.Minute,
		portAppRegistrationTimeoutError("ttd/app", 5005, time.Minute),
	)

	if baseURL != "" {
		t.Fatalf("registerAppWithStartupMonitor() baseURL = %q, want none", baseURL)
	}
	if !errors.Is(err, studioctlserver.ErrLocaltestUnavailable) {
		t.Fatalf("registerAppWithStartupMonitor() error = %v, want %v", err, studioctlserver.ErrLocaltestUnavailable)
	}
	want := "localtest is not reachable: run '" + osutil.CurrentBin() + " env up'"
	if err.Error() != want {
		t.Fatalf("registerAppWithStartupMonitor() error = %q, want %q", err, want)
	}
}

func TestAppStartupTimeoutError_ContextCancelledDuringStatusReturnsRunStopped(t *testing.T) {
	t.Parallel()

	ctx, cancel := context.WithCancel(t.Context())
	client := appStartupClientStub{
		statusFunc: func(context.Context) (*studioctlserver.Status, error) {
			cancel()
			return nil, context.Canceled
		},
	}

	err := appStartupTimeoutError(
		ctx,
		client,
		studioctlserver.AppRegistration{},
		errAppStartupTimedOut,
	)
	if !errors.Is(err, errAppRunStopped) {
		t.Fatalf("appStartupTimeoutError() error = %v, want errAppRunStopped", err)
	}
}

func TestAppStartupTimeoutError_StatusFailurePreservesTimeoutAndContext(t *testing.T) {
	t.Parallel()

	client := appStartupClientStub{
		statusFunc: func(context.Context) (*studioctlserver.Status, error) {
			return nil, errStatusUnavailable
		},
	}
	timeoutErr := processAppRegistrationTimeoutError("ttd/app", 42, 30*time.Second)

	err := appStartupTimeoutError(
		t.Context(),
		client,
		studioctlserver.AppRegistration{AppID: "ttd/app", ProcessID: 42},
		timeoutErr,
	)

	if !errors.Is(err, errAppStartupTimedOut) {
		t.Fatalf("appStartupTimeoutError() error = %v, want errAppStartupTimedOut", err)
	}
	if !errors.Is(err, errStatusUnavailable) {
		t.Fatalf("appStartupTimeoutError() error = %v, want errStatusUnavailable", err)
	}
	if !strings.Contains(err.Error(), "could not inspect studioctl-server status: status unavailable") {
		t.Fatalf("appStartupTimeoutError() error = %v, want Status failure context", err)
	}
}

func TestAppStartupTimeoutErrorFromStatusReportsLocaltestStorage(t *testing.T) {
	t.Parallel()

	processID := 42
	hostPort := 5100
	registration := studioctlserver.AppRegistration{
		AppID:          "ttd/app",
		ContainerID:    "",
		HostPort:       hostPort,
		ProcessID:      processID,
		TimeoutSeconds: 30,
	}
	status := &studioctlserver.Status{Apps: []studioctlserver.DiscoveredApp{{
		ProcessID:   &processID,
		HostPort:    &hostPort,
		AppID:       "TTD/APP",
		BaseURL:     "http://127.0.0.1:5100/",
		Source:      "process",
		Description: "Altinn.Application.dll",
		Name:        "Altinn.Application.dll",
		ContainerID: "",
	}}}

	timeoutErr := processAppRegistrationTimeoutError("ttd/app", processID, 30*time.Second)
	err := appStartupTimeoutErrorFromStatus(registration, status, timeoutErr)
	if !errors.Is(err, errAppStartupTimedOut) {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, want errAppStartupTimedOut", err)
	}
	if !strings.Contains(err.Error(), "endpoint http://127.0.0.1:5100/ was discovered") {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, want discovered endpoint", err)
	}
	if !strings.Contains(err.Error(), "Localtest Storage did not return metadata for ttd/app") {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, want Localtest Storage detail", err)
	}
	if strings.Contains(err.Error(), "was not discovered") {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, contains contradictory discovery detail", err)
	}
}

func TestAppStartupTimeoutErrorFromStatusReportsMissingMatchingEndpoint(t *testing.T) {
	t.Parallel()

	otherProcessID := 41
	registration := studioctlserver.AppRegistration{
		AppID:          "ttd/app",
		ContainerID:    "",
		HostPort:       0,
		ProcessID:      42,
		TimeoutSeconds: 30,
	}
	status := &studioctlserver.Status{Apps: []studioctlserver.DiscoveredApp{{
		ProcessID:   &otherProcessID,
		HostPort:    nil,
		AppID:       "ttd/app",
		BaseURL:     "http://127.0.0.1:5100/",
		Source:      "process",
		Description: "Altinn.Application.dll",
		Name:        "Altinn.Application.dll",
		ContainerID: "",
	}}}

	err := appStartupTimeoutErrorFromStatus(registration, status, errAppStartupTimedOut)
	if !errors.Is(err, errAppStartupTimedOut) {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, want errAppStartupTimedOut", err)
	}
	if !strings.Contains(err.Error(), "no matching app metadata endpoint was discovered") {
		t.Fatalf("appStartupTimeoutErrorFromStatus() error = %v, want missing endpoint detail", err)
	}
}

type appStartupClientStub struct {
	registerAppFunc func(context.Context, studioctlserver.AppRegistration) (string, error)
	statusFunc      func(context.Context) (*studioctlserver.Status, error)
}

func (s appStartupClientStub) RegisterApp(
	ctx context.Context,
	registration studioctlserver.AppRegistration,
) (string, error) {
	if s.registerAppFunc == nil {
		return "", errUnexpectedRegisterApp
	}
	return s.registerAppFunc(ctx, registration)
}

func (s appStartupClientStub) Status(ctx context.Context) (*studioctlserver.Status, error) {
	if s.statusFunc == nil {
		return nil, errUnexpectedStatus
	}
	return s.statusFunc(ctx)
}

func TestRunJSONRequiresDetach(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	err := cmd.RunWithCommandPath(t.Context(), []string{"--json"}, "run")
	if err == nil {
		t.Fatal("RunWithCommandPath() error = nil, want error")
	}
	if !strings.Contains(err.Error(), "--json requires --detach") {
		t.Fatalf("RunWithCommandPath() error = %v, want detach/json error", err)
	}
}

func TestAppRunJSONRequiresDetach(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	err := cmd.RunWithCommandPath(t.Context(), []string{"--json"}, "app run")
	if err == nil {
		t.Fatal("RunWithCommandPath() error = nil, want error")
	}
	if !strings.Contains(err.Error(), "--json requires --detach") {
		t.Fatalf("RunWithCommandPath() error = %v, want detach/json error", err)
	}
}

func TestParseRunFlagsUsesProcessMode(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, _, _, err := cmd.parseRunFlags([]string{"--mode", "process"}, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if flags.mode != runModeProcess {
		t.Fatalf("mode = %q, want %q", flags.mode, runModeProcess)
	}
	if !flags.randomHostPort {
		t.Fatal("randomHostPort = false, want true")
	}
	if flags.startupTimeout != 30*time.Second {
		t.Fatalf("startupTimeout = %s, want 30s", flags.startupTimeout)
	}
}

func TestParseRunFlagsCanDisableRandomHostPort(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, _, _, err := cmd.parseRunFlags([]string{"--random-host-port=false"}, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if flags.randomHostPort {
		t.Fatal("randomHostPort = true, want false")
	}
}

func TestParseRunFlagsReadsDevFrontend(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, _, _, err := cmd.parseRunFlags([]string{"--dev-frontend"}, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if !flags.devFrontend {
		t.Fatal("devFrontend = false, want true")
	}
}

func TestParseRunFlagsReadsStartupTimeout(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, _, _, err := cmd.parseRunFlags([]string{"--startup-timeout", "60s"}, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if flags.startupTimeout != 60*time.Second {
		t.Fatalf("startupTimeout = %s, want 1m0s", flags.startupTimeout)
	}
}

func TestParseRunFlagsRejectsNonPositiveStartupTimeout(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, dotnetArgs, help, err := cmd.parseRunFlags([]string{"--startup-timeout", "0s"}, "run")
	if err == nil {
		t.Fatalf(
			"parseRunFlags() = flags %#v, dotnetArgs %v, help %v, error nil; want error",
			flags,
			dotnetArgs,
			help,
		)
	}
	if !strings.Contains(err.Error(), "--startup-timeout must be at least 1s") {
		t.Fatalf("parseRunFlags() error = %v, want startup-timeout error", err)
	}
}

func TestParseRunFlagsReadsRuntimeVersion(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags, _, _, err := cmd.parseRunFlags([]string{"--runtime-version", "9"}, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if flags.runtimeVersion != 9 {
		t.Fatalf("runtimeVersion = %d, want 9", flags.runtimeVersion)
	}

	flags, _, _, err = cmd.parseRunFlags(nil, "run")
	if err != nil {
		t.Fatalf("parseRunFlags() error = %v", err)
	}
	if flags.runtimeVersion != 0 {
		t.Fatalf("runtimeVersion = %d, want none", flags.runtimeVersion)
	}
}

func TestParseRunFlagsRejectsARuntimeVersionThatIsNotAWholeNumber(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	for _, value := range []string{"0", "-9", "9.0", "v9", ""} {
		_, _, _, err := cmd.parseRunFlags([]string{"--runtime-version", value}, "run")
		if err == nil || !strings.Contains(err.Error(), "-runtime-version: must be a positive whole number") {
			t.Errorf("parseRunFlags(--runtime-version %q) error = %v, want the flag's error", value, err)
		}
	}
}

func TestBuildDotnetAppIfNeededSkipsBuildWhenRequested(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	spec := appsvc.DotnetRunSpec{
		Dir:       filepath.Join(t.TempDir(), "does-not-exist"),
		BuildArgs: []string{"build", "does-not-exist.csproj"},
	}

	if err := cmd.buildDotnetAppIfNeeded(t.Context(), spec, runFlags{skipBuild: true}); err != nil {
		t.Fatalf("buildDotnetAppIfNeeded() error = %v, want nil when skip-build is set", err)
	}
}

func TestRunAppFrontendAssetBaseUrlUsesTopologyFrontendDevServer(t *testing.T) {
	t.Parallel()

	got := runAppFrontendAssetBaseUrl(envtopology.NewLocal("8000"), runFlags{devFrontend: true})
	want := "http://app-frontend.local.altinn.cloud:8000"
	if got != want {
		t.Fatalf("runAppFrontendAssetBaseUrl() = %q, want %q", got, want)
	}
}

func TestRunDetachedOutputPrintJSON(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	result := runDetachedOutput{
		AppID:      "ttd/app",
		Mode:       runModeProcess,
		URL:        "http://localtest.localhost/app",
		LogPath:    "/tmp/app.log",
		ProcessID:  123,
		JSONOutput: true,
	}
	if err := result.Print(ui.NewOutput(&out, io.Discard, false)); err != nil {
		t.Fatalf("Print() error = %v", err)
	}

	var got runDetachedOutput
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal() error = %v", err)
	}
	if got.AppID != result.AppID || got.Mode != result.Mode || got.URL != result.URL ||
		got.LogPath != result.LogPath || got.ProcessID != result.ProcessID {
		t.Fatalf("output = %+v, want %+v", got, result)
	}
}

func TestRunDetachedOutputPrintHumanNoOutput(t *testing.T) {
	t.Setenv("NO_COLOR", "1")

	var out bytes.Buffer
	result := runDetachedOutput{
		AppID:     "ttd/app",
		Mode:      runModeProcess,
		URL:       "http://local.altinn.cloud:8000/ttd/app/",
		ProcessID: 123,
	}
	if err := result.Print(ui.NewOutput(&out, io.Discard, false)); err != nil {
		t.Fatalf("Print() error = %v", err)
	}

	if got := out.String(); got != "" {
		t.Fatalf("output = %q, want empty output", got)
	}
}

func TestPrintAppReadyUsesStudioctlStatusLinesWithoutPortsOrLogPath(t *testing.T) {
	t.Setenv("NO_COLOR", "1")

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}

	cmd.printAppReady("ttd/app", "http://local.altinn.cloud:8000/ttd/app/", processRunDetails(123)...)

	rendered := out.String()
	for _, want := range []string{
		"studioctl  App ready: http://local.altinn.cloud:8000/ttd/app/",
		"studioctl    - Mode: process",
		"studioctl    - PID: 123",
		"studioctl  Logs: studioctl app logs",
	} {
		if !strings.Contains(rendered, want) {
			t.Fatalf("output %q missing %q", rendered, want)
		}
	}
	for _, unwanted := range []string{"Log:", "Container:", "Port:", "/tmp/", "Maskinporten"} {
		if strings.Contains(rendered, unwanted) {
			t.Fatalf("output %q contains %q", rendered, unwanted)
		}
	}
}

func TestPrintAppReadyNamesTheStoredMaskinportenClient(t *testing.T) {
	t.Setenv("NO_COLOR", "1")

	home := t.TempDir()
	cfg := &config.Config{Home: home, Version: config.NewVersion("test-version")}
	client, err := appsecrets.ParseMaskinportenClient([]byte(`{
		"clientId": "client-1", "authority": "https://test.maskinporten.no/",
		"jwk": {"kty": "RSA", "use": "sig", "kid": "k1", "alg": "RS256", "n": "m", "e": "AQAB",
			"d": "private", "p": "p", "q": "q", "qi": "qi", "dp": "dp", "dq": "dq"}
	}`))
	if err != nil {
		t.Fatalf("ParseMaskinportenClient() error = %v", err)
	}
	dir, err := cfg.AppSecretsDir("ttd/app")
	if err != nil {
		t.Fatalf("AppSecretsDir() error = %v", err)
	}
	if _, err := appsecrets.StoreMaskinportenClient(dir, client); err != nil {
		t.Fatalf("StoreMaskinportenClient() error = %v", err)
	}

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false), cfg: cfg}

	cmd.printAppReady("ttd/app", "http://local.altinn.cloud:8000/ttd/app/", processRunDetails(123)...)

	rendered := out.String()
	if !strings.Contains(rendered, "studioctl    - Maskinporten: client-1 (test)") {
		t.Fatalf("output %q missing the Maskinporten client line", rendered)
	}
	if strings.Contains(rendered, "private") {
		t.Fatalf("output %q leaks key material", rendered)
	}
}

func TestPrintAppReadyUsesContainerDetails(t *testing.T) {
	t.Setenv("NO_COLOR", "1")

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}

	cmd.printAppReady(
		"ttd/app",
		"http://local.altinn.cloud:8000/ttd/app/",
		containerRunDetails("localtest-app-test")...)

	rendered := out.String()
	for _, want := range []string{
		"studioctl    - Mode: container",
		"studioctl    - Name: localtest-app-test",
	} {
		if !strings.Contains(rendered, want) {
			t.Fatalf("output %q missing %q", rendered, want)
		}
	}
}

func TestPrintAppStoppedUsesStudioctlStatusLine(t *testing.T) {
	t.Setenv("NO_COLOR", "1")

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}

	cmd.printAppStopped()

	want := "studioctl  App stopped."
	if got := out.String(); !strings.Contains(got, want) {
		t.Fatalf("output = %q, want %q", got, want)
	}
}

func TestAppRunDisplayURLUsesTopologyAppRoute(t *testing.T) {
	t.Parallel()

	got := appRunDisplayURL(envtopology.NewLocal("8000"), "ttd/app")
	want := "http://local.altinn.cloud:8000/ttd/app/"
	if got != want {
		t.Fatalf("appRunDisplayURL() = %q, want %q", got, want)
	}
}

func TestDotnetRunCommandEnvEnablesAnsiColorForForeground(t *testing.T) {
	t.Parallel()

	got := dotnetRunCommandEnv([]string{"PATH=/bin"}, runFlags{}, true)
	if !envContains(got, dotnetAnsiColorRedirectionEnv+"=1") {
		t.Fatalf("env = %v, want %s=1", got, dotnetAnsiColorRedirectionEnv)
	}
}

func TestDotnetRunCommandEnvPreservesUserColorSetting(t *testing.T) {
	t.Parallel()

	env := []string{dotnetAnsiColorRedirectionEnv + "=false"}
	got := dotnetRunCommandEnv(env, runFlags{}, true)
	if len(got) != 1 || got[0] != env[0] {
		t.Fatalf("env = %v, want preserved user setting %v", got, env)
	}
}

func TestDotnetRunCommandEnvDoesNotEnableAnsiColorForDetached(t *testing.T) {
	t.Parallel()

	got := dotnetRunCommandEnv([]string{"PATH=/bin"}, runFlags{detach: true}, true)
	if envContainsPrefix(got, dotnetAnsiColorRedirectionEnv+"=") {
		t.Fatalf("env = %v, did not want %s", got, dotnetAnsiColorRedirectionEnv)
	}
}

func TestDotnetRunCommandEnvDoesNotEnableAnsiColorWhenOutputIsNotTerminal(t *testing.T) {
	t.Parallel()

	got := dotnetRunCommandEnv([]string{"PATH=/bin"}, runFlags{}, false)
	if envContainsPrefix(got, dotnetAnsiColorRedirectionEnv+"=") {
		t.Fatalf("env = %v, did not want %s", got, dotnetAnsiColorRedirectionEnv)
	}
}

func TestNextAppLogPathUsesNextRunIDForDate(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	for _, name := range []string{
		"2026-04-20-1.log",
		"2026-04-20-3.log",
		"2026-04-19-10.log",
		"2026-04-20-not-a-number.log",
	} {
		if err := os.WriteFile(filepath.Join(dir, name), nil, osutil.FilePermOwnerOnly); err != nil {
			t.Fatalf("write log file: %v", err)
		}
	}

	got, err := appsupport.NextLogPath(dir, time.Date(2026, 4, 20, 12, 0, 0, 0, time.UTC))
	if err != nil {
		t.Fatalf("NextLogPath() error = %v", err)
	}

	want := filepath.Join(dir, "2026-04-20-4.log")
	if got != want {
		t.Fatalf("NextLogPath() = %q, want %q", got, want)
	}
}

func TestContainerAppRunInfoIncludesContainerHandle(t *testing.T) {
	t.Parallel()

	got := containerAppRunInfo("container-id", types.ContainerInfo{
		ID:    "container-id",
		Name:  "container-name",
		State: types.ContainerState{Running: true},
		Ports: []types.PublishedPort{
			{
				ContainerPort: "5005",
				HostPort:      "5006",
			},
		},
	})

	if got.ContainerID != "container-id" || got.HostPort != 5006 {
		t.Fatalf("containerAppRunInfo() = %+v, want container handle and host port", got)
	}
}

func TestPrepareDockerRunImagePullUsesProgressRenderer(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}
	flags := runFlags{imageTag: "example/app:test", pullImage: true, skipBuild: true}
	spec := appsvc.DockerRunSpec{Config: types.ContainerConfig{
		Name:  "localtest-app-test",
		Image: flags.imageTag,
	}}
	progress := cmd.startContainerRunProgress(spec, flags)
	defer progress.Stop()

	client := containermock.New()
	progressHandlerCalled := false
	client.ImagePullWithProgressFunc = func(
		_ context.Context,
		image string,
		onProgress types.ProgressHandler,
	) error {
		if image != flags.imageTag {
			t.Fatalf("image = %q, want %q", image, flags.imageTag)
		}
		if onProgress == nil {
			t.Fatal("onProgress = nil, want progress handler")
		}
		progressHandlerCalled = true
		onProgress(types.ProgressUpdate{Message: "downloading", Current: 1, Total: 2})
		return nil
	}

	err := cmd.prepareDockerRunImage(t.Context(), client, repocontext.Detection{}, nil, flags.imageTag, flags, progress)
	if err != nil {
		t.Fatalf("prepareDockerRunImage() error = %v", err)
	}
	progress.Stop()

	if !progressHandlerCalled {
		t.Fatal("progress handler was not called")
	}
	assertContainerCall(t, client.Calls, "ImagePullWithProgress")
	assertNoContainerCall(t, client.Calls, "ImagePull")

	rendered := out.String()
	for _, want := range []string{
		"Pulling and starting app container...",
		"localtest-app-test: pulling",
		"downloading",
		"localtest-app-test: image ready",
	} {
		if !strings.Contains(rendered, want) {
			t.Fatalf("rendered output %q missing %q", rendered, want)
		}
	}
}

func TestCreateDockerAppContainerRendersStartAndCanSuppressPlainInfo(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}
	spec := appContainerProgressTestSpec()
	progress := cmd.startContainerRunProgress(spec, runFlags{skipBuild: true})
	defer progress.Stop()

	client := containermock.New()
	client.ContainerRemoveFunc = func(context.Context, string, bool) error {
		return types.ErrContainerNotFound
	}
	client.ContainerInspectFunc = func(context.Context, string) (types.ContainerInfo, error) {
		return appContainerProgressTestInfo(spec), nil
	}

	_, _, err := cmd.createDockerAppContainer(t.Context(), client, spec, progress)
	if err != nil {
		t.Fatalf("createDockerAppContainer() error = %v", err)
	}
	progress.Stop()

	rendered := out.String()
	if !strings.Contains(rendered, "localtest-app-test: starting") {
		t.Fatalf("rendered output %q missing container starting state", rendered)
	}
	if strings.Contains(rendered, "Container:") || strings.Contains(rendered, "Port:") {
		t.Fatalf("rendered output %q contains plain container info despite quiet output", rendered)
	}
}

func TestCreateDockerAppContainerRendersExistingContainerRemoval(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}
	spec := appContainerProgressTestSpec()
	progress := cmd.startContainerRunProgress(spec, runFlags{skipBuild: true})
	defer progress.Stop()

	client := containermock.New()
	client.ContainerInspectFunc = func(context.Context, string) (types.ContainerInfo, error) {
		return appContainerProgressTestInfo(spec), nil
	}

	_, _, err := cmd.createDockerAppContainer(t.Context(), client, spec, progress)
	if err != nil {
		t.Fatalf("createDockerAppContainer() error = %v", err)
	}
	progress.Stop()

	rendered := out.String()
	for _, want := range []string{
		"localtest-app-test: stopping",
		"localtest-app-test: removed",
		"localtest-app-test: starting",
	} {
		if !strings.Contains(rendered, want) {
			t.Fatalf("rendered output %q missing %q", rendered, want)
		}
	}
}

func TestCreateDockerAppContainerRendersRemoveFailure(t *testing.T) {
	t.Parallel()

	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}
	spec := appContainerProgressTestSpec()
	progress := cmd.startContainerRunProgress(spec, runFlags{skipBuild: true})
	defer progress.Stop()

	client := containermock.New()
	client.ContainerRemoveFunc = func(context.Context, string, bool) error {
		return errRemoveFailed
	}

	_, _, err := cmd.createDockerAppContainer(t.Context(), client, spec, progress)
	if err == nil {
		t.Fatal("createDockerAppContainer() error = nil, want error")
	}
	progress.Fail(err)

	rendered := out.String()
	if !strings.Contains(rendered, "localtest-app-test: stopping") {
		t.Fatalf("rendered output %q missing removal start", rendered)
	}
	if !strings.Contains(rendered, "localtest-app-test: failed: remove failed") {
		t.Fatalf("rendered output %q missing removal failure", rendered)
	}
}

func appContainerProgressTestSpec() appsvc.DockerRunSpec {
	return appsvc.DockerRunSpec{Config: types.ContainerConfig{
		Name:  "localtest-app-test",
		Image: "example/app:test",
	}}
}

func appContainerProgressTestInfo(spec appsvc.DockerRunSpec) types.ContainerInfo {
	return types.ContainerInfo{
		ID:    "container-id",
		Name:  spec.Config.Name,
		State: types.ContainerState{Running: true},
		Ports: []types.PublishedPort{{
			ContainerPort: "5005",
			HostPort:      "5006",
		}},
	}
}

func assertContainerCall(t *testing.T, calls []containermock.Call, method string) {
	t.Helper()

	for _, call := range calls {
		if call.Method == method {
			return
		}
	}
	t.Fatalf("container calls = %+v, want %s", calls, method)
}

func assertNoContainerCall(t *testing.T, calls []containermock.Call, method string) {
	t.Helper()

	for _, call := range calls {
		if call.Method == method {
			t.Fatalf("container calls = %+v, did not want %s", calls, method)
		}
	}
}

func envContains(env []string, want string) bool {
	return slices.Contains(env, want)
}

func envContainsPrefix(env []string, prefix string) bool {
	for _, entry := range env {
		if strings.HasPrefix(entry, prefix) {
			return true
		}
	}
	return false
}
