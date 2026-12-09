package components

import (
	"context"
	"strings"

	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"slices"

	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/envtopology"
	"altinn.studio/studioctl/internal/osutil"
)

const localtestStorageDir = "AltinnPlatformLocal"

// ContainerSpec defines a container to run.
type ContainerSpec struct {
	HealthCheck    *types.HealthCheck
	Name           string
	Ports          []types.PortMapping
	Environment    map[string]string
	Volumes        []types.VolumeMount
	ExtraHosts     []string
	NetworkAliases []string
	Dependencies   []string
	Command        []string
	UseDefaultUser bool // When true, ignore host user override and use the image's default user.
}

// Options holds options for building the resource graph.
type Options struct {
	DevConfig         *DevImageConfig
	CABundle          *CABundle // the host's STUDIO_CA_BUNDLE, which pdf3 takes; nil for none
	RuntimeUser       string    // "uid:gid" to run containers as (prevents root-owned bind mount files)
	RuntimeUsernsMode string
	Images            config.ImagesConfig
	Paths             Paths
	Topology          envtopology.Local
	ImageMode         ImageMode
	PrebuiltDevImages bool
	DevWorkflowEngine bool
	IncludeMonitoring bool
	IncludePgAdmin    bool
	RelabelBinds      bool
}

// Paths contains localtest data paths used by component resources.
type Paths struct {
	DataDir  string
	InfraDir string
}

// NewPaths derives localtest component paths from the configured data directory.
func NewPaths(dataDir string) Paths {
	return Paths{
		DataDir:  dataDir,
		InfraDir: filepath.Join(dataDir, "infra"),
	}
}

// LocaltestStoragePath returns the host path used for localtest persisted storage.
func LocaltestStoragePath(dataDir string) string {
	return filepath.Join(dataDir, localtestStorageDir)
}

// EnsureLocaltestStorageDir creates the localtest persisted storage directory.
func EnsureLocaltestStorageDir(dataDir string) error {
	if err := os.MkdirAll(LocaltestStoragePath(dataDir), osutil.DirPermDefault); err != nil {
		return fmt.Errorf("create localtest storage directory: %w", err)
	}
	return nil
}

// PublishedHostIP is the host address every container port is published on.
const PublishedHostIP = "127.0.0.1"

func newPort(hostPort, containerPort string) types.PortMapping {
	return types.PortMapping{
		HostPort:      hostPort,
		ContainerPort: containerPort,
		HostIP:        PublishedHostIP,
		Protocol:      "",
	}
}

func newVolume(hostPath, containerPath string) types.VolumeMount {
	return types.VolumeMount{
		HostPath:       hostPath,
		ContainerPath:  containerPath,
		Type:           types.VolumeMountTypeBind,
		SELinuxRelabel: types.SELinuxRelabelNone,
		ReadOnly:       false,
	}
}

func newReadOnlyVolume(hostPath, containerPath string) types.VolumeMount {
	return types.VolumeMount{
		HostPath:       hostPath,
		ContainerPath:  containerPath,
		Type:           types.VolumeMountTypeBind,
		SELinuxRelabel: types.SELinuxRelabelNone,
		ReadOnly:       true,
	}
}

func newNamedVolume(name, containerPath string) types.VolumeMount {
	return types.VolumeMount{
		HostPath:       name,
		ContainerPath:  containerPath,
		Type:           types.VolumeMountTypeVolume,
		SELinuxRelabel: types.SELinuxRelabelNone,
		ReadOnly:       false,
	}
}

func newContainerSpec(
	name string,
	ports []types.PortMapping,
	env map[string]string,
	volumes []types.VolumeMount,
	networkAliases, deps, cmd []string,
) *ContainerSpec {
	return &ContainerSpec{
		HealthCheck:    nil,
		Name:           name,
		Ports:          ports,
		Environment:    env,
		Volumes:        volumes,
		ExtraHosts:     nil,
		NetworkAliases: networkAliases,
		Dependencies:   deps,
		Command:        cmd,
		UseDefaultUser: false,
	}
}

func buildCacheOptions(ref string) types.BuildOptions {
	if ref == "" || !config.IsCI() {
		return types.BuildOptions{
			CacheFrom: nil,
			CacheTo:   nil,
		}
	}

	opts := types.BuildOptions{
		CacheFrom: []string{"type=registry,ref=" + ref},
		CacheTo:   nil,
	}
	if config.IsTruthyEnv(os.Getenv(config.EnvRegistryCacheWrite)) {
		opts.CacheTo = []string{"type=registry,ref=" + ref + ",mode=max"}
	}
	return opts
}

