package kind

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"sigs.k8s.io/yaml"

	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/resource"
)

const (
	// AppStandInImage is the image that stands in for an app, as kind's nodes pull it. It answers the probes on the
	// app's port, and has a shell for tests to look inside the pod.
	AppStandInImage = "localhost:5001/app-chart-stand-in:latest"
	// AppChartURL is where kind's nodes pull the app chart from, as a runtime cluster's OCIRepository names it.
	AppChartURL = "oci://kind-registry:5000/studio-apps/app-chart/deployment"
	// AppsEnvironment is the runtime environment whose apps-config the cluster has.
	AppsEnvironment = "at22"

	appsRuntimeName = "apps-runtime"
	appsConfigName  = "apps-config"
	appChartPush    = "oci://localhost:" + registryPort + "/studio-apps/app-chart"
)

var errInvalidAppFiles = errors.New("the checkout's files for apps are not as expected")

// appVolumes are what the platform gives apps in a runtime cluster, which the app chart mounts: the keys volume, the
// access token, and the v8 settings with the service owner's vault credential, here without one.
const appVolumes = `apiVersion: v1
kind: PersistentVolumeClaim
metadata:
  name: keys
  namespace: default
spec:
  accessModes: [ReadWriteOnce]
  resources:
    requests:
      storage: 10Mi
---
apiVersion: v1
kind: Secret
metadata:
  name: accesstoken
  namespace: default
stringData:
  token: local
---
apiVersion: v1
kind: Secret
metadata:
  name: altinn-appsettings-secret
  namespace: default
stringData:
  altinn-appsettings-secret.json: "{}"
---
apiVersion: v1
kind: Namespace
metadata:
  name: runtime-platform-proxy
`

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

// appsResources gives the cluster what a runtime cluster gives apps, from the checkout at root: the app chart in the
// registry, followed by the syncroot's OCIRepository, the startup values of runtime version 9, the environment's
// apps-config, the volumes apps mount, the platform proxy's namespace, and the stand-in app's image.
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
			resource.Ref(chart),
			resource.Ref(standInPublished),
		},
	}
	return []resource.Resource{chart, standIn, standInPublished, appsConfig, runtime}, nil
}

// appsRuntimeManifest gives the syncroot's objects for apps, pointed at the chart in the cluster's registry, and the
// volumes apps mount.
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
	return strings.Join([]string{string(startupValues), string(chartRepository), appVolumes}, "\n---\n"), nil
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
