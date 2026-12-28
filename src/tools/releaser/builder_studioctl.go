package main

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"

	"altinn.studio/releaser/internal"
	"altinn.studio/releaser/internal/version"
)

type studioctlBuilder struct {
	log internal.Logger
}

const distManifestFile = ".dist-manifest.json"

var errDistManifestArtifactPathMissing = errors.New("dist manifest contains artifact without path")

type studioctlDistManifest struct {
	Artifacts []string `json:"artifacts"`
}

func newStudioctlBuilder() *studioctlBuilder {
	return &studioctlBuilder{
		log: internal.NopLogger{},
	}
}

func (b *studioctlBuilder) Build(
	ctx context.Context,
	ver *version.Version,
	outputDir string,
) ([]string, error) {
	buildDir, err := b.prepare(ctx, outputDir)
	if err != nil {
		return nil, err
	}

	b.log.Info("Building studioctl distribution...")
	manifestPath := filepath.Join(outputDir, distManifestFile)
	if err := b.runDist(ctx, ver.String(), buildDir, outputDir, distPath{"-manifest", manifestPath}); err != nil {
		return nil, fmt.Errorf("build studioctl distribution: %w", err)
	}

	return readStudioctlDistManifest(manifestPath)
}

// Stage builds the studioctl distribution without packing it, and copies the Windows files to sign to toSignDir.
func (b *studioctlBuilder) Stage(ctx context.Context, ver *version.Version, outputDir, toSignDir string) error {
	buildDir, err := b.prepare(ctx, outputDir)
	if err != nil {
		return err
	}

	b.log.Info("Staging studioctl distribution for signing...")
	if err := b.runDist(ctx, ver.String(), buildDir, outputDir, distPath{"-to-sign", toSignDir}); err != nil {
		return fmt.Errorf("stage studioctl distribution: %w", err)
	}
	return nil
}

// Finish packs the studioctl distribution staged in outputDir with the signed Windows files in signedDir.
func (b *studioctlBuilder) Finish(
	ctx context.Context,
	ver *version.Version,
	outputDir, signedDir string,
) ([]string, error) {
	buildDir, err := b.prepare(ctx, outputDir)
	if err != nil {
		return nil, err
	}

	b.log.Info("Packing signed studioctl distribution...")
	manifestPath := filepath.Join(outputDir, distManifestFile)
	if err := b.runDist(
		ctx, ver.String(), buildDir, outputDir,
		distPath{"-signed", signedDir},
		distPath{"-manifest", manifestPath},
	); err != nil {
		return nil, fmt.Errorf("pack studioctl distribution: %w", err)
	}

	return readStudioctlDistManifest(manifestPath)
}

func (b *studioctlBuilder) prepare(ctx context.Context, outputDir string) (string, error) {
	if b.log == nil {
		b.log = internal.NopLogger{}
	}

	root, err := internal.NewGitCLI().RepoRoot(ctx)
	if err != nil {
		return "", fmt.Errorf("get repo root: %w", err)
	}
	if err := internal.EnsureDir(outputDir); err != nil {
		return "", fmt.Errorf("create output directory: %w", err)
	}
	return filepath.Join(root, "src/cli"), nil
}

// distPath is a dist flag that takes a path.
type distPath struct {
	flag string
	path string
}

// runDist runs the studioctl dist command for a release of all platforms. It makes the paths absolute, since the
// command runs from buildDir.
func (b *studioctlBuilder) runDist(ctx context.Context, ver, buildDir, outputDir string, paths ...distPath) error {
	absOutputDir, err := filepath.Abs(outputDir)
	if err != nil {
		return fmt.Errorf("resolve output directory: %w", err)
	}

	args := []string{
		"run",
		"./cmd/dev",
		"dist",
		"-version", ver,
		"-output", absOutputDir,
		"-platform", "all",
		"-release",
	}
	for _, path := range paths {
		absPath, absErr := filepath.Abs(path.path)
		if absErr != nil {
			return fmt.Errorf("resolve %s path: %w", path.flag, absErr)
		}
		args = append(args, path.flag, absPath)
	}
	//nolint:gosec // G204: command and arguments are fixed local tooling paths and release version.
	cmd := exec.CommandContext(ctx, "go", args...)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	cmd.Dir = buildDir

	if err := cmd.Run(); err != nil {
		return fmt.Errorf("run studioctl dist command: %w", err)
	}
	return nil
}

func readStudioctlDistManifest(path string) ([]string, error) {
	content, err := os.ReadFile(path) //nolint:gosec // G304: path is created by local dist command.
	if err != nil {
		return nil, fmt.Errorf("read dist manifest: %w", err)
	}

	var manifest studioctlDistManifest
	if err := json.Unmarshal(content, &manifest); err != nil {
		return nil, fmt.Errorf("parse dist manifest: %w", err)
	}

	var artifacts []string
	for _, artifact := range manifest.Artifacts {
		if artifact == "" {
			return nil, errDistManifestArtifactPathMissing
		}
		artifacts = append(artifacts, artifact)
	}

	return artifacts, nil
}
