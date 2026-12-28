// Command compare-fleet builds every app's HelmRelease in a checkout of the deployed apps with two versions of the
// deploy pipeline and the app chart, and reports how the HelmRelease and the chart's output differ, grouped by the
// change, and fails when any app differs. The head deploys an app with the image labels Designer would give its
// release: an app whose forms app library version the contract gives a runtime version gets that version's setup.
// The apps' source is private, so it runs locally, not in CI.
//
//	go run ./cmd/compare-fleet --apps <dir> --environment <env> --base <chart> [--head <chart>]
//	  [--base-pipeline <deploy-app.yaml>] [--head-pipeline <deploy-app.yaml>] [--ignore-chart-label]
//	  [--ignore-default-strategy] [--out <dir>]
//
// --apps is a folder with apps/<org>/<app>/deployment, such as altinn-apps/prod, and --environment the deploy's
// APP_ENVIRONMENT, such as production. --base and --head are chart folders or packages; --head defaults to
// charts/app. Each pipeline defaults to src/App/azure-pipelines/deploy-app.yaml. --ignore-chart-label ignores the
// chart's version in the chart label, which every release changes. --ignore-default-strategy ignores the Deployment
// strategy the API server defaults to, which the chart sets from 3.15.0. --out writes each app's diff.
package main

import (
	"errors"
	"flag"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"

	"golang.org/x/mod/semver"
	"sigs.k8s.io/yaml"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"

	"altinn.studio/app-chart/test/deploy"
)

var (
	chartLabel = regexp.MustCompile(`(?m)^(\s*chart: deployment-).*$`)
	// The strategy the API server defaults a Deployment to, with the chart's comment.
	defaultStrategy = regexp.MustCompile(`(?m)^(  #[^\n]*\n)*  strategy:\n    type: RollingUpdate\n    rollingUpdate:\n` +
		`      maxSurge: 25%\n      maxUnavailable: 25%\n`)
	// The exact version of the forms app library, Altinn.App.Api, that App/App.csproj references, as Designer reads
	// it.
	formsAppLibraryReference = regexp.MustCompile(`<PackageReference\s+Include="Altinn\.App\.Api"\s+Version="([^"*\[\]()]+)"`)
)

// defaultAppSpec is what Designer records for an app without deployment/app.yaml.
const defaultAppSpec = `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}`

type options struct {
	apps, environment, base, head, basePipeline, headPipeline, out string
	ignoreChartLabel, ignoreDefaultStrategy                        bool
}

