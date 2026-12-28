package app_test

import (
	"path/filepath"
	"strings"
	"testing"

	"altinn.studio/common/snapshot"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/envtopology"
)

// The environment an app is started with, for each kind of run, from the run's options and the developer's shell.
func TestRunEnvironment(t *testing.T) {
	t.Parallel()

	const collector = "http://otel.local.altinn.cloud:4317"
	const frontend = "http://app-frontend.local.altinn.cloud:8000"
	shell := []string{
		"PATH=/usr/bin",
		"ASPNETCORE_ENVIRONMENT=Staging",
		"STUDIOCTL_APP_RUN=0",
		"RUNTIME_APP_SECRETS_DIR=/elsewhere",
		"RUNTIME_APP_SECRETS_MASKINPORTEN_FILENAME=other.json",
		"RUNTIME_APP_SECRETS_APPCODES_FILENAME=other.json",
		"GeneralSettings__HostName=custom.altinn.example",
		"PlatformSettings__ApiStorageEndpoint=http://storage.example/api/v1/",
		"AppSettings__AppFrontendAssetBaseUrl=http://localhost:5173",
		"Kestrel__EndPoints__Http__Url=http://127.0.0.1:6000",
		"OTEL_EXPORTER_OTLP_ENDPOINT=http://mine:4318",
		"PlatformFrontendSettings__ArbeidsflateInboxUrl=",
		"PATH=/second/value/ignored",
		"malformed",
		"=no-key",
	}

	for _, tc := range []struct {
		name      string
		port      string
		otlp      string
		frontend  string
		current   []string
		container bool
	}{
		{name: "native"},
		{name: "native_on_port_80", port: "80"},
		{name: "native_with_collector", otlp: collector},
		{name: "native_with_shell", current: shell},
		{name: "native_with_shell_and_collector", current: shell, otlp: collector},
		{name: "native_with_empty_endpoint", current: []string{"OTEL_EXPORTER_OTLP_ENDPOINT="}},
		{
			name:    "native_with_empty_endpoint_and_collector",
			current: []string{"OTEL_EXPORTER_OTLP_ENDPOINT="},
			otlp:    collector,
		},
		{
			name:    "native_with_collector_and_open_telemetry_off",
			current: []string{"AppSettings__UseOpenTelemetry=false"},
			otlp:    collector,
		},
		{name: "native_with_frontend_option", current: shell, frontend: frontend},
		{name: "container", container: true},
		{name: "container_with_collector", container: true, otlp: collector},
		{name: "container_with_frontend_option", container: true, frontend: frontend},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			port := tc.port
			if port == "" {
				port = "8000"
			}
			topology := envtopology.NewLocal(port)
			home := t.TempDir()
			service := appsvc.NewService(&config.Config{Home: home, Version: config.NewVersion("test-version")})
			appPath := t.TempDir()
			writeAppMetadata(t, appPath, `{"id":"ttd/test-app"}`)

			var env []string
			if tc.container {
				spec, err := service.BuildDockerRunSpec(
					repocontext.Detection{AppRoot: appPath, InAppRepo: true},
					nil,
					topology,
					appsvc.DockerRunOptions{AppFrontendAssetBaseUrl: tc.frontend, OTLPEndpoint: tc.otlp},
				)
				if err != nil {
					t.Fatalf("BuildDockerRunSpec() error = %v", err)
				}
				env = spec.Config.Env
			} else {
				writeAppProject(t, appPath)
				spec, err := service.BuildDotnetRunSpec(
					t.Context(),
					appPath,
					nil,
					tc.current,
					topology,
					appsvc.DotnetRunOptions{AppFrontendAssetBaseUrl: tc.frontend, OTLPEndpoint: tc.otlp},
				)
				if err != nil {
					t.Fatalf("BuildDotnetRunSpec() error = %v", err)
				}
				env = spec.Env
			}

			values := make(map[string]string, len(env))
			for _, entry := range env {
				key, value, _ := strings.Cut(entry, "=")
				if _, duplicate := values[key]; duplicate {
					t.Fatalf("%s is set twice", key)
				}
				// The same snapshot on every OS: the home is a temporary directory, with backslashes on Windows.
				values[key] = strings.ReplaceAll(filepath.ToSlash(value), filepath.ToSlash(home), "$STUDIOCTL_HOME")
			}
			snapshot.MatchJSON(t, values, "")
		})
	}
}

// The environment of an app on runtime version 9: the startup values of its setup and studioctl's own variables, and
// none of the variables of the setup v8 apps have.
func TestRuntimeVersionRunEnvironment(t *testing.T) {
	t.Parallel()

	const collector = "http://otel.local.altinn.cloud:4317"
	shell := []string{
		"PATH=/usr/bin",
		"ALTINN_ENVIRONMENT=tt02",
		"PlatformSettings__ApiStorageEndpoint=http://storage.example/api/v1/",
		"OTEL_EXPORTER_OTLP_ENDPOINT=http://mine:4318",
	}
	for _, tc := range []struct {
		name      string
		otlp      string
		current   []string
		container bool
	}{
		{name: "native"},
		{name: "native_with_collector", otlp: collector},
		{name: "native_with_shell", current: shell, otlp: collector},
		{name: "container", container: true, otlp: collector},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			topology := envtopology.NewLocal("8000")
			home := t.TempDir()
			service := appsvc.NewService(&config.Config{Home: home, Version: config.NewVersion("test-version")})
			appPath := t.TempDir()
			writeAppMetadata(t, appPath, `{"id":"ttd/test-app"}`)

			var env []string
			if tc.container {
				spec, err := service.BuildDockerRunSpec(
					repocontext.Detection{AppRoot: appPath, InAppRepo: true},
					nil,
					topology,
					appsvc.DockerRunOptions{OTLPEndpoint: tc.otlp, Setup: appsvc.RuntimeVersionSetup(9)},
				)
				if err != nil {
					t.Fatalf("BuildDockerRunSpec() error = %v", err)
				}
				env = spec.Config.Env
			} else {
				writeAppProject(t, appPath)
				spec, err := service.BuildDotnetRunSpec(
					t.Context(),
					appPath,
					nil,
					tc.current,
					topology,
					appsvc.DotnetRunOptions{OTLPEndpoint: tc.otlp, Setup: appsvc.RuntimeVersionSetup(9)},
				)
				if err != nil {
					t.Fatalf("BuildDotnetRunSpec() error = %v", err)
				}
				env = spec.Env
			}

			values := make(map[string]string, len(env))
			for _, entry := range env {
				key, value, _ := strings.Cut(entry, "=")
				values[key] = strings.ReplaceAll(filepath.ToSlash(value), filepath.ToSlash(home), "$STUDIOCTL_HOME")
			}
			snapshot.MatchJSON(t, values, "")
		})
	}
}
