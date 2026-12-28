package components

import (
	"path/filepath"

	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/studioctl/internal/envtopology"
)

const (
	devImageTagPDF3   = "localtest-pdf3:dev"
	buildCacheRefPDF3 = "ghcr.io/altinn/altinn-studio/localtest-pdf3-dev-cache:buildcache"
)

func registerPDFComponents(manifest *Manifest, opts *Options) {
	manifest.addContainer(opts, pdfImage(opts), pdfContainer(opts), true)
	manifest.addBinding(envtopology.RuntimeBinding{
		ComponentID: envtopology.ComponentPDF,
		Destination: envtopology.BoundTopologyDestination{
			Location: envtopology.DestinationLocationEnv,
			Kind:     envtopology.DestinationKindHTTP,
			URL:      "http://" + ContainerPDF3 + ":5031",
		},
		Enabled: true,
	})
}

func pdfImage(ctx *Options) resource.ImageResource {
	if ctx.ImageMode == DevMode && ctx.DevConfig != nil {
		// src/ is the build context, for the shared Go module in src/common/go.
		return localDevImage(ctx.PrebuiltDevImages, &resource.BuiltImage{
			Enabled:     nil,
			ContextPath: filepath.ToSlash(filepath.Join(ctx.DevConfig.RepoRoot, "src")),
			Dockerfile: filepath.ToSlash(
				filepath.Join(ctx.DevConfig.RepoRoot, "src/Runtime/pdf3/Dockerfile.worker"),
			),
			Build:     buildCacheOptions(buildCacheRefPDF3),
			Tag:       devImageTagPDF3,
			DependsOn: nil,
		})
	}
	return &resource.PulledImage{
		Enabled:    nil,
		Ref:        ctx.Images.Core.PDF3.Ref(),
		PullPolicy: pullPolicyFor(ctx.Images.Core.PDF3),
	}
}

func pdfContainer(ctx *Options) *ContainerSpec {
	env := pdfEnv(ctx.Topology)
	spec := newContainerSpec(
		ContainerPDF3,
		// TODO: same as above, we only need host port mapping here because old
		[]types.PortMapping{newPort("5300", "5031")},
		env,
		// pdf3's entrypoint imports the bundle into its Chromium's certificate store, which ignores the system's.
		ctx.CABundle.Mount(env, nil),
		nil,
		[]string{ContainerLocaltest},
		nil,
	)
	// PDF runs as an internal service and has no host-writable mounts, so avoid host UID/GID remapping.
	spec.UseDefaultUser = true
	return spec
}

func pdfEnv(topology envtopology.Local) map[string]string {
	return map[string]string{
		"TZ":                             "Europe/Oslo",
		"PDF3_ENVIRONMENT":               "localtest",
		"PDF3_QUEUE_SIZE":                "3",
		"PDF3_LOCALTEST_PUBLIC_BASE_URL": topology.LocaltestBaseURL(),
	}
}
