package apprelease

import (
	"encoding/json"
	"errors"
	"fmt"
	"regexp"
	"strings"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	apiextensionsv1 "k8s.io/apiextensions-apiserver/pkg/apis/apiextensions/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	"altinn.studio/common/domain/app"
)

// AppSpecAnnotation holds the App spec on the HelmRelease, as JSON in an AppSpecDocument. The runtime operator reads
// which secrets the app may read from it, and the App resource will start from it, so it is a contract like the image's
// app spec label: everything Render needs besides the subscription key is in it, which the tests check by rendering
// again from the annotation alone.
//
// Readers have to handle every version ever written. Within a version, changes are additive: a new optional field,
// which a release without it does without. A change that breaks a reader, such as removing, renaming or changing the
// meaning of a field, needs a new version, and readers handle it alongside the old ones.
const AppSpecAnnotation = "altinn.studio/app-spec"

const (
	// AppSpecAPIVersion and AppSpecKind are those of the App resource the annotation leads to.
	AppSpecAPIVersion = "resources.altinn.studio/v1"
	AppSpecKind       = "App"
)

// AppSpecDocument is the annotation's JSON.
type AppSpecDocument struct {
	APIVersion string  `json:"apiVersion"`
	Kind       string  `json:"kind"`
	Spec       AppSpec `json:"spec"`
}

const namespace = "default"

// AppSpec is everything a deploy decides about the app. The App resource will hold the same.
type AppSpec struct {
	Deploy Deploy `json:"deploy"`
	Image  Image  `json:"image"`
	Org    string `json:"org"`
	App    string `json:"app"`
	// Environment is the runtime environment, such as tt02 or production.
	Environment string `json:"environment"`
	// StudioEnvironment is the Studio environment that deploys the app: dev, staging or prod.
	StudioEnvironment string `json:"studioEnvironment"`
	// FormsAppLibraryVersion is the version of the forms app library that the app references, if any.
	FormsAppLibraryVersion string `json:"formsAppLibraryVersion,omitempty"`
	// Declared is the image's app spec label as Designer recorded it, compacted: what the app asks of the runtime in
	// every environment. The rest of AppSpec is what the deploy adds to it.
	Declared       json.RawMessage `json:"appSpec"`
	RuntimeVersion int             `json:"runtimeVersion"`
}

type Image struct {
	Repository string `json:"repository"`
	Tag        string `json:"tag"`
}

// Deploy identifies the deploy in Studio.
type Deploy struct {
	DeploymentID string `json:"deploymentId"`
	BuildID      string `json:"buildId"`
	Traceparent  string `json:"traceparent,omitempty"`
	Tracestate   string `json:"tracestate,omitempty"`
}

var (
	errInvalidSpec = errors.New("invalid App spec")
	errNoAppSpec   = errors.New("the HelmRelease has no App spec")
	// The names Designer allows, which name the app's Kubernetes objects.
	orgName = regexp.MustCompile(`^[a-z0-9]([a-z0-9-]*[a-z0-9])?$`)
	appName = regexp.MustCompile(`^[a-z][a-z0-9-]{1,28}[a-z0-9]$`)
	// The names of the runtime environments, such as production, tt02 and at22.
	environmentName = regexp.MustCompile(`^[a-z][a-z0-9]*$`)
)

// ReleaseName is the Helm release of the app, which names its Kubernetes objects.
func (s AppSpec) ReleaseName() string { return strings.ToLower(s.Org + "-" + s.App) }

