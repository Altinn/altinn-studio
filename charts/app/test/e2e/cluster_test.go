//go:build e2e

// Package e2e installs apps with the app chart through Flux in devenv's cluster, the way runtime clusters do: the
// chart comes from an OCIRepository that follows a ring's tag in a registry, and Flux's helm-controller installs and
// upgrades it. The API server checks every object the chart renders.
package e2e

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strings"
	"sync"
	"testing"
	"time"

	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/apis/meta/v1/unstructured"
	"k8s.io/apimachinery/pkg/runtime/schema"
	"k8s.io/apimachinery/pkg/types"
	"k8s.io/client-go/dynamic"
	"k8s.io/client-go/tools/clientcmd"
	"sigs.k8s.io/yaml"

	"altinn.studio/devenv/pkg/helm"

	"altinn.studio/app-chart/test/deploy"
)

const (
	namespace = "default"
	// The registry as the test pushes to it, and as the cluster pulls from it.
	pushRegistry    = "localhost:5001"
	clusterRegistry = "kind-registry:5000"
	chartRepository = "studio-apps/app-chart"
	timeout         = 5 * time.Minute
)

var (
	helmReleases    = schema.GroupVersionResource{Group: "helm.toolkit.fluxcd.io", Version: "v2", Resource: "helmreleases"}
	ociRepositories = schema.GroupVersionResource{Group: "source.toolkit.fluxcd.io", Version: "v1", Resource: "ocirepositories"}
	helmRepos       = schema.GroupVersionResource{Group: "source.toolkit.fluxcd.io", Version: "v1", Resource: "helmrepositories"}
	versionLine     = regexp.MustCompile(`(?m)^version: .*$`)
)

// cluster is devenv's cluster and the repository the tests read the chart, the syncroot and the pipeline from.
type cluster struct {
	client   dynamic.Interface
	context  string
	root     string
	pipeline *deploy.Pipeline
	fixtures map[string]deploy.Fixture
	image    string
	// The .NET stand-ins for an app on runtime version 9, by the kind of image.
	dotnetImages map[string]string
}

func connect(t *testing.T) *cluster {
	t.Helper()
	contextName := os.Getenv("APP_CHART_E2E_CONTEXT")
	image := os.Getenv("APP_CHART_E2E_IMAGE")
	if contextName == "" || image == "" {
		t.Fatal("run the e2e tests with the tester: go run ./cmd/tester test")
	}
	config, err := clientcmd.NewNonInteractiveDeferredLoadingClientConfig(
		clientcmd.NewDefaultClientConfigLoadingRules(),
		&clientcmd.ConfigOverrides{CurrentContext: contextName},
	).ClientConfig()
	if err != nil {
		t.Fatalf("load the kubeconfig: %v", err)
	}
	config.QPS = 50
	config.Burst = 100
	client, err := dynamic.NewForConfig(config)
	if err != nil {
		t.Fatalf("create the client: %v", err)
	}
	root, err := deploy.RepositoryRoot()
	if err != nil {
		t.Fatal(err)
	}
	pipeline, err := deploy.LoadPipeline(filepath.Join(root, "src/App/azure-pipelines/deploy-app.yaml"))
	if err != nil {
		t.Fatal(err)
	}
	fixtures, err := deploy.Fixtures(filepath.Join(root, "charts/app/test/fixtures"))
	if err != nil {
		t.Fatal(err)
	}
	byName := map[string]deploy.Fixture{}
	for _, fixture := range fixtures {
		byName[fixture.Name] = fixture
	}
	dotnetImages := map[string]string{
		"alpine":   os.Getenv("APP_CHART_E2E_ALPINE_IMAGE"),
		"chiseled": os.Getenv("APP_CHART_E2E_CHISELED_IMAGE"),
	}
	for kind, ref := range dotnetImages {
		if ref == "" {
			t.Fatalf("no %s image: run the e2e tests with the tester: go run ./cmd/tester test", kind)
		}
	}
	return &cluster{
		client: client, context: contextName, root: root, pipeline: pipeline, fixtures: byName, image: image,
		dotnetImages: dotnetImages,
	}
}

// sharedChart is this checkout's chart, published once for the tests that run at the same time.
var sharedChart struct {
	chart *published
	sync.Mutex
}

