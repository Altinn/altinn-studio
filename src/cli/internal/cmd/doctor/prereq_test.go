//nolint:testpackage // These tests exercise unexported doctor probe wiring without shelling out.
package doctor

import (
	"context"
	"errors"
	"testing"

	"altinn.studio/devenv/pkg/container"
	containermock "altinn.studio/devenv/pkg/container/mock"
	"altinn.studio/devenv/pkg/container/types"
)

const (
	colimaTool            = "colima"
	dockerTool            = "docker"
	dotnetTool            = "dotnet"
	podmanTool            = "podman"
	resolvedDockerDefault = "Docker Engine API -> Docker (Default)"
)

var (
	errMissingTool      = errors.New("missing tool")
	errUnexpectedTool   = errors.New("unexpected tool")
	errNoRuntimeRunning = errors.New("no runtime running")
)

func TestProbeContainerRuntime(t *testing.T) {
	svc := &Service{
		debugf: func(string, ...any) {},
		lookPath: func(string) (string, error) {
			return "/bin/tool", nil
		},
		versionOutput: func(_ context.Context, name string, args ...string) ([]byte, error) {
			if !testArgsEqual(args, "--version") {
				return nil, errUnexpectedTool
			}
			switch name {
			case dockerTool:
				return []byte("Docker version 25.0.1, build deadbeef"), nil
			case podmanTool:
				return []byte("podman version 5.4.0"), nil
			case colimaTool:
				return []byte("colima version 0.8.1"), nil
			default:
				return nil, errUnexpectedTool
			}
		},
		containerDetect: func(context.Context) (container.ContainerClient, error) {
			return &dockerEngineClient{Client: containermock.New()}, nil
		},
	}

	value, resolved, tools, versions, err := svc.probeContainerRuntime(t.Context())
	if err != nil {
		t.Fatalf("probeContainerRuntime() error = %v", err)
	}
	if versions != (runtimeVersions{}) {
		t.Fatalf("probeContainerRuntime() versions = %#v, want empty", versions)
	}

	if value != "Docker (25.0.1)" {
		t.Fatalf("probeContainerRuntime() value = %q, want %q", value, "Docker (25.0.1)")
	}
	if resolved != resolvedDockerDefault {
		t.Fatalf("probeContainerRuntime() resolved = %q, want %q", resolved, resolvedDockerDefault)
	}

	want := []ContainerTool{
		{Name: colimaTool, Version: "0.8.1"},
		{Name: dockerTool, Version: "25.0.1"},
		{Name: podmanTool, Version: "5.4.0"},
	}
	if len(tools) != len(want) {
		t.Fatalf("probeContainerRuntime() tools len = %d, want %d", len(tools), len(want))
	}
	for i := range want {
		if tools[i] != want[i] {
			t.Fatalf("probeContainerRuntime() tools[%d] = %#v, want %#v", i, tools[i], want[i])
		}
	}
}

func TestCollectPrerequisitesIncludesDockerHost(t *testing.T) {
	svc := &Service{
		debugf: func(string, ...any) {},
		lookPath: func(name string) (string, error) {
			if name == dockerTool {
				return "/bin/docker", nil
			}
			return "", errMissingTool
		},
		versionOutput: func(_ context.Context, name string, args ...string) ([]byte, error) {
			if !testArgsEqual(args, "--version") {
				return nil, errUnexpectedTool
			}
			switch name {
			case dotnetTool:
				return []byte("10.0.103"), nil
			case dockerTool:
				return []byte("Docker version 25.0.1, build deadbeef"), nil
			default:
				return nil, errUnexpectedTool
			}
		},
		containerDetect: func(context.Context) (container.ContainerClient, error) {
			return &dockerEngineClient{Client: containermock.New()}, nil
		},
	}

	t.Setenv("DOCKER_HOST", "unix:///tmp/podman.sock")

	prereqs := svc.collectPrerequisites(t.Context(), nil)
	if prereqs.ContainerHost != "unix:///tmp/podman.sock" {
		t.Fatalf("collectPrerequisites() ContainerHost = %q", prereqs.ContainerHost)
	}
	if prereqs.ContainerResolved != resolvedDockerDefault {
		t.Fatalf("collectPrerequisites() ContainerResolved = %q", prereqs.ContainerResolved)
	}
}

