package kubernetes

import (
	"errors"
	"strings"
	"testing"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/runtime"
	"k8s.io/apimachinery/pkg/runtime/schema"
	"k8s.io/client-go/discovery/cached/memory"
	fakediscovery "k8s.io/client-go/discovery/fake"
	fakedynamic "k8s.io/client-go/dynamic/fake"
	"k8s.io/client-go/restmapper"
	clienttesting "k8s.io/client-go/testing"
)

func TestObjectsManifestRendersTypedAndUnstructuredObjects(t *testing.T) {
	t.Parallel()

	manifest, err := ObjectsManifest([]runtime.Object{
		&corev1.Namespace{
			TypeMeta: metav1.TypeMeta{APIVersion: "v1", Kind: "Namespace"},
			ObjectMeta: metav1.ObjectMeta{
				Name: "runtime-test",
			},
		},
		&unstructured.Unstructured{Object: map[string]any{
			"apiVersion": "v1",
			"kind":       "ConfigMap",
			"metadata": map[string]any{
				"name":      "settings",
				"namespace": "runtime-test",
			},
		}},
	})
	if err != nil {
		t.Fatalf("ObjectsManifest() error = %v", err)
	}

	for _, want := range []string{
		"kind: Namespace",
		"name: runtime-test",
		"---\n",
		"kind: ConfigMap",
		"namespace: runtime-test",
	} {
		if !strings.Contains(manifest, want) {
			t.Fatalf("ObjectsManifest() missing %q:\n%s", want, manifest)
		}
	}
}

func TestObjectToUnstructuredRejectsNil(t *testing.T) {
	t.Parallel()

	if _, err := ObjectToUnstructured(nil); err == nil || !errors.Is(err, errObjectRequired) {
		t.Fatalf("ObjectToUnstructured(nil) error = %v, want %v", err, errObjectRequired)
	}
}

// Applying the fixture again puts back the fields a test applied as another field manager: devenv applies with force.
// Without it, the API server answers a conflict, and the cluster does not start again.
func TestApplyUnstructuredTakesBackTheFixturesFields(t *testing.T) {
	gvr := schema.GroupVersionResource{Group: "source.toolkit.fluxcd.io", Version: "v1", Resource: "ocirepositories"}
	discovery := &fakediscovery.FakeDiscovery{Fake: &clienttesting.Fake{Resources: []*metav1.APIResourceList{{
		GroupVersion: gvr.GroupVersion().String(),
		APIResources: []metav1.APIResource{{Name: gvr.Resource, Kind: "OCIRepository", Namespaced: true}},
	}}}}
	dynamicClient := fakedynamic.NewSimpleDynamicClientWithCustomListKinds(runtime.NewScheme(),
		map[schema.GroupVersionResource]string{gvr: "OCIRepositoryList"})
	var options []metav1.PatchOptions
	dynamicClient.PrependReactor("patch", "ocirepositories",
		func(action clienttesting.Action) (bool, runtime.Object, error) {
			patch, ok := action.(clienttesting.PatchActionImpl)
			if !ok {
				t.Fatalf("action %T is not a patch", action)
			}
			options = append(options, patch.PatchOptions)
			return true, &unstructured.Unstructured{}, nil
		})
	client := &KubernetesClient{
		dynamicClient: dynamicClient,
		mapper:        restmapper.NewDeferredDiscoveryRESTMapper(memory.NewMemCacheClient(discovery)),
	}
	object := &unstructured.Unstructured{Object: map[string]any{
		"apiVersion": gvr.GroupVersion().String(), "kind": "OCIRepository",
		"metadata": map[string]any{"name": "app-chart", "namespace": "default"},
	}}

	if _, err := client.applyUnstructured(t.Context(), object); err != nil {
		t.Fatal(err)
	}

	if len(options) != 1 || options[0].FieldManager != fixtureFieldManager || options[0].Force == nil ||
		!*options[0].Force {
		t.Errorf("applied with %+v, want the fixture's field manager, forced", options)
	}
}

// A HelmRelease's chart comes from its chart's sourceRef, or from its chartRef, as a release on the ring's
// OCIRepository has it.
func TestSourceRefMapReadsAHelmReleasesChartSource(t *testing.T) {
	for name, tt := range map[string]struct {
		spec map[string]any
		want string
	}{
		"chart": {
			spec: map[string]any{"chart": map[string]any{"spec": map[string]any{
				"sourceRef": map[string]any{"kind": "HelmRepository", "name": "altinn-charts"},
			}}},
			want: "HelmRepository/altinn-charts",
		},
		"chartRef": {
			spec: map[string]any{"chartRef": map[string]any{"kind": "OCIRepository", "name": "app-chart"}},
			want: "OCIRepository/app-chart",
		},
	} {
		t.Run(name, func(t *testing.T) {
			ref, found, err := sourceRefMap("helmreleases", "app", map[string]any{"spec": tt.spec})
			if err != nil || !found {
				t.Fatalf("found %v, error %v", found, err)
			}
			if got := getString(ref, "kind") + "/" + getString(ref, "name"); got != tt.want {
				t.Errorf("source = %s, want %s", got, tt.want)
			}
		})
	}
}
