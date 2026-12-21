//go:build e2e

package e2e

import (
	"context"
	"encoding/base64"
	"maps"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"testing"

	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/types"
)

// The runtime operator writes files into an app's Secret <release>-deployment-secrets, and every app needs them. A
// release's stored manifest declares the Secret's data empty, or has no data. These tests start from each, apply the
// release client-side and server-side, and check that the Secret is the same object with the operator's files after
// every upgrade, rollback and reinstall.

const (
	keepAnnotation         = "helm.sh/resource-policy"
	declaresDataAnnotation = "altinn.studio/declares-data"
	// The OCIRepository of the chart before the Secret could declare its data.
	beforeSource = "app-chart-before-secret-data"
)

// operatorFiles stand for the files the operator writes. The stand-in app only answers the probes, so their content is
// made up. They include the provisioned services that runtimeVersion9 writes, so that it changes none of them.
var operatorFiles = func() map[string]string {
	files := map[string]string{
		"app-codes.json":             `{"AppCodes":{}}`,
		"maskinporten-settings.json": `{"made-up":"maskinporten settings"}`,
	}
	maps.Copy(files, provisionedServices)
	return files
}()

// stored is the shape of a release's stored manifest, and the chart that installs a release with it.
type stored struct {
	name string
	// key goes into the release's name.
	key string
	// declaresData is whether the stored manifest declares the Secret's data empty.
	declaresData bool
	from         func(*unstructured.Unstructured)
	// chartVersion is the version the release has on the chart.
	chartVersion func(before published) string
}

var storedShapes = []stored{
	{
		name: "data declared empty, chart 3.10.0", key: "310", declaresData: true,
		from:         func(h *unstructured.Unstructured) { fromLegacySource(h, "3.10.0") },
		chartVersion: func(published) string { return "3.10.0" },
	},
	{
		name: "no data, chart 3.13.0", key: "313",
		from:         func(h *unstructured.Unstructured) { fromLegacySource(h, "3.13.0") },
		chartVersion: func(published) string { return "3.13.0" },
	},
	{
		name: "no data, the app chart before", key: "pre",
		from:         func(h *unstructured.Unstructured) { fromRingAs(h, beforeSource) },
		chartVersion: func(before published) string { return before.installedVersion() },
	},
}

// applyModes are helm-controller's two ways to apply a release, by whether it installed the release server-side.
var applyModes = []struct {
	name, key  string
	serverSide bool
}{{"client-side", "c", false}, {"server-side", "s", true}}

// writeOperatorFiles writes the files into the release's Secret as the operator does, by updating the Secret, and
// returns the Secret's UID.
func (c *cluster) writeOperatorFiles(t *testing.T, release string) types.UID {
	t.Helper()
	name := release + "-deployment-secrets"
	c.waitFor(t, "the Secret "+name, func() (bool, error) {
		_, err := c.client.Resource(secrets).Namespace(namespace).Get(t.Context(), name, metav1.GetOptions{})
		if apierrors.IsNotFound(err) {
			return false, nil
		}
		return err == nil, err
	})
	object := c.get(t, secrets, name)
	data := map[string]any{}
	for file, content := range operatorFiles {
		data[file] = base64.StdEncoding.EncodeToString([]byte(content))
	}
	object.Object["data"] = data
	_, err := c.client.Resource(secrets).Namespace(namespace).Update(t.Context(), object,
		metav1.UpdateOptions{FieldManager: "manager"})
	if err != nil {
		t.Fatalf("write the operator's files into %s: %v", name, err)
	}
	return object.GetUID()
}

// keepsOperatorFiles fails the test unless the release's Secret is the one with the UID, has the operator's files and
// nothing else, and has the annotations of a Secret that declares its data or of one that does not.
func (c *cluster) keepsOperatorFiles(t *testing.T, step, release string, uid types.UID, declaresData, keep bool) {
	t.Helper()
	annotations := c.hasOperatorFiles(t, step, release, uid).GetAnnotations()
	if _, ok := annotations[declaresDataAnnotation]; ok != declaresData {
		t.Errorf("%s: the Secret has %s: %v, not %v", step, declaresDataAnnotation, ok, declaresData)
	}
	if (annotations[keepAnnotation] == "keep") != keep {
		t.Errorf("%s: the Secret has the keep annotation: %v, not %v", step, !keep, keep)
	}
}

