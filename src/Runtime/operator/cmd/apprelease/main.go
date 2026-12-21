// Command apprelease renders the deploy of an app with a runtime version, for the deploy pipeline
// (src/App/azure-pipelines/deploy-app.yaml).
//
//	apprelease render --image-labels <file> --out <dir> --org ... (see -h)
//	  reads the release, and whether Studio built the image with its default Dockerfile, from the image's labels, as
//	  docker image inspect prints them, and writes helmrelease.yaml into --out. SUBSCRIPTION_KEY is the app's APIM subscription key, which the chart gives the platform proxy.
//	  --service-owner-host-names has the other names of each service owner that has any, as JSON such as
//	  {"example-owner":["example-other"]}. Every app of a service owner answers on its own path on each of them.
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
	errUsage                 = errors.New("usage: apprelease render [flags]")
	errWithoutRuntimeVersion = errors.New("the release has no runtime version, so the deploy gives it the v8 setup")
	errUnknownRecord         = errors.New("a kind of release record this renderer does not know")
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
	var deployment apprelease.Deployment
	flags.Func("org", "the service owner's code", func(value string) error {
		return deployment.Org.UnmarshalText([]byte(value))
	})
	flags.Func("app", "the app's name", func(value string) error {
		return deployment.App.UnmarshalText([]byte(value))
	})
	flags.Func("environment", "the runtime environment, such as tt02 or production", func(value string) error {
		return deployment.Environment.UnmarshalText([]byte(value))
	})
	flags.StringVar(&deployment.StudioEnvironment, "studio-environment", "", "dev, staging or prod")
	flags.StringVar(&deployment.Image.Repository, "image-repository", "", "the image's repository")
	flags.StringVar(&deployment.Image.Tag, "image-tag", "", "the release's tag")
	flags.StringVar(&deployment.Commit, "commit", "", "the app repository's commit the release was built from")
	flags.StringVar(&deployment.Deploy.DeploymentID, "deployment-id", "", "the deploy's id in Studio")
	flags.StringVar(&deployment.Deploy.BuildID, "build-id", "", "the deploy pipeline's build id")
	flags.StringVar(&deployment.Deploy.Traceparent, "traceparent", "", "the deploy's W3C traceparent")
	flags.StringVar(&deployment.Deploy.Tracestate, "tracestate", "", "the deploy's W3C tracestate")
	hostNames := flags.String("service-owner-host-names", "",
		`the other names of each service owner, as JSON such as {"example-owner":["example-other"]}`)
	if err := flags.Parse(args); err != nil {
		return fmt.Errorf("render: %w", err)
	}
	if *hostNames != "" {
		var byOwner map[string][]string
		if err := json.Unmarshal([]byte(*hostNames), &byOwner); err != nil {
			return fmt.Errorf("render: read --service-owner-host-names: %w", err)
		}
		deployment.ServiceOwnerHostNames = byOwner[deployment.Org.String()]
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
	release, err := releaseOnRuntimeVersion(labels, contract)
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	library, _ := release.LibraryVersion()
	fmt.Fprintf(os.Stderr, "Runtime version %d, forms app library %s, app spec %s\n",
		release.RuntimeVersion(), library, release.Spec().Record())
	deployment.Image.DefaultPackaging, err = app.ReadDefaultPackaging(labels, contract)
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	if packaging := deployment.Image.DefaultPackaging; packaging != nil {
		fmt.Fprintf(os.Stderr, "Studio's default Dockerfile, on %s (%s, revision %s)\n",
			packaging.Base.Reference, packaging.Base.Line, packaging.Base.Revision)
	}

	helmRelease, err := apprelease.Render(release, deployment, os.Getenv("SUBSCRIPTION_KEY"))
	if err != nil {
		return fmt.Errorf("render: %w", err)
	}
	return write(filepath.Join(*out, "helmrelease.yaml"), helmRelease)
}

func releaseOnRuntimeVersion(labels map[string]string, contract app.Contract) (app.ReleaseOnRuntimeVersion, error) {
	record, err := app.ReadReleaseRecord(labels, contract)
	if err != nil {
		return nil, fmt.Errorf("read the release record: %w", err)
	}
	switch record := record.(type) {
	case app.ReleaseOnRuntimeVersion:
		return record, nil
	case app.ReleaseWithoutRuntimeVersion:
		return nil, errWithoutRuntimeVersion
	default:
		return nil, fmt.Errorf("%w: %T", errUnknownRecord, record)
	}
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