// alongside runs the test at the same time as the others that call it, after the tests that change what they share:
// the ring's chart, the proxy's namespace and the runtime configuration. The ring points at this checkout's chart, and
// the test's apps have names of their own, starting with prefix, so no two tests share a release.
func alongside(t *testing.T, prefix string) (*cluster, published) {
	t.Helper()
	t.Parallel()
	c := connect(t)
	for name, fixture := range c.fixtures {
		fixture.App = prefix + "-" + fixture.App
		c.fixtures[name] = fixture
	}
	c.proxyNamespace(t, true)
	sharedChart.Lock()
	defer sharedChart.Unlock()
	if sharedChart.chart == nil {
		chart := c.publishChart(t, filepath.Join(c.root, "charts/app"), version(t, "3.16.0"), "at_ring1")
		sharedChart.chart = &chart
	} else {
		// With -count above 1, the sequential tests of a later round have moved the ring since.
		writeManifest(t, "at_ring1", readManifest(t, strings.ReplaceAll(sharedChart.chart.version, "+", "_")))
	}
	c.followRing(t, "at_ring1", *sharedChart.chart)
	return c, *sharedChart.chart
}

// release is the Helm release of the fixture's app.
func (c *cluster) release(fixture string) string {
	return c.fixtures[fixture].Org + "-" + c.fixtures[fixture].App
}

// published is a chart the test pushed: the version it pushed it as, and the digest of its manifest.
type published struct {
	version string
	digest  string
}

// installedVersion is the chart version a release of the published chart has. helm-controller replaces the build
// metadata of a chart from an OCIRepository with the start of the artifact's digest.
func (p published) installedVersion() string {
	base, _, _ := strings.Cut(p.version, "+")
	return base + "+" + strings.TrimPrefix(p.digest, "sha256:")[:12]
}

// publishChart pushes the chart as version and points each tag at it, as deploy-runtime-app-chart.yaml does.
func (c *cluster) publishChart(t *testing.T, chart, version string, tags ...string) published {
	t.Helper()
	dir := filepath.Join(t.TempDir(), "deployment")
	if err := os.CopyFS(dir, os.DirFS(chart)); err != nil {
		t.Fatalf("copy the chart: %v", err)
	}
	chartFile := filepath.Join(dir, "Chart.yaml")
	data, err := os.ReadFile(chartFile)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(chartFile, versionLine.ReplaceAll(data, []byte("version: "+version)), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := helm.NewClient().PushChart(dir, "oci://"+pushRegistry+"/"+chartRepository); err != nil {
		t.Fatalf("push the chart: %v", err)
	}
	source := strings.ReplaceAll(version, "+", "_")
	manifest := readManifest(t, source)
	for _, tag := range tags {
		writeManifest(t, tag, manifest)
	}
	sum := sha256.Sum256(manifest)
	return published{version: version, digest: "sha256:" + hex.EncodeToString(sum[:])}
}

const manifestMediaType = "application/vnd.oci.image.manifest.v1+json"

func manifestURL(reference string) string {
	return "http://" + pushRegistry + "/v2/" + chartRepository + "/deployment/manifests/" + reference
}

func readManifest(t *testing.T, reference string) []byte {
	t.Helper()
	request, _ := http.NewRequestWithContext(t.Context(), http.MethodGet, manifestURL(reference), nil)
	request.Header.Set("Accept", manifestMediaType)
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatalf("read the manifest %s: %v", reference, err)
	}
	manifest, err := io.ReadAll(response.Body)
	_ = response.Body.Close()
	if err != nil || response.StatusCode != http.StatusOK {
		t.Fatalf("read the manifest %s: %d %v", reference, response.StatusCode, err)
	}
	return manifest
}

// writeManifest points tag at the manifest, as flux tag artifact does.
func writeManifest(t *testing.T, tag string, manifest []byte) {
	t.Helper()
	request, _ := http.NewRequestWithContext(t.Context(), http.MethodPut, manifestURL(tag), bytes.NewReader(manifest))
	request.Header.Set("Content-Type", manifestMediaType)
	response, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatalf("tag %s: %v", tag, err)
	}
	_ = response.Body.Close()
	if response.StatusCode != http.StatusCreated {
		t.Fatalf("tag %s: %d", tag, response.StatusCode)
	}
}

