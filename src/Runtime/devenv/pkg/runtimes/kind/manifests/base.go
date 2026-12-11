// Package manifests builds the Kubernetes objects used by the Kind runtime bootstrap.
//
//nolint:mnd // Manifest literals intentionally use concrete ports and chart defaults.
package manifests

import (
	"encoding/json"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	sourcev1 "github.com/fluxcd/source-controller/api/v1"
	corev1 "k8s.io/api/core/v1"
	apiextensionsv1 "k8s.io/apiextensions-apiserver/pkg/apis/apiextensions/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"

	"altinn.studio/devenv/pkg/runtimecluster"
)

const (
	fluxSystemNamespace   = "flux-system"
	interval1h            = time.Hour
	traefikInstallRetries = 5
)

// BuildBaseInfrastructure creates all base infrastructure resources.
func BuildBaseInfrastructure(caCrt, issuerCrt, issuerKey []byte, includeLinkerd bool) []runtime.Object {
	// TODO: take this one step further and have abstractions to represent resources and have better support
	// for modeling references/dependencies without a ton of magic strings.
	objs := []runtime.Object{
		// Namespaces
		buildNamespace("traefik"),
		buildNamespace("monitoring"),

		// HelmRepositories
		buildHelmRepository("metrics-server", "https://kubernetes-sigs.github.io/metrics-server/"),
		buildHelmRepository("traefik", "https://traefik.github.io/charts"),
		buildHelmRepository("traefik-crds", "https://traefik.github.io/charts"),
		buildHelmRepository("altinn-studio", "https://charts.altinn.studio"),

		// HelmReleases
		buildMetricsServerRelease(),
		buildTraefikCRDsRelease(),
		buildTraefikRelease(includeLinkerd),
	}

	if includeLinkerd {
		objs = append(objs,
			buildNamespace("linkerd"),
			buildLinkerdIdentitySecret(caCrt, issuerCrt, issuerKey),
			buildHelmRepository("linkerd-edge", "https://helm.linkerd.io/edge"),
			buildLinkerdCRDsRelease(),
			buildLinkerdControlPlaneRelease(),
		)
	}

	return objs
}

func buildNamespace(name string) *corev1.Namespace {
	return &corev1.Namespace{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "v1",
			Kind:       "Namespace",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name: name,
		},
	}
}

func buildLinkerdIdentitySecret(caCrt, issuerCrt, issuerKey []byte) *corev1.Secret {
	return &corev1.Secret{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "v1",
			Kind:       "Secret",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "linkerd-identity-issuer",
			Namespace: "linkerd",
		},
		Type: corev1.SecretTypeOpaque,
		StringData: map[string]string{
			"ca.crt":  string(caCrt),
			"tls.crt": string(issuerCrt),
			"tls.key": string(issuerKey),
		},
	}
}

func buildHelmRepository(name, url string) *sourcev1.HelmRepository {
	return &sourcev1.HelmRepository{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "source.toolkit.fluxcd.io/v1",
			Kind:       "HelmRepository",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      name,
			Namespace: fluxSystemNamespace,
		},
		Spec: sourcev1.HelmRepositorySpec{
			Interval: metav1.Duration{Duration: interval1h},
			URL:      url,
		},
	}
}

func buildMetricsServerRelease() *helmv2.HelmRelease {
	values := map[string]any{
		"args": []string{
			"--kubelet-insecure-tls",
			"--kubelet-preferred-address-types=InternalIP,Hostname,ExternalIP",
		},
	}

	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "helm.toolkit.fluxcd.io/v2",
			Kind:       "HelmRelease",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "metrics-server",
			Namespace: "kube-system",
		},
		Spec: helmv2.HelmReleaseSpec{
			Interval: metav1.Duration{Duration: interval1h},
			Install: &helmv2.Install{
				DisableWait: true,
			},
			Upgrade: &helmv2.Upgrade{
				DisableWait: true,
			},
			Chart: &helmv2.HelmChartTemplate{
				Spec: helmv2.HelmChartTemplateSpec{
					Chart:   "metrics-server",
					Version: "3.13.0",
					SourceRef: helmv2.CrossNamespaceObjectReference{
						Kind:      "HelmRepository",
						Name:      "metrics-server",
						Namespace: fluxSystemNamespace,
					},
				},
			},
			Values: mustMarshalJSON(values),
		},
	}
}

