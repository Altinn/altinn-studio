package appimage_test

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/appimage"
	repocontext "altinn.studio/studioctl/internal/context"
)

// The v9 app template and Studio's default Dockerfile for its line, as this checkout has them.
const (
	v9TemplateRoot     = "../../../App/template/v9/src"
	v9DefaultDirectory = "../../../App/base-images/9-11.0"
)

func TestBuildSpecForApp_StandaloneAppWithoutDockerfileUsesStudioDefault(t *testing.T) {
	t.Parallel()

	appRoot := copyV9Template(t)
	studioDefault := readV9Default(t)

	spec, err := appimage.BuildSpecForApp(repocontext.Detection{AppRoot: appRoot, InAppRepo: true}, "", studioDefault)
	if err != nil {
		t.Fatalf("BuildSpecForApp() error = %v", err)
	}

	if spec.ContextPath != appRoot {
		t.Fatalf("ContextPath = %q, want %q", spec.ContextPath, appRoot)
	}
	if spec.Dockerfile != "" {
		t.Fatalf("Dockerfile = %q, want generated dockerfile", spec.Dockerfile)
	}
	assertInOrder(t, spec.DockerfileContent, []string{
		"FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS build",
		"RUN dotnet publish App/App.csproj --configuration Release --output /app_output",
		`COPY ["App/config/","/app_output/config/"]`,
		"FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final",
		`ENTRYPOINT ["dotnet", "Altinn.Application.dll"]`,
	})
	if spec.DockerignoreContent != studioDefault.Dockerignore {
		t.Fatalf("DockerignoreContent = %q, want the default's", spec.DockerignoreContent)
	}

	cleanup, err := appimage.MaterializeDockerfile(&spec)
	if err != nil {
		t.Fatalf("MaterializeDockerfile() error = %v", err)
	}
	t.Cleanup(func() {
		if cleanupErr := cleanup(); cleanupErr != nil {
			t.Errorf("cleanup() error = %v", cleanupErr)
		}
	})
	written, err := os.ReadFile(spec.Dockerfile + ".dockerignore")
	if err != nil {
		t.Fatalf("read the Dockerfile's own ignore file: %v", err)
	}
	if string(written) != studioDefault.Dockerignore {
		t.Fatalf("written ignore file = %q, want the default's", written)
	}
}

func TestBuildSpecForApp_StudioRepoAppWithoutDockerfileTakesStagesFromStudioDefault(t *testing.T) {
	t.Parallel()

	studioRoot, err := filepath.Abs(filepath.Join("..", "..", "..", ".."))
	if err != nil {
		t.Fatalf("filepath.Abs() error = %v", err)
	}
	appRoot := filepath.Join(studioRoot, "src", "App", "template", "v9", "src")
	if appimage.HasDockerfile(appRoot) {
		t.Fatalf("%s has a Dockerfile, want the template without one", appRoot)
	}

	spec, err := appimage.BuildSpecForApp(repocontext.Detection{
		AppRoot:      appRoot,
		StudioRoot:   studioRoot,
		InAppRepo:    true,
		InStudioRepo: true,
	}, "", readV9Default(t))
	if err != nil {
		t.Fatalf("BuildSpecForApp() error = %v", err)
	}

	assertInOrder(t, spec.DockerfileContent, []string{
		"FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet-build:9-11.0 AS restore",
		`RUN ["dotnet","restore","App/template/v9/src/App/App.csproj"]`,
		`COPY ["App/template/v9/src/App/config/","/app_output/config/"]`,
		"FROM ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0 AS final",
		`ENTRYPOINT ["dotnet", "Altinn.Application.dll"]`,
	})
	if !strings.HasPrefix(spec.DockerignoreContent, "**\n") {
		t.Fatalf("DockerignoreContent = %q, want the generated allowlist", spec.DockerignoreContent)
	}
}

func TestBuildSpecForApp_AppWithoutDockerfileOrStudioDefaultIsRefused(t *testing.T) {
	t.Parallel()

	_, err := appimage.BuildSpecForApp(repocontext.Detection{AppRoot: copyV9Template(t), InAppRepo: true}, "", nil)
	if !errors.Is(err, appimage.ErrDockerfileNotFound) {
		t.Fatalf("BuildSpecForApp() error = %v, want %v", err, appimage.ErrDockerfileNotFound)
	}
}

func TestBuildSpecForApp_StudioDefaultThisStudioctlLacksIsRefused(t *testing.T) {
	t.Parallel()

	_, err := appimage.BuildSpecForApp(
		repocontext.Detection{AppRoot: copyV9Template(t), InAppRepo: true},
		"",
		&appimage.DefaultDockerfile{Line: "10-12.0", Dockerfile: "", Dockerignore: ""},
	)
	if err == nil || !strings.Contains(err.Error(), "10-12.0") || !strings.Contains(err.Error(), "update studioctl") {
		t.Fatalf("BuildSpecForApp() error = %v, want it to name the line and to update studioctl", err)
	}
}

func TestBuildSpecForApp_AppDockerfileWinsOverStudioDefault(t *testing.T) {
	t.Parallel()

	appRoot := t.TempDir()
	writeTestAppDockerfile(t, appRoot, "Altinn.Application.dll")

	spec, err := appimage.BuildSpecForApp(
		repocontext.Detection{AppRoot: appRoot, InAppRepo: true},
		"",
		readV9Default(t),
	)
	if err != nil {
		t.Fatalf("BuildSpecForApp() error = %v", err)
	}
	if spec.Dockerfile != filepath.Join(appRoot, "Dockerfile") || spec.DockerignoreContent != "" {
		t.Fatalf("spec = %+v, want the app's own Dockerfile", spec)
	}
}

func readV9Default(t *testing.T) *appimage.DefaultDockerfile {
	t.Helper()
	dockerfile, err := os.ReadFile(filepath.Join(filepath.FromSlash(v9DefaultDirectory), "app.Dockerfile"))
	if err != nil {
		t.Fatalf("read the default Dockerfile: %v", err)
	}
	dockerignore, err := os.ReadFile(
		filepath.Join(filepath.FromSlash(v9DefaultDirectory), "app.Dockerfile.dockerignore"),
	)
	if err != nil {
		t.Fatalf("read the default Dockerfile's ignore file: %v", err)
	}
	return &appimage.DefaultDockerfile{
		Line:         "9-11.0",
		Dockerfile:   string(dockerfile),
		Dockerignore: string(dockerignore),
	}
}

// copyV9Template copies the v9 app template, which has no Dockerfile, to a folder outside the Studio repository.
func copyV9Template(t *testing.T) string {
	t.Helper()
	appRoot := filepath.Join(t.TempDir(), "app")
	if err := os.CopyFS(appRoot, os.DirFS(filepath.FromSlash(v9TemplateRoot))); err != nil {
		t.Fatalf("copy the v9 template: %v", err)
	}
	if appimage.HasDockerfile(appRoot) {
		t.Fatalf("the v9 template has a Dockerfile, want one without")
	}
	return appRoot
}
