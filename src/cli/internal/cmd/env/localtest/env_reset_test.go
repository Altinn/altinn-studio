//nolint:testpackage // Same-package test keeps reset-path coverage small and avoids test-only exports.
package localtest

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	containermock "altinn.studio/devenv/pkg/container/mock"
	containertypes "altinn.studio/devenv/pkg/container/types"
	containerbackend "altinn.studio/devenv/pkg/resource/executor/container"
	"altinn.studio/studioctl/internal/cmd/env/localtest/components"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

func TestReset_RemovesPersistedDataWhenAlreadyStopped(t *testing.T) {
	dataDir := t.TempDir()
	localtestDataDir := filepath.Join(dataDir, "AltinnPlatformLocal")
	workflowEngineDataDir := components.WorkflowEngineDbDataPath(dataDir)
	createDir(t, localtestDataDir)
	createDir(t, workflowEngineDataDir)

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		containermock.New(),
	)
	if err := env.Reset(context.Background()); err != nil {
		t.Fatalf("Reset() error = %v", err)
	}

	assertCallRecorded(t, clientCalls(env), "CreateContainer")
	assertCallRecorded(t, clientCalls(env), "ContainerWait")
	assertCallRecorded(t, clientCalls(env), "VolumeRemove")
	assertNotExists(t, localtestDataDir)
	assertNotExists(t, workflowEngineDataDir)
}

func TestReset_ForgetsTheRecordedPort(t *testing.T) {
	cfg := &config.Config{DataDir: t.TempDir(), Images: testResetImages()}
	if err := WriteState(cfg, State{PublicPort: 8100}); err != nil {
		t.Fatalf("WriteState() error = %v", err)
	}

	env := NewEnv(cfg, ui.NewOutput(io.Discard, io.Discard, false), containermock.New())
	if err := env.Reset(context.Background()); err != nil {
		t.Fatalf("Reset() error = %v", err)
	}
	if state, found, err := ReadState(cfg); err != nil || found {
		t.Fatalf("ReadState() = %+v, %t, %v, want no record", state, found, err)
	}
}

func TestReset_StopsManagedResourcesBeforeRemovingPersistedData(t *testing.T) {
	dataDir := t.TempDir()
	localtestDataDir := filepath.Join(dataDir, "AltinnPlatformLocal")
	workflowEngineDataDir := components.WorkflowEngineDbDataPath(dataDir)
	createDir(t, localtestDataDir)
	createDir(t, workflowEngineDataDir)

	client := containermock.New()
	client.ContainerInspectFunc = func(context.Context, string) (containertypes.ContainerInfo, error) {
		return containertypes.ContainerInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: graphID},
		}, nil
	}
	client.NetworkInspectFunc = func(context.Context, string) (containertypes.NetworkInfo, error) {
		return containertypes.NetworkInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: graphID},
		}, nil
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.Reset(context.Background()); err != nil {
		t.Fatalf("Reset() error = %v", err)
	}

	assertCallRecorded(t, client.Calls, "CreateContainer")
	assertCallRecorded(t, client.Calls, "ContainerWait")
	assertCallRecorded(t, client.Calls, "ContainerRemove")
	assertCallRecorded(t, client.Calls, "NetworkRemove")
	assertCallRecorded(t, client.Calls, "VolumeRemove")
	assertNotExists(t, localtestDataDir)
	assertNotExists(t, workflowEngineDataDir)
}

