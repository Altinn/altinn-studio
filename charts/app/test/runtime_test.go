package charttest

import (
	"bytes"
	"encoding/json"
	"fmt"
	"maps"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
	appsv1 "k8s.io/api/apps/v1"
	corev1 "k8s.io/api/core/v1"
	"sigs.k8s.io/yaml"

	"altinn.studio/app-chart/test/deploy"
)

func runtimeFixture(t *testing.T, fixtures []deploy.Fixture) deploy.Fixture {
	t.Helper()
	for _, fixture := range fixtures {
		if fixture.Name == "runtime-version-9" {
			return fixture
		}
	}
	t.Fatal("no fixture runtime-version-9")
	return deploy.Fixture{}
}

// renderRuntime renders the release of the fixture runtime-version-9 in tt02, with runtime version 9's setup from
// the contract.
func renderRuntime(t *testing.T) (deploy.Fixture, app.RuntimeVersionSetup, []byte) {
	t.Helper()
	chart, _, fixtures := setup(t)
	fixture := runtimeFixture(t, fixtures)
	helmRelease, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"))
	if err != nil {
		t.Fatal(err)
	}
	manifests, err := deploy.Render(chart, helmRelease)
	if err != nil {
		t.Fatal(err)
	}
	return fixture, runtimeVersion9(t), manifests
}

// runtimeVersion9 is runtime version 9's setup in the contract.
func runtimeVersion9(t *testing.T) app.RuntimeVersionSetup {
	t.Helper()
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	setup, ok := contract.Find(9)
	if !ok {
		t.Fatal("the contract has no runtime version 9")
	}
	return setup
}

// objects reads the rendered objects of the kind.
func objects[T any](t *testing.T, manifests []byte, kind string) []T {
	t.Helper()
	var found []T
	for _, part := range bytes.Split(manifests, []byte("\n---")) {
		var object struct {
			Kind string `json:"kind"`
		}
		if yaml.Unmarshal(part, &object) != nil || object.Kind != kind {
			continue
		}
		var typed T
		if err := yaml.Unmarshal(part, &typed); err != nil {
			t.Fatal(err)
		}
		found = append(found, typed)
	}
	if len(found) == 0 {
		t.Fatalf("no %s rendered", kind)
	}
	return found
}

// object reads the first rendered object of the kind.
func object[T any](t *testing.T, manifests []byte, kind string) T {
	t.Helper()
	return objects[T](t, manifests, kind)[0]
}

// container is the app's container in the rendered Deployment.
func container(t *testing.T, manifests []byte) corev1.Container {
	t.Helper()
	return object[appsv1.Deployment](t, manifests, "Deployment").Spec.Template.Spec.Containers[0]
}

// A release moves between v8 and v9 in place only if both setups write the same HelmRelease apart from its values
// and annotations.
func TestBothSetupsWriteTheSameHelmRelease(t *testing.T) {
	_, pipeline, fixtures := setup(t)
	fixture := runtimeFixture(t, fixtures)
	v8, err := pipeline.BuildHelmRelease(fixture.In("tt02"))
	if err != nil {
		t.Fatal(err)
	}
	v9, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"))
	if err != nil {
		t.Fatal(err)
	}
	withoutValues := func(helmRelease map[string]any) map[string]any {
		spec := map[string]any{}
		for key, value := range helmRelease["spec"].(map[string]any) {
			if key != "values" {
				spec[key] = value
			}
		}
		// Go writes 5m as 5m0s.
		spec["interval"] = strings.TrimSuffix(spec["interval"].(string), "0s")
		metadata := map[string]any{}
		for key, value := range helmRelease["metadata"].(map[string]any) {
			if key != "annotations" {
				metadata[key] = value
			}
		}
		return map[string]any{
			"apiVersion": helmRelease["apiVersion"], "kind": helmRelease["kind"], "metadata": metadata, "spec": spec,
		}
	}
	if got, want := withoutValues(v9), withoutValues(v8); !reflect.DeepEqual(got, want) {
		t.Errorf("v9's HelmRelease differs from v8's:\n  v9: %v\n  v8: %v", got, want)
	}
}

