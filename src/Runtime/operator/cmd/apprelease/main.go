// Command apprelease renders the deploy of an app with a runtime version, for the deploy pipeline
// (src/App/azure-pipelines/deploy-app.yaml).
//
//	apprelease render --image-labels <file> --out <dir> --org ... (see -h)
//	  reads the release from the image's labels, as docker image inspect prints them, and writes helmrelease.yaml
//	  into --out. SUBSCRIPTION_KEY is the app's APIM subscription key, which the chart gives the platform proxy.
package main

import (
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"os"
	"path/filepath"

	"sigs.k8s.io/yaml"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"

	"altinn.studio/operator/internal/apprelease"
)

func main() {
	if err := run(os.Args[1:]); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

var (
	errUsage  = errors.New("usage: apprelease render [flags]")
	errLegacy = errors.New("the image has no runtime version, so the deploy gives it the legacy setup")
)

func run(args []string) error {
	if len(args) == 0 || args[0] != "render" {
		return errUsage
	}
	return render(args[1:])
}

func render(args []string) error {
	flags := flag.NewFlagSet("render", flag.ContinueOnError)
	labelsFile := flags.String("image-labels", "", "a JSON file with the image's labels")
	out := flags.String("out", "", "the directory to write the manifests into")
	var spec apprelease.AppSpec
	flags.StringVar(&spec.Org, "org", "", "the service owner")
	flags.StringVar(&spec.App, "app", "", "the app")
	flags.StringVar(&spec.Environment, "environment", "", "the runtime environment, such as tt02 or production")
	flags.StringVar(&spec.StudioEnvironment, "studio-environment", "", "dev, staging or prod")
	flags.StringVar(&spec.Image.Repository, "image-repository", "", "the image's repository")
	flags.StringVar(&spec.Image.Tag, "image-tag", "", "the release's tag")
	flags.StringVar(&spec.Deploy.DeploymentID, "deployment-id", "", "the deploy's id in Studio")
	flags.StringVar(&spec.Deploy.BuildID, "build-id", "", "the deploy pipeline's build id")
	flags.StringVar(&spec.Deploy.Traceparent, "traceparent", "", "the deploy's W3C traceparent")
	flags.StringVar(&spec.Deploy.Tracestate, "tracestate", "", "the deploy's W3C tracestate")
	if err := flags.Parse(args); err != nil {
		return fmt.Errorf("render: %w", err)
	}

	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	data, err := os.ReadFile(*labelsFile)
	if err != nil {
		return fmt.Errorf("read the image labels: %w", err)
	}
	// docker image inspect prints null for an image without labels.
	var labels map[string]string
	if err = json.Unmarshal(data, &labels); err != nil {
		return fmt.Errorf("parse the image labels: %w", err)
	}
	release, err := apprelease.FromImageLabels(contract, labels)
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	if release.RuntimeVersion == 0 {
		return fmt.Errorf("render: %w", errLegacy)
	}
	fmt.Fprintf(os.Stderr, "Runtime version %d, forms app library %s, app spec %s\n",
		release.RuntimeVersion, release.FormsAppLibraryVersion, release.AppSpec)
	spec.RuntimeVersion = release.RuntimeVersion
	spec.FormsAppLibraryVersion = release.FormsAppLibraryVersion
	spec.Declared = release.AppSpec

	// FromImageLabels refuses a runtime version the contract doesn't have.
	version, _ := contract.RuntimeVersion(release.RuntimeVersion)
	helmRelease, err := apprelease.Render(version, spec, os.Getenv("SUBSCRIPTION_KEY"))
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	return write(filepath.Join(*out, "helmrelease.yaml"), helmRelease)
}

// write writes an object as YAML, without the empty status and creationTimestamp that typed objects carry.
func write(path string, object any) error {
	data, err := json.Marshal(object)
	if err != nil {
		return fmt.Errorf("encode %s: %w", path, err)
	}
	var fields map[string]any
	if err = json.Unmarshal(data, &fields); err != nil {
		return fmt.Errorf("encode %s: %w", path, err)
	}
	delete(fields, "status")
	if metadata, ok := fields["metadata"].(map[string]any); ok {
		delete(metadata, "creationTimestamp")
	}
	out, err := yaml.Marshal(fields)
	if err != nil {
		return fmt.Errorf("encode %s: %w", path, err)
	}
	if err = os.WriteFile(path, out, 0o600); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}
