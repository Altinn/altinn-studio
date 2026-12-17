// Package apprelease turns a release on a runtime version, which Designer accepted, into the app's HelmRelease, as
// the contract in src/common/app-contract says. The deploy pipeline runs it through cmd/apprelease, and the runtime
// operator reads the app release deployment it puts on the HelmRelease.
package apprelease

import (
	"encoding/json"
	"errors"
	"fmt"
	"strconv"
	"strings"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	apiextensionsv1 "k8s.io/apiextensions-apiserver/pkg/apis/apiextensions/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
	"altinn.studio/common/domain/serviceowner"
)

// AppReleaseDeploymentAnnotation holds, as JSON in an AppReleaseDeployment, one release of the app that Designer
// accepted, deployed to one environment. The runtime operator reads which secrets the app may read from it. Everything
// Render needs besides the subscription key is in it, which the tests check by rendering again from the annotation
// alone, so it is a contract like the image's labels.
//
// Readers have to handle every version ever written. Within a version, changes are additive: a new optional field,
// which a release without it does without. A change that breaks a reader, such as removing, renaming or changing the
// meaning of a field, needs a new version, and readers handle it alongside the old ones.
const AppReleaseDeploymentAnnotation = "altinn.studio/app-release-deployment"

const (
	// AppReleaseDeploymentAPIVersion and AppReleaseDeploymentKind identify the annotation's document. The group is the
	// runtime operator's.
	AppReleaseDeploymentAPIVersion = "resources.altinn.studio/v1"
	AppReleaseDeploymentKind       = "AppReleaseDeployment"
)

// AppReleaseDeployment is the annotation's JSON.
type AppReleaseDeployment struct {
	APIVersion string                   `json:"apiVersion"`
	Kind       string                   `json:"kind"`
	Spec       AppReleaseDeploymentSpec `json:"spec"`
}

const namespace = "default"

// AppReleaseDeploymentSpec is everything a deploy decides about the app: the release Designer accepted, and the
// deployment.
type AppReleaseDeploymentSpec struct {
	Deployment

	// AppSpec is the release's app spec, written as its record.
	AppSpec app.Spec `json:"appSpec"`
	// FormsAppLibraryVersion is the version of the forms app library that the app references, if any.
	FormsAppLibraryVersion string             `json:"formsAppLibraryVersion,omitempty"`
	RuntimeVersion         app.RuntimeVersion `json:"runtimeVersion"`
}

// Deployment is what the deploy adds to the release: the app, where it goes, the image and the deploy in Studio.
type Deployment struct {
	Deploy Deploy            `json:"deploy"`
	Image  Image             `json:"image"`
	Org    serviceowner.Code `json:"org"`
	App    app.Name          `json:"app"`
	// Commit is the commit of the app's repository that the release was built from. Annotations written before deploys
	// gave it have none.
	Commit string `json:"commit,omitempty"`
	// Environment is the runtime environment, such as tt02 or production.
	Environment environment.Runtime `json:"environment"`
	// StudioEnvironment is the Studio environment that deploys the app: dev, staging or prod.
	StudioEnvironment string `json:"studioEnvironment"`
}

type Image struct {
	// DefaultPackaging is there when Studio built the image with its default Dockerfile, from the image's labels, with
	// the base image it was built on. Annotations written before deploys read it have none.
	DefaultPackaging *app.DefaultPackaging `json:"defaultPackaging,omitempty"`
	Repository       string                `json:"repository"`
	Tag              string                `json:"tag"`
}

// Deploy identifies the deploy in Studio.
type Deploy struct {
	DeploymentID string `json:"deploymentId"`
	BuildID      string `json:"buildId"`
	Traceparent  string `json:"traceparent,omitempty"`
	Tracestate   string `json:"tracestate,omitempty"`
}

var (
	errInvalidReleaseDeployment = errors.New("invalid app release deployment")
	errNoReleaseDeployment      = errors.New("the HelmRelease has no app release deployment")
)

// ID is the app's ID, org/app.
func (s Deployment) ID() app.ID { return app.ID{Org: s.Org, Name: s.App} }

// ReleaseName is the Helm release of the app, which names its Kubernetes objects.
func (s Deployment) ReleaseName() string { return s.ID().Release() }

