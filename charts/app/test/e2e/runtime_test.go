//go:build e2e

package e2e

import (
	"context"
	"fmt"
	"path/filepath"
	"strings"
	"testing"

	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/runtime/schema"
	"k8s.io/apimachinery/pkg/types"

	"altinn.studio/app-chart/test/deploy"
)

const proxyNamespace = "runtime-platform-proxy"

var (
	namespaces = schema.GroupVersionResource{Version: "v1", Resource: "namespaces"}
	secrets    = schema.GroupVersionResource{Version: "v1", Resource: "secrets"}
	configMaps = schema.GroupVersionResource{Version: "v1", Resource: "configmaps"}
)

// runtimeHelmRelease is the HelmRelease the renderer writes for a release of the fixture with a runtime version.
func (c *cluster) runtimeHelmRelease(t *testing.T, fixture, environment string) *unstructured.Unstructured {
	t.Helper()
	object, err := deploy.BuildRuntimeHelmRelease(c.fixtures[fixture].In(environment), c.fixtures[fixture].RuntimeVersion)
	if err != nil {
		t.Fatal(err)
	}
	values := object["spec"].(map[string]any)["values"].(map[string]any)
	image := values["image"].(map[string]any)
	repository, tag, _ := strings.Cut(c.image, ":")
	image["repository"], image["tag"] = repository, tag
	values["ipv6"] = map[string]any{"enabled": false}
	return &unstructured.Unstructured{Object: object}
}

// runtimeVersion9 gives the cluster what version 9's setup reads: the syncroot's ConfigMap of startup values, and the
// app's secrets and app codes, which the runtime operator writes.
func (c *cluster) runtimeVersion9(t *testing.T, release string) {
	t.Helper()
	c.apply(t, configMaps, c.syncrootObject(t, "app-runtime-9.yaml", nil))
	appSecrets := &unstructured.Unstructured{Object: map[string]any{
		"apiVersion": "v1", "kind": "Secret",
		"metadata":   map[string]any{"name": release + "-deployment-app-secrets", "namespace": namespace},
		"stringData": map[string]any{"secrets.json": "{}"},
	}}
	c.apply(t, secrets, appSecrets)
	patch := `{"stringData":{"app-codes.json":"{\"AppCodes\":{}}"}}`
	_, err := c.client.Resource(secrets).Namespace(namespace).Patch(t.Context(), release+"-deployment-secrets",
		types.MergePatchType, []byte(patch), metav1.PatchOptions{})
	if err != nil {
		t.Fatalf("write the app codes: %v", err)
	}
}

func (c *cluster) proxyNamespace(t *testing.T, present bool) {
	t.Helper()
	client := c.client.Resource(namespaces)
	if present {
		object := &unstructured.Unstructured{Object: map[string]any{
			"apiVersion": "v1", "kind": "Namespace", "metadata": map[string]any{"name": proxyNamespace},
		}}
		_, err := client.Create(t.Context(), object, metav1.CreateOptions{})
		if err != nil && !apierrors.IsAlreadyExists(err) {
			t.Fatalf("create the namespace %s: %v", proxyNamespace, err)
		}
		return
	}
	err := client.Delete(t.Context(), proxyNamespace, metav1.DeleteOptions{})
	if err != nil && !apierrors.IsNotFound(err) {
		t.Fatalf("delete the namespace %s: %v", proxyNamespace, err)
	}
	c.waitFor(t, "the namespace "+proxyNamespace+" to go", func() (bool, error) {
		_, err := client.Get(context.Background(), proxyNamespace, metav1.GetOptions{})
		return apierrors.IsNotFound(err), nil
	})
}

func (c *cluster) proxySecret(t *testing.T, release string) (string, bool) {
	t.Helper()
	object, err := c.client.Resource(secrets).Namespace(proxyNamespace).Get(t.Context(), release, metav1.GetOptions{})
	if apierrors.IsNotFound(err) {
		return "", false
	}
	if err != nil {
		t.Fatalf("get the proxy's Secret: %v", err)
	}
	var secret corev1.Secret
	if err := runtimeDefaultConverter(object, &secret); err != nil {
		t.Fatal(err)
	}
	return string(secret.Data["apim-subscription-key"]), true
}

