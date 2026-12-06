package charttest

import (
	"bytes"
	"fmt"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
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

// Version 9's setup gives what the contract says: every startup value from its source, from the pod or from the
// runtime syncroot's ConfigMap, the runtime directory with its subdirectories, and the pod's port and probes.
func TestRuntimeVersion9MatchesTheContract(t *testing.T) {
	chart, _, fixtures := setup(t)
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	version, ok := contract.RuntimeVersion(9)
	if !ok {
		t.Fatal("the contract has no runtime version 9")
	}
	fixture := runtimeFixture(t, fixtures)
	helmRelease, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"))
	if err != nil {
		t.Fatal(err)
	}
	manifests, err := deploy.Render(chart, helmRelease)
	if err != nil {
		t.Fatal(err)
	}
	deployment := document(t, manifests, "Deployment")
	root, _ := deploy.RepositoryRoot()
	data, err := os.ReadFile(filepath.Join(root, "infra/runtime/syncroot/base/app-runtime-9.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	var configMap struct {
		Data map[string]string `json:"data"`
	}
	if err := yaml.Unmarshal(data, &configMap); err != nil {
		t.Fatal(err)
	}

	type probe struct {
		HTTPGet struct {
			Port any    `json:"port"`
			Path string `json:"path"`
		} `json:"httpGet"`
	}
	var pod struct {
		Spec struct {
			Template struct {
				Spec struct {
					Containers []struct {
						Env []struct {
							Name      string `json:"name"`
							Value     string `json:"value"`
							ValueFrom struct {
								FieldRef struct {
									FieldPath string `json:"fieldPath"`
								} `json:"fieldRef"`
							} `json:"valueFrom"`
						} `json:"env"`
						EnvFrom []struct {
							ConfigMapRef struct{ Name string } `json:"configMapRef"`
						} `json:"envFrom"`
						Ports []struct {
							Name          string `json:"name"`
							ContainerPort int    `json:"containerPort"`
						} `json:"ports"`
						StartupProbe   probe `json:"startupProbe"`
						ReadinessProbe probe `json:"readinessProbe"`
						LivenessProbe  probe `json:"livenessProbe"`
						VolumeMounts   []struct {
							Name      string `json:"name"`
							MountPath string `json:"mountPath"`
						} `json:"volumeMounts"`
					} `json:"containers"`
					Volumes []struct {
						Name      string `json:"name"`
						Projected struct {
							Sources []map[string]struct {
								Items []struct{ Path string } `json:"items"`
							} `json:"sources"`
						} `json:"projected"`
					} `json:"volumes"`
				} `json:"spec"`
			} `json:"template"`
		} `json:"spec"`
	}
	if err := yaml.Unmarshal(deployment, &pod); err != nil {
		t.Fatal(err)
	}
	container := pod.Spec.Template.Spec.Containers[0]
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
	for _, value := range version.StartupValues {
		want = append(want, value.Name)
		source := value.Deployed
		index, set := inPod[value.Name]
		var got string
		if set {
			got = container.Env[index].Value
		} else {
			got = configMap.Data[value.Name]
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

	// The health checks call the contract's paths on the ports it names, which the container has.
	ports := map[string]int{}
	for _, port := range container.Ports {
		ports[port.Name] = port.ContainerPort
	}
	for _, port := range version.Ports {
		if ports[port.Name] != port.Number {
			t.Errorf("the port %s is %d, the contract says %d", port.Name, ports[port.Name], port.Number)
		}
	}
	if len(ports) != len(version.Ports) {
		t.Errorf("ports: %v, the contract has %d", ports, len(version.Ports))
	}
	for _, pair := range []struct {
		got   probe
		check app.HealthCheck
		name  string
	}{
		{container.StartupProbe, version.Health.Startup, "startup"},
		{container.ReadinessProbe, version.Health.Readiness, "readiness"},
		{container.LivenessProbe, version.Health.Liveness, "liveness"},
	} {
		if pair.got.HTTPGet.Path != pair.check.Path || fmt.Sprint(pair.got.HTTPGet.Port) != pair.check.Port {
			t.Errorf("the %s check calls %s on %v, the contract says %s on %s",
				pair.name, pair.got.HTTPGet.Path, pair.got.HTTPGet.Port, pair.check.Path, pair.check.Port)
		}
	}

	// The routes lead to their port through the Service.
	var service struct {
		Spec struct {
			Ports []struct {
				TargetPort any `json:"targetPort"`
			} `json:"ports"`
		} `json:"spec"`
	}
	if err := yaml.Unmarshal(document(t, manifests, "Service"), &service); err != nil {
		t.Fatal(err)
	}
	ingressRoute := string(document(t, manifests, "IngressRoute"))
	for _, route := range version.Routes {
		if got := fmt.Sprint(service.Spec.Ports[0].TargetPort); got != route.Port && got != fmt.Sprint(ports[route.Port]) {
			t.Errorf("the Service leads to %s, the route to %s", got, route.Port)
		}
		if path := placeholders.Replace(route.Path); !strings.Contains(ingressRoute, "PathPrefix(`"+path+"`)") {
			t.Errorf("no route for %s: %s", path, ingressRoute)
		}
	}

	directories := map[string]string{}
	for _, value := range version.StartupValues {
		if value.Deployed.Value != nil {
			directories[value.Name] = *value.Deployed.Value
		}
	}
	mounts := map[string]string{}
	for _, mount := range container.VolumeMounts {
		mounts[mount.Name] = mount.MountPath
	}
	if got, want := mounts["runtime-directory"], directories["ALTINN_RUNTIME_DIRECTORY"]; got != want {
		t.Errorf("the runtime directory is at %s, the contract says %s", got, want)
	}
	if got, want := mounts["datakeys"], directories["ALTINN_KEYS_DIRECTORY"]; got != want {
		t.Errorf("the keys are at %s, the contract says %s", got, want)
	}

	var paths []string
	for _, volume := range pod.Spec.Template.Spec.Volumes {
		if volume.Name != "runtime-directory" {
			continue
		}
		for _, source := range volume.Projected.Sources {
			for _, projected := range source {
				for _, item := range projected.Items {
					paths = append(paths, item.Path)
				}
			}
		}
	}
	var files []string
	for _, directory := range []app.Subdirectory{
		version.RuntimeDirectory.RuntimeConfiguration,
		version.RuntimeDirectory.AppSecrets,
		version.RuntimeDirectory.ProvisionedSecrets,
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

// document returns the first rendered object of the kind.
func document(t *testing.T, manifests []byte, kind string) []byte {
	t.Helper()
	for _, part := range bytes.Split(manifests, []byte("\n---")) {
		var object struct {
			Kind string `json:"kind"`
		}
		if yaml.Unmarshal(part, &object) == nil && object.Kind == kind {
			return part
		}
	}
	t.Fatalf("no %s rendered", kind)
	return nil
}

// The platform proxy reads a v9 app's key from a Secret in its own namespace, named after the release
// (src/Runtime/platform-proxy). The app's pods get no key.
func TestRuntimeVersion9GivesThePlatformProxyTheKey(t *testing.T) {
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
	type secretObject struct {
		Metadata struct {
			Name      string            `json:"name"`
			Namespace string            `json:"namespace"`
			Labels    map[string]string `json:"labels"`
		} `json:"metadata"`
		StringData map[string]string `json:"stringData"`
	}
	var secret secretObject
	for _, part := range bytes.Split(manifests, []byte("\n---")) {
		var object secretObject
		if yaml.Unmarshal(part, &object) == nil && object.Metadata.Namespace == "runtime-platform-proxy" {
			secret = object
			break
		}
	}
	if secret.Metadata.Namespace == "" {
		t.Fatal("no Secret in runtime-platform-proxy")
	}
	if secret.Metadata.Name != fixture.Org+"-"+fixture.App {
		t.Errorf("the Secret is named %s", secret.Metadata.Name)
	}
	if len(secret.Metadata.Labels) != 0 || len(secret.StringData) != 1 ||
		secret.StringData["apim-subscription-key"] != deploy.SubscriptionKey {
		t.Errorf("the Secret is %+v", secret)
	}
	if bytes.Contains(document(t, manifests, "Deployment"), []byte(deploy.SubscriptionKey)) {
		t.Error("the Deployment holds the key")
	}
}