func buildTraefikCRDsRelease() *helmv2.HelmRelease {
	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "helm.toolkit.fluxcd.io/v2",
			Kind:       "HelmRelease",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "traefik-crds",
			Namespace: "traefik",
		},
		Spec: helmv2.HelmReleaseSpec{
			Interval: metav1.Duration{Duration: interval1h},
			Chart: &helmv2.HelmChartTemplate{
				Spec: helmv2.HelmChartTemplateSpec{
					Chart:   "traefik-crds",
					Version: "1.13.1",
					SourceRef: helmv2.CrossNamespaceObjectReference{
						Kind:      "HelmRepository",
						Name:      "traefik-crds",
						Namespace: fluxSystemNamespace,
					},
				},
			},
		},
	}
}

func buildLinkerdCRDsRelease() *helmv2.HelmRelease {
	values := map[string]any{
		"installGatewayAPI": true,
	}

	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "helm.toolkit.fluxcd.io/v2",
			Kind:       "HelmRelease",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "linkerd-crds",
			Namespace: "linkerd",
		},
		Spec: helmv2.HelmReleaseSpec{
			Interval: metav1.Duration{Duration: interval1h},
			Chart: &helmv2.HelmChartTemplate{
				Spec: helmv2.HelmChartTemplateSpec{
					Chart:   "linkerd-crds",
					Version: runtimecluster.Current().Packages.Linkerd.Chart,
					SourceRef: helmv2.CrossNamespaceObjectReference{
						Kind:      "HelmRepository",
						Name:      "linkerd-edge",
						Namespace: fluxSystemNamespace,
					},
				},
			},
			Values: mustMarshalJSON(values),
		},
	}
}

// buildLinkerdControlPlaneRelease keeps the values that change behavior in step with the runtime clusters' Linkerd
// (dis-way/gitops-manifests, oci/linkerd). From 2026.7.2 the chart injects the proxy as a native sidecar by default.
func buildLinkerdControlPlaneRelease() *helmv2.HelmRelease {
	values := map[string]any{
		"policyController": map[string]any{
			"image": map[string]any{
				"name": "ghcr.io/linkerd/policy-controller",
			},
		},
		"proxy": map[string]any{
			"image": map[string]any{
				"name": "ghcr.io/linkerd/proxy",
			},
			"livenessProbe":  map[string]any{"timeoutSeconds": 10},
			"readinessProbe": map[string]any{"timeoutSeconds": 10},
		},
		// A failing injector blocks pod creation, as in the runtime clusters, rather than
		// letting a pod start without its proxy.
		"webhookFailurePolicy": "Fail",
		"proxyInit": map[string]any{
			"image": map[string]any{
				"name": "ghcr.io/linkerd/proxy-init",
			},
		},
		"debugContainer": map[string]any{
			"image": map[string]any{
				"name": "ghcr.io/linkerd/debug",
			},
		},
	}

	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "helm.toolkit.fluxcd.io/v2",
			Kind:       "HelmRelease",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "linkerd-control-plane",
			Namespace: "linkerd",
		},
		Spec: helmv2.HelmReleaseSpec{
			Interval: metav1.Duration{Duration: interval1h},
			Install: &helmv2.Install{
				CRDs: helmv2.Skip,
			},
			Upgrade: &helmv2.Upgrade{
				CRDs: helmv2.Skip,
			},
			DependsOn: []helmv2.DependencyReference{
				{Name: "linkerd-crds", Namespace: "linkerd"},
			},
			Chart: &helmv2.HelmChartTemplate{
				Spec: helmv2.HelmChartTemplateSpec{
					Chart:   "linkerd-control-plane",
					Version: runtimecluster.Current().Packages.Linkerd.Chart,
					SourceRef: helmv2.CrossNamespaceObjectReference{
						Kind:      "HelmRepository",
						Name:      "linkerd-edge",
						Namespace: fluxSystemNamespace,
					},
				},
			},
			Values: mustMarshalJSON(values),
			ValuesFrom: []helmv2.ValuesReference{
				{
					Kind:       "Secret",
					Name:       "linkerd-identity-issuer",
					ValuesKey:  "ca.crt",
					TargetPath: "identityTrustAnchorsPEM",
				},
				{
					Kind:       "Secret",
					Name:       "linkerd-identity-issuer",
					ValuesKey:  "tls.crt",
					TargetPath: "identity.issuer.tls.crtPEM",
				},
				{
					Kind:       "Secret",
					Name:       "linkerd-identity-issuer",
					ValuesKey:  "tls.key",
					TargetPath: "identity.issuer.tls.keyPEM",
				},
			},
		},
	}
}