// followRing applies the syncroot's OCIRepository for the ring, pointed at devenv's registry, and waits until it has
// the chart.
func (c *cluster) followRing(t *testing.T, ring string, chart published) {
	t.Helper()
	c.followRingAs(t, "app-chart", ring, chart)
}

// followRingAs is followRing with an OCIRepository of another name, for a chart that only one test follows.
func (c *cluster) followRingAs(t *testing.T, name, ring string, chart published) {
	t.Helper()
	object := c.syncrootObject(t, "app-chart.yaml", map[string]string{"${UPGRADE_CHANNEL}": ring})
	object.SetName(name)
	spec := object.Object["spec"].(map[string]any)
	spec["url"] = "oci://" + clusterRegistry + "/" + chartRepository + "/deployment"
	spec["provider"] = "generic"
	spec["insecure"] = true
	c.apply(t, ociRepositories, object)
	c.reconcile(t, ociRepositories, name)
	c.waitFor(t, "the OCIRepository "+name+" to have "+chart.version, func() (bool, error) {
		object := c.get(t, ociRepositories, name)
		revision, _, _ := unstructured.NestedString(object.Object, "status", "artifact", "revision")
		return ready(object) && strings.HasSuffix(revision, "@"+chart.digest), nil
	})
}

// legacySource applies the syncroot's HelmRepository, which releases installed the charts before 3.14.0 from.
func (c *cluster) legacySource(t *testing.T) {
	t.Helper()
	c.apply(t, helmRepos, c.syncrootObject(t, "altinn-charts.yaml", nil))
}

func (c *cluster) syncrootObject(t *testing.T, file string, substitutions map[string]string) *unstructured.Unstructured {
	t.Helper()
	data, err := os.ReadFile(filepath.Join(c.root, "infra/runtime/syncroot/base", file))
	if err != nil {
		t.Fatal(err)
	}
	text := string(data)
	for from, to := range substitutions {
		text = strings.ReplaceAll(text, from, to)
	}
	var object map[string]any
	if err := yaml.Unmarshal([]byte(text), &object); err != nil {
		t.Fatal(err)
	}
	return &unstructured.Unstructured{Object: object}
}

// helmRelease is the HelmRelease a deploy of the fixture writes, with the test's stand-in image. devenv's cluster
// has no IPv6, so the Service asks for IPv4 only.
func (c *cluster) helmRelease(t *testing.T, fixture, environment string) *unstructured.Unstructured {
	t.Helper()
	found, ok := c.fixtures[fixture]
	if !ok {
		t.Fatalf("no fixture %s", fixture)
	}
	object, err := c.pipeline.BuildHelmRelease(found.In(environment))
	if err != nil {
		t.Fatal(err)
	}
	values := object["spec"].(map[string]any)["values"].(map[string]any)
	image := values["image"].(map[string]any)
	repository, tag, _ := strings.Cut(c.image, ":")
	image["repository"], image["tag"] = repository, tag
	values["ipv6"] = map[string]any{"enabled": false}
	fastProbes(values)
	return &unstructured.Unstructured{Object: object}
}

// fastProbes removes the production startup/readiness/liveness delays on v8 test releases so the stand-in app becomes
// ready in seconds instead of waiting 30s per pod.
func fastProbes(values map[string]any) {
	if readiness, ok := values["readiness"].(map[string]any); ok {
		readiness["initialDelaySeconds"] = 0
		readiness["periodSeconds"] = 1
	}
	if liveness, ok := values["liveness"].(map[string]any); ok {
		liveness["initialDelaySeconds"] = 0
	}
	if startup, ok := values["startup"].(map[string]any); ok {
		startup["periodSeconds"] = 1
	}
}

// fromRing makes the HelmRelease take the chart from the ring's OCIRepository, through chartRef.
func fromRing(helmRelease *unstructured.Unstructured) {
	fromRingAs(helmRelease, "app-chart")
}

// fromRingAs makes the HelmRelease take the chart from the named OCIRepository, through chartRef.
func fromRingAs(helmRelease *unstructured.Unstructured, name string) {
	spec := helmRelease.Object["spec"].(map[string]any)
	delete(spec, "chart")
	spec["chartRef"] = map[string]any{"kind": "OCIRepository", "name": name, "namespace": namespace}
}

