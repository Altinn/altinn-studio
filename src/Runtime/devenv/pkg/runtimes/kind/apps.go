package kind

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"sigs.k8s.io/yaml"

	"altinn.studio/devenv/pkg/kubernetes"
	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/devenv/pkg/runtimes/kind/manifests"
)

const (
	// AppStandInImage is the image that stands in for an app, as kind's nodes pull it. It answers the probes on the
	// app's port, and has a shell for tests to look inside the pod.
	AppStandInImage = "localhost:5001/app-chart-stand-in:latest"
	// AppChartURL is where kind's nodes pull the app chart from, as a runtime cluster's OCIRepository names it.
	AppChartURL = "oci://kind-registry:5000/studio-apps/app-chart/deployment"
	// AppsEnvironment is the runtime environment whose apps-config the cluster has.
	AppsEnvironment = "at22"

	appsRuntimeName  = "apps-runtime"
	appsConfigName   = "apps-config"
	appsPlatformName = "apps-platform"
	appChartPush     = "oci://localhost:" + registryPort + "/studio-apps/app-chart"
)

var errInvalidAppFiles = errors.New("the checkout's files for apps are not as expected")

// AppsRef returns a reference to what apps need in the cluster, which IncludeApps adds. An app's HelmRelease depends on
// it.
func (r *KindContainerRuntime) AppsRef() resource.ResourceRef {
	return resource.RefID(resource.KubernetesObjectSetID(appsRuntimeName))
}

func (r *KindContainerRuntime) addApps(graph *resource.Graph, baseInfra *resource.KubernetesObjectSet) error {
	root, err := projectroot.Find(projectroot.RepositoryMarker)
	if err != nil {
		return fmt.Errorf("find repository root for apps: %w", err)
	}
	resources, err := appsResources(root, r.ClusterRef(), r.RegistryRef(), baseInfra)
	if err != nil {
		return err
	}
	if err := graph.AddAll(resources...); err != nil {
		return fmt.Errorf("add apps resources: %w", err)
	}
	return nil
}

// appsResources gives the cluster what a runtime cluster gives apps. From the checkout at root: the app chart in the
// registry, followed by the syncroot's OCIRepository, the syncroot's startup values of runtime version 9 and platform
// proxy's namespace, the environment's apps-config, and the stand-in app's image. Besides, what the platform team's
// cluster configuration gives apps (manifests.BuildAppPlatform).
func appsResources(
	root string,
	cluster resource.ResourceRef,
	registry resource.ResourceRef,
	baseInfra *resource.KubernetesObjectSet,
) ([]resource.Resource, error) {
	chartPath := filepath.Join(root, "charts", "app")
	version, err := chartVersion(chartPath)
	if err != nil {
		return nil, err
	}
	chart := &resource.OCIArtifact{
		Format:    resource.OCIArtifactFormatHelmChart,
		Name:      "app-chart",
		URL:       appChartPush,
		Path:      chartPath,
		DependsOn: []resource.ResourceRef{registry},
	}
	standInPath := filepath.Join(chartPath, "test", "app")
	standIn := &resource.BuiltImage{
		ContextPath: standInPath,
		Dockerfile:  filepath.Join(standInPath, "Dockerfile"),
		Tag:         "app-chart-stand-in:latest",
	}
	standInPublished := &resource.PublishedImage{
		Ref:       AppStandInImage,
		Source:    resource.Ref(standIn),
		DependsOn: []resource.ResourceRef{registry},
	}
	appsConfig := &resource.KubernetesObjectSet{
		Name:      appsConfigName,
		Cluster:   cluster,
		Path:      filepath.Join(root, "infra", "runtime", "apps-config", AppsEnvironment),
		DependsOn: []resource.ResourceRef{resource.Ref(baseInfra)},
	}
	platformManifest, err := kubernetes.ObjectsManifest(manifests.BuildAppPlatform())
	if err != nil {
		return nil, fmt.Errorf("render what the platform gives apps: %w", err)
	}
	platform := &resource.KubernetesObjectSet{
		Name:      appsPlatformName,
		Cluster:   cluster,
		Manifest:  platformManifest,
		DependsOn: []resource.ResourceRef{resource.Ref(baseInfra)},
	}
	manifest, err := appsRuntimeManifest(root, version)
	if err != nil {
		return nil, err
	}
	runtime := &resource.KubernetesObjectSet{
		Name:     appsRuntimeName,
		Cluster:  cluster,
		Manifest: manifest,
		DependsOn: []resource.ResourceRef{
			resource.Ref(baseInfra),
			resource.Ref(appsConfig),
			resource.Ref(platform),
			resource.Ref(chart),
			resource.Ref(standInPublished),
		},
	}
	return []resource.Resource{chart, standIn, standInPublished, appsConfig, platform, runtime}, nil
}