// hasOperatorFiles fails the test unless the release's Secret is the one with the UID and has the operator's files and
// nothing else, and returns the Secret.
func (c *cluster) hasOperatorFiles(t *testing.T, step, release string, uid types.UID) *unstructured.Unstructured {
	t.Helper()
	object := c.get(t, secrets, release+"-deployment-secrets")
	if object.GetUID() != uid {
		t.Errorf("%s: the Secret was replaced", step)
	}
	data, _, _ := unstructured.NestedStringMap(object.Object, "data")
	for file, content := range operatorFiles {
		if data[file] != base64.StdEncoding.EncodeToString([]byte(content)) {
			t.Errorf("%s: the Secret lost or changed %s", step, file)
		}
	}
	if files := slices.Sorted(maps.Keys(data)); len(files) != len(operatorFiles) {
		t.Errorf("%s: the Secret has the files %v", step, files)
	}
	return object
}

// withoutSecret deletes the release's Secret, which Helm keeps when it uninstalls the release, now and when the test
// ends, so that each test starts without one.
func (c *cluster) withoutSecret(t *testing.T, release string) {
	t.Helper()
	remove := func() {
		err := c.client.Resource(secrets).Namespace(namespace).Delete(context.Background(),
			release+"-deployment-secrets", metav1.DeleteOptions{})
		if err != nil && !apierrors.IsNotFound(err) {
			t.Errorf("delete the Secret of %s: %v", release, err)
		}
	}
	remove()
	t.Cleanup(remove)
}

