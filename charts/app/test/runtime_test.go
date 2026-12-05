package charttest

import (
	"bytes"
	"os"
	"path/filepath"
	"reflect"
	"slices"
	"strings"
	"testing"

	appcontract "altinn.studio/app-contract"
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
	v9, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"), fixture.RuntimeVersion)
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

// Version 9's setup gives what the contract says: every startup value, from the pod or from the runtime syncroot's
// ConfigMap, and the runtime directory with its subdirectories.
func TestRuntimeVersion9MatchesTheContract(t *testing.T) {
	chart, _, fixtures := setup(t)
	contract, err := appcontract.Load()
	if err != nil {
		t.Fatal(err)
	}
	version, ok := contract.RuntimeVersion(9)
	if !ok {
		t.Fatal("the contract has no runtime version 9")
	}
	fixture := runtimeFixture(t, fixtures)
	helmRelease, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"), 9)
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

	var pod struct {
		Spec struct {
			Template struct {
				Spec struct {
					Containers []struct {
						Env     []struct{ Name string } `json:"env"`
						EnvFrom []struct {
							ConfigMapRef struct{ Name string } `json:"configMapRef"`
						} `json:"envFrom"`
						VolumeMounts []struct {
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

	var given []string
	for _, variable := range container.Env {
		given = append(given, variable.Name)
	}
	for name, value := range configMap.Data {
		given = append(given, name)
		if want := contract.StartupValues[name].Deployed.Value; want != "" && value != want {
			t.Errorf("%s is %q, the contract says %q", name, value, want)
		}
	}
	slices.Sort(given)
	want := slices.Sorted(slices.Values(version.Setup.StartupValues))
	if !slices.Equal(given, want) {
		t.Errorf("startup values:\n  given: %v\n  contract: %v", given, want)
	}

	mounts := map[string]string{}
	for _, mount := range container.VolumeMounts {
		mounts[mount.Name] = mount.MountPath
	}
	if got, want := mounts["runtime-directory"], contract.StartupValues["ALTINN_RUNTIME_DIRECTORY"].Deployed.Value; got != want {
		t.Errorf("the runtime directory is at %s, the contract says %s", got, want)
	}
	if got, want := mounts["datakeys"], contract.StartupValues["ALTINN_KEYS_DIRECTORY"].Deployed.Value; got != want {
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
	directories := map[string]appcontract.Subdirectory{
		"runtimeConfiguration": contract.RuntimeDirectory.RuntimeConfiguration,
		"appSecrets":           contract.RuntimeDirectory.AppSecrets,
		"provisionedSecrets":   contract.RuntimeDirectory.ProvisionedSecrets,
	}
	for _, kind := range version.Setup.RuntimeDirectory {
		for _, file := range directories[kind].Files {
			// Nothing in the runtime cluster provides the service owner's file yet, so the chart mounts none.
			if file.Name != "30-service-owner.json" {
				files = append(files, directories[kind].Name+"/"+file.Name)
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
	helmRelease, err := deploy.BuildRuntimeHelmRelease(fixture.In("tt02"), 9)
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
