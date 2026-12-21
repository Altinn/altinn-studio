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

//nolint:gochecknoglobals // Fixed list of the install scripts a release ships.
var releaseInstallScripts = []string{
	filepath.FromSlash(releaseInstallScriptShell),
	filepath.FromSlash(releaseInstallScriptPowerShell),
}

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

// windowsRCRevision is the revision of rc.0, half of the 16-bit range. Previews keep their number as the revision,
// as they always have, so each channel gets one half below the stable release's 65535.
const windowsRCRevision = 32768

// WindowsFileVersion maps a studioctl release to four unsigned 16-bit numbers. The revision sorts the releases
// of one version: preview.N is N, rc.N is 32768+N and the stable release is 65535.
func WindowsFileVersion(buildVersion string) ([4]uint16, error) {
	tag, err := normalizeReleaseVersion(buildVersion)
	if err != nil {
		return [4]uint16{}, err
	}
	v, ok := parseStudioctlTagVersion(tag)
	if ok {
		revision, encodable := windowsRevision(v)
		if encodable && max(v.major, v.minor, v.patch) <= math.MaxUint16 {
			//nolint:gosec // G115: all components are nonnegative and bounded above.
			return [4]uint16{uint16(v.major), uint16(v.minor), uint16(v.patch), uint16(revision)}, nil
		}
	}
	return [4]uint16{}, fmt.Errorf(
		"%w: cannot encode %q as a Windows file version",
		errInvalidReleaseVersion,
		buildVersion,
	)
}

func windowsRevision(v studioctlTagVersion) (int, bool) {
	switch v.channel {
	case channelPreview:
		return v.number, v.number < windowsRCRevision
	case channelRC:
		return windowsRCRevision + v.number, v.number < math.MaxUint16-windowsRCRevision
	case channelStable:
		return math.MaxUint16, true
	default:
		return 0, false
	}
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
