package deploy

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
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
// renderer the deploy runs (src/Runtime/operator/cmd/apprelease), from the image's labels.
func BuildRuntimeHelmRelease(app App) (map[string]any, error) {
	renderer, err := buildRenderer()
	if err != nil {
		return nil, err
	}
	out, err := os.MkdirTemp("", "app-chart-release-")
	if err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	defer func() { _ = os.RemoveAll(out) }()
	labels, err := json.Marshal(app.ImageLabels)
	if err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	labelsFile := filepath.Join(out, "image-labels.json")
	if err := os.WriteFile(labelsFile, labels, 0o600); err != nil {
		return nil, fmt.Errorf("render: %w", err)
	}
	release := strings.ToLower(app.Org + "-" + app.Name)
	cmd := exec.Command(renderer, "render",
		"--image-labels", labelsFile,
		"--out", out,
		"--org", app.Org, "--app", app.Name, "--environment", app.Environment, "--studio-environment", "prod",
		"--image-repository", app.Org+"altinnregistry01.azurecr.io/"+release, "--image-tag", "release-tag",
		"--commit", "app-commit",
		"--deployment-id", "deployment-id", "--build-id", "1",
	)
	if app.ServiceOwnerHostNames != "" {
		cmd.Args = append(cmd.Args, "--service-owner-host-names", app.ServiceOwnerHostNames)
	}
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