// fromLegacySource makes the HelmRelease take a version of the chart from charts.altinn.studio, as an app's did before
// the ring's chart.
func fromLegacySource(helmRelease *unstructured.Unstructured, version string) {
	spec := helmRelease.Object["spec"].(map[string]any)
	delete(spec, "chartRef")
	spec["chart"] = map[string]any{"spec": map[string]any{
		"version":   version,
		"chart":     "deployment",
		"sourceRef": map[string]any{"kind": "HelmRepository", "name": "altinn-charts", "namespace": namespace},
	}}
}

func (c *cluster) apply(t *testing.T, resource schema.GroupVersionResource, object *unstructured.Unstructured) {
	t.Helper()
	data, err := json.Marshal(object.Object)
	if err != nil {
		t.Fatal(err)
	}
	force := true
	// Not the test's context, which ends before its cleanup, which applies objects too.
	_, err = c.client.Resource(resource).Namespace(namespace).Patch(context.Background(), object.GetName(),
		types.ApplyPatchType, data, metav1.PatchOptions{FieldManager: "app-chart-e2e", Force: &force})
	if err != nil {
		t.Fatalf("apply %s %s: %v", resource.Resource, object.GetName(), err)
	}
}

func (c *cluster) get(t *testing.T, resource schema.GroupVersionResource, name string) *unstructured.Unstructured {
	t.Helper()
	object, err := c.client.Resource(resource).Namespace(namespace).Get(t.Context(), name, metav1.GetOptions{})
	if err != nil {
		t.Fatalf("get %s %s: %v", resource.Resource, name, err)
	}
	return object
}

// uninstall deletes the HelmRelease, which uninstalls the release, and waits until it is gone.
func (c *cluster) uninstall(t *testing.T, name string) {
	t.Helper()
	err := c.client.Resource(helmReleases).Namespace(namespace).Delete(context.Background(), name, metav1.DeleteOptions{})
	if err != nil {
		t.Errorf("delete the HelmRelease %s: %v", name, err)
		return
	}
	c.waitFor(t, "the HelmRelease "+name+" to go", func() (bool, error) {
		_, err := c.client.Resource(helmReleases).Namespace(namespace).Get(context.Background(), name, metav1.GetOptions{})
		return apierrors.IsNotFound(err), nil
	})
}

func (c *cluster) reconcile(t *testing.T, resource schema.GroupVersionResource, name string) {
	t.Helper()
	patch := fmt.Sprintf(`{"metadata":{"annotations":{"reconcile.fluxcd.io/requestedAt":%q}}}`, time.Now().Format(time.RFC3339Nano))
	_, err := c.client.Resource(resource).Namespace(namespace).Patch(t.Context(), name, types.MergePatchType,
		[]byte(patch), metav1.PatchOptions{})
	if err != nil {
		t.Fatalf("reconcile %s %s: %v", resource.Resource, name, err)
	}
}

// waitForRelease waits until the HelmRelease is Ready with its latest generation, on the chart version, and returns
// its Helm history, newest first.
func (c *cluster) waitForRelease(t *testing.T, name, chartVersion string) []map[string]any {
	t.Helper()
	var history []map[string]any
	c.waitFor(t, "the HelmRelease "+name+" on chart "+chartVersion, func() (bool, error) {
		object := c.get(t, helmReleases, name)
		observed, _, _ := unstructured.NestedInt64(object.Object, "status", "observedGeneration")
		if observed != object.GetGeneration() || !ready(object) {
			return false, nil
		}
		entries, _, _ := unstructured.NestedSlice(object.Object, "status", "history")
		history = history[:0]
		for _, entry := range entries {
			history = append(history, entry.(map[string]any))
		}
		return len(history) > 0 && fmt.Sprint(history[0]["chartVersion"]) == chartVersion, nil
	})
	return history
}

func ready(object *unstructured.Unstructured) bool {
	conditions, _, _ := unstructured.NestedSlice(object.Object, "status", "conditions")
	for _, condition := range conditions {
		fields := condition.(map[string]any)
		if fields["type"] == "Ready" {
			return fields["status"] == "True"
		}
	}
	return false
}