func (s AppSpec) validate() error {
	var missing []string
	for name, value := range map[string]string{
		"org": s.Org, "app": s.App, "environment": s.Environment, "studioEnvironment": s.StudioEnvironment,
		"image.repository": s.Image.Repository, "image.tag": s.Image.Tag,
		"deploy.deploymentId": s.Deploy.DeploymentID, "deploy.buildId": s.Deploy.BuildID,
	} {
		if value == "" {
			missing = append(missing, name)
		}
	}
	if len(missing) > 0 {
		return fmt.Errorf("%w: %s missing", errInvalidSpec, strings.Join(missing, ", "))
	}
	if !orgName.MatchString(s.Org) || !appName.MatchString(s.App) {
		return fmt.Errorf("%w: %s/%s is not a valid app name", errInvalidSpec, s.Org, s.App)
	}
	if s.RuntimeVersion < 9 {
		return fmt.Errorf("%w: runtime version %d has no setup here", errInvalidSpec, s.RuntimeVersion)
	}
	if len(s.Declared) == 0 {
		return fmt.Errorf("%w: appSpec missing", errInvalidSpec)
	}
	// The environment goes to the app by the name deployment/app.yaml gives it, which the pipeline passes.
	if !environmentName.MatchString(s.Environment) || s.Environment == "prod" {
		return fmt.Errorf(
			"%w: %q is not an environment's name, such as production or tt02",
			errInvalidSpec,
			s.Environment,
		)
	}
	return nil
}

