//go:build e2e

package e2e

import (
	"bytes"
	"encoding/json"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"

	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/runtime/schema"
	"sigs.k8s.io/yaml"
)

const (
	runtimeConfiguration = "runtime-version-9-runtime-configuration"
	platformProxy        = "http://platform-proxy.runtime-platform-proxy.svc.cluster.local"
)

var events = schema.GroupVersionResource{Version: "v1", Resource: "events"}

// runningPod returns the name of one of the release's pods that runs and is not shutting down.
func (c *cluster) runningPod(t *testing.T, release string) string {
	t.Helper()
	list, err := c.client.Resource(pods).Namespace(namespace).List(t.Context(),
		metav1.ListOptions{LabelSelector: "app=" + release + "-deployment"})
	if err != nil {
		t.Fatalf("list the pods: %v", err)
	}
	for _, pod := range list.Items {
		phase, _, _ := unstructured.NestedString(pod.Object, "status", "phase")
		if phase == "Running" && pod.GetDeletionTimestamp() == nil {
			return pod.GetName()
		}
	}
	t.Fatalf("no running pod of %s", release)
	return ""
}

// inPod runs a command in the app's container in one of the release's pods.
func (c *cluster) inPod(t *testing.T, release string, command ...string) string {
	t.Helper()
	args := append([]string{"--context", c.context, "-n", namespace, "exec", c.runningPod(t, release),
		"-c", "deployment", "--"}, command...)
	out, err := exec.CommandContext(t.Context(), "kubectl", args...).Output()
	if err != nil {
		t.Fatalf("kubectl %s: %v", strings.Join(args, " "), err)
	}
	return string(out)
}

// podEnvironmentValues returns the environment of the app's container in one of the release's pods.
func (c *cluster) podEnvironmentValues(t *testing.T, release string) map[string]string {
	t.Helper()
	values := map[string]string{}
	for line := range strings.SplitSeq(c.inPod(t, release, "env"), "\n") {
		if name, value, ok := strings.Cut(line, "="); ok {
			values[name] = value
		}
	}
	return values
}

// isV8Environment fails the test unless a v8 pod gets the platform's endpoints from the v8 setup, and nothing for
// OpenTelemetry but the pod's UID, which the chart has always given v8 apps.
func (c *cluster) isV8Environment(t *testing.T, release string) {
	t.Helper()
	environment := c.podEnvironmentValues(t, release)
	if got := environment["PlatformSettings__ApiStorageEndpoint"]; got != "https://platform.at22.altinn.cloud/storage/api/v1/" {
		t.Errorf("a v8 pod's storage endpoint is %q", got)
	}
	for name, value := range environment {
		if strings.HasPrefix(name, "OTEL_") && (name != "OTEL_RESOURCE_ATTRIBUTES" || !strings.HasPrefix(value, "k8s.pod.uid=")) {
			t.Errorf("a v8 pod gets %s=%s", name, value)
		}
	}
}

// isV9RuntimeConfiguration fails the test unless a v9 pod's runtime configuration sends the platform's APIs
// through the platform proxy.
func (c *cluster) isV9RuntimeConfiguration(t *testing.T, release string) {
	t.Helper()
	settings := map[string]string{}
	for _, file := range []string{"10-common.json", "20-environment.json"} {
		var document struct {
			PlatformSettings map[string]string `json:"PlatformSettings"`
		}
		content := c.inPod(t, release, "cat", "/mnt/altinn-runtime/runtime-config/"+file)
		if err := json.Unmarshal([]byte(content), &document); err != nil {
			t.Fatalf("%s: %v", file, err)
		}
		for name, value := range document.PlatformSettings {
			settings[name] = value
		}
	}
	for name, want := range map[string]string{
		"ApiStorageEndpoint":        platformProxy + "/storage/api/v1/",
		"ApiAuthorizationEndpoint":  platformProxy + "/authorization/api/v1/",
		"ApiCorrespondenceEndpoint": platformProxy + "/correspondence/api/v1/",
	} {
		if settings[name] != want {
			t.Errorf("a v9 pod's %s is %q, not %q", name, settings[name], want)
		}
	}
}

// appsConfigObject is an object of the cluster's apps-config, infra/runtime/apps-config/at22.
func (c *cluster) appsConfigObject(t *testing.T, name string) *unstructured.Unstructured {
	t.Helper()
	out, err := exec.CommandContext(t.Context(), "kubectl", "kustomize",
		filepath.Join(c.root, "infra/runtime/apps-config/at22")).Output()
	if err != nil {
		t.Fatalf("render apps-config: %v", err)
	}
	for _, part := range bytes.Split(out, []byte("\n---\n")) {
		object := &unstructured.Unstructured{}
		if err := yaml.Unmarshal(part, &object.Object); err != nil {
			t.Fatal(err)
		}
		if object.GetName() == name {
			return object
		}
	}
	t.Fatalf("apps-config has no %s", name)
	return nil
}

// A release of runtime version 9 doesn't start where the cluster lacks its runtime configuration, and starts once
// the configuration arrives, without another deploy.
func TestRuntimeVersion9NeedsItsRuntimeConfiguration(t *testing.T) {
	c := connect(t)
	c.proxyNamespace(t, true)
	chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.15.0"), "at_ring1")
	c.followRing(t, "at_ring1", chart)
	const release = "ttd-runtime-version-9"
	configMap := c.appsConfigObject(t, runtimeConfiguration)
	t.Cleanup(func() { c.apply(t, configMaps, configMap) })
	err := c.client.Resource(configMaps).Namespace(namespace).Delete(t.Context(), runtimeConfiguration,
		metav1.DeleteOptions{})
	if err != nil && !apierrors.IsNotFound(err) {
		t.Fatal(err)
	}

	// Events last about an hour, so only one about this release's pod since the install counts.
	installed := time.Now().Truncate(time.Second)
	helmRelease := c.runtimeHelmRelease(t, "runtime-version-9", "at22")
	c.apply(t, helmReleases, helmRelease)
	t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
	c.runtimeVersion9(t, release)
	want := `configmap "` + runtimeConfiguration + `" not found`
	c.waitFor(t, "the pod to wait for "+runtimeConfiguration, func() (bool, error) {
		list, err := c.client.Resource(events).Namespace(namespace).List(t.Context(), metav1.ListOptions{})
		if err != nil {
			return false, err
		}
		for _, event := range list.Items {
			reason, _, _ := unstructured.NestedString(event.Object, "reason")
			message, _, _ := unstructured.NestedString(event.Object, "message")
			pod, _, _ := unstructured.NestedString(event.Object, "involvedObject", "name")
			last, _, _ := unstructured.NestedString(event.Object, "lastTimestamp")
			at, err := time.Parse(time.RFC3339, last)
			if reason == "FailedMount" && strings.Contains(message, want) &&
				strings.HasPrefix(pod, release+"-deployment-v2-") && err == nil && !at.Before(installed) {
				return true, nil
			}
		}
		return false, nil
	})

	c.apply(t, configMaps, configMap)
	c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
	c.waitForPods(t, release)
	c.isV9RuntimeConfiguration(t, release)
}