func TestReset_RemovesWorkflowEngineDbVolumeWithoutLegacyDataDir(t *testing.T) {
	dataDir := t.TempDir()
	localtestDataDir := filepath.Join(dataDir, "AltinnPlatformLocal")
	createDir(t, localtestDataDir)

	client := containermock.New()
	client.VolumeRemoveFunc = func(_ context.Context, name string, force bool) error {
		if name != components.WorkflowEngineDbVolume {
			t.Fatalf("VolumeRemove() name = %q, want %q", name, components.WorkflowEngineDbVolume)
		}
		if !force {
			t.Fatal("VolumeRemove() force = false, want true")
		}
		return nil
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.Reset(context.Background()); err != nil {
		t.Fatalf("Reset() error = %v", err)
	}

	assertCallNotRecorded(t, client.Calls, "CreateContainer")
	assertCallRecorded(t, client.Calls, "VolumeRemove")
	assertNotExists(t, localtestDataDir)
}

func TestReset_IgnoresMissingWorkflowEngineDbVolume(t *testing.T) {
	dataDir := t.TempDir()
	createDir(t, filepath.Join(dataDir, "AltinnPlatformLocal"))

	client := containermock.New()
	client.VolumeRemoveFunc = func(context.Context, string, bool) error {
		return containertypes.ErrVolumeNotFound
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.Reset(context.Background()); err != nil {
		t.Fatalf("Reset() error = %v, want nil", err)
	}
}

func TestReset_RefusesLegacyLocaltest(t *testing.T) {
	dataDir := t.TempDir()
	createDir(t, filepath.Join(dataDir, "AltinnPlatformLocal"))
	createDir(t, components.WorkflowEngineDbDataPath(dataDir))

	client := containermock.New()
	client.ContainerInspectFunc = func(_ context.Context, name string) (containertypes.ContainerInfo, error) {
		if name == components.ContainerLocaltest {
			return containertypes.ContainerInfo{
				Name:   components.ContainerLocaltest,
				Labels: map[string]string{},
				State:  containertypes.ContainerState{Running: true},
			}, nil
		}
		return containertypes.ContainerInfo{}, containertypes.ErrContainerNotFound
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	err := env.Reset(context.Background())
	if !errors.Is(err, ErrLegacyLocaltestRunning) {
		t.Fatalf("Reset() error = %v, want ErrLegacyLocaltestRunning", err)
	}
}

// The helper that deletes the legacy workflow-engine database files mounts them as the localtest containers mount
// theirs: relabelled where Podman enforces SELinux, so the helper may delete them, and as they are on Docker, which
// is never asked about SELinux.
func TestReset_CleanupHelperRelabelsItsMountUnderSELinux(t *testing.T) {
	tests := []struct {
		name     string
		want     containertypes.SELinuxRelabel
		platform containertypes.ContainerPlatform
		selinux  bool
	}{
		{
			name:     "podman with SELinux",
			want:     containertypes.SELinuxRelabelShared,
			platform: containertypes.PlatformPodman,
			selinux:  true,
		},
		{
			name:     "podman without SELinux",
			want:     containertypes.SELinuxRelabelNone,
			platform: containertypes.PlatformPodman,
		},
		{name: "docker", want: containertypes.SELinuxRelabelNone, platform: containertypes.PlatformDocker},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			dataDir := t.TempDir()
			createDir(t, components.WorkflowEngineDbDataPath(dataDir))

			client := containermock.New()
			client.ToolchainFunc = func() containertypes.ContainerToolchain {
				return containertypes.ContainerToolchain{Platform: tt.platform}
			}
			client.DetailsFunc = func(context.Context) containertypes.RuntimeDetails {
				if tt.platform != containertypes.PlatformPodman {
					t.Errorf("Details() called on %s", tt.platform)
				}
				return containertypes.RuntimeDetails{SELinux: tt.selinux}
			}
			var cleanupMounts []containertypes.VolumeMount
			client.CreateContainerFunc = func(_ context.Context, cfg containertypes.ContainerConfig) (string, error) {
				cleanupMounts = cfg.Volumes
				return "cleanup-helper", nil
			}

			env := NewEnv(
				&config.Config{DataDir: dataDir, Images: testResetImages()},
				ui.NewOutput(io.Discard, io.Discard, false),
				client,
			)
			if err := env.Reset(t.Context()); err != nil {
				t.Fatalf("Reset() error = %v", err)
			}

			if len(cleanupMounts) != 1 {
				t.Fatalf("cleanup helper mounts = %+v, want one", cleanupMounts)
			}
			if got := cleanupMounts[0].SELinuxRelabel; got != tt.want {
				t.Fatalf("cleanup helper mount relabel = %q, want %q", got, tt.want)
			}
		})
	}
}

func TestReset_IgnoresLegacyWorkflowEngineDbDataCleanupFailure(t *testing.T) {
	dataDir := t.TempDir()
	createDir(t, filepath.Join(dataDir, "AltinnPlatformLocal"))
	createDir(t, components.WorkflowEngineDbDataPath(dataDir))
	var stderr bytes.Buffer

	client := containermock.New()
	client.ContainerWaitFunc = func(context.Context, string) (int, error) {
		return 17, nil
	}
	client.ContainerLogsFunc = func(_ context.Context, nameOrID string, follow bool, tail string) (io.ReadCloser, error) {
		if follow {
			t.Fatal("ContainerLogs() follow = true, want false")
		}
		if tail != cleanupHelperLogTail {
			t.Fatalf("ContainerLogs() tail = %q, want %q", tail, cleanupHelperLogTail)
		}
		return io.NopCloser(strings.NewReader("permission denied\nrm: cannot remove /cleanup/foo\n")), nil
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, &stderr, true),
		client,
	)
	err := env.Reset(context.Background())
	if err != nil {
		t.Fatalf("Reset() error = %v, want nil", err)
	}
	assertCallRecorded(t, client.Calls, "VolumeRemove")
	gotStderr := stderr.String()
	if !strings.Contains(gotStderr, "Failed to remove legacy workflow-engine database data") {
		t.Fatalf("stderr = %q, want legacy cleanup verbose message", gotStderr)
	}
	if !strings.Contains(gotStderr, "permission denied") {
		t.Fatalf("stderr = %q, want helper log output", gotStderr)
	}
}

func TestRemoveResetDataPath_RejectsSymlink(t *testing.T) {
	if runtime.GOOS == osutil.OSWindows {
		t.Skip("symlink creation requires elevated privileges on some Windows setups")
	}

	dataDir := t.TempDir()
	targetDir := t.TempDir()
	linkPath := components.WorkflowEngineDbDataPath(dataDir)
	if err := os.Symlink(targetDir, linkPath); err != nil {
		t.Fatalf("Symlink() error = %v", err)
	}

	err := removeResetDataPath(dataDir, linkPath)
	if !errors.Is(err, errResetTargetSymlink) {
		t.Fatalf("removeResetDataPath() error = %v, want errResetTargetSymlink", err)
	}
}

