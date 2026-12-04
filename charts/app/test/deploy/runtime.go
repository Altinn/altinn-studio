package deploy

import (
	"bytes"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"

	"sigs.k8s.io/yaml"
)

// SubscriptionKey is the APIM subscription key the deploys in the tests have.
const SubscriptionKey = "subscription-key"

var buildRenderer = sync.OnceValues(func() (string, error) {
	root, err := RepositoryRoot()
	if err != nil {
		return "", err
	}
	dir, err := os.MkdirTemp("", "apprelease-")
	if err != nil {
		return "", fmt.Errorf("build the renderer: %w", err)
	}
	binary := filepath.Join(dir, "apprelease")
	cmd := exec.Command("go", "build", "-o", binary, "./cmd/apprelease")
	cmd.Dir = filepath.Join(root, "src/Runtime/operator")
	if out, err := cmd.CombinedOutput(); err != nil {
		return "", fmt.Errorf("build the renderer: %w: %s", err, out)
	}
	return binary, nil
})

// BuildRuntimeHelmRelease returns the HelmRelease a deploy of a release with a runtime version writes, with the
// renderer the deploy runs (src/Runtime/operator/cmd/apprelease).
func BuildRuntimeHelmRelease(app App, runtimeVersion int) (map[string]any, error) {
	renderer, err := buildRenderer()
	if err != nil {
		return nil, err
	}
	out, err := os.MkdirTemp("", "app-chart-release-")
	if err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	defer func() { _ = os.RemoveAll(out) }()
	release := strings.ToLower(app.Org + "-" + app.Name)
	cmd := exec.Command(renderer, "render",
		"--app-file", filepath.Join(app.Dir, "deployment", "app.yaml"),
		"--out", out,
		"--org", app.Org, "--app", app.Name, "--environment", app.Environment, "--studio-environment", "prod",
		"--image-repository", app.Org+"altinnregistry01.azurecr.io/"+release, "--image-tag", "release-tag",
		"--deployment-id", "deployment-id", "--build-id", "1",
		"--runtime-version", strconv.Itoa(runtimeVersion),
	)
	cmd.Env = append(os.Environ(), "SUBSCRIPTION_KEY="+SubscriptionKey)
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		return nil, fmt.Errorf("render: %w: %s", err, stderr.String())
	}
	data, err := os.ReadFile(filepath.Join(out, "helmrelease.yaml"))
	if err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	var helmRelease map[string]any
	if err := yaml.Unmarshal(data, &helmRelease); err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	return helmRelease, nil
}
