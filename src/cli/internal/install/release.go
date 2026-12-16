package install

import (
	"errors"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"strings"
)

const (
	releaseInstallScriptShell      = "cmd/studioctl/install.sh"
	releaseInstallScriptPowerShell = "cmd/studioctl/install.ps1"
)

var errUnexpectedReleaseInstallScript = errors.New("unexpected release install script")

func studioctlReleaseTag(buildVersion string) (string, error) {
	releaseTag, err := normalizeReleaseVersion(buildVersion)
	if err != nil {
		return "", fmt.Errorf("normalize release version: %w", err)
	}
	if releaseTag == "" {
		return "", fmt.Errorf("%w: release version required", errInvalidReleaseVersion)
	}
	if _, ok := parseStudioctlTagVersion(releaseTag); !ok {
		return "", fmt.Errorf("%w: expected vX.Y.Z or studioctl/vX.Y.Z", errInvalidReleaseVersion)
	}
	return releaseTag, nil
}

// FileVersion holds the four Windows version components in display order.
type FileVersion [4]uint16

func (v FileVersion) String() string {
	return fmt.Sprintf("%d.%d.%d.%d", v[0], v[1], v[2], v[3])
}

// WindowsFileVersion maps a studioctl release to four unsigned 16-bit numbers.
// The highest revision sorts the stable release after all previews of the same version.
func WindowsFileVersion(buildVersion string) (FileVersion, error) {
	tag, err := normalizeReleaseVersion(buildVersion)
	if err != nil {
		return FileVersion{}, err
	}
	v, ok := parseStudioctlTagVersion(tag)
	if !ok || max(v.major, v.minor, v.patch) > math.MaxUint16 || v.preview >= math.MaxUint16 {
		return FileVersion{}, fmt.Errorf(
			"%w: cannot encode %q as a Windows file version",
			errInvalidReleaseVersion,
			buildVersion,
		)
	}
	revision := math.MaxUint16
	if v.isPreview {
		revision = v.preview
	}
	//nolint:gosec // G115: all components are nonnegative and bounded above.
	return FileVersion{uint16(v.major), uint16(v.minor), uint16(v.patch), uint16(revision)}, nil
}

func copyInstallScript(src, outputDir, releaseTag string) (string, error) {
	dst := filepath.Join(outputDir, filepath.Base(src))
	content, info, err := readReleaseInstallScript(src)
	if err != nil {
		return "", err
	}

	stamped := strings.Replace(string(content), "__STUDIOCTL_DEFAULT_VERSION__", releaseTag, 1)
	if err := writeFileWithMode(dst, stamped, info.Mode().Perm()); err != nil {
		return "", fmt.Errorf("write install script %s: %w", filepath.Base(dst), err)
	}
	return dst, nil
}

func readReleaseInstallScript(src string) ([]byte, os.FileInfo, error) {
	switch filepath.ToSlash(filepath.Clean(src)) {
	case releaseInstallScriptShell:
		content, err := os.ReadFile(releaseInstallScriptShell)
		if err != nil {
			return nil, nil, fmt.Errorf("read install script %s: %w", releaseInstallScriptShell, err)
		}
		info, err := os.Stat(releaseInstallScriptShell)
		if err != nil {
			return nil, nil, fmt.Errorf("stat install script %s: %w", releaseInstallScriptShell, err)
		}
		return content, info, nil
	case releaseInstallScriptPowerShell:
		content, err := os.ReadFile(releaseInstallScriptPowerShell)
		if err != nil {
			return nil, nil, fmt.Errorf("read install script %s: %w", releaseInstallScriptPowerShell, err)
		}
		info, err := os.Stat(releaseInstallScriptPowerShell)
		if err != nil {
			return nil, nil, fmt.Errorf("stat install script %s: %w", releaseInstallScriptPowerShell, err)
		}
		return content, info, nil
	default:
		return nil, nil, fmt.Errorf("%w: %s", errUnexpectedReleaseInstallScript, src)
	}
}
