// Package appimage builds container image specifications for Altinn apps.
package appimage

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"

	"altinn.studio/devenv/pkg/container/types"
	"altinn.studio/studioctl/internal/appnaming"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
	"altinn.studio/studioctl/internal/osutil"
)

const (
	defaultLocalTagPrefix           = "localtest-app:"
	generatedDockerfilePattern      = "localtest-app-*.Dockerfile"
	generatedAppBuildCacheRefPrefix = "ghcr.io/altinn/altinn-studio/app-cache:"
	maxDockerTagLength              = 128
)

// ErrDockerfileNotFound is returned when an app Dockerfile cannot be found.
var ErrDockerfileNotFound = errors.New("dockerfile not found")

// BuildSpec contains container image build details for an app.
type BuildSpec struct {
	ContextPath       string
	Dockerfile        string
	DockerfileContent string
	// DockerignoreContent is the generated Dockerfile's own <Dockerfile>.dockerignore.
	DockerignoreContent string
	ImageTag            string
	Build               types.BuildOptions
}

// DefaultDockerfile is Studio's default Dockerfile for the app's line of base images, which a release of an app
// without a Dockerfile is built with. studioctl-server gives it, from the files of the app.
type DefaultDockerfile struct {
	// Line is the line of base images, such as 9-11.0.
	Line string
	// Dockerfile is the Dockerfile, empty when studioctl-server has none for the line.
	Dockerfile string
	// Dockerignore is the Dockerfile's own ignore file.
	Dockerignore string
}

// HasDockerfile reports whether the app has a Dockerfile of its own at its root, which studioctl builds it with.
func HasDockerfile(appRoot string) bool {
	return fileExists(filepath.Join(appRoot, "Dockerfile"))
}

// BuildSpecForApp builds image build configuration for an app container. studioDefault is Studio's default
// Dockerfile, which builds an app without a Dockerfile of its own, or nil.
func BuildSpecForApp(
	result repocontext.Detection,
	imageTag string,
	studioDefault *DefaultDockerfile,
) (BuildSpec, error) {
	runRepo, err := newRepoContext(result)
	if err != nil {
		return BuildSpec{}, err
	}
	dockerfile, err := readAppDockerfile(runRepo.AppRoot, studioDefault)
	if err != nil {
		return BuildSpec{}, err
	}
	inputs, err := dockerBuildInputs(runRepo, dockerfile)
	if err != nil {
		return BuildSpec{}, err
	}
	var buildOptions types.BuildOptions
	if runRepo.UseGeneratedDockerfile {
		buildCacheRef, err := generatedAppBuildCacheRef(runRepo)
		if err != nil {
			return BuildSpec{}, err
		}
		buildOptions = buildCacheOptions(buildCacheRef)
	}

	if imageTag == "" {
		imageTag = DefaultLocalTag(result.AppRoot)
	}

	return BuildSpec{
		ContextPath:         inputs.ContextPath,
		Dockerfile:          inputs.Dockerfile,
		DockerfileContent:   inputs.DockerfileContent,
		DockerignoreContent: inputs.DockerignoreContent,
		ImageTag:            imageTag,
		Build:               buildOptions,
	}, nil
}

// DefaultLocalTag returns the local app image tag used when no tag is specified.
func DefaultLocalTag(appPath string) string {
	return defaultLocalTagPrefix + appnaming.AppNameFromPath(appPath)
}

// MaterializeDockerfile writes a generated Dockerfile to disk when needed.
func MaterializeDockerfile(spec *BuildSpec) (func() error, error) {
	cleanup := func() error { return nil }
	if spec.DockerfileContent != "" {
		dockerfile, err := writeGeneratedDockerfile(spec.DockerfileContent)
		if err != nil {
			return cleanup, err
		}
		spec.Dockerfile = dockerfile
		cleanup, err = writeGeneratedDockerignore(dockerfile, spec.DockerignoreContent)
		if err != nil {
			return cleanup, err
		}
	}
	if _, statErr := os.Stat(spec.Dockerfile); statErr != nil {
		cleanupErr := cleanup()
		if os.IsNotExist(statErr) {
			return cleanup, fmt.Errorf("%w: %s", ErrDockerfileNotFound, spec.Dockerfile)
		}
		return cleanup, fmt.Errorf("stat dockerfile: %w", errors.Join(statErr, cleanupErr))
	}
	return cleanup, nil
}

type buildInputs struct {
	ContextPath         string
	Dockerfile          string
	DockerfileContent   string
	DockerignoreContent string
}