// podEnvironment lists the names of the environment variables of the release's Deployment's container.
func (c *cluster) podEnvironment(t *testing.T, release string) []string {
	t.Helper()
	deployment := c.get(t, schema.GroupVersionResource{Group: "apps", Version: "v1", Resource: "deployments"},
		release+"-deployment-v2")
	containers, _, _ := unstructured.NestedSlice(deployment.Object, "spec", "template", "spec", "containers")
	var names []string
	for _, variable := range containers[0].(map[string]any)["env"].([]any) {
		names = append(names, variable.(map[string]any)["name"].(string))
	}
	return names
}

// A release of runtime version 9 installs only where the platform proxy runs, since the chart writes the app's key
// into the proxy's namespace.
func TestRuntimeVersion9NeedsThePlatformProxy(t *testing.T) {
	c := connect(t)
	c.proxyNamespace(t, false)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), "at_ring1")
	c.followRing(t, "at_ring1", chart)

	helmRelease := c.runtimeHelmRelease(t, "runtime-version-9", "at22")
	c.apply(t, helmReleases, helmRelease)
	t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
	c.waitFor(t, "the install to fail for want of the namespace", func() (bool, error) {
		object := c.get(t, helmReleases, helmRelease.GetName())
		conditions, _, _ := unstructured.NestedSlice(object.Object, "status", "conditions")
		for _, condition := range conditions {
			message, _ := condition.(map[string]any)["message"].(string)
			if strings.Contains(message, `namespaces "`+proxyNamespace+`" not found`) {
				return true, nil
			}
		}
		return false, nil
	})
}

// A release moves from the v8 setup to version 9's and back as Helm upgrades: only the pods change, and the proxy's
// Secret comes and goes with version 9's setup.
func TestMoveBetweenSetupsInPlace(t *testing.T) {
	c := connect(t)
	c.proxyNamespace(t, true)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), "at_ring1")
	c.followRing(t, "at_ring1", chart)
	const release = "ttd-runtime-version-9"

	v8 := c.helmRelease(t, "runtime-version-9", "at22")
	c.apply(t, helmReleases, v8)
	t.Cleanup(func() { c.uninstall(t, v8.GetName()) })
	c.waitForRelease(t, v8.GetName(), chart.installedVersion())
	c.waitForPods(t, release)
	c.runtimeVersion9(t, release)
	before := c.objects(t, release)
	if _, ok := c.proxySecret(t, release); ok {
		t.Error("a v8 release has a Secret for the proxy")
	}

	v9 := c.runtimeHelmRelease(t, "runtime-version-9", "at22")
	c.apply(t, helmReleases, v9)
	c.waitForRevision(t, v9.GetName(), 2)
	c.waitForPods(t, release)
	inPlace(t, "v8 to v9", before, c.objects(t, release))
	if key, ok := c.proxySecret(t, release); !ok || key != deploy.SubscriptionKey {
		t.Errorf("the proxy's Secret: %q, %v", key, ok)
	}
	for _, name := range c.podEnvironment(t, release) {
		if strings.Contains(strings.ToLower(name), "subscription") || strings.HasPrefix(name, "PlatformSettings") {
			t.Errorf("a v9 pod gets %s", name)
		}
	}

	c.apply(t, helmReleases, c.helmRelease(t, "runtime-version-9", "at22"))
	c.waitForRevision(t, v8.GetName(), 3)
	c.waitForPods(t, release)
	inPlace(t, "v9 to v8", before, c.objects(t, release))
	if _, ok := c.proxySecret(t, release); ok {
		t.Error("the proxy's Secret stays after the release moves back to v8")
	}
}

// inPlace fails the test when anything but the pods was replaced, added or removed.
func inPlace(t *testing.T, move string, before, after []string) {
	t.Helper()
	gone, added := difference(before, after)
	for _, object := range append(gone, added...) {
		if !strings.HasPrefix(object, "Pod/") {
			t.Errorf("%s changed %s", move, object)
		}
	}
}

// waitForRevision waits until the HelmRelease is Ready on Helm revision revision.
func (c *cluster) waitForRevision(t *testing.T, name string, revision int64) {
	t.Helper()
	c.waitFor(t, fmt.Sprintf("the HelmRelease %s on revision %d", name, revision), func() (bool, error) {
		object := c.get(t, helmReleases, name)
		observed, _, _ := unstructured.NestedInt64(object.Object, "status", "observedGeneration")
		history, _, _ := unstructured.NestedSlice(object.Object, "status", "history")
		if observed != object.GetGeneration() || !ready(object) || len(history) == 0 {
			return false, nil
		}
		version, _, _ := unstructured.NestedInt64(history[0].(map[string]any), "version")
		return version == revision, nil
	})
}