// chartBefore is this checkout's chart with the Secret as the chart had it before the Secret could declare its data:
// without data.
func chartBefore(t *testing.T, root string) string {
	t.Helper()
	dir := filepath.Join(t.TempDir(), "app")
	if err := os.CopyFS(dir, os.DirFS(filepath.Join(root, "charts/app"))); err != nil {
		t.Fatalf("copy the chart: %v", err)
	}
	secret, err := os.ReadFile(filepath.Join(root, "charts/app/test/e2e/testdata/secret-without-data.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "templates", "secret.yaml"), secret, 0o600); err != nil {
		t.Fatal(err)
	}
	return dir
}

// withApp is the fixture under another app name, so that each case has a release of its own. An app's name has at
// most 30 characters. Call it before the cases run in parallel.
func (c *cluster) withApp(fixture, suffix string) string {
	found := c.fixtures[fixture]
	found.App += "-" + suffix
	c.fixtures[found.App] = found
	return found.App
}

// sharedBefore is the chart before, published once for the tests that run at the same time.
var sharedBefore struct {
	chart *published
	sync.Mutex
}

// beforeChart publishes the chart before, once for the tests that run at the same time.
func (c *cluster) beforeChart(t *testing.T) published {
	t.Helper()
	sharedBefore.Lock()
	defer sharedBefore.Unlock()
	if sharedBefore.chart == nil {
		chart := c.publishChart(t, chartBefore(t, c.root), version(t, "3.16.1"), "secret_data_before")
		c.followRingAs(t, beforeSource, "secret_data_before", chart)
		sharedBefore.chart = &chart
	}
	return *sharedBefore.chart
}

// secretCases gives each stored shape and apply mode a release of the fixture.
func (c *cluster) secretCases(t *testing.T, fixture string) (cases []secretCase) {
	t.Helper()
	c.legacySource(t)
	before := c.beforeChart(t)
	for _, shape := range storedShapes {
		for _, mode := range applyModes {
			cases = append(cases, secretCase{
				name: shape.name + ", " + mode.name, shape: shape, serverSide: mode.serverSide, before: before,
				fixture: c.withApp(fixture, shape.key+"-"+mode.key),
			})
		}
	}
	return cases
}

type secretCase struct {
	name       string
	shape      stored
	serverSide bool
	before     published
	fixture    string
}

// lightweightPod configures a release in the Secret tests to run a single unmeshed pod with minimal drain so installs,
// upgrades, rollbacks and uninstalls complete in seconds without affecting how Helm manages the Secret.
func lightweightPod(helmRelease *unstructured.Unstructured) *unstructured.Unstructured {
	values := helmRelease.Object["spec"].(map[string]any)["values"].(map[string]any)
	values["autoscaling"] = map[string]any{"enabled": false}
	values["replicaCount"] = 1
	values["linkerd"] = map[string]any{"enabled": false}
	values["terminationGracePeriodSeconds"] = 1
	return helmRelease
}

// install installs the case's release from its stored shape's chart, writes the operator's files and returns the
// HelmRelease, the release and the Secret's UID.
func (c *cluster) install(t *testing.T, tc secretCase) (*unstructured.Unstructured, string, types.UID) {
	t.Helper()
	release := c.release(tc.fixture)
	helmRelease := lightweightPod(c.helmRelease(t, tc.fixture, "at22"))
	tc.shape.from(helmRelease)
	helmRelease.Object["spec"].(map[string]any)["install"].(map[string]any)["serverSideApply"] = tc.serverSide
	c.withoutSecret(t, release)
	c.apply(t, helmReleases, helmRelease)
	t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
	c.waitForRelease(t, helmRelease.GetName(), tc.shape.chartVersion(tc.before))
	uid := c.writeOperatorFiles(t, release)
	c.keepsOperatorFiles(t, "installed", release, uid, false, !tc.shape.declaresData)
	return helmRelease, release, uid
}

// newestHistory is the HelmRelease's entry for its newest Helm revision.
func (c *cluster) newestHistory(t *testing.T, name string) map[string]any {
	t.Helper()
	history, _, _ := unstructured.NestedSlice(c.get(t, helmReleases, name).Object, "status", "history")
	if len(history) == 0 {
		t.Fatalf("the HelmRelease %s has no history", name)
	}
	return history[0].(map[string]any)
}

// revision is the newest Helm revision of the HelmRelease.
func (c *cluster) revision(t *testing.T, name string) int64 {
	t.Helper()
	revision, _, _ := unstructured.NestedInt64(c.newestHistory(t, name), "version")
	return revision
}

// upgrade applies the HelmRelease and waits until Helm has upgraded it, from the revision it had.
func (c *cluster) upgrade(t *testing.T, helmRelease *unstructured.Unstructured) {
	t.Helper()
	revision := c.revision(t, helmRelease.GetName())
	c.apply(t, helmReleases, helmRelease)
	c.waitForRevision(t, helmRelease.GetName(), revision+1)
}

// failingUpgrade applies the HelmRelease with an image that does not exist, and waits until helm-controller has rolled
// the failed upgrade back to the revision it had, on the chart version, whether the rollback's pods then become ready
// or not, and the Secret has that chart's label again. Then it restores the image.
func (c *cluster) failingUpgrade(t *testing.T, helmRelease *unstructured.Unstructured, rollbackTo string) {
	t.Helper()
	// The failed upgrade is the next revision, and a rollback any revision after it, with the configuration of the
	// revision it rolls back to.
	firstRollback := c.revision(t, helmRelease.GetName()) + 2
	target := c.newestHistory(t, helmRelease.GetName())["configDigest"]
	spec := helmRelease.Object["spec"].(map[string]any)
	image := spec["values"].(map[string]any)["image"].(map[string]any)
	tag := image["tag"]
	image["tag"] = "missing"
	upgrade := spec["upgrade"].(map[string]any)
	upgrade["timeout"] = "10s"
	spec["rollback"] = map[string]any{"timeout": "30s"}
	c.apply(t, helmReleases, helmRelease)
	var history []any
	defer func() {
		if t.Failed() {
			t.Logf("the HelmRelease %s: %v", helmRelease.GetName(), history)
		}
	}()
	c.waitFor(t, "helm-controller to roll back "+helmRelease.GetName()+" to "+rollbackTo, func() (bool, error) {
		history, _, _ = unstructured.NestedSlice(c.get(t, helmReleases, helmRelease.GetName()).Object,
			"status", "history")
		for _, entry := range history {
			fields := entry.(map[string]any)
			revision, _, _ := unstructured.NestedInt64(fields, "version")
			finished := fields["status"] == "deployed" || fields["status"] == "failed"
			if revision >= firstRollback && finished && fields["chartVersion"] == rollbackTo &&
				fields["configDigest"] == target {
				return true, nil
			}
		}
		return false, nil
	})
	label := "deployment-" + strings.ReplaceAll(rollbackTo, "+", "_")
	release, _, _ := unstructured.NestedString(helmRelease.Object, "spec", "releaseName")
	if got := c.get(t, secrets, release+"-deployment-secrets").GetLabels()["chart"]; got != label {
		t.Errorf("the rollback to %s left the Secret with the chart label %s", rollbackTo, got)
	}
	image["tag"] = tag
	delete(upgrade, "timeout")
	delete(spec, "rollback")
}

// A release moves to this chart, and then upgrades again.
func TestUpgradesKeepTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "upgrade")
	for _, tc := range c.secretCases(t, "template") {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()
			helmRelease, release, uid := c.install(t, tc)
			declares := tc.shape.declaresData

			fromRing(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, "moved to this chart", release, uid, declares, true)

			c.upgrade(t, withDeploymentID(helmRelease, "second"))
			c.keepsOperatorFiles(t, "upgraded again", release, uid, declares, true)
		})
	}
}

