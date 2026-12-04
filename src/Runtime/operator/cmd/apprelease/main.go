// Command apprelease renders the deploy of an app with a runtime version, for the deploy pipeline
// (src/App/azure-pipelines/deploy-app.yaml).
//
//	apprelease setup --contract <dir> --image-labels <file>
//	  prints {"runtimeVersion": 9, "altinnAppVersion": "..."} from the image's labels, as docker image inspect
//	  prints them. runtimeVersion 0 means the image has none and gets the legacy setup.
//	apprelease render --contract <dir> --app-file <deployment/app.yaml> --out <dir> --org ... (see -h)
//	  validates deployment/app.yaml and writes helmrelease.yaml into --out. With SUBSCRIPTION_KEY set, it also writes
//	  subscription-key.yaml, the Secret the egress proxy reads.
package main

import (
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"

	"sigs.k8s.io/yaml"

	"altinn.studio/operator/internal/apprelease"
)

func main() {
	if err := run(os.Args[1:]); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

var errUsage = errors.New("usage: apprelease setup|render [flags]")

func run(args []string) error {
	if len(args) == 0 {
		return errUsage
	}
	switch args[0] {
	case "setup":
		return setup(args[1:])
	case "render":
		return render(args[1:])
	default:
		return fmt.Errorf("%w: unknown command %q", errUsage, args[0])
	}
}

func setup(args []string) error {
	flags := flag.NewFlagSet("setup", flag.ContinueOnError)
	contractDir := flags.String("contract", "", "the contract's directory, src/common/app-contract")
	labelsFile := flags.String("image-labels", "", "a JSON file with the image's labels")
	if err := flags.Parse(args); err != nil {
		return fmt.Errorf("setup: %w", err)
	}
	contract, err := apprelease.LoadContract(*contractDir)
	if err != nil {
		return fmt.Errorf("setup: %w", err)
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
	versions, err := contract.FromImageLabels(labels)
	if err != nil {
		return fmt.Errorf("setup: %w", err)
	}
	err = json.NewEncoder(os.Stdout).Encode(map[string]any{
		"runtimeVersion":   versions.RuntimeVersion,
		"altinnAppVersion": versions.AltinnAppVersion,
	})
	if err != nil {
		return fmt.Errorf("setup: %w", err)
	}
	return nil
}

func render(args []string) error {
	flags := flag.NewFlagSet("render", flag.ContinueOnError)
	contractDir := flags.String("contract", "", "the contract's directory, src/common/app-contract")
	appFile := flags.String("app-file", "", "the app's deployment/app.yaml, which may not exist")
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
	flags.IntVar(&spec.RuntimeVersion, "runtime-version", 0, "the runtime version from the image's labels")
	flags.StringVar(&spec.AltinnAppVersion, "altinn-app-version", "", "the Altinn.App version from the image's labels")
	if err := flags.Parse(args); err != nil {
		return fmt.Errorf("render: %w", err)
	}

	contract, err := apprelease.LoadContract(*contractDir)
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	data, err := os.ReadFile(*appFile)
	switch {
	case errors.Is(err, fs.ErrNotExist):
		fmt.Fprintf(os.Stderr, "%s does not exist, so the app gets the runtime's defaults\n", *appFile)
	case err != nil:
		return fmt.Errorf("read %s: %w", *appFile, err)
	default:
		if spec.File, err = contract.ParseAppFile(data); err != nil {
			return fmt.Errorf("render: %w", err)
		}
	}

	helmRelease, err := apprelease.Render(spec)
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	if err := write(filepath.Join(*out, "helmrelease.yaml"), helmRelease); err != nil {
		return err
	}
	if key := os.Getenv("SUBSCRIPTION_KEY"); key != "" {
		return write(filepath.Join(*out, "subscription-key.yaml"), apprelease.SubscriptionKeySecret(spec, key))
	}
	return nil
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