func (s Deployment) validate() error {
	var missing []string
	for name, value := range map[string]string{
		"org": s.Org.String(), "app": s.App.String(), "environment": s.Environment.String(), "studioEnvironment": s.StudioEnvironment,
		"image.repository": s.Image.Repository, "image.tag": s.Image.Tag,
		"deploy.deploymentId": s.Deploy.DeploymentID, "deploy.buildId": s.Deploy.BuildID,
	} {
		if value == "" {
			missing = append(missing, name)
		}
	}
	if len(missing) > 0 {
		return fmt.Errorf("%w: %s missing", errInvalidReleaseDeployment, strings.Join(missing, ", "))
	}
	return nil
}

// Render gives the app's HelmRelease. Its name, labels and annotations are those of a v8 app's, which the gateway,
// Designer's deploy events and undeploy rely on, so a release moves between v8 and v9 in place.
//
// The setup of the release's runtime version is the contract's, with the app's ports, routes and health checks.
// subscriptionKey is the app's APIM subscription key. The chart writes it into a Secret in the platform proxy's
// namespace, which adds it to the app's requests to Altinn Platform. It is not in the app release deployment, since that
// goes on the HelmRelease as an annotation.
func Render(
	release app.ReleaseOnRuntimeVersion,
	deployment Deployment,
	subscriptionKey string,
) (*helmv2.HelmRelease, error) {
	if err := deployment.validate(); err != nil {
		return nil, err
	}
	// Only rendering requires the commit, so that readers still take annotations written without it.
	if deployment.Commit == "" {
		return nil, fmt.Errorf("%w: commit missing", errInvalidReleaseDeployment)
	}
	setup := release.Setup()
	library, _ := release.LibraryVersion()
	spec := AppReleaseDeploymentSpec{
		AppSpec:                release.Spec(),
		Deployment:             deployment,
		FormsAppLibraryVersion: library,
		RuntimeVersion:         release.RuntimeVersion(),
	}
	specJSON, err := json.Marshal(AppReleaseDeployment{
		APIVersion: AppReleaseDeploymentAPIVersion, Kind: AppReleaseDeploymentKind, Spec: spec,
	})
	if err != nil {
		return nil, fmt.Errorf("encode the app release deployment: %w", err)
	}
	result, err := values(setup, deployment, release.Spec().ForEnvironment(deployment.Environment), subscriptionKey)
	if err != nil {
		return nil, err
	}
	valuesJSON, err := json.Marshal(result)
	if err != nil {
		return nil, fmt.Errorf("encode the values: %w", err)
	}

	annotations := map[string]string{AppReleaseDeploymentAnnotation: string(specJSON)}
	if spec.Deploy.Traceparent != "" {
		annotations["altinn.studio/traceparent"] = spec.Deploy.Traceparent
	}
	if spec.Deploy.Tracestate != "" {
		annotations["altinn.studio/tracestate"] = spec.Deploy.Tracestate
	}
	installRetries, upgradeRetries := -1, 1

	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{APIVersion: helmv2.GroupVersion.String(), Kind: helmv2.HelmReleaseKind},
		ObjectMeta: metav1.ObjectMeta{
			// {org}-{app}-{studio environment}, which undeploy parses when the HelmRelease is deleted.
			Name:        spec.ReleaseName() + "-" + spec.StudioEnvironment,
			Namespace:   namespace,
			Labels:      labels(spec),
			Annotations: annotations,
		},
		Spec: helmv2.HelmReleaseSpec{
			ReleaseName:     spec.ReleaseName(),
			TargetNamespace: namespace,
			Interval:        metav1.Duration{Duration: 5 * 60e9},
			Install:         &helmv2.Install{Remediation: &helmv2.InstallRemediation{Retries: installRetries}},
			Upgrade:         &helmv2.Upgrade{Remediation: &helmv2.UpgradeRemediation{Retries: upgradeRetries}},
			ChartRef: &helmv2.CrossNamespaceSourceReference{
				Kind:      "OCIRepository",
				Name:      "app-chart",
				Namespace: namespace,
			},
			Values: &apiextensionsv1.JSON{Raw: valuesJSON},
		},
	}, nil
}