func dockerBuildInputs(runRepo repoContext, dockerfile appDockerfile) (buildInputs, error) {
	if runRepo.UseGeneratedDockerfile {
		content, err := generateDockerfile(runRepo, dockerfile)
		if err != nil {
			return buildInputs{}, err
		}
		dockerignore, err := generateDockerignore(runRepo)
		if err != nil {
			return buildInputs{}, err
		}
		return buildInputs{
			ContextPath:         runRepo.BuildRoot,
			Dockerfile:          "",
			DockerfileContent:   content,
			DockerignoreContent: dockerignore,
		}, nil
	}

	content, ok, err := appDockerfileWithConfigCopy(runRepo, dockerfile)
	if err != nil {
		return buildInputs{}, err
	}
	if dockerfile.IsDefault() {
		if !ok {
			content = string(dockerfile.Content)
		}
		return buildInputs{
			ContextPath:         runRepo.BuildRoot,
			Dockerfile:          "",
			DockerfileContent:   content,
			DockerignoreContent: dockerfile.Dockerignore,
		}, nil
	}
	if ok {
		return buildInputs{
			ContextPath:         runRepo.BuildRoot,
			Dockerfile:          "",
			DockerfileContent:   content,
			DockerignoreContent: "",
		}, nil
	}
	return buildInputs{
		ContextPath:         runRepo.BuildRoot,
		Dockerfile:          dockerfile.Path,
		DockerfileContent:   "",
		DockerignoreContent: "",
	}, nil
}

func generatedAppBuildCacheRef(runRepo repoContext) (string, error) {
	rel, err := relPathWithin(runRepo.BuildRoot, runRepo.AppRoot)
	if err != nil {
		return "", err
	}
	return generatedAppBuildCacheRefPrefix + dockerTagFromPath(rel), nil
}

func dockerTagFromPath(path string) string {
	tag := appnaming.DockerNameFragment(path)
	if tag == "" {
		tag = "app"
	}
	if len(tag) <= maxDockerTagLength {
		return tag
	}

	hash := sha256.Sum256([]byte(tag))
	suffix := "-" + hex.EncodeToString(hash[:])[:12]
	return strings.Trim(tag[:maxDockerTagLength-len(suffix)], "-") + suffix
}

func buildCacheOptions(ref string) types.BuildOptions {
	if ref == "" || !config.IsCI() {
		return types.BuildOptions{
			CacheFrom: nil,
			CacheTo:   nil,
		}
	}

	opts := types.BuildOptions{
		CacheFrom: []string{"type=registry,ref=" + ref},
		CacheTo:   nil,
	}
	if config.IsTruthyEnv(os.Getenv(config.EnvRegistryCacheWrite)) {
		opts.CacheTo = []string{"type=registry,ref=" + ref + ",mode=max"}
	}
	return opts
}

// writeGeneratedDockerignore writes the Dockerfile's own ignore file next to it, where Docker reads it also outside
// the context, and returns a cleanup that removes both.
func writeGeneratedDockerignore(dockerfile, content string) (func() error, error) {
	removeDockerfile := func() error { return os.Remove(dockerfile) }
	if content == "" {
		return removeDockerfile, nil
	}
	dockerignore := dockerfile + ".dockerignore"
	if err := os.WriteFile(dockerignore, []byte(content), osutil.FilePermOwnerOnly); err != nil {
		return removeDockerfile, fmt.Errorf("write generated dockerignore: %w", errors.Join(err, removeDockerfile()))
	}
	return func() error { return errors.Join(os.Remove(dockerfile), os.Remove(dockerignore)) }, nil
}

func writeGeneratedDockerfile(content string) (string, error) {
	file, err := os.CreateTemp("", generatedDockerfilePattern)
	if err != nil {
		return "", fmt.Errorf("create generated dockerfile: %w", err)
	}
	if _, err := file.WriteString(content); err != nil {
		closeErr := file.Close()
		removeErr := os.Remove(file.Name())
		return "", fmt.Errorf("write generated dockerfile: %w", errors.Join(err, closeErr, removeErr))
	}
	if err := file.Close(); err != nil {
		if removeErr := os.Remove(file.Name()); removeErr != nil {
			return "", fmt.Errorf("close generated dockerfile: %w", errors.Join(err, removeErr))
		}
		return "", fmt.Errorf("close generated dockerfile: %w", err)
	}
	return file.Name(), nil
}