func main() {
	if err := run(); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func run() error {
	root, err := deploy.RepositoryRoot()
	if err != nil {
		return err
	}
	pipelinePath := filepath.Join(root, "src/App/azure-pipelines/deploy-app.yaml")
	var opts options
	flag.StringVar(&opts.apps, "apps", "", "a folder with apps/<org>/<app>/deployment")
	flag.StringVar(&opts.environment, "environment", "", "the APP_ENVIRONMENT the apps deploy to")
	flag.StringVar(&opts.base, "base", "", "the chart to compare against")
	flag.StringVar(&opts.head, "head", filepath.Join(root, "charts/app"), "the chart to compare")
	flag.StringVar(&opts.basePipeline, "base-pipeline", pipelinePath, "the deploy-app.yaml that builds the base's values")
	flag.StringVar(&opts.headPipeline, "head-pipeline", pipelinePath, "the deploy-app.yaml that builds the head's values")
	flag.BoolVar(&opts.ignoreChartLabel, "ignore-chart-label", false, "ignore the chart version in the chart label")
	flag.BoolVar(&opts.ignoreDefaultStrategy, "ignore-default-strategy", false,
		"ignore the Deployment strategy the API server defaults to")
	flag.StringVar(&opts.out, "out", "", "a folder to write each app's diff into")
	flag.Parse()
	if opts.apps == "" || opts.environment == "" || opts.base == "" {
		return errors.New("--apps, --environment and --base are required")
	}
	return compare(opts)
}

func compare(opts options) error {
	basePipeline, err := deploy.LoadPipeline(opts.basePipeline)
	if err != nil {
		return err
	}
	headPipeline, err := deploy.LoadPipeline(opts.headPipeline)
	if err != nil {
		return err
	}
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		return fmt.Errorf("read the contract: %w", err)
	}
	appsRoot := filepath.Join(opts.apps, "apps")
	orgs, err := os.ReadDir(appsRoot)
	if err != nil {
		return fmt.Errorf("read %s: %w", appsRoot, err)
	}

	groups := map[string][]string{}
	var failures []string
	total, identical, onLibrary9, withRuntimeVersion := 0, 0, 0, 0
	for _, org := range orgs {
		apps, err := os.ReadDir(filepath.Join(appsRoot, org.Name()))
		if err != nil {
			return fmt.Errorf("read %s: %w", org.Name(), err)
		}
		for _, app := range apps {
			if !app.IsDir() {
				continue
			}
			total++
			name := org.Name() + "/" + app.Name()
			target := deploy.App{
				Dir: filepath.Join(appsRoot, org.Name(), app.Name()), Org: org.Name(), Name: app.Name(),
				Environment: opts.environment,
			}
			headTarget := target
			libraryVersion, err := formsAppLibraryVersionOf(target.Dir)
			if err != nil {
				return err
			}
			if semver.Major("v"+libraryVersion) == "v9" {
				onLibrary9++
			}
			headTarget.ImageLabels, err = imageLabels(contract, target.Dir, libraryVersion)
			if headTarget.ImageLabels[contract.ImageLabels.RuntimeVersion] != "" {
				withRuntimeVersion++
			}
			base, baseErr := render(basePipeline, opts.base, target, contract.ImageLabels.RuntimeVersion)
			head, headErr := render(headPipeline, opts.head, headTarget, contract.ImageLabels.RuntimeVersion)
			base, head = opts.normalize(base), opts.normalize(head)
			if err != nil {
				headErr = err
			}
			if baseErr != nil || headErr != nil {
				failures = append(failures, fmt.Sprintf("%s\n  base: %v\n  head: %v", name, baseErr, headErr))
				continue
			}
			if base == head {
				identical++
				if opts.out != "" {
					if err := removeDiff(opts.out, org.Name(), app.Name()); err != nil {
						return err
					}
				}
				continue
			}
			patch, err := diff(base, head)
			if err != nil {
				return err
			}
			if opts.out != "" {
				if err := writeDiff(opts.out, org.Name(), app.Name(), patch); err != nil {
					return err
				}
			}
			key := signature(patch, org.Name(), app.Name())
			groups[key] = append(groups[key], name)
		}
	}

	fmt.Printf("%s: %d apps, %d render identically, %d differ, %d fail to render\n",
		opts.environment, total, identical, total-identical-len(failures), len(failures))
	fmt.Printf("%d apps on version 9 of the forms app library, of which the contract gives %d a runtime version\n",
		onLibrary9, withRuntimeVersion)
	for _, failure := range failures {
		fmt.Printf("\nFails: %s\n", failure)
	}
	keys := make([]string, 0, len(groups))
	for key := range groups {
		keys = append(keys, key)
	}
	sort.Slice(keys, func(i, j int) bool { return len(groups[keys[i]]) > len(groups[keys[j]]) })
	for index, key := range keys {
		apps := groups[key]
		fmt.Printf("\nDifference %d: %d apps, such as %s\n%s\n", index+1, len(apps), strings.Join(apps[:min(3, len(apps))], ", "), key)
	}
	if len(failures) > 0 {
		return errors.New("some apps fail to render")
	}
	if len(groups) > 0 {
		return errors.New("some apps render differently")
	}
	return nil
}

// formsAppLibraryVersionOf returns the exact version of the forms app library that the app references, or "" for none.
func formsAppLibraryVersionOf(dir string) (string, error) {
	data, err := os.ReadFile(filepath.Join(dir, "App", "App.csproj"))
	if errors.Is(err, os.ErrNotExist) {
		return "", nil
	}
	if err != nil {
		return "", fmt.Errorf("read the app project: %w", err)
	}
	if match := formsAppLibraryReference.FindSubmatch(data); match != nil {
		return string(match[1]), nil
	}
	return "", nil
}