// An upgrade to this chart fails and helm-controller rolls it back, as the pipeline's HelmRelease asks. Then the
// release moves to this chart, and an upgrade from it fails and is rolled back too.
func TestRolledBackUpgradesKeepTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "rollback")
	for _, tc := range c.secretCases(t, "template") {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()
			helmRelease, release, uid := c.install(t, tc)
			declares := tc.shape.declaresData

			fromRing(helmRelease)
			c.failingUpgrade(t, helmRelease, tc.shape.chartVersion(tc.before))
			c.keepsOperatorFiles(t, "rolled back from this chart", release, uid, false, !declares)

			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, "moved to this chart", release, uid, declares, true)

			c.failingUpgrade(t, withDeploymentID(helmRelease, "failing"), chart.installedVersion())
			c.keepsOperatorFiles(t, "rolled back on this chart", release, uid, declares, true)

			c.upgrade(t, withDeploymentID(helmRelease, "second"))
			c.keepsOperatorFiles(t, "upgraded again", release, uid, declares, true)
		})
	}
}

// A release on this chart moves from the v8 setup to version 9's, which mounts the operator's files, and back.
func TestMoveBetweenSetupsKeepsTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "setup")
	for _, tc := range c.secretCases(t, "runtime-version-9") {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()
			helmRelease, release, uid := c.install(t, tc)
			declares := tc.shape.declaresData
			// Writes the files the operator's files already have, and the app's other Secret.
			c.runtimeVersion9(t, release)

			fromRing(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, "moved to this chart", release, uid, declares, true)

			c.upgrade(t, lightweightPod(c.runtimeHelmRelease(t, tc.fixture, "at22")))
			c.waitForPods(t, release)
			c.keepsOperatorFiles(t, "moved to version 9's setup", release, uid, declares, true)

			c.upgrade(t, helmRelease)
			c.waitForPods(t, release)
			c.keepsOperatorFiles(t, "moved back to the v8 setup", release, uid, declares, true)
		})
	}
}

// An install fails, helm-controller uninstalls the release and installs it again, until the image is fixed. The
// Secret keeps the operator's files throughout, and a new release's Secret does not declare its data.
func TestFailedInstallKeepsTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "retry")
	for _, mode := range applyModes {
		fixture := c.withApp("template", mode.key)
		t.Run(mode.name, func(t *testing.T) {
			t.Parallel()
			release := c.release(fixture)
			helmRelease := lightweightPod(c.helmRelease(t, fixture, "at22"))
			fromRing(helmRelease)
			spec := helmRelease.Object["spec"].(map[string]any)
			spec["install"].(map[string]any)["serverSideApply"] = mode.serverSide
			spec["timeout"] = "10s"
			spec["interval"] = "10s"
			image := spec["values"].(map[string]any)["image"].(map[string]any)
			tag := image["tag"]
			image["tag"] = "missing"
			c.withoutSecret(t, release)
			c.apply(t, helmReleases, helmRelease)
			t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
			uid := c.writeOperatorFiles(t, release)

			// Two failures, with an uninstall between them.
			c.waitFor(t, "two failed installs of "+release, func() (bool, error) {
				failures, _, _ := unstructured.NestedInt64(c.get(t, helmReleases, helmRelease.GetName()).Object,
					"status", "installFailures")
				return failures >= 2, nil
			})
			c.keepsOperatorFiles(t, "uninstalled", release, uid, false, true)

			image["tag"] = tag
			delete(spec, "timeout")
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, "installed", release, uid, false, true)

			c.upgrade(t, withDeploymentID(helmRelease, "second"))
			c.keepsOperatorFiles(t, "upgraded", release, uid, false, true)
		})
	}
}

// A release that the chart before installed is uninstalled, and Helm keeps its Secret. Chart 3.10.0 installs it again
// and takes over the Secret, which keeps the keep annotation when Helm applies it client-side. Then the release moves to
// this chart.
func TestReinstallFromAnOldChartKeepsTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "reinstall")
	var cases []secretCase
	for _, tc := range c.secretCases(t, "template") {
		if tc.shape.key == "pre" {
			cases = append(cases, tc)
		}
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()
			helmRelease, release, uid := c.install(t, tc)
			c.uninstall(t, helmRelease.GetName())
			c.hasOperatorFiles(t, "uninstalled", release, uid)

			fromLegacySource(helmRelease, "3.10.0")
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), "3.10.0")
			if c.hasOperatorFiles(t, "installed from 3.10.0", release, uid).GetAnnotations()[declaresDataAnnotation] != "" {
				t.Errorf("installed from 3.10.0: the Secret has %s", declaresDataAnnotation)
			}

			fromRing(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, "moved to this chart", release, uid, true, true)

			c.upgrade(t, withDeploymentID(helmRelease, "second"))
			c.keepsOperatorFiles(t, "upgraded again", release, uid, true, true)
		})
	}
}