func labels(spec AppReleaseDeploymentSpec) map[string]string {
	return map[string]string{
		"altinn.studio/managed-by":         "altinn-studio",
		"altinn.studio/source-environment": spec.StudioEnvironment,
		"altinn.studio/build-id":           spec.Deploy.BuildID,
		"altinn.studio/org":                spec.Org.String(),
		"altinn.studio/app":                spec.App.String(),
	}
}

// The app's host name in a runtime environment.
func hostName(in environment.Runtime) string {
	switch {
	case in.IsProduction():
		return "altinn.no"
	case in.Name() == "tt02":
		return "tt02.altinn.no"
	default:
		return in.Name() + ".altinn.cloud"
	}
}

// routeMatch is the gateway's rule for the routes: each path with what follows it, and the path without its last
// slash. All of them lead to one port, the one the app's Service leads to. The app's own routes, on its service
// owner's host, come first. Then come the hosts and paths the app spec adds: each of the app's paths on each of its
// hosts. The model refuses a host name or path that could end the rule's quotes.
func routeMatch(setup app.RuntimeVersionSetup, spec Deployment, routes *app.Routes) (string, int, error) {
	if len(setup.Routes) == 0 {
		return "", 0, fmt.Errorf("%w: runtime version %d has no route", errInvalidReleaseDeployment, setup.Version)
	}
	domain := hostName(spec.Environment)
	hosts := []string{fmt.Sprintf("%s.apps.%s", spec.Org, domain)}
	placeholders := strings.NewReplacer("{org}", spec.Org.String(), "{app}", spec.App.String())
	paths := make([]string, 0, len(setup.Routes))
	for _, route := range setup.Routes {
		if route.Port != setup.Routes[0].Port {
			return "", 0, fmt.Errorf("%w: the routes lead to more than one port", errInvalidReleaseDeployment)
		}
		paths = append(paths, placeholders.Replace(route.Path))
	}
	if routes != nil {
		for _, name := range routes.HostNames {
			hosts = append(hosts, fmt.Sprintf("%s.apps.%s", name, domain))
		}
		paths = append(paths, routes.Paths...)
	}
	rules := make([]string, 0, 2*len(hosts)*len(paths))
	for _, host := range hosts {
		for _, path := range paths {
			rules = append(rules,
				fmt.Sprintf("Host(`%s`)&&PathPrefix(`%s`)", host, path),
				fmt.Sprintf("Host(`%s`)&&Path(`%s`)", host, strings.TrimSuffix(path, "/")),
			)
		}
	}
	for _, port := range setup.Ports {
		if port.Name == setup.Routes[0].Port {
			return strings.Join(rules, "||"), port.Number, nil
		}
	}
	return "", 0, fmt.Errorf(
		"%w: the route's port %s is not one of the ports",
		errInvalidReleaseDeployment,
		setup.Routes[0].Port,
	)
}

func values(
	setup app.RuntimeVersionSetup,
	spec Deployment,
	settings app.Settings,
	subscriptionKey string,
) (map[string]any, error) {
	release := spec.ReleaseName()
	match, routedPort, err := routeMatch(setup, spec, settings.Routes)
	if err != nil {
		return nil, err
	}
	ports := make([]any, 0, len(setup.Ports))
	for _, port := range setup.Ports {
		ports = append(ports, map[string]any{"name": port.Name, "port": port.Number})
	}
	health := map[string]any{}
	for name, check := range map[string]app.HealthCheck{
		"startup": setup.Health.Startup, "readiness": setup.Health.Readiness, "liveness": setup.Health.Liveness,
	} {
		health[name] = map[string]any{"port": check.Port, "path": check.Path}
	}
	image := map[string]any{
		"repository":  spec.Image.Repository,
		"tag":         spec.Image.Tag,
		"pullSecrets": []any{},
	}
	// The chart does not read it. It records, for as long as the release runs, that the image is a base image of a line
	// with the app's files, which a chart could run on a later base image of that line.
	if spec.Image.DefaultPackaging != nil {
		image["defaultPackaging"] = spec.Image.DefaultPackaging
	}
	result := map[string]any{
		"runtimeVersion": setup.Version,
		"app": map[string]any{
			"org": spec.Org.String(), "name": spec.App.String(), "version": spec.Image.Tag,
			"environment": spec.Environment.String(), "commit": spec.Commit,
		},
		"ports":  ports,
		"health": health,
		"image":  image,
		// The gateway reads these from the pod template to tell Designer which deploy runs.
		"podAnnotations": map[string]any{
			"altinn.studio/deployment-id":      spec.Deploy.DeploymentID,
			"altinn.studio/build-id":           spec.Deploy.BuildID,
			"altinn.studio/source-environment": spec.StudioEnvironment,
		},
		"service": map[string]any{"name": release, "internalPort": routedPort},
		"ingressRoute": map[string]any{
			"tls":  map[string]any{},
			"name": release + "-ingress-route",
			"routes": []any{map[string]any{
				"kind":        "Rule",
				"match":       match,
				"services":    []any{map[string]any{"name": release + "-deployment", "port": 80}},
				"middlewares": []any{map[string]any{"name": "hsts-header"}},
			}},
		},
	}
	if subscriptionKey != "" {
		result["platformProxy"] = map[string]any{"subscriptionKey": subscriptionKey}
	}
	if settings.Scaling != nil {
		addScaling(result, *settings.Scaling)
	}
	addRuntimeSettings(result, settings)
	return result, nil
}

