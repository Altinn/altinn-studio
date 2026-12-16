package deploy

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
)

var errNotFound = errors.New("not found")

// Render renders a chart with a HelmRelease's release name, namespace and values, as helm-controller installs it.
func Render(chart string, helmRelease map[string]any) ([]byte, error) {
	spec, _ := helmRelease["spec"].(map[string]any)
	values, err := json.Marshal(orEmpty(spec["values"]))
	if err != nil {
		return nil, fmt.Errorf("encode the values: %w", err)
	}
	file, err := os.CreateTemp("", "app-chart-values-*.json")
	if err != nil {
		return nil, fmt.Errorf("write the values: %w", err)
	}
	defer func() { _ = os.Remove(file.Name()) }()
	if _, err := file.Write(values); err != nil {
		return nil, fmt.Errorf("write the values: %w", err)
	}
	if err := file.Close(); err != nil {
		return nil, fmt.Errorf("write the values: %w", err)
	}
	namespace, _ := spec["targetNamespace"].(string)
	if namespace == "" {
		namespace = "default"
	}
	releaseName, _ := spec["releaseName"].(string)
	cmd := exec.Command("helm", "template", releaseName, chart, "--namespace", namespace, "--values", file.Name())
	var stdout, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	if err := cmd.Run(); err != nil {
		return nil, fmt.Errorf("helm template: %w: %s", err, stderr.String())
	}
	return stdout.Bytes(), nil
}

func orEmpty(values any) any {
	if values == nil {
		return map[string]any{}
	}
	return values
}

// RepositoryRoot is the root of the altinn-studio repository, which holds the marker file .altinn-studio-root.
func RepositoryRoot() (string, error) {
	dir, err := os.Getwd()
	if err != nil {
		return "", fmt.Errorf("find the repository root: %w", err)
	}
	for {
		if _, err := os.Stat(filepath.Join(dir, ".altinn-studio-root")); err == nil {
			return dir, nil
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			return "", fmt.Errorf("the repository root: %w", errNotFound)
		}
		dir = parent
	}
}
