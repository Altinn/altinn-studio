package runtimecluster

import (
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"
	"testing"

	"altinn.studio/devenv/pkg/projectroot"
)

var (
	nodeImageMinor = regexp.MustCompile(`^kindest/node:v(1\.\d+)\.\d+@sha256:[a-f0-9]{64}$`)
	// The modules Kubernetes publishes from its own repository share its minor version, as v0.<minor>.<patch>.
	kubernetesModule = regexp.MustCompile(`(?m)^\s*(?:require\s+)?(k8s\.io/[a-z-]+) (v0\.([1-9]\d*)\.\d+)\b`)
	kubectlVersion   = regexp.MustCompile(`(?m)^ARG KUBECTL_VERSION=(1\.(\d+)\.\d+)$`)
)

func TestDecodeRejectsAnUnknownField(t *testing.T) {
	data := strings.Replace(string(file), `"kubernetes": {`, `"kubernetes": {"image": "kindest/node",`, 1)
	if _, err := decode([]byte(data)); err == nil || !strings.Contains(err.Error(), `unknown field "image"`) {
		t.Fatalf("decode() error = %v, want an error for the unknown field image", err)
	}
}

func TestDecodeRejectsAnEmptyVersion(t *testing.T) {
	data := strings.Replace(string(file), `"chart": "`+Current().Packages.Traefik.Chart+`"`, `"chart": ""`, 1)
	if _, err := decode([]byte(data)); !errors.Is(err, errIncomplete) {
		t.Fatalf("decode() error = %v, want errIncomplete", err)
	}
}

func TestDecodeRejectsAVerifiedThatIsNotADay(t *testing.T) {
	data := strings.Replace(string(file), `"verified": "`+Current().Flux.Verified+`"`, `"verified": "december"`, 1)
	if _, err := decode([]byte(data)); !errors.Is(err, errNotADay) {
		t.Fatalf("decode() error = %v, want errNotADay", err)
	}
}

func TestEncodeWritesTheFileAsItIs(t *testing.T) {
	encoded, err := Encode(Current())
	if err != nil {
		t.Fatalf("Encode() error = %v", err)
	}
	if string(encoded) != string(file) {
		t.Fatalf("Encode() = %s, want runtime-cluster.json as it is:\n%s", encoded, file)
	}
}

func TestNodeImageHasTheKubernetesVersion(t *testing.T) {
	kubernetes := Current().Kubernetes
	match := nodeImageMinor.FindStringSubmatch(kubernetes.NodeImage)
	if match == nil {
		t.Fatalf("nodeImage = %q, want kindest/node:v<version>@sha256:<digest>", kubernetes.NodeImage)
	}
	if match[1] != kubernetes.Version {
		t.Fatalf("nodeImage %q is Kubernetes %s, want %s", kubernetes.NodeImage, match[1], kubernetes.Version)
	}
}

// The modules with Kubernetes clients that run in the runtime clusters, or that talk to them or to the fixture.
var runtimeClusterModules = []string{
	"charts/app/test",
	"src/Runtime/devenv",
	"src/Runtime/gateway/test",
	"src/Runtime/operator",
	"src/Runtime/operator/test",
	"src/Runtime/pdf3/test",
	"src/Runtime/platform-proxy",
	"src/tools/health",
}

// The modules with Kubernetes clients for another cluster, whose version is not in runtime-cluster.json.
var otherClusterModules = []string{
	// The Studio cluster.
	"src/ci/runner-org-sync",
	"src/ci/sandbox-node",
}

// A client more than one minor version from the cluster is outside the version skew that Kubernetes supports for
// kubectl. We hold the clients in runtimeClusterModules to the same, so that a client update cannot outrun the
// runtime clusters.
func TestKubernetesClientsAreWithinOneMinorOfTheCluster(t *testing.T) {
	cluster := clusterMinor(t)
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		t.Fatalf("find the repository root: %v", err)
	}

	checked := 0
	for _, goMod := range goModFiles(t, root) {
		data, readErr := os.ReadFile(filepath.Clean(goMod))
		if readErr != nil {
			t.Fatalf("read %s: %v", goMod, readErr)
		}
		clients := kubernetesModule.FindAllStringSubmatch(string(data), -1)
		if len(clients) == 0 {
			continue
		}
		module, relErr := filepath.Rel(root, filepath.Dir(goMod))
		if relErr != nil {
			t.Fatalf("path of %s from %s: %v", goMod, root, relErr)
		}
		module = filepath.ToSlash(module)
		if slices.Contains(otherClusterModules, module) {
			continue
		}
		if !slices.Contains(runtimeClusterModules, module) {
			t.Errorf("%s has Kubernetes clients: add it to runtimeClusterModules or otherClusterModules", module)
			continue
		}
		checked++
		for _, match := range clients {
			minor, convErr := strconv.Atoi(match[3])
			if convErr != nil {
				t.Fatalf("minor version of %s %s: %v", match[1], match[2], convErr)
			}
			if minor < cluster-1 || minor > cluster+1 {
				t.Errorf(
					"%s has %s %s, more than one minor version from Kubernetes %s in runtime-cluster.json",
					module, match[1], match[2], Current().Kubernetes.Version,
				)
			}
		}
	}
	if checked != len(runtimeClusterModules) {
		t.Errorf("found Kubernetes clients in %d of the %d runtimeClusterModules", checked, len(runtimeClusterModules))
	}
}

// The images with kubectl take its patches from Renovate. Its minor version changes by hand, with the cluster's.
func TestKubectlIsWithinOneMinorOfTheCluster(t *testing.T) {
	cluster := clusterMinor(t)
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		t.Fatalf("find the repository root: %v", err)
	}

	for _, dockerfile := range []string{"agents/Dockerfile", "src/ci/github-runner/Dockerfile"} {
		data, readErr := os.ReadFile(filepath.Join(root, filepath.FromSlash(dockerfile)))
		if readErr != nil {
			t.Fatalf("read %s: %v", dockerfile, readErr)
		}
		match := kubectlVersion.FindStringSubmatch(string(data))
		if match == nil {
			t.Fatalf("%s has no ARG KUBECTL_VERSION", dockerfile)
		}
		minor, convErr := strconv.Atoi(match[2])
		if convErr != nil {
			t.Fatalf("minor version of kubectl %s: %v", match[1], convErr)
		}
		if minor < cluster-1 || minor > cluster+1 {
			t.Errorf(
				"%s has kubectl %s, more than one minor version from Kubernetes %s in runtime-cluster.json",
				dockerfile, match[1], Current().Kubernetes.Version,
			)
		}
	}
}

func clusterMinor(t *testing.T) int {
	t.Helper()
	version := Current().Kubernetes.Version
	minor, err := strconv.Atoi(strings.TrimPrefix(version, "1."))
	if err != nil {
		t.Fatalf("kubernetes.version = %q, want 1.<minor>", version)
	}
	return minor
}

func goModFiles(t *testing.T, root string) []string {
	t.Helper()
	var files []string
	err := filepath.WalkDir(root, func(path string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		name := entry.Name()
		if entry.IsDir() && path != root && (name == "node_modules" || strings.HasPrefix(name, ".")) {
			return filepath.SkipDir
		}
		if !entry.IsDir() && name == "go.mod" {
			files = append(files, path)
		}
		return nil
	})
	if err != nil {
		t.Fatalf("find go.mod files under %s: %v", root, err)
	}
	return files
}