// addRuntimeSettings sets the chart's values for the app's identity, health checks, shutdown and network.
func addRuntimeSettings(result map[string]any, settings app.Settings) {
	if identity := settings.Identity; identity != nil && identity.Azure != nil {
		// Azure Workload Identity's webhook gives the pods of a ServiceAccount with the client id a token for the
		// identity, when the pods have the label.
		result["serviceAccount"] = map[string]any{
			"annotations": map[string]any{"azure.workload.identity/client-id": identity.Azure.ClientID},
		}
		result["podLabels"] = map[string]any{"azure.workload.identity/use": "true"}
	}
	if checks := settings.HealthChecks; checks != nil {
		probes := map[string]any{}
		for name, timing := range map[string]*app.HealthCheckTiming{
			"startup": checks.Startup, "readiness": checks.Readiness, "liveness": checks.Liveness,
		} {
			if timing == nil {
				continue
			}
			// The chart's values for a probe keep their defaults for what the spec leaves out.
			probe := map[string]any{}
			setInt(probe, "periodSeconds", timing.IntervalSeconds)
			setInt(probe, "timeoutSeconds", timing.TimeoutSeconds)
			setInt(probe, "failureThreshold", timing.Failures)
			probes[name] = probe
		}
		result["probes"] = probes
	}
	if settings.Shutdown != nil {
		result["terminationGracePeriodSeconds"] = settings.Shutdown.GracePeriodSeconds
	}
	if settings.Network != nil {
		annotations, _ := result["podAnnotations"].(map[string]any)
		annotations["config.linkerd.io/proxy-outbound-connect-timeout"] = fmt.Sprintf(
			"%ds", settings.Network.ConnectTimeoutSeconds,
		)
	}
}

func setInt(values map[string]any, name string, value *int) {
	if value != nil {
		values[name] = *value
	}
}

