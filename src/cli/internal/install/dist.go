package install

import (
	"fmt"
	"os"
	"path/filepath"

	agentskills "altinn.studio/studioctl/internal/cmd/agent/skills"
	"altinn.studio/studioctl/internal/osutil"
)

const releaseNotesFileName = "release-notes.md"

// ResourcesSources are the inputs a resources archive is made from.
type ResourcesSources struct {
	ServerDir    string
	LocaltestDir string
	// AgentSkillDirs are the skill directories to ship. The archive names each after the name in its SKILL.md.
	AgentSkillDirs []string
}

// ResourcesArchiveOptions describes the inputs needed to create a resources archive.
type ResourcesArchiveOptions struct {
	GOOS      string
	GOARCH    string
	OutputDir string
	Sources   ResourcesSources
}

// CreateResourcesArchive creates a studioctl resources archive for a target platform.
func CreateResourcesArchive(opts ResourcesArchiveOptions) (path string, err error) {
	if _, nameErr := resourcesArchiveAssetName(opts.GOOS, opts.GOARCH); nameErr != nil {
		return "", nameErr
	}

	stagingDir := filepath.Join(opts.OutputDir, ".resources-"+opts.GOOS+"-"+opts.GOARCH)
	if removeErr := os.RemoveAll(stagingDir); removeErr != nil {
		return "", fmt.Errorf("clean resources staging dir: %w", removeErr)
	}
	defer func() {
		if removeErr := os.RemoveAll(stagingDir); removeErr != nil && err == nil {
			err = fmt.Errorf("remove resources staging dir: %w", removeErr)
		}
	}()

	if stageErr := StageResources(opts.Sources, stagingDir); stageErr != nil {
		return "", stageErr
	}
	return ArchiveStagedResources(opts.GOOS, opts.GOARCH, stagingDir, opts.OutputDir)
}

// StageResources lays out the resources in stagingDir as the resources archive holds them.
func StageResources(sources ResourcesSources, stagingDir string) error {
	if mkdirErr := os.MkdirAll(stagingDir, osutil.DirPermDefault); mkdirErr != nil {
		return fmt.Errorf("create resources staging dir: %w", mkdirErr)
	}

	skillsDir := filepath.Join(stagingDir, filepath.FromSlash(resourcesAgentSkillsDir))
	for _, skillDir := range sources.AgentSkillDirs {
		if copyErr := copyDir(skillDir, filepath.Join(skillsDir, filepath.Base(skillDir))); copyErr != nil {
			return fmt.Errorf("stage Agent Skill %s: %w", skillDir, copyErr)
		}
	}
	if canonicalizeErr := agentskills.CanonicalizeResourceDirs(skillsDir); canonicalizeErr != nil {
		return fmt.Errorf("stage Agent Skills: %w", canonicalizeErr)
	}
	if copyErr := copyDir(sources.ServerDir, filepath.Join(stagingDir, resourcesServerDir)); copyErr != nil {
		return fmt.Errorf("stage %s: %w", resourcesServerDir, copyErr)
	}
	return stageLocaltestResources(sources.LocaltestDir, filepath.Join(stagingDir, resourcesLocaltestDir))
}

// ArchiveStagedResources packs a directory laid out by StageResources into the platform's resources archive
// in outputDir.
func ArchiveStagedResources(goos, goarch, stagingDir, outputDir string) (string, error) {
	archiveName, err := resourcesArchiveAssetName(goos, goarch)
	if err != nil {
		return "", err
	}

	entries, err := os.ReadDir(stagingDir)
	if err != nil {
		return "", fmt.Errorf("list staged resources: %w", err)
	}
	archiveEntries := make([]string, 0, len(entries))
	for _, entry := range entries {
		archiveEntries = append(archiveEntries, entry.Name())
	}

	archivePath := filepath.Join(outputDir, archiveName)
	if archiveErr := createTarGz(archivePath, stagingDir, archiveEntries...); archiveErr != nil {
		return "", fmt.Errorf("create resources archive: %w", archiveErr)
	}
	return archivePath, nil
}

// WriteReleaseInstallScripts writes the install scripts of a studioctl release to outputDir, set to install
// buildVersion by default.
func WriteReleaseInstallScripts(outputDir, buildVersion string) ([]string, error) {
	releaseTag, err := studioctlReleaseTag(buildVersion)
	if err != nil {
		return nil, err
	}
	scripts := make([]string, 0, len(releaseInstallScripts))
	for _, script := range releaseInstallScripts {
		scriptPath, err := copyInstallScript(script, outputDir, releaseTag)
		if err != nil {
			return nil, err
		}
		scripts = append(scripts, scriptPath)
	}
	return scripts, nil
}

// ReleaseInstallScriptNames returns the file names of the install scripts that WriteReleaseInstallScripts writes.
func ReleaseInstallScriptNames() []string {
	names := make([]string, 0, len(releaseInstallScripts))
	for _, script := range releaseInstallScripts {
		names = append(names, filepath.Base(script))
	}
	return names
}

// WriteReleaseChecksums writes the checksums of the release assets in outputDir and returns the checksum file's path.
func WriteReleaseChecksums(outputDir string) (string, error) {
	if err := writeSHA256SUMS(outputDir, checksumAssetName, map[string]bool{
		checksumAssetName:    true,
		releaseNotesFileName: true,
	}); err != nil {
		return "", fmt.Errorf("generate checksums: %w", err)
	}
	return filepath.Join(outputDir, checksumAssetName), nil
}
