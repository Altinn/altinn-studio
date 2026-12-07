package kind

import (
	"strings"
	"testing"

	"sigs.k8s.io/yaml"

	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/resource"
)

// The cluster gives apps the syncroot's objects, pointed at the chart in its registry.
func TestAppsRuntimeManifest(t *testing.T) {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		t.Fatal(err)
	}
	version, err := chartVersion(root + "/charts/app")
	if err != nil {
		t.Fatal(err)
	}

	manifest, err := appsRuntimeManifest(root, version)
	if err != nil {
		t.Fatal(err)
	}

	kinds := manifestObjects(t, manifest)
	for _, want := range []string{"ConfigMap/app-runtime-9", "OCIRepository/app-chart", "Namespace/runtime-platform-proxy"} {
		if kinds[want] == nil {
			t.Errorf("no %s", want)
		}
	}
	spec, specOK := kinds["OCIRepository/app-chart"]["spec"].(map[string]any)
	ref, refOK := spec["ref"].(map[string]any)
	if !specOK || !refOK {
		t.Fatalf("the OCIRepository has no spec or ref: %v", kinds["OCIRepository/app-chart"])
	}
	if spec["url"] != AppChartURL || ref["tag"] != version || spec["insecure"] != true {
		t.Errorf("the OCIRepository does not follow the chart in the registry: %v", spec)
	}
	if strings.Contains(manifest, "${") {
		t.Error("the manifest has a substitution left")
	}
}

// What apps need depends on the chart and the stand-in being in the registry, on apps-config, and on what the
// platform gives apps.
func TestAppsResources(t *testing.T) {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		t.Fatal(err)
	}
	base := &resource.KubernetesObjectSet{Name: "base"}
	resources, err := appsResources(root, resource.RefID("cluster"), resource.RefID("registry"), base)
	if err != nil {
		t.Fatal(err)
	}
	sets := map[string]*resource.KubernetesObjectSet{}
	for _, res := range resources {
		if set, ok := res.(*resource.KubernetesObjectSet); ok {
			sets[set.Name] = set
		}
	}
	runtime, platform := sets[appsRuntimeName], sets[appsPlatformName]
	if runtime == nil || platform == nil || len(runtime.DependsOn) != 5 {
		t.Fatalf("the apps' object sets are %v", sets)
	}
	objects := manifestObjects(t, platform.Manifest)
	for _, want := range []string{"PersistentVolumeClaim/keys", "Secret/accesstoken", "Secret/altinn-appsettings-secret"} {
		if objects[want] == nil {
			t.Errorf("the platform's objects have no %s", want)
		}
	}
	if (&KindContainerRuntime{}).AppsRef().ID() != runtime.ID() {
		t.Error("AppsRef does not name the apps' object set")
	}
}

// manifestObjects gives the manifest's objects by kind and name.
func manifestObjects(t *testing.T, manifest string) map[string]map[string]any {
	t.Helper()
	kinds := map[string]map[string]any{}
	for document := range strings.SplitSeq(manifest, "\n---\n") {
		var object map[string]any
		if err := yaml.Unmarshal([]byte(document), &object); err != nil {
			t.Fatalf("a document is not YAML: %v", err)
		}
		if object == nil {
			continue
		}
		metadata, metadataOK := object["metadata"].(map[string]any)
		kind, kindOK := object["kind"].(string)
		name, nameOK := metadata["name"].(string)
		if !metadataOK || !kindOK || !nameOK {
			t.Fatalf("a document has no kind or name: %v", object)
		}
		kinds[kind+"/"+name] = object
	}
	return kinds
}
