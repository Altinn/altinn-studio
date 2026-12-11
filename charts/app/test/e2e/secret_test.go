//go:build e2e

package e2e

import (
	"encoding/base64"
	"fmt"
	"maps"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/types"
)

// operatorFiles stand for the files the runtime operator writes into an app's Secret <release>-deployment-secrets.
var operatorFiles = map[string]string{
	"app-codes.json":             `{"made-up":"app codes"}`,
	"maskinporten-settings.json": `{"made-up":"maskinporten settings"}`,
	"postgresql.json":            `{"made-up":"postgresql"}`,
}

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

// keepsOperatorFiles fails the test unless the release's Secret is the one with the UID and has the operator's files
// and nothing else.
func (c *cluster) keepsOperatorFiles(t *testing.T, release string, uid types.UID) {
	t.Helper()
	object := c.get(t, secrets, release+"-deployment-secrets")
	if object.GetUID() != uid {
		t.Errorf("the Secret was replaced")
	}
	data, _, _ := unstructured.NestedStringMap(object.Object, "data")
	for file, content := range operatorFiles {
		if data[file] != base64.StdEncoding.EncodeToString([]byte(content)) {
			t.Errorf("the Secret lost or changed %s", file)
		}
	}
	if files := slices.Sorted(maps.Keys(data)); len(files) != len(operatorFiles) {
		t.Errorf("the Secret has the files %v", files)
	}
}

// chartWithoutSecretData is the chart as it was before the Secret declared its data.
func chartWithoutSecretData(t *testing.T, root string) string {
	t.Helper()
	dir := filepath.Join(t.TempDir(), "app")
	if err := os.CopyFS(dir, os.DirFS(filepath.Join(root, "charts/app"))); err != nil {
		t.Fatalf("copy the chart: %v", err)
	}
	template := filepath.Join(dir, "templates", "secret.yaml")
	data, err := os.ReadFile(template)
	if err != nil {
		t.Fatal(err)
	}
	without := strings.Replace(string(data), "data: {}\n", "", 1)
	if len(without) == len(data) {
		t.Fatal("the chart's Secret declares no data to remove")
	}
	if err := os.WriteFile(template, []byte(without), 0o600); err != nil {
		t.Fatal(err)
	}
	return dir
}

// withApp is the fixture under another app name, so that each case has a release of its own.
func (c *cluster) withApp(fixture, app string) string {
	found := c.fixtures[fixture]
	found.App = app
	c.fixtures[app] = found
	return app
}

// The Secret keeps the operator's files when a release moves to the ring's chart, whether its stored manifest declares
// the Secret's data empty, as charts 3.7.0 to 3.10.0 did, or does not declare it, as 3.10.1 to 3.13.0 and the app chart
// before 3.16.0 did. That holds for releases Helm applies client-side, as it does for a release that a Helm 3
// helm-controller installed, and for releases it applies server-side.
func TestUpgradesKeepTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "secret")
	c.legacySource(t)
	before := c.publishChart(t, chartWithoutSecretData(t, c.root), version(t, "3.15.0"), "secret_data_before")
	c.followRingAs(t, "app-chart-before-secret-data", "secret_data_before", before)

	type from struct {
		name  string
		chart func(*unstructured.Unstructured)
		at    string
	}
	froms := []from{
		{"3.10.0", func(h *unstructured.Unstructured) { fromLegacySource(h, "3.10.0") }, "3.10.0"},
		{"3.13.0", func(h *unstructured.Unstructured) { fromLegacySource(h, "3.13.0") }, "3.13.0"},
		{"app chart without data", func(h *unstructured.Unstructured) {
			fromRing(h)
			h.Object["spec"].(map[string]any)["chartRef"].(map[string]any)["name"] = "app-chart-before-secret-data"
		}, before.installedVersion()},
	}
	type testCase struct {
		from       from
		serverSide bool
		fixture    string
	}
	var cases []testCase
	for index, from := range froms {
		for _, serverSide := range []bool{false, true} {
			app := fmt.Sprintf("secret-%d-%v", index, serverSide)
			cases = append(cases, testCase{from, serverSide, c.withApp("template", c.fixtures["template"].App+"-"+app)})
		}
	}
	for _, tc := range cases {
		t.Run(fmt.Sprintf("from %s, server-side %v", tc.from.name, tc.serverSide), func(t *testing.T) {
			t.Parallel()
			release := c.release(tc.fixture)
			helmRelease := c.helmRelease(t, tc.fixture, "at22")
			tc.from.chart(helmRelease)
			helmRelease.Object["spec"].(map[string]any)["install"].(map[string]any)["serverSideApply"] = tc.serverSide
			c.apply(t, helmReleases, helmRelease)
			t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
			c.waitForRelease(t, helmRelease.GetName(), tc.from.at)
			uid := c.writeOperatorFiles(t, release)

			fromRing(helmRelease)
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, release, uid)
		})
	}
}

// An install that fails is uninstalled and installed again, and the Secret keeps the operator's files throughout.
func TestFailedInstallKeepsTheSecretsData(t *testing.T) {
	c, chart := alongside(t, "retry")
	for _, serverSide := range []bool{false, true} {
		fixture := c.withApp("template", fmt.Sprintf("%s-%v", c.fixtures["template"].App, serverSide))
		t.Run(fmt.Sprintf("server-side %v", serverSide), func(t *testing.T) {
			t.Parallel()
			release := c.release(fixture)
			helmRelease := c.helmRelease(t, fixture, "at22")
			fromRing(helmRelease)
			spec := helmRelease.Object["spec"].(map[string]any)
			spec["install"].(map[string]any)["serverSideApply"] = serverSide
			spec["timeout"] = "20s"
			image := spec["values"].(map[string]any)["image"].(map[string]any)
			tag := image["tag"]
			image["tag"] = "missing"
			c.apply(t, helmReleases, helmRelease)
			t.Cleanup(func() { c.uninstall(t, helmRelease.GetName()) })
			uid := c.writeOperatorFiles(t, release)

			// Two failures, with an uninstall between them.
			c.waitFor(t, "two failed installs of "+release, func() (bool, error) {
				failures, _, _ := unstructured.NestedInt64(c.get(t, helmReleases, helmRelease.GetName()).Object,
					"status", "installFailures")
				return failures >= 2, nil
			})
			c.keepsOperatorFiles(t, release, uid)

			image["tag"] = tag
			delete(spec, "timeout")
			c.apply(t, helmReleases, helmRelease)
			c.waitForRelease(t, helmRelease.GetName(), chart.installedVersion())
			c.keepsOperatorFiles(t, release, uid)
		})
	}
}
