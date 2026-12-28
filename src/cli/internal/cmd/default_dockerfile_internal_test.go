package cmd

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"altinn.studio/devenv/pkg/container"
	containermock "altinn.studio/devenv/pkg/container/mock"
	"altinn.studio/devenv/pkg/container/types"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// studioDefaultFor9 is Studio's default Dockerfile for line 9-11.0, as studioctl-server gives it.
func studioDefaultFor9(t *testing.T) *studioctlserver.DefaultDockerfile {
	t.Helper()
	directory := filepath.Join("..", "..", "..", "App", "base-images", "9-11.0")
	dockerfile, err := os.ReadFile(filepath.Join(directory, "app.Dockerfile"))
	if err != nil {
		t.Fatalf("read the default Dockerfile: %v", err)
	}
	dockerignore, err := os.ReadFile(filepath.Join(directory, "app.Dockerfile.dockerignore"))
	if err != nil {
		t.Fatalf("read the default Dockerfile's ignore file: %v", err)
	}
	return &studioctlserver.DefaultDockerfile{
		Line:         "9-11.0",
		Dockerfile:   string(dockerfile),
		Dockerignore: string(dockerignore),
	}
}

// v9TemplateApp copies the v9 app template, which has no Dockerfile, to a folder outside the Studio repository.
func v9TemplateApp(t *testing.T) string {
	t.Helper()
	appRoot := filepath.Join(t.TempDir(), "app")
	template := filepath.Join("..", "..", "..", "App", "template", "v9", "src")
	if err := os.CopyFS(appRoot, os.DirFS(template)); err != nil {
		t.Fatalf("copy the v9 template: %v", err)
	}
	return appRoot
}

// buildRecorder is a container client that keeps the Dockerfile and its own ignore file of the build it is asked
// for, which studioctl removes once the build is done.
type buildRecorder struct {
	contextPath  string
	dockerfile   string
	dockerignore string
}

func (r *buildRecorder) client(t *testing.T) *containermock.Client {
	t.Helper()
	client := containermock.New()
	client.BuildFunc = func(_ context.Context, contextPath, dockerfile, _ string, _ ...types.BuildOptions) error {
		r.contextPath = contextPath
		content, err := os.ReadFile(dockerfile)
		if err != nil {
			t.Fatalf("read the Dockerfile of the build: %v", err)
		}
		r.dockerfile = string(content)
		ignore, err := os.ReadFile(dockerfile + ".dockerignore")
		if err != nil {
			t.Fatalf("read the Dockerfile's own ignore file: %v", err)
		}
		r.dockerignore = string(ignore)
		return nil
	}
	return client
}

func (r *buildRecorder) assertStudioDefault(
	t *testing.T,
	appRoot string,
	studioDefault *studioctlserver.DefaultDockerfile,
) {
	t.Helper()
	if r.contextPath != appRoot {
		t.Errorf("build context = %q, want %q", r.contextPath, appRoot)
	}
	head, _, found := strings.Cut(studioDefault.Dockerfile, "COPY . .")
	if !found || !strings.HasPrefix(r.dockerfile, head) {
		t.Errorf("Dockerfile = %q, want Studio's default", r.dockerfile)
	}
	if !strings.Contains(r.dockerfile, `COPY ["App/config/","/app_output/config/"]`) {
		t.Errorf("Dockerfile = %q, want the app's config copied", r.dockerfile)
	}
	if r.dockerignore != studioDefault.Dockerignore {
		t.Errorf("ignore file = %q, want the default's", r.dockerignore)
	}
}

func newBuildCommand(t *testing.T, client container.ContainerClient, localRuns appsvc.LocalRunAcceptor) *AppCommand {
	t.Helper()
	home := t.TempDir()
	cfg := &config.Config{Home: home, DataDir: filepath.Join(home, "data"), Version: config.NewVersion("test-version")}
	return &AppCommand{
		containerClient: func(context.Context) (container.ContainerClient, error) { return client, nil },
		localRuns:       localRuns,
		out:             ui.NewOutput(io.Discard, io.Discard, false),
		cfg:             cfg,
		service:         appsvc.NewService(cfg),
	}
}