// Version 9's startup values are the contract's, each from its source: from the pod, or from the runtime syncroot's
// ConfigMap. The pod has no others.
func TestRuntimeVersion9GivesTheContractsStartupValues(t *testing.T) {
	fixture, setup, manifests := renderRuntime(t)
	container := container(t, manifests)
	root, _ := deploy.RepositoryRoot()
	data, err := os.ReadFile(filepath.Join(root, "infra/runtime/syncroot/base/app-runtime-9.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	var configMap corev1.ConfigMap
	if err := yaml.Unmarshal(data, &configMap); err != nil {
		t.Fatal(err)
	}
	if len(container.EnvFrom) != 1 || container.EnvFrom[0].ConfigMapRef.Name != "app-runtime-9" {
		t.Errorf("envFrom: %+v", container.EnvFrom)
	}

	// The deploy's values, which the contract's templates refer to. The chart gives the pod its own id in
	// instanceID, which is the chart's own and not a startup value.
	const instanceID = "POD_UID"
	placeholders := strings.NewReplacer(
		"{org}", fixture.Org, "{app}", fixture.App, "{appVersion}", "release-tag", "{runtimeVersion}", "9",
		"{environment}", "tt02", "{instanceId}", "$("+instanceID+")",
	)
	inPod := map[string]int{}
	for index, variable := range container.Env {
		inPod[variable.Name] = index
	}
	if index, ok := inPod[instanceID]; !ok || container.Env[index].ValueFrom.FieldRef.FieldPath != "metadata.uid" {
		t.Errorf("the pod has no %s from its UID", instanceID)
	}
	var given, want []string
	for name := range configMap.Data {
		given = append(given, name)
	}
	for _, variable := range container.Env {
		if variable.Name != instanceID {
			given = append(given, variable.Name)
		}
	}
	for _, value := range setup.StartupValues {
		want = append(want, value.Name)
		source := value.Deployed
		index, set := inPod[value.Name]
		got := configMap.Data[value.Name]
		if set {
			got = container.Env[index].Value
		}
		switch {
		case source.Value != nil:
			if got != *source.Value {
				t.Errorf("%s is %q, the contract says %q", value.Name, got, *source.Value)
			}
		case source.ByEnvironment != nil:
			// The syncroot's base is for every environment but those the contract names, which overlays set.
			if got != source.ByEnvironment.Otherwise {
				t.Errorf("%s is %q, the contract says %q", value.Name, got, source.ByEnvironment.Otherwise)
			}
		case source.Format != nil:
			if want := placeholders.Replace(*source.Format); got != want {
				t.Errorf("%s is %q, the contract says %q", value.Name, got, want)
			}
		case source.Attributes != nil:
			attributes := make([]string, 0, len(source.Attributes))
			for _, attribute := range source.Attributes {
				attributes = append(attributes, attribute.Name+"="+placeholders.Replace(attribute.Value))
			}
			if want := strings.Join(attributes, ","); got != want {
				t.Errorf("%s is %q, the contract says %q", value.Name, got, want)
			}
		default:
			t.Errorf("%s has no source this test knows", value.Name)
		}
		// The pod sets the instance's id before the value that refers to it.
		if strings.Contains(got, "$("+instanceID+")") && (!set || inPod[instanceID] > index) {
			t.Errorf("%s refers to %s, which the pod does not set before it", value.Name, instanceID)
		}
	}
	slices.Sort(given)
	slices.Sort(want)
	if !slices.Equal(given, want) {
		t.Errorf("startup values:\n  given: %v\n  contract: %v", given, want)
	}
}

// Version 9's container listens on the contract's ports, its health checks call the contract's paths on them, and
// the routes lead to their port through the Service.
func TestRuntimeVersion9ListensWhereTheContractSays(t *testing.T) {
	fixture, setup, manifests := renderRuntime(t)
	container := container(t, manifests)
	ports := map[string]int32{}
	for _, port := range container.Ports {
		ports[port.Name] = port.ContainerPort
	}
	for _, port := range setup.Ports {
		if int(ports[port.Name]) != port.Number {
			t.Errorf("the port %s is %d, the contract says %d", port.Name, ports[port.Name], port.Number)
		}
	}
	if len(ports) != len(setup.Ports) {
		t.Errorf("ports: %v, the contract has %d", ports, len(setup.Ports))
	}
	for name, pair := range map[string]struct {
		got   *corev1.Probe
		check app.HealthCheck
	}{
		"startup":   {container.StartupProbe, setup.Health.Startup},
		"readiness": {container.ReadinessProbe, setup.Health.Readiness},
		"liveness":  {container.LivenessProbe, setup.Health.Liveness},
	} {
		if pair.got == nil || pair.got.HTTPGet.Path != pair.check.Path || pair.got.HTTPGet.Port.String() != pair.check.Port {
			t.Errorf("the %s check is %+v, the contract says %s on %s", name, pair.got, pair.check.Path, pair.check.Port)
		}
	}

	targetPort := object[corev1.Service](t, manifests, "Service").Spec.Ports[0].TargetPort.String()
	ingressRoute := fmt.Sprint(object[map[string]any](t, manifests, "IngressRoute")["spec"])
	placeholders := strings.NewReplacer("{org}", fixture.Org, "{app}", fixture.App)
	for _, route := range setup.Routes {
		if targetPort != route.Port && targetPort != fmt.Sprint(ports[route.Port]) {
			t.Errorf("the Service leads to %s, the route to %s", targetPort, route.Port)
		}
		if path := placeholders.Replace(route.Path); !strings.Contains(ingressRoute, "PathPrefix(`"+path+"`)") {
			t.Errorf("no route for %s: %s", path, ingressRoute)
		}
	}
}

// Version 9's runtime directory and keys are where the contract's startup values say, and the runtime directory has
// the contract's files.
func TestRuntimeVersion9MountsTheContractsRuntimeDirectory(t *testing.T) {
	_, setup, manifests := renderRuntime(t)
	pod := object[appsv1.Deployment](t, manifests, "Deployment").Spec.Template.Spec
	directories := map[string]string{}
	for _, value := range setup.StartupValues {
		if value.Deployed.Value != nil {
			directories[value.Name] = *value.Deployed.Value
		}
	}
	mounts := map[string]string{}
	for _, mount := range pod.Containers[0].VolumeMounts {
		mounts[mount.Name] = mount.MountPath
	}
	if got, want := mounts["runtime-directory"], directories["ALTINN_RUNTIME_DIRECTORY"]; got != want {
		t.Errorf("the runtime directory is at %s, the contract says %s", got, want)
	}
	if got, want := mounts["datakeys"], directories["ALTINN_KEYS_DIRECTORY"]; got != want {
		t.Errorf("the keys are at %s, the contract says %s", got, want)
	}

	var paths []string
	for _, volume := range pod.Volumes {
		if volume.Name != "runtime-directory" {
			continue
		}
		for _, source := range volume.Projected.Sources {
			var items []corev1.KeyToPath
			if source.ConfigMap != nil {
				items = source.ConfigMap.Items
			}
			if source.Secret != nil {
				items = source.Secret.Items
			}
			for _, item := range items {
				paths = append(paths, item.Path)
			}
		}
	}
	var files []string
	for _, directory := range []app.Subdirectory{
		setup.RuntimeDirectory.RuntimeConfiguration,
		setup.RuntimeDirectory.AppSecrets,
		setup.RuntimeDirectory.ProvisionedSecrets,
	} {
		for _, file := range directory.Files {
			// Nothing in the runtime cluster provides the service owner's file yet, so the chart mounts none.
			if file.Name != "30-service-owner.json" {
				files = append(files, directory.Name+"/"+file.Name)
			}
		}
	}
	slices.Sort(paths)
	slices.Sort(files)
	if !slices.Equal(paths, files) {
		t.Errorf("runtime directory:\n  mounted:  %v\n  contract: %v", paths, files)
	}
}

// The platform proxy reads a v9 app's key from a Secret in its own namespace, named after the release
// (src/Runtime/platform-proxy). The app's pods get no key.
func TestRuntimeVersion9GivesThePlatformProxyTheKey(t *testing.T) {
	fixture, _, manifests := renderRuntime(t)
	var secret *corev1.Secret
	for _, candidate := range objects[corev1.Secret](t, manifests, "Secret") {
		if candidate.Namespace == "runtime-platform-proxy" {
			secret = &candidate
		}
	}
	if secret == nil {
		t.Fatal("no Secret in runtime-platform-proxy")
	}
	if secret.Name != fixture.Org+"-"+fixture.App {
		t.Errorf("the Secret is named %s", secret.Name)
	}
	if len(secret.Labels) != 0 || len(secret.StringData) != 1 ||
		secret.StringData["apim-subscription-key"] != deploy.SubscriptionKey {
		t.Errorf("the Secret is %+v", secret)
	}
	if bytes.Contains(object[json.RawMessage](t, manifests, "Deployment"), []byte(deploy.SubscriptionKey)) {
		t.Error("the Deployment holds the key")
	}
}

// A limit without a request reaches the Deployment without the chart's default request, which could be above the
// limit. Kubernetes then takes the limit as the request.
func TestRuntimeVersion9LimitWithoutRequest(t *testing.T) {
	chart, _, fixtures := setup(t)
	app := runtimeFixture(t, fixtures).In("tt02")
	app.ImageLabels = map[string]string{
		"studio.altinn.app-runtime.version":       "9",
		"studio.altinn.forms-app.library.version": "9.0.0",
		"studio.altinn.app.spec": `{"apiVersion":"altinn.studio/v1","kind":"App",` +
			`"spec":{"scaling":{"vertical":{"fixed":{"limits":{"memory":"128Mi"}}}}}}`,
	}
	helmRelease, err := deploy.BuildRuntimeHelmRelease(app)
	if err != nil {
		t.Fatal(err)
	}
	manifests, err := deploy.Render(chart, helmRelease)
	if err != nil {
		t.Fatal(err)
	}
	resources := container(t, manifests).Resources
	if _, ok := resources.Requests[corev1.ResourceMemory]; ok || resources.Requests.Cpu().String() != "50m" ||
		resources.Limits.Memory().String() != "128Mi" {
		t.Errorf("resources %+v, want the default CPU request, no memory request and the memory limit", resources)
	}
}

// Version 9's container runs as Microsoft's app user with a read-only root file system, no capabilities and the
// runtime's default seccomp profile. /tmp is the only place it writes besides the keys.
func TestRuntimeVersion9RunsLocked(t *testing.T) {
	_, _, manifests := renderRuntime(t)
	pod := object[appsv1.Deployment](t, manifests, "Deployment").Spec.Template.Spec
	context := pod.Containers[0].SecurityContext
	if context == nil || context.RunAsUser == nil || *context.RunAsUser != 1654 ||
		context.RunAsGroup == nil || *context.RunAsGroup != 1654 ||
		context.RunAsNonRoot == nil || !*context.RunAsNonRoot ||
		context.AllowPrivilegeEscalation == nil || *context.AllowPrivilegeEscalation ||
		context.ReadOnlyRootFilesystem == nil || !*context.ReadOnlyRootFilesystem ||
		context.Capabilities == nil || !slices.Equal(context.Capabilities.Drop, []corev1.Capability{"ALL"}) ||
		len(context.Capabilities.Add) != 0 ||
		context.SeccompProfile == nil || context.SeccompProfile.Type != corev1.SeccompProfileTypeRuntimeDefault {
		t.Errorf("the container's security context is %+v", context)
	}
	// The pod's own settings would reach the containers Linkerd injects too.
	if pod.SecurityContext != nil && !reflect.DeepEqual(*pod.SecurityContext, corev1.PodSecurityContext{}) {
		t.Errorf("the pod has a security context: %+v", pod.SecurityContext)
	}
	writable := map[string]bool{}
	for _, mount := range pod.Containers[0].VolumeMounts {
		writable[mount.MountPath] = !mount.ReadOnly
	}
	if !writable["/tmp"] {
		t.Error("/tmp is not writable")
	}
	for _, volume := range pod.Volumes {
		if volume.Name == "tmp" && (volume.EmptyDir == nil || volume.EmptyDir.Medium != corev1.StorageMediumDefault) {
			t.Errorf("/tmp is %+v, not an emptyDir on the node's disk", volume.VolumeSource)
		}
	}
}

// An image Studio built with its default Dockerfile gives the release its packaging and base image, from the labels,
// through the renderer the deploy runs. The chart does not read them, so the manifests are those of the same release
// without them.
func TestRuntimeVersion9DefaultPackaging(t *testing.T) {
	chart, _, fixtures := setup(t)
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	plain := runtimeFixture(t, fixtures).In("tt02")
	packaged := plain
	packaged.ImageLabels = maps.Clone(plain.ImageLabels)
	packaged.ImageLabels[contract.ImageLabels.FormsAppPackaging] = "default"
	packaged.ImageLabels[contract.ImageLabels.FormsAppBaseImage] =
		"ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786"
	packaged.ImageLabels[contract.ImageLabels.FormsAppBaseImageLine] = "9-11.0"
	packaged.ImageLabels[contract.ImageLabels.FormsAppBaseImageRevision] = "20261209135312"

	var manifests [2][]byte
	var images [2]any
	for i, release := range []deploy.App{plain, packaged} {
		helmRelease, buildErr := deploy.BuildRuntimeHelmRelease(release)
		if buildErr != nil {
			t.Fatal(buildErr)
		}
		spec, _ := helmRelease["spec"].(map[string]any)
		values, _ := spec["values"].(map[string]any)
		images[i] = values["image"]
		if manifests[i], err = deploy.Render(chart, helmRelease); err != nil {
			t.Fatal(err)
		}
	}

	want := map[string]any{"base": map[string]any{
		"reference": "ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786",
		"line":      "9-11.0",
		"revision":  "20261209135312",
	}}
	if plainImage, _ := images[0].(map[string]any); plainImage["defaultPackaging"] != nil {
		t.Errorf("the release without the labels has the image values %v", plainImage)
	}
	if packagedImage, _ := images[1].(map[string]any); !reflect.DeepEqual(packagedImage["defaultPackaging"], want) {
		t.Errorf("the release's image.defaultPackaging is %v", packagedImage["defaultPackaging"])
	}
	if !bytes.Equal(manifests[0], manifests[1]) {
		t.Error("the chart renders a release with default packaging differently")
	}
}