// appsRuntimeManifest gives the syncroot's objects for apps: the startup values of runtime version 9, the app chart's
// OCIRepository, pointed at the chart in the cluster's registry, and the platform proxy's namespace, which the chart
// writes the app's subscription key into.
func appsRuntimeManifest(root, chartVersion string) (string, error) {
	syncroot := filepath.Join(root, "infra", "runtime", "syncroot", "base")
	startupValues, err := os.ReadFile(filepath.Clean(filepath.Join(syncroot, "app-runtime-9.yaml")))
	if err != nil {
		return "", fmt.Errorf("read the startup values of runtime version 9: %w", err)
	}
	data, err := os.ReadFile(filepath.Clean(filepath.Join(syncroot, "app-chart.yaml")))
	if err != nil {
		return "", fmt.Errorf("read the app chart's OCIRepository: %w", err)
	}
	var repository map[string]any
	if unmarshalErr := yaml.Unmarshal(data, &repository); unmarshalErr != nil {
		return "", fmt.Errorf("read the app chart's OCIRepository: %w", unmarshalErr)
	}
	spec, ok := repository["spec"].(map[string]any)
	if !ok {
		return "", fmt.Errorf("%w: the app chart's OCIRepository has no spec", errInvalidAppFiles)
	}
	// The ring's tag is the chart's version here, which the registry has without a ring.
	spec["url"] = AppChartURL
	spec["provider"] = "generic"
	spec["insecure"] = true
	spec["ref"] = map[string]any{"tag": chartVersion}
	chartRepository, err := yaml.Marshal(repository)
	if err != nil {
		return "", fmt.Errorf("write the app chart's OCIRepository: %w", err)
	}
	proxyNamespace, err := syncrootObject(filepath.Join(syncroot, "platform-proxy.yaml"), "Namespace")
	if err != nil {
		return "", err
	}
	return strings.Join([]string{string(startupValues), string(chartRepository), proxyNamespace}, "\n---\n"), nil
}

// syncrootObject gives the document of the kind in the syncroot's file, which can hold several.
func syncrootObject(file, kind string) (string, error) {
	data, err := os.ReadFile(filepath.Clean(file))
	if err != nil {
		return "", fmt.Errorf("read %s: %w", filepath.Base(file), err)
	}
	for document := range strings.SplitSeq(string(data), "\n---\n") {
		var object struct {
			Kind string `json:"kind"`
		}
		if yaml.Unmarshal([]byte(document), &object) == nil && object.Kind == kind {
			return document, nil
		}
	}
	return "", fmt.Errorf("%w: %s has no %s", errInvalidAppFiles, filepath.Base(file), kind)
}

func chartVersion(chartPath string) (string, error) {
	data, err := os.ReadFile(filepath.Clean(filepath.Join(chartPath, "Chart.yaml")))
	if err != nil {
		return "", fmt.Errorf("read the app chart: %w", err)
	}
	var chart struct {
		Version string `json:"version"`
	}
	if err := yaml.Unmarshal(data, &chart); err != nil || chart.Version == "" {
		return "", fmt.Errorf("%w: the app chart has no version", errInvalidAppFiles)
	}
	return chart.Version, nil
}