// Render gives the app's HelmRelease. Its name, labels and annotations are those of a v8 app's, which the gateway,
// Designer's deploy events and undeploy rely on, so a release moves between v8 and v9 in place.
//
// version is the contract's runtime version the spec has, with the app's ports, routes and health checks.
// subscriptionKey is the app's APIM subscription key. The chart writes it into a Secret in the platform proxy's
// namespace, which adds it to the app's requests to Altinn Platform. It is not part of the App spec, since the App
// spec goes on the HelmRelease as an annotation.
func Render(version app.RuntimeVersion, spec AppSpec, subscriptionKey string) (*helmv2.HelmRelease, error) {
	if err := spec.validate(); err != nil {
		return nil, err
	}
	if version.Version != spec.RuntimeVersion {
		return nil, fmt.Errorf("%w: the spec has runtime version %d, the contract's %d", errInvalidSpec,
			spec.RuntimeVersion, version.Version)
	}
	appSpec, err := app.ParseAppSpec(string(spec.Declared))
	if err != nil {
		return nil, fmt.Errorf("%w: %w", errInvalidSpec, err)
	}
	specJSON, err := json.Marshal(AppSpecDocument{APIVersion: AppSpecAPIVersion, Kind: AppSpecKind, Spec: spec})
	if err != nil {
		return nil, fmt.Errorf("encode the App spec: %w", err)
	}
	result, err := values(version, spec, appSpec.Spec.ForEnvironment(spec.Environment), subscriptionKey)
	if err != nil {
		return nil, err
	}
	valuesJSON, err := json.Marshal(result)
	if err != nil {
		return nil, fmt.Errorf("encode the values: %w", err)
	}

	annotations := map[string]string{AppSpecAnnotation: string(specJSON)}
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

func labels(spec AppSpec) map[string]string {
	return map[string]string{
		"altinn.studio/managed-by":         "altinn-studio",
		"altinn.studio/source-environment": spec.StudioEnvironment,
		"altinn.studio/build-id":           spec.Deploy.BuildID,
		"altinn.studio/org":                spec.Org,
		"altinn.studio/app":                spec.App,
	}
}

// The app's host name in a runtime environment.
func hostName(environment string) string {
	switch environment {
	case "production":
		return "altinn.no"
	case "tt02":
		return "tt02.altinn.no"
	default:
		return environment + ".altinn.cloud"
	}
}

// routeMatch is the gateway's rule for the routes: each path with what follows it, and the path without its last
// slash. All of them lead to one port, the one the app's Service leads to.
func routeMatch(version app.RuntimeVersion, spec AppSpec) (string, int, error) {
	if len(version.Routes) == 0 {
		return "", 0, fmt.Errorf("%w: runtime version %d has no route", errInvalidSpec, version.Version)
	}
	host := fmt.Sprintf("%s.apps.%s", spec.Org, hostName(spec.Environment))
	placeholders := strings.NewReplacer("{org}", spec.Org, "{app}", spec.App)
	rules := make([]string, 0, 2*len(version.Routes))
	for _, route := range version.Routes {
		if route.Port != version.Routes[0].Port {
			return "", 0, fmt.Errorf("%w: the routes lead to more than one port", errInvalidSpec)
		}
		path := placeholders.Replace(route.Path)
		rules = append(rules,
			fmt.Sprintf("Host(`%s`)&&PathPrefix(`%s`)", host, path),
			fmt.Sprintf("Host(`%s`)&&Path(`%s`)", host, strings.TrimSuffix(path, "/")),
		)
	}
	for _, port := range version.Ports {
		if port.Name == version.Routes[0].Port {
			return strings.Join(rules, "||"), port.Number, nil
		}
	}
	return "", 0, fmt.Errorf("%w: the route's port %s is not one of the ports", errInvalidSpec, version.Routes[0].Port)
}

func values(
	version app.RuntimeVersion,
	spec AppSpec,
	settings app.Settings,
	subscriptionKey string,
) (map[string]any, error) {
	release := spec.ReleaseName()
	match, routedPort, err := routeMatch(version, spec)
	if err != nil {
		return nil, err
	}
	ports := make([]any, 0, len(version.Ports))
	for _, port := range version.Ports {
		ports = append(ports, map[string]any{"name": port.Name, "port": port.Number})
	}
	health := map[string]any{}
	for name, check := range map[string]app.HealthCheck{
		"startup": version.Health.Startup, "readiness": version.Health.Readiness, "liveness": version.Health.Liveness,
	} {
		health[name] = map[string]any{"port": check.Port, "path": check.Path}
	}
	result := map[string]any{
		"runtimeVersion": spec.RuntimeVersion,
		"app": map[string]any{
			"org": spec.Org, "name": spec.App, "version": spec.Image.Tag, "environment": spec.Environment,
		},
		"ports":  ports,
		"health": health,
		"image": map[string]any{
			"repository":  spec.Image.Repository,
			"tag":         spec.Image.Tag,
			"pullSecrets": []any{},
		},
		// The gateway reads these from the pod template to tell Designer which deploy runs.
		"podAnnotations": map[string]any{
			"altinn.studio/deployment-id":      spec.Deploy.DeploymentID,
			"altinn.studio/build-id":           spec.Deploy.BuildID,
			"altinn.studio/source-environment": spec.StudioEnvironment,
		},
		"service": map[string]any{"name": release, "internalPort": routedPort},
		"ingressRoute": map[string]any{
			"tls":  map[string]any{},
			"name": spec.Org + "-" + spec.App + "-ingress-route",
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
	return result, nil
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
		if horizontal.Autoscaling.CPUUtilization != nil {
			autoscaling["avgCpuUtilization"] = *horizontal.Autoscaling.CPUUtilization
		}
		result["autoscaling"] = autoscaling
	}
	if vertical := scaling.Vertical; vertical != nil && vertical.Fixed != nil {
		resources := map[string]any{}
		for name, amounts := range map[string]*app.ComputeResources{
			"requests": vertical.Fixed.Requests, "limits": vertical.Fixed.Limits,
		} {
			if amounts == nil {
				continue
			}
			set := map[string]any{}
			if amounts.CPU != "" {
				set["cpu"] = amounts.CPU
			}
			if amounts.Memory != "" {
				set["memory"] = amounts.Memory
			}
			resources[name] = set
		}
		result["resources"] = resources
	}
}

// ReadAppSpec reads the App spec from a HelmRelease that Render wrote.
func ReadAppSpec(helmRelease *helmv2.HelmRelease) (AppSpec, error) {
	value, ok := helmRelease.Annotations[AppSpecAnnotation]
	if !ok {
		return AppSpec{}, fmt.Errorf("%w: %s", errNoAppSpec, helmRelease.Name)
	}
	var document AppSpecDocument
	if err := json.Unmarshal([]byte(value), &document); err != nil {
		return AppSpec{}, fmt.Errorf("%w: %s: %w", errInvalidSpec, helmRelease.Name, err)
	}
	if document.APIVersion != AppSpecAPIVersion || document.Kind != AppSpecKind {
		return AppSpec{}, fmt.Errorf(
			"%w: %s has %s %s, which this reader does not know",
			errInvalidSpec, helmRelease.Name, document.APIVersion, document.Kind,
		)
	}
	return document.Spec, nil
}
