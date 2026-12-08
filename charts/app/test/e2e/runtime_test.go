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
	return c.renderedHelmRelease(t, c.fixtures[fixture].In(environment))
}

// singleInstance is the app spec of an app that runs as a single instance.
const singleInstance = `{"scaling":{"horizontal":{"single":{}}}}`

// withSpec is the HelmRelease of a forms app's release of the fixture on runtime version 9, with the app spec.
func (c *cluster) withSpec(t *testing.T, fixture, environment, spec string) *unstructured.Unstructured {
	t.Helper()
	app := c.fixtures[fixture].In(environment)
	app.ImageLabels = map[string]string{
		"studio.altinn.app-runtime.version":       "9",
		"studio.altinn.forms-app.library.version": "9.0.0",
		"studio.altinn.app.spec":                  `{"apiVersion":"altinn.studio/v1","kind":"App","spec":` + spec + `}`,
	}
	return c.renderedHelmRelease(t, app)
}

func (c *cluster) renderedHelmRelease(t *testing.T, app deploy.App) *unstructured.Unstructured {
	t.Helper()
	return c.renderedWithImage(t, app, c.image)
}

func (c *cluster) renderedWithImage(t *testing.T, app deploy.App, ref string) *unstructured.Unstructured {
	t.Helper()
	object, err := deploy.BuildRuntimeHelmRelease(app)
	if err != nil {
		t.Fatal(err)
	}
	values := object["spec"].(map[string]any)["values"].(map[string]any)
	image := values["image"].(map[string]any)
	repository, tag, _ := strings.Cut(ref, ":")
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
	// The chart writes the Secret, so a release that is installing may not have it yet.
	patch := `{"stringData":{"app-codes.json":"{\"AppCodes\":{}}"}}`
	c.waitFor(t, "the app codes to be written", func() (bool, error) {
		_, err := c.client.Resource(secrets).Namespace(namespace).Patch(context.Background(),
			release+"-deployment-secrets", types.MergePatchType, []byte(patch), metav1.PatchOptions{})
		if apierrors.IsNotFound(err) {
			return false, nil
		}
		return err == nil, err
	})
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

// A release of runtime version 9 installs only where the platform proxy runs, since the chart writes the app's key
// into the proxy's namespace.
func TestRuntimeVersion9NeedsThePlatformProxy(t *testing.T) {
	c := connect(t)
	c.proxyNamespace(t, false)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.16.0"), "at_ring1")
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
	c, chart := alongside(t, "setups")
	release := c.release("runtime-version-9")

	v8 := c.helmRelease(t, "runtime-version-9", "at22")
	c.apply(t, helmReleases, v8)
	t.Cleanup(func() { c.uninstall(t, v8.GetName()) })
	c.waitForRelease(t, v8.GetName(), chart.installedVersion())
	c.waitForPods(t, release)
	c.isV8Environment(t, release)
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
	c.isV9RuntimeConfiguration(t, release)
	if key, ok := c.proxySecret(t, release); !ok || key != deploy.SubscriptionKey {
		t.Errorf("the proxy's Secret: %q, %v", key, ok)
	}
	environment := c.podEnvironmentValues(t, release)
	if version, _, _ := unstructured.NestedString(v9.Object, "spec", "values", "app", "version"); version == "" ||
		environment["ALTINN_APP_VERSION"] != version {
		t.Errorf("a v9 pod's ALTINN_APP_VERSION is %q, not the release's %q", environment["ALTINN_APP_VERSION"], version)
	}
	for name := range environment {
		if strings.Contains(strings.ToLower(name), "subscription") || strings.HasPrefix(name, "PlatformSettings") {
			t.Errorf("a v9 pod gets %s", name)
		}
	}

	c.apply(t, helmReleases, c.helmRelease(t, "runtime-version-9", "at22"))
	c.waitForRevision(t, v8.GetName(), 3)
	c.waitForPods(t, release)
	inPlace(t, "v9 to v8", before, c.objects(t, release))
	c.isV8Environment(t, release)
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

// waitForRevision waits until the HelmRelease is Ready on Helm revision revision, and calls each on every poll.
func (c *cluster) waitForRevision(t *testing.T, name string, revision int64, each ...func()) {
	t.Helper()
	var conditions []any
	defer func() {
		if t.Failed() {
			t.Logf("the HelmRelease %s: %v", name, conditions)
		}
	}()
	c.waitFor(t, fmt.Sprintf("the HelmRelease %s on revision %d", name, revision), func() (bool, error) {
		for _, call := range each {
			call()
		}
		object := c.get(t, helmReleases, name)
		conditions, _, _ = unstructured.NestedSlice(object.Object, "status", "conditions")
		observed, _, _ := unstructured.NestedInt64(object.Object, "status", "observedGeneration")
		history, _, _ := unstructured.NestedSlice(object.Object, "status", "history")
		if observed != object.GetGeneration() || !ready(object) || len(history) == 0 {
			return false, nil
		}
		version, _, _ := unstructured.NestedInt64(history[0].(map[string]any), "version")
		return version == revision, nil
	})
}

var (
	deployments = schema.GroupVersionResource{Group: "apps", Version: "v1", Resource: "deployments"}
	pods        = schema.GroupVersionResource{Version: "v1", Resource: "pods"}
)

// withDeploymentID gives the HelmRelease another deploy, which rolls the pods.
func withDeploymentID(helmRelease *unstructured.Unstructured, deploymentID string) *unstructured.Unstructured {
	values := helmRelease.Object["spec"].(map[string]any)["values"].(map[string]any)
	values["podAnnotations"].(map[string]any)["altinn.studio/deployment-id"] = deploymentID
	return helmRelease
}

// isSingleInstance fails the test unless the release's Deployment runs one replica, and stops it before it starts
// another.
func (c *cluster) isSingleInstance(t *testing.T, release string) {
	t.Helper()
	deployment := c.get(t, deployments, release+"-deployment-v2")
	strategy, _, _ := unstructured.NestedString(deployment.Object, "spec", "strategy", "type")
	replicas, _, _ := unstructured.NestedInt64(deployment.Object, "spec", "replicas")
	if strategy != "Recreate" || replicas != 1 {
		t.Errorf("a single instance's Deployment has the strategy %s and %d replicas", strategy, replicas)
	}
}

// livePods lists the release's pods that may still run a container, those shutting down included, by name and phase.
// It leaves out a pod in the phase Succeeded or Failed, whose containers have all stopped: Recreate starts the new pod
// as soon as the old one reaches such a phase, which is before the kubelet removes it.
func (c *cluster) livePods(t *testing.T, release string) []string {
	t.Helper()
	list, err := c.client.Resource(pods).Namespace(namespace).List(t.Context(),
		metav1.ListOptions{LabelSelector: "app=" + release + "-deployment"})
	if err != nil {
		t.Fatalf("list the pods: %v", err)
	}
	var live []string
	for _, pod := range list.Items {
		phase, _, _ := unstructured.NestedString(pod.Object, "status", "phase")
		if phase == string(corev1.PodSucceeded) || phase == string(corev1.PodFailed) {
			continue
		}
		live = append(live, pod.GetName()+" ("+phase+")")
	}
	return live
}

// A release of runtime version 9 moves between a fixed number of replicas and a single instance in place. A single
// instance has one pod, no autoscaler and no PodDisruptionBudget, and a deploy never runs two of its pods at once.
func TestMoveBetweenScalingsInPlace(t *testing.T) {
	c, chart := alongside(t, "scalings")
	release := c.release("runtime-version-9")

	// tt02 has a fixed number of replicas in the fixture's app spec.
	fixed := c.runtimeHelmRelease(t, "runtime-version-9", "tt02")
	c.apply(t, helmReleases, fixed)
	t.Cleanup(func() { c.uninstall(t, fixed.GetName()) })
	c.runtimeVersion9(t, release)
	c.waitForRelease(t, fixed.GetName(), chart.installedVersion())
	c.waitForPods(t, release)
	before := c.objects(t, release)

	c.apply(t, helmReleases, c.withSpec(t, "runtime-version-9", "tt02", singleInstance))
	c.waitForRevision(t, fixed.GetName(), 2)
	c.waitForPods(t, release)
	inPlace(t, "fixed to single", before, c.objects(t, release))
	c.isSingleInstance(t, release)

	// A deploy of a single instance stops the running pod before it starts the new one.
	c.apply(t, helmReleases, withDeploymentID(c.withSpec(t, "runtime-version-9", "tt02", singleInstance), "single-2"))
	var most []string
	c.waitForRevision(t, fixed.GetName(), 3, func() {
		if live := c.livePods(t, release); len(live) > len(most) {
			most = live
		}
	})
	c.waitForPods(t, release)
	if len(most) > 1 {
		t.Errorf("the single instance ran %d pods at once during a deploy: %v", len(most), most)
	}

	c.apply(t, helmReleases, c.runtimeHelmRelease(t, "runtime-version-9", "tt02"))
	c.waitForRevision(t, fixed.GetName(), 4)
	c.waitForPods(t, release)
	inPlace(t, "single to fixed", before, c.objects(t, release))
}

// A release with no replicas is ready with no pods, and has no autoscaler and no PodDisruptionBudget.
func TestZeroReplicas(t *testing.T) {
	c, chart := alongside(t, "zero")
	release := c.release("runtime-version-9")

	helmRelease := c.withSpec(t, "runtime-version-9", "production", `{"scaling":{"horizontal":{"fixed":{"replicas":0}}}}`)
	c.apply(t, helmReleases, helmRelease)
	t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
	c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())

	if live := c.livePods(t, release); len(live) != 0 {
		t.Errorf("a release with no replicas has the pods %v", live)
	}
	for _, kind := range c.objects(t, release) {
		if strings.HasPrefix(kind, "HorizontalPodAutoscaler/") || strings.HasPrefix(kind, "PodDisruptionBudget/") {
			t.Errorf("a release with no replicas has %s", kind)
		}
	}
}

// Both kinds of image an app on runtime version 9 has start on version 9's setup, as a non-root user with a read-only
// root file system and no capabilities: Microsoft's Alpine image with the user dotnet, which the v9 previews have, and
// Microsoft's Chiseled image. Each stand-in is ready only once it has written a temporary file and a key.
func TestRuntimeVersion9RunsBothKindsOfImage(t *testing.T) {
	for _, kind := range []string{"alpine", "chiseled"} {
		t.Run(kind, func(t *testing.T) {
			c, chart := alongside(t, kind)
			release := c.release("runtime-version-9")
			helmRelease := c.renderedWithImage(t, c.fixtures["runtime-version-9"].In("at22"), c.dotnetImages[kind])
			c.apply(t, helmReleases, helmRelease)
			t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
			c.runtimeVersion9(t, release)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.waitForPods(t, release)
		})
	}
}
