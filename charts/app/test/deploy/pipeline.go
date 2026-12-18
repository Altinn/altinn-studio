// Package deploy builds an app's HelmRelease the way a deploy does: it runs the steps of
// src/App/azure-pipelines/deploy-app.yaml that turn the app's deployment/values*.yaml into the HelmRelease, as Azure
// Pipelines runs them, and renders the chart with the HelmRelease's values.
package deploy

import (
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"

	"sigs.k8s.io/yaml"
)

// Steps are the steps that turn an app's files into its HelmRelease, in pipeline order. Steps that call Azure, Gitea
// or the container registry are left out. Their outputs are the fixed inputs in BuildHelmRelease.
var Steps = []string{
	"Set STUDIO_ENVIRONMENT based on ALTINN_STUDIO_HOSTNAME",
	"Create lowercase release name ",
	"Process custom IngressRoute for staf org",
	"Fail if unsupported templates directory exists",
	"Set environment variables (ALTINN_HOST) based on APP_ENVIRONMENT",
	"Create flux artifact directory",
	"Generate helmrelease template file without values",
	"Generate overrides file.",
	"Generate final helmrelease with merged values from values and overrides file",
}

var (
	errNoStep     = errors.New("deploy-app.yaml has no step")
	errStepFailed = errors.New("step failed")
	macro         = regexp.MustCompile(`\$\(([A-Za-z_][A-Za-z0-9_]*)\)`)
	setVariable   = regexp.MustCompile(`##vso\[task\.setvariable variable=([A-Za-z_]+);\](.*)`)
)

// Pipeline is the part of deploy-app.yaml the steps need.
type Pipeline struct {
	Variables map[string]any `json:"variables"`
	Steps     []Step         `json:"steps"`
}

// Step is one step of the pipeline.
type Step struct {
	DisplayName string `json:"displayName"`
	Condition   string `json:"condition"`
	Inputs      struct {
		Script           string `json:"script"`
		WorkingDirectory string `json:"workingDirectory"`
		FailOnStderr     any    `json:"failOnStderr"`
	} `json:"inputs"`
}

// LoadPipeline reads deploy-app.yaml.
func LoadPipeline(path string) (*Pipeline, error) {
	data, err := os.ReadFile(filepath.Clean(path))
	if err != nil {
		return nil, fmt.Errorf("read %s: %w", path, err)
	}
	var pipeline Pipeline
	if err := yaml.Unmarshal(data, &pipeline); err != nil {
		return nil, fmt.Errorf("parse %s: %w", path, err)
	}
	return &pipeline, nil
}

// App is an app to deploy: Dir holds its deployment/ folder, Environment is the deploy's APP_ENVIRONMENT, such as
// tt02, and ImageLabels are the release image's labels. ServiceOwnerHostNames are the other names of each service
// owner that the renderer gets, as JSON.
type App struct {
	ImageLabels           map[string]string
	Dir                   string
	Org                   string
	Name                  string
	Environment           string
	ServiceOwnerHostNames string
}

// BuildHelmRelease runs the pipeline's steps for the app and returns the HelmRelease they write.
func (p *Pipeline) BuildHelmRelease(app App) (map[string]any, error) {
	root, err := os.MkdirTemp("", "app-chart-deploy-")
	if err != nil {
		return nil, fmt.Errorf("create a working directory: %w", err)
	}
	defer func() { _ = os.RemoveAll(root) }()

	const commit = "app-commit"
	if err := copyDeploymentFolder(app.Dir, filepath.Join(root, commit)); err != nil {
		return nil, err
	}
	env := map[string]string{}
	for name, value := range p.Variables {
		if value != nil {
			env[name] = fmt.Sprint(value)
		} else {
			env[name] = ""
		}
	}
	for name, value := range map[string]string{
		"APP_OWNER":                    app.Org,
		"APP_REPO":                     app.Name,
		"APP_ENVIRONMENT":              app.Environment,
		"ALTINN_STUDIO_HOSTNAME":       "altinn.studio",
		"APP_COMMIT_ID":                commit,
		"TAGNAME":                      "release-tag",
		"DEPLOYMENT_ID":                "deployment-id",
		"BUILD_BUILDID":                "1",
		"SUBSCRIPTION_KEY":             "subscription-key",
		"APP_MASKINPORTEN_SCOPES_JSON": "[]",
	} {
		env[name] = value
	}

	for _, name := range Steps {
		step := p.step(name)
		if step == nil {
			return nil, fmt.Errorf("%w named %q", errNoStep, name)
		}
		holds, err := ConditionHolds(step.Condition, env)
		if err != nil {
			return nil, fmt.Errorf("step %q: %w", name, err)
		}
		if !holds {
			continue
		}
		stdout, err := step.run(filepath.Join(root, expandMacros(orDefault(step.Inputs.WorkingDirectory, "."), env)), env)
		if err != nil {
			return nil, err
		}
		for _, match := range setVariable.FindAllStringSubmatch(stdout, -1) {
			env[match[1]] = strings.TrimRight(match[2], "\r")
		}
	}

	data, err := os.ReadFile(filepath.Join(root, env["FLUX_ARTIFACT_DIR"], env["HELMRELEASE_FILE"]))
	if err != nil {
		return nil, fmt.Errorf("read the HelmRelease: %w", err)
	}
	var helmRelease map[string]any
	if err := yaml.Unmarshal(data, &helmRelease); err != nil {
		return nil, fmt.Errorf("parse the HelmRelease: %w", err)
	}
	return helmRelease, nil
}

func (p *Pipeline) step(displayName string) *Step {
	for i := range p.Steps {
		if p.Steps[i].DisplayName == displayName {
			return &p.Steps[i]
		}
	}
	return nil
}

// run runs the step's script as the Bash@3 task does: without -e, failing on a non-zero exit, and on any output to
// stderr when the step sets failOnStderr.
func (s *Step) run(dir string, env map[string]string) (string, error) {
	cmd := exec.Command("bash", "--noprofile", "--norc", "-c", expandMacros(s.Inputs.Script, env))
	cmd.Dir = dir
	cmd.Env = os.Environ()
	for name, value := range env {
		cmd.Env = append(cmd.Env, name+"="+value)
	}
	var stdout, stderr strings.Builder
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	err := cmd.Run()
	failOnStderr := fmt.Sprint(s.Inputs.FailOnStderr) == "true"
	if err != nil || (failOnStderr && strings.TrimSpace(stderr.String()) != "") {
		return "", fmt.Errorf("%w: %q: %v\n%s%s", errStepFailed, s.DisplayName, err, stdout.String(), stderr.String())
	}
	return stdout.String(), nil
}

// expandMacros replaces $(NAME) macros of defined variables, as Azure Pipelines does before a script runs, and leaves
// anything else, such as bash's command substitution, as it is.
func expandMacros(text string, env map[string]string) string {
	return macro.ReplaceAllStringFunc(text, func(match string) string {
		if value, ok := env[match[2:len(match)-1]]; ok {
			return value
		}
		return match
	})
}

func orDefault(value, fallback string) string {
	if value == "" {
		return fallback
	}
	return value
}

func copyDeploymentFolder(appDir, target string) error {
	source := filepath.Join(appDir, "deployment")
	if err := os.MkdirAll(target, 0o750); err != nil {
		return fmt.Errorf("create %s: %w", target, err)
	}
	if _, err := os.Stat(source); errors.Is(err, os.ErrNotExist) {
		return nil
	}
	if err := os.CopyFS(filepath.Join(target, "deployment"), os.DirFS(source)); err != nil {
		return fmt.Errorf("copy %s: %w", source, err)
	}
	return nil
}