func TestAppBuildBuildsAnAppWithoutDockerfileWithStudiosDefault(t *testing.T) {
	t.Parallel()

	appRoot := v9TemplateApp(t)
	studioDefault := studioDefaultFor9(t)
	var asked studioctlserver.LocalRun
	var recorder buildRecorder
	command := newBuildCommand(t, recorder.client(t), fakeLocalRuns{
		asked: &asked,
		acceptance: studioctlserver.LocalRunAcceptance{
			Setup:             studioctlserver.LocalRunOnRuntimeVersion,
			RuntimeVersion:    9,
			DefaultDockerfile: studioDefault,
		},
	})

	if err := command.runBuild(t.Context(), []string{"-p", appRoot}); err != nil {
		t.Fatalf("runBuild() error = %v", err)
	}

	if asked.AppRoot != appRoot {
		t.Errorf("studioctl-server was asked about %q, want %q", asked.AppRoot, appRoot)
	}
	recorder.assertStudioDefault(t, appRoot, studioDefault)
}

func TestAppBuildRefusesAnAppWithoutDockerfileThatStudiosDefaultDoesNotBuild(t *testing.T) {
	t.Parallel()

	appRoot := v9TemplateApp(t)
	client := containermock.New()
	command := newBuildCommand(t, client, fakeLocalRuns{
		acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
	})

	err := command.runBuild(t.Context(), []string{"-p", appRoot})
	if !errors.Is(err, appsvc.ErrNoDockerfile) {
		t.Fatalf("runBuild() error = %v, want %v", err, appsvc.ErrNoDockerfile)
	}
	assertNoContainerCall(t, client.Calls, "Build")
}

func TestAppBuildDoesNotAskStudioctlServerAboutAnAppWithADockerfile(t *testing.T) {
	t.Parallel()

	appRoot := v9TemplateApp(t)
	own := "FROM example.test/sdk AS build\nRUN dotnet publish -o /app_output\nFROM example.test/aspnet AS final\n" +
		"COPY --from=build /app_output .\n"
	if err := os.WriteFile(filepath.Join(appRoot, "Dockerfile"), []byte(own), 0o600); err != nil {
		t.Fatalf("write Dockerfile: %v", err)
	}
	var asked studioctlserver.LocalRun
	client := containermock.New()
	command := newBuildCommand(t, client, fakeLocalRuns{asked: &asked})

	if err := command.runBuild(t.Context(), []string{"-p", appRoot}); err != nil {
		t.Fatalf("runBuild() error = %v", err)
	}

	if asked.AppRoot != "" {
		t.Errorf("studioctl-server was asked about %q, want no question", asked.AppRoot)
	}
	assertContainerCall(t, client.Calls, "Build")
}

func TestRunInAContainerBuildsAnAppWithoutDockerfileWithStudiosDefault(t *testing.T) {
	t.Parallel()

	appRoot := v9TemplateApp(t)
	studioDefault := studioDefaultFor9(t)
	var out bytes.Buffer
	cmd := &RunCommand{out: ui.NewOutput(&out, io.Discard, false)}
	flags := runFlags{}
	progress := cmd.startContainerRunProgress(appsvc.DockerRunSpec{}, flags)
	defer progress.Stop()
	var recorder buildRecorder
	run, err := appsvc.ResolveLocalRun(t.Context(), cmd.out, fakeLocalRuns{
		acceptance: studioctlserver.LocalRunAcceptance{
			Setup:             studioctlserver.LocalRunOnRuntimeVersion,
			RuntimeVersion:    9,
			DefaultDockerfile: studioDefault,
		},
	}, appRoot, 0)
	if err != nil {
		t.Fatalf("ResolveLocalRun() error = %v", err)
	}

	err = cmd.prepareDockerRunImage(
		t.Context(),
		recorder.client(t),
		repocontext.Detection{AppRoot: appRoot, InAppRepo: true},
		run.DefaultDockerfile,
		"localtest-app:app",
		flags,
		progress,
	)
	if err != nil {
		t.Fatalf("prepareDockerRunImage() error = %v", err)
	}

	recorder.assertStudioDefault(t, appRoot, studioDefault)
}

func TestRunInAContainerRefusesAnAppWithoutDockerfileThatStudiosDefaultDoesNotBuild(t *testing.T) {
	t.Parallel()

	cmd := &RunCommand{out: ui.NewOutput(io.Discard, io.Discard, false)}
	flags := runFlags{}
	progress := cmd.startContainerRunProgress(appsvc.DockerRunSpec{}, flags)
	defer progress.Stop()
	client := containermock.New()

	err := cmd.prepareDockerRunImage(
		t.Context(),
		client,
		repocontext.Detection{AppRoot: v9TemplateApp(t), InAppRepo: true},
		nil,
		"localtest-app:app",
		flags,
		progress,
	)
	if !errors.Is(err, appsvc.ErrNoDockerfile) {
		t.Fatalf("prepareDockerRunImage() error = %v, want %v", err, appsvc.ErrNoDockerfile)
	}
	assertNoContainerCall(t, client.Calls, "BuildWithProgress")
}
