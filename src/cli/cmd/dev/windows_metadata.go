package main

import (
	"fmt"
	"os"
	"strings"

	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/winmeta"
)

func windowsVersionInfo(name, description, release string) (winmeta.VersionInfo, error) {
	v, err := install.WindowsFileVersion(release)
	if err != nil {
		return winmeta.VersionInfo{}, fmt.Errorf("encode Windows file version: %w", err)
	}
	productVersion := strings.TrimPrefix(strings.TrimPrefix(strings.TrimSpace(release), "studioctl/"), "v")
	return winmeta.VersionInfo{
		CompanyName:      "Digitaliseringsdirektoratet",
		ProductName:      "Altinn Studio",
		ProductVersion:   productVersion,
		FileDescription:  description,
		OriginalFilename: name + ".exe",
		InternalName:     name,
		FileVersion:      v,
		Prerelease:       strings.Contains(productVersion, "-preview."),
	}, nil
}

func stampWindowsExecutable(path string, info winmeta.VersionInfo) error {
	//nolint:gosec // G304: path comes from the distribution build.
	data, err := os.ReadFile(path)
	if err != nil {
		return fmt.Errorf("read %s: %w", path, err)
	}
	data, err = winmeta.Stamp(data, info)
	if err != nil {
		return fmt.Errorf("stamp %s: %w", path, err)
	}
	//nolint:gosec // G703: overwrite only the build output read above.
	if err := os.WriteFile(path, data, osutil.FilePermOwnerOnly); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}