// waitFor polls until done, and fails the test after timeout.
func (c *cluster) waitFor(t *testing.T, what string, done func() (bool, error)) {
	t.Helper()
	deadline := time.Now().Add(timeout)
	for {
		ok, err := done()
		if err != nil {
			t.Fatalf("wait for %s: %v", what, err)
		}
		if ok {
			return
		}
		if time.Now().After(deadline) {
			t.Fatalf("%s did not happen in %s", what, timeout)
		}
		time.Sleep(500 * time.Millisecond)
	}
}

// objects lists the release's objects in the namespace with their UIDs, the Deployment's selector and its pods,
// sorted, so two lists compare as text.
func (c *cluster) objects(t *testing.T, release string) []string {
	t.Helper()
	resources := []schema.GroupVersionResource{
		{Group: "apps", Version: "v1", Resource: "deployments"},
		{Version: "v1", Resource: "services"},
		{Version: "v1", Resource: "secrets"},
		{Version: "v1", Resource: "serviceaccounts"},
		{Version: "v1", Resource: "pods"},
		{Group: "autoscaling", Version: "v2", Resource: "horizontalpodautoscalers"},
		{Group: "policy", Version: "v1", Resource: "poddisruptionbudgets"},
		{Group: "policy.linkerd.io", Version: "v1beta3", Resource: "servers"},
		{Group: "policy.linkerd.io", Version: "v1beta1", Resource: "serverauthorizations"},
		{Group: "traefik.io", Version: "v1alpha1", Resource: "middlewares"},
		{Group: "traefik.io", Version: "v1alpha1", Resource: "ingressroutes"},
	}
	var lines []string
	for _, resource := range resources {
		list, err := c.client.Resource(resource).Namespace(namespace).List(t.Context(), metav1.ListOptions{})
		if err != nil {
			t.Fatalf("list %s: %v", resource.Resource, err)
		}
		for _, item := range list.Items {
			if !strings.HasPrefix(item.GetName(), release+"-") || item.GetDeletionTimestamp() != nil ||
				strings.HasPrefix(item.GetName(), "sh.helm.release") {
				continue
			}
			line := fmt.Sprintf("%s/%s %s", item.GetKind(), item.GetName(), item.GetUID())
			if item.GetKind() == "Deployment" {
				selector, _, _ := unstructured.NestedStringMap(item.Object, "spec", "selector", "matchLabels")
				line += fmt.Sprintf(" selector=%v", selector)
			}
			lines = append(lines, line)
		}
	}
	sort.Strings(lines)
	return lines
}

// waitForPods waits until the release's Deployment has rolled out with every replica available.
func (c *cluster) waitForPods(t *testing.T, release string) {
	t.Helper()
	c.waitForReplicas(t, release, 1)
}

// waitForReplicas waits until the release's Deployment has rolled out with at least minAvailable replicas available.
func (c *cluster) waitForReplicas(t *testing.T, release string, minAvailable int64) {
	t.Helper()
	deployments := schema.GroupVersionResource{Group: "apps", Version: "v1", Resource: "deployments"}
	c.waitFor(t, fmt.Sprintf("the Deployment of %s to roll out", release), func() (bool, error) {
		object := c.get(t, deployments, release+"-deployment-v2")
		generation := object.GetGeneration()
		observed, _, _ := unstructured.NestedInt64(object.Object, "status", "observedGeneration")
		replicas, _, _ := unstructured.NestedInt64(object.Object, "status", "replicas")
		updated, _, _ := unstructured.NestedInt64(object.Object, "status", "updatedReplicas")
		available, _, _ := unstructured.NestedInt64(object.Object, "status", "availableReplicas")
		return observed == generation && replicas == updated && updated == available && available >= minAvailable, nil
	})
}

// difference lists the lines only in before and only in after.
func difference(before, after []string) (gone, added []string) {
	inAfter := map[string]bool{}
	for _, line := range after {
		inAfter[line] = true
	}
	inBefore := map[string]bool{}
	for _, line := range before {
		inBefore[line] = true
		if !inAfter[line] {
			gone = append(gone, line)
		}
	}
	for _, line := range after {
		if !inBefore[line] {
			added = append(added, line)
		}
	}
	return gone, added
}

func runtimeDefaultConverter(object *unstructured.Unstructured, into any) error {
	data, err := json.Marshal(object.Object)
	if err != nil {
		return err
	}
	return json.Unmarshal(data, into)
}