func clientCalls(env *Env) []containermock.Call {
	client, ok := env.client.(*containermock.Client)
	if !ok {
		return nil
	}
	return client.Calls
}

func testResetImages() config.ImagesConfig {
	return config.ImagesConfig{
		Core: config.CoreImages{
			Localtest:        config.ImageSpec{Image: "ghcr.io/altinn/test-localtest", Tag: "latest"},
			PDF3:             config.ImageSpec{Image: "ghcr.io/altinn/test-pdf3", Tag: "latest"},
			WorkflowEngineDb: config.ImageSpec{Image: "postgres", Tag: "18"},
			WorkflowEngine:   config.ImageSpec{Image: "ghcr.io/altinn/test-workflow-engine", Tag: "latest"},
			PgAdmin:          config.ImageSpec{Image: "dpage/pgadmin4", Tag: "latest"},
		},
		Monitoring: config.MonitoringImages{
			VictoriaMetrics: config.ImageSpec{Image: "victoriametrics/victoria-metrics", Tag: "latest"},
			VictoriaTraces:  config.ImageSpec{Image: "victoriametrics/victoria-traces", Tag: "latest"},
			VictoriaLogs:    config.ImageSpec{Image: "victoriametrics/victoria-logs", Tag: "latest"},
			OtelCollector:   config.ImageSpec{Image: "otel/opentelemetry-collector-contrib", Tag: "latest"},
			Grafana:         config.ImageSpec{Image: "grafana/grafana", Tag: "latest"},
		},
	}
}

func createDir(t *testing.T, path string) {
	t.Helper()
	if err := os.MkdirAll(path, 0o755); err != nil {
		t.Fatalf("MkdirAll(%q) error = %v", path, err)
	}
}

func assertNotExists(t *testing.T, path string) {
	t.Helper()
	if _, err := os.Stat(path); !os.IsNotExist(err) {
		t.Fatalf("Stat(%q) error = %v, want not exists", path, err)
	}
}

func assertCallRecorded(t *testing.T, calls []containermock.Call, method string) {
	t.Helper()
	for _, call := range calls {
		if call.Method == method {
			return
		}
	}
	t.Fatalf("calls = %v, want method %q", calls, method)
}

func assertCallNotRecorded(t *testing.T, calls []containermock.Call, method string) {
	t.Helper()
	for _, call := range calls {
		if call.Method == method {
			t.Fatalf("calls = %v, want no method %q", calls, method)
		}
	}
}

func TestResetWorkflowEngineData_KeepsLocaltestStorage(t *testing.T) {
	dataDir := t.TempDir()
	localtestDataDir := filepath.Join(dataDir, "AltinnPlatformLocal")
	workflowEngineDataDir := components.WorkflowEngineDbDataPath(dataDir)
	createDir(t, localtestDataDir)
	createDir(t, workflowEngineDataDir)

	client := containermock.New()
	client.VolumeRemoveFunc = func(_ context.Context, name string, force bool) error {
		if name != components.WorkflowEngineDbVolume {
			t.Fatalf("VolumeRemove() name = %q, want %q", name, components.WorkflowEngineDbVolume)
		}
		if !force {
			t.Fatal("VolumeRemove() force = false, want true")
		}
		return nil
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.ResetWorkflowEngineData(context.Background()); err != nil {
		t.Fatalf("ResetWorkflowEngineData() error = %v", err)
	}

	assertCallRecorded(t, client.Calls, "VolumeRemove")
	assertCallNotRecorded(t, client.Calls, "NetworkRemove")
	assertNotExists(t, workflowEngineDataDir)
	if _, err := os.Stat(localtestDataDir); err != nil {
		t.Fatalf("Stat(%q) error = %v, want localtest storage kept", localtestDataDir, err)
	}
}

func TestResetWorkflowEngineData_StopsManagedResourcesFirst(t *testing.T) {
	dataDir := t.TempDir()
	createDir(t, filepath.Join(dataDir, "AltinnPlatformLocal"))

	client := containermock.New()
	client.ContainerInspectFunc = func(context.Context, string) (containertypes.ContainerInfo, error) {
		return containertypes.ContainerInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: graphID},
		}, nil
	}
	client.NetworkInspectFunc = func(context.Context, string) (containertypes.NetworkInfo, error) {
		return containertypes.NetworkInfo{
			Labels: map[string]string{containerbackend.GraphIDLabel: graphID},
		}, nil
	}

	env := NewEnv(
		&config.Config{
			DataDir: dataDir,
			Images:  testResetImages(),
		},
		ui.NewOutput(io.Discard, io.Discard, false),
		client,
	)
	if err := env.ResetWorkflowEngineData(context.Background()); err != nil {
		t.Fatalf("ResetWorkflowEngineData() error = %v", err)
	}

	assertCallRecorded(t, client.Calls, "ContainerRemove")
	assertCallRecorded(t, client.Calls, "NetworkRemove")
	assertCallRecorded(t, client.Calls, "VolumeRemove")
}