func resourceEnabledRef(enabled bool) *bool {
	if enabled {
		return nil
	}
	return new(false)
}

// disabledImagePrefix marks the placeholder reference given to a component that is not part
// of this run. It is never pulled, and never names a build anything ran.
const disabledImagePrefix = "disabled.local/"

func imageRef(ref, name string, enabled bool) string {
	if enabled {
		return ref
	}
	return disabledImagePrefix + name + ":disabled"
}

// IsDisabledImageRef reports whether a reference is the placeholder for a disabled component.
func IsDisabledImageRef(ref string) bool {
	return strings.HasPrefix(ref, disabledImagePrefix)
}

func newContainerResource(
	spec *ContainerSpec,
	imageRes resource.ImageResource,
	network resource.ResourceRef,
	user string,
	usernsMode string,
	relabelBinds bool,
	enabled *bool,
) *resource.Container {
	containerUser := user
	if spec.UseDefaultUser {
		containerUser = ""
		usernsMode = ""
	}

	return &resource.Container{
		HealthCheck: spec.HealthCheck,
		Name:        spec.Name,
		Image:       resource.Ref(imageRes),
		Enabled:     enabled,
		Networks:    []resource.ResourceRef{network},
		DependsOn:   containerDependencyRefs(spec.Dependencies),
		Ports:       spec.Ports,
		Volumes:     RelabelBindMounts(spec.Volumes, relabelBinds),
		Env:         toEnvSlice(spec.Environment),
		Labels:      nil,
		Command:     spec.Command,
		ExtraHosts:  spec.ExtraHosts,
		Lifecycle: resource.ContainerLifecycleOptions{
			LifecycleOptions: resource.LifecycleOptions{
				HandleDestroyError: nil,
				RetainOnDestroy:    false,
			},
			WaitForReady: true,
		},
		NetworkAliases: spec.NetworkAliases,
		RestartPolicy:  "",
		User:           containerUser,
		UsernsMode:     usernsMode,
	}
}

// RuntimeClient is what RuntimeUser asks of a container client.
type RuntimeClient interface {
	Toolchain() types.ContainerToolchain
	Details(ctx context.Context) types.RuntimeDetails
}

// RuntimeUser decides how a container that reads or writes the developer's files runs on the client's
// runtime: as the developer's uid:gid (empty on Windows, which has no uids and where Docker Desktop's file
// sharing makes mounts readable anyway), with podman keeping that uid inside the container, and with bind
// mounts relabelled where SELinux enforces. The localtest containers and an app container run the same way.
// Only on podman does it ask the runtime whether SELinux is enabled.
func RuntimeUser(ctx context.Context, client RuntimeClient) (user, usernsMode string, relabelBinds bool) {
	if runtime.GOOS != osutil.OSWindows {
		user = fmt.Sprintf("%d:%d", os.Getuid(), os.Getgid())
	}
	if client.Toolchain().Platform == types.PlatformPodman {
		usernsMode = "keep-id"
		relabelBinds = client.Details(ctx).SELinux
	}
	return user, usernsMode, relabelBinds
}

// RelabelBindMounts marks bind mounts shared for SELinux when the runtime needs it.
func RelabelBindMounts(volumes []types.VolumeMount, relabel bool) []types.VolumeMount {
	if len(volumes) == 0 {
		return nil
	}
	result := slices.Clone(volumes)
	if !relabel {
		return result
	}
	for i, volume := range result {
		if volume.Type == types.VolumeMountTypeBind {
			result[i].SELinuxRelabel = types.SELinuxRelabelShared
		}
	}
	return result
}

func containerDependencyRefs(names []string) []resource.ResourceRef {
	if len(names) == 0 {
		return nil
	}
	refs := make([]resource.ResourceRef, len(names))
	for i, name := range names {
		refs[i] = resource.RefID(resource.ContainerID(name))
	}
	return refs
}

func toEnvSlice(env map[string]string) []string {
	if len(env) == 0 {
		return nil
	}
	result := make([]string, 0, len(env))
	keys := make([]string, 0, len(env))
	for k := range env {
		keys = append(keys, k)
	}
	slices.Sort(keys)
	for _, k := range keys {
		result = append(result, k+"="+env[k])
	}
	return result
}