// addScaling sets the chart's values for how the app scales.
func addScaling(result map[string]any, scaling app.Scaling) {
	switch horizontal := scaling.Horizontal; {
	case horizontal == nil:
	case horizontal.Single != nil:
		result["singleInstance"] = true
	case horizontal.Fixed != nil:
		result["autoscaling"] = map[string]any{"enabled": false}
		result["replicaCount"] = horizontal.Fixed.Replicas
	case horizontal.Autoscaling != nil:
		autoscaling := map[string]any{
			"enabled":  true,
			"replicas": map[string]any{"min": horizontal.Autoscaling.Min, "max": horizontal.Autoscaling.Max},
		}
		setInt(autoscaling, "avgCpuUtilization", horizontal.Autoscaling.CPUUtilization)
		setInt(autoscaling, "avgMemoryUtilization", horizontal.Autoscaling.MemoryUtilization)
		behavior := map[string]any{}
		for name, pace := range map[string]*app.ScalingPace{
			"scaleUp": horizontal.Autoscaling.ScaleUp, "scaleDown": horizontal.Autoscaling.ScaleDown,
		} {
			if pace == nil {
				continue
			}
			// The chart's behavior keeps its default for what the spec leaves out of a direction.
			direction := map[string]any{}
			setInt(direction, "stabilizationWindowSeconds", pace.WaitSeconds)
			if pace.Rate != nil {
				direction["policies"] = []any{map[string]any{
					"type": "Pods", "value": pace.Rate.Replicas, "periodSeconds": pace.Rate.PeriodSeconds,
				}}
			}
			behavior[name] = direction
		}
		if len(behavior) > 0 {
			autoscaling["behavior"] = behavior
		}
		result["autoscaling"] = autoscaling
	}
	if vertical := scaling.Vertical; vertical != nil && vertical.Fixed != nil {
		requests, limits := computeResources(vertical.Fixed.Requests), computeResources(vertical.Fixed.Limits)
		// A limit without a request removes the chart's default request, so Kubernetes takes the limit as the request,
		// as it does for a container that sets only a limit. The default could be above the limit.
		for name := range limits {
			if _, ok := requests[name]; !ok {
				requests[name] = nil
			}
		}
		resources := map[string]any{}
		if vertical.Fixed.Requests != nil || len(requests) > 0 {
			resources["requests"] = requests
		}
		if vertical.Fixed.Limits != nil {
			resources["limits"] = limits
		}
		result["resources"] = resources
	}
}

func computeResources(amounts *app.ComputeResources) map[string]any {
	set := map[string]any{}
	if amounts == nil {
		return set
	}
	if amounts.CPU != "" {
		set["cpu"] = amounts.CPU
	}
	if amounts.Memory != "" {
		set["memory"] = amounts.Memory
	}
	return set
}

// ReadAppReleaseDeployment reads the app release deployment from a HelmRelease that Render wrote.
func ReadAppReleaseDeployment(helmRelease *helmv2.HelmRelease) (AppReleaseDeploymentSpec, error) {
	value, ok := helmRelease.Annotations[AppReleaseDeploymentAnnotation]
	if !ok {
		return AppReleaseDeploymentSpec{}, fmt.Errorf("%w: %s", errNoReleaseDeployment, helmRelease.Name)
	}
	var document AppReleaseDeployment
	if err := json.Unmarshal([]byte(value), &document); err != nil {
		return AppReleaseDeploymentSpec{}, fmt.Errorf("%w: %s: %w", errInvalidReleaseDeployment, helmRelease.Name, err)
	}
	if document.APIVersion != AppReleaseDeploymentAPIVersion || document.Kind != AppReleaseDeploymentKind {
		return AppReleaseDeploymentSpec{}, fmt.Errorf(
			"%w: %s has %s %s, which this reader does not know",
			errInvalidReleaseDeployment, helmRelease.Name, document.APIVersion, document.Kind,
		)
	}
	// Readers take the deployment as Render checked it, such as the environment that chooses the app's settings.
	if err := document.Spec.validate(); err != nil {
		return AppReleaseDeploymentSpec{}, fmt.Errorf("%s: %w", helmRelease.Name, err)
	}
	return document.Spec, nil
}

// Release reads the release back from the app release deployment, by the labels its image had. Like the labels, it
// holds what Render needs besides the deployment.
//
//nolint:ireturn // The caller renders the release, which is one of the record's kinds.
func (s AppReleaseDeploymentSpec) Release(contract app.Contract) (app.ReleaseOnRuntimeVersion, error) {
	labels := map[string]string{
		contract.ImageLabels.RuntimeVersion: strconv.Itoa(int(s.RuntimeVersion)),
		contract.ImageLabels.AppSpec:        s.AppSpec.Record(),
	}
	if s.FormsAppLibraryVersion != "" {
		labels[contract.ImageLabels.FormsAppLibraryVersion] = s.FormsAppLibraryVersion
	}
	record, err := app.ReadReleaseRecord(labels, contract)
	if err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidReleaseDeployment, err)
	}
	release, ok := record.(app.ReleaseOnRuntimeVersion)
	if !ok {
		return nil, fmt.Errorf("%w: it has no runtime version", errInvalidReleaseDeployment)
	}
	return release, nil
}