//nolint:funlen // The manifest literal is easier to review as one block.
func buildTraefikRelease(includeLinkerd bool) *helmv2.HelmRelease {
	values := map[string]any{
		"global": map[string]any{
			"checkNewVersion":    false,
			"sendAnonymousUsage": false,
		},
		"deployment": map[string]any{
			"podAnnotations": map[string]any{
				"linkerd.io/inject": "enabled",
			},
		},
		"providers": map[string]any{
			"kubernetesCRD": map[string]any{
				"enabled": true,
			},
			"kubernetesGateway": map[string]any{
				"enabled": false,
			},
			"kubernetesIngress": map[string]any{
				"enabled": false,
			},
		},
		"ports": map[string]any{
			"web": map[string]any{
				"nodePort": 30000,
				"expose": map[string]any{
					"default": true,
				},
			},
			"websecure": map[string]any{
				"nodePort": 30001,
				"expose": map[string]any{
					"default": true,
				},
			},
			"traefik": map[string]any{
				"nodePort": 30002,
				"expose": map[string]any{
					"default": true,
				},
				"forwardedHeaders": map[string]any{
					"insecure": true,
				},
			},
		},
		"service": map[string]any{
			"type": "NodePort",
		},
	}

	dependsOn := []helmv2.DependencyReference{
		{Name: "traefik-crds", Namespace: "traefik"},
	}
	if includeLinkerd {
		dependsOn = append(dependsOn,
			helmv2.DependencyReference{Name: "linkerd-crds", Namespace: "linkerd"},
			helmv2.DependencyReference{Name: "linkerd-control-plane", Namespace: "linkerd"},
		)
	}

	return &helmv2.HelmRelease{
		TypeMeta: metav1.TypeMeta{
			APIVersion: "helm.toolkit.fluxcd.io/v2",
			Kind:       "HelmRelease",
		},
		ObjectMeta: metav1.ObjectMeta{
			Name:      "traefik",
			Namespace: "traefik",
		},
		Spec: helmv2.HelmReleaseSpec{
			Interval: metav1.Duration{Duration: interval1h},
			// Traefik's Service goes through Linkerd's injector, which can refuse connections for a moment after
			// Linkerd's release is ready. Flux tries again, as it does in the runtime clusters.
			Install: &helmv2.Install{
				DisableWait: true,
				CRDs:        helmv2.Skip,
				Remediation: &helmv2.InstallRemediation{Retries: traefikInstallRetries},
			},
			Upgrade: &helmv2.Upgrade{
				DisableWait: true,
				CRDs:        helmv2.Skip,
				Remediation: &helmv2.UpgradeRemediation{Retries: traefikInstallRetries},
			},
			DependsOn: dependsOn,
			Chart: &helmv2.HelmChartTemplate{
				Spec: helmv2.HelmChartTemplateSpec{
					Chart:   "traefik",
					Version: runtimecluster.Current().Packages.Traefik.Chart,
					SourceRef: helmv2.CrossNamespaceObjectReference{
						Kind:      "HelmRepository",
						Name:      "traefik",
						Namespace: fluxSystemNamespace,
					},
				},
			},
			Values: mustMarshalJSON(values),
		},
	}
}

func mustMarshalJSON(v any) *apiextensionsv1.JSON {
	data, err := json.Marshal(v)
	if err != nil {
		panic(err)
	}
	return &apiextensionsv1.JSON{Raw: data}
}