func TestProbeContainerRuntimeReturnsDetectedToolsOnFailure(t *testing.T) {
	svc := &Service{
		debugf: func(string, ...any) {},
		lookPath: func(name string) (string, error) {
			if name == dockerTool {
				return "/bin/docker", nil
			}
			return "", errMissingTool
		},
		versionOutput: func(_ context.Context, name string, args ...string) ([]byte, error) {
			if !testArgsEqual(args, "--version") {
				return nil, errUnexpectedTool
			}
			if name == dockerTool {
				return []byte("Docker version 25.0.1, build deadbeef"), nil
			}
			return nil, errUnexpectedTool
		},
		containerDetect: func(context.Context) (container.ContainerClient, error) {
			return nil, errNoRuntimeRunning
		},
	}

	value, resolved, tools, _, err := svc.probeContainerRuntime(t.Context())
	if err == nil {
		t.Fatal("probeContainerRuntime() error = nil, want non-nil")
	}
	if value != "" || resolved != "" {
		t.Fatalf("probeContainerRuntime() returned value=%q resolved=%q on error", value, resolved)
	}
	if len(tools) != 1 || tools[0].Name != dockerTool {
		t.Fatalf("probeContainerRuntime() tools = %#v, want detected docker tool", tools)
	}
}

func TestProbeContainerRuntime_APIWithoutCLIStillSucceeds(t *testing.T) {
	svc := &Service{
		debugf: func(string, ...any) {},
		lookPath: func(string) (string, error) {
			return "", errMissingTool
		},
		versionOutput: func(_ context.Context, name string, args ...string) ([]byte, error) {
			return nil, errUnexpectedTool
		},
		containerDetect: func(context.Context) (container.ContainerClient, error) {
			return &dockerEngineClient{
				Client: containermock.New(),
				toolchain: types.ContainerToolchain{
					Platform:   types.PlatformDocker,
					AccessMode: types.AccessDockerEngineAPI,
					Source:     types.SourceDefault,
					SocketPath: "",
				},
			}, nil
		},
	}

	value, resolved, tools, _, err := svc.probeContainerRuntime(t.Context())
	if err != nil {
		t.Fatalf("probeContainerRuntime() error = %v", err)
	}
	if value != "Docker (unknown)" {
		t.Fatalf("probeContainerRuntime() value = %q, want %q", value, "Docker (unknown)")
	}
	if resolved != resolvedDockerDefault {
		t.Fatalf("probeContainerRuntime() resolved = %q", resolved)
	}
	if len(tools) != 0 {
		t.Fatalf("probeContainerRuntime() tools = %#v, want empty", tools)
	}
}

func TestCollectPrerequisitesReportsPodmanClientServerMismatch(t *testing.T) {
	svc := &Service{
		debugf: func(string, ...any) {},
		lookPath: func(name string) (string, error) {
			if name == podmanTool {
				return "/bin/podman", nil
			}
			return "", errMissingTool
		},
		versionOutput: func(_ context.Context, name string, args ...string) ([]byte, error) {
			if !testArgsEqual(args, "--version") {
				return nil, errUnexpectedTool
			}
			switch name {
			case dotnetTool:
				return []byte("10.0.103"), nil
			case podmanTool:
				return []byte("podman version 5.8.2"), nil
			default:
				return nil, errUnexpectedTool
			}
		},
		containerDetect: func(context.Context) (container.ContainerClient, error) {
			return &dockerEngineClient{
				Client: containermock.New(),
				toolchain: types.ContainerToolchain{
					ClientVersion: "5.8.2",
					Platform:      types.PlatformPodman,
					AccessMode:    types.AccessPodmanCLI,
					Source:        types.SourcePodmanCLI,
				},
				details: types.RuntimeDetails{ServerVersion: "5.2.4"},
			}, nil
		},
	}

	prereqs := svc.collectPrerequisites(t.Context(), nil)
	if prereqs.Container.OK {
		t.Fatal("collectPrerequisites() Container.OK = true, want false")
	}
	if prereqs.ContainerClient != "5.8.2" || prereqs.ContainerServer != "5.2.4" {
		t.Fatalf(
			"collectPrerequisites() container versions = client %q server %q",
			prereqs.ContainerClient,
			prereqs.ContainerServer,
		)
	}
	want := "podman client/server version mismatch: client 5.8.2, server 5.2.4"
	if prereqs.Container.Error != want {
		t.Fatalf("collectPrerequisites() Container.Error = %q, want %q", prereqs.Container.Error, want)
	}
}

func testArgsEqual(got []string, want ...string) bool {
	if len(got) != len(want) {
		return false
	}
	for i := range want {
		if got[i] != want[i] {
			return false
		}
	}
	return true
}

type dockerEngineClient struct {
	*containermock.Client

	details   types.RuntimeDetails
	toolchain types.ContainerToolchain
}

func (c *dockerEngineClient) Details(context.Context) types.RuntimeDetails {
	return c.details
}

func (c *dockerEngineClient) Toolchain() types.ContainerToolchain {
	if c.toolchain != (types.ContainerToolchain{}) {
		return c.toolchain
	}
	return types.ContainerToolchain{
		Platform:   types.PlatformDocker,
		AccessMode: types.AccessDockerEngineAPI,
		Source:     types.SourceDefault,
		SocketPath: "",
	}
}