// imageLabels are the labels Designer gives a release of the app: its forms app library version, and the runtime
// version the contract gives that version, if any, with the app spec. Only Designer reads deployment/app.yaml, so an
// app with one fails.
func imageLabels(contract app.Contract, dir, libraryVersion string) (map[string]string, error) {
	if libraryVersion == "" {
		return nil, nil
	}
	labels := map[string]string{contract.ImageLabels.FormsAppLibraryVersion: libraryVersion}
	for _, versions := range contract.FormsApp.RuntimeVersions {
		version := "v" + libraryVersion
		if semver.Compare(version, "v"+versions.LibraryVersions.From) < 0 ||
			semver.Compare(version, "v"+versions.LibraryVersions.Before) >= 0 {
			continue
		}
		if _, err := os.Stat(filepath.Join(dir, "deployment", "app.yaml")); err == nil {
			return nil, errors.New("the app has deployment/app.yaml, which only Designer reads")
		}
		labels[contract.ImageLabels.RuntimeVersion] = strconv.Itoa(int(versions.RuntimeVersion))
		labels[contract.ImageLabels.AppSpec] = defaultAppSpec
	}
	// The deploy reads the labels as the record of an accepted release, so they have to be one.
	if _, err := app.ReadReleaseRecord(labels, contract); err != nil {
		return nil, fmt.Errorf("the labels are not the record of a release: %w", err)
	}
	return labels, nil
}

// render builds the app's HelmRelease, through the renderer for a release with a runtime version, and renders it.
func render(pipeline *deploy.Pipeline, chart string, app deploy.App, runtimeVersionLabel string) (string, error) {
	var helmRelease map[string]any
	var err error
	if app.ImageLabels[runtimeVersionLabel] != "" {
		helmRelease, err = deploy.BuildRuntimeHelmRelease(app)
	} else {
		helmRelease, err = pipeline.BuildHelmRelease(app)
	}
	if err != nil {
		return "", err
	}
	document, err := yaml.Marshal(helmRelease)
	if err != nil {
		return "", fmt.Errorf("encode the HelmRelease: %w", err)
	}
	manifests, err := deploy.Render(chart, helmRelease)
	if err != nil {
		return "", err
	}
	return "# HelmRelease\n" + string(document) + "---\n" + string(manifests), nil
}

// normalize removes what the options ignore.
func (o options) normalize(output string) string {
	if o.ignoreChartLabel {
		output = chartLabel.ReplaceAllString(output, "${1}<version>")
	}
	if o.ignoreDefaultStrategy {
		output = defaultStrategy.ReplaceAllString(output, "")
	}
	return output
}

func diff(base, head string) (string, error) {
	dir, err := os.MkdirTemp("", "app-chart-diff-")
	if err != nil {
		return "", fmt.Errorf("diff: %w", err)
	}
	defer func() { _ = os.RemoveAll(dir) }()
	for name, content := range map[string]string{"base.yaml": base, "head.yaml": head} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte(content), 0o600); err != nil {
			return "", fmt.Errorf("diff: %w", err)
		}
	}
	cmd := exec.Command("diff", "-u", "base.yaml", "head.yaml")
	cmd.Dir = dir
	out, err := cmd.Output()
	if exitErr, ok := errors.AsType[*exec.ExitError](err); ok && exitErr.ExitCode() == 1 {
		return string(out), nil
	}
	if err != nil {
		return "", fmt.Errorf("diff: %w", err)
	}
	return string(out), nil
}

func writeDiff(out, org, app, patch string) error {
	if err := os.MkdirAll(filepath.Join(out, org), 0o750); err != nil {
		return fmt.Errorf("write the diff: %w", err)
	}
	if err := os.WriteFile(filepath.Join(out, org, app+".diff"), []byte(patch), 0o600); err != nil {
		return fmt.Errorf("write the diff: %w", err)
	}
	return nil
}

// removeDiff removes an app's diff from an earlier run, now that the app renders the same.
func removeDiff(out, org, app string) error {
	err := os.Remove(filepath.Join(out, org, app+".diff"))
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		return fmt.Errorf("remove the old diff: %w", err)
	}
	return nil
}

// signature is a diff with the app's own names replaced, so that apps with the same change fall into one group.
func signature(patch, org, app string) string {
	release := strings.ToLower(org + "-" + app)
	word := func(name string) *regexp.Regexp {
		return regexp.MustCompile(`(^|[^A-Za-z0-9])` + regexp.QuoteMeta(name) + `([^A-Za-z0-9]|$)`)
	}
	orgWord, appWord := word(org), word(app)
	var lines []string
	for _, line := range strings.Split(patch, "\n") {
		if !strings.HasPrefix(line, "+") && !strings.HasPrefix(line, "-") ||
			strings.HasPrefix(line, "+++ ") || strings.HasPrefix(line, "--- ") {
			continue
		}
		line = strings.ReplaceAll(line, release, "<release>")
		line = orgWord.ReplaceAllString(line, "${1}<org>${2}")
		line = appWord.ReplaceAllString(line, "${1}<app>${2}")
		lines = append(lines, line)
	}
	return strings.Join(lines, "\n")
}
