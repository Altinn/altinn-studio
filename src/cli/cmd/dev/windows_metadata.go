package main

import (
	"bytes"
	"errors"
	"fmt"
	"os"
	"strings"

	"github.com/tc-hib/winres"
	winversion "github.com/tc-hib/winres/version"

	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
)

const (
	windowsCompany = "Digitaliseringsdirektoratet"
	windowsProduct = "Altinn Studio"
)

func stampWindowsExecutable(path, name, description, buildVersion string) error {
	info, err := windowsVersionInfo(name, description, buildVersion)
	if err != nil {
		return err
	}
	//nolint:gosec // G304: path is the executable just built by Go or dotnet publish.
	data, err := os.ReadFile(path)
	if err != nil {
		return fmt.Errorf("read %s: %w", path, err)
	}
	// Keep existing resources, including the .NET host's application manifest.
	resources, err := winres.LoadFromEXE(bytes.NewReader(data))
	if err != nil && !errors.Is(err, winres.ErrNoResources) {
		return fmt.Errorf("read resources from %s: %w", path, err)
	}
	resources.SetVersionInfo(info)
	var updated bytes.Buffer
	if err := resources.WriteToEXE(&updated, bytes.NewReader(data)); err != nil {
		return fmt.Errorf("embed Windows version in %s: %w", path, err)
	}
	if err := os.WriteFile(path, updated.Bytes(), osutil.FilePermOwnerOnly); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}

func windowsVersionInfo(name, description, buildVersion string) (winversion.Info, error) {
	var info winversion.Info
	fileVersion, err := install.WindowsFileVersion(buildVersion)
	if err != nil {
		return info, fmt.Errorf("encode Windows file version: %w", err)
	}
	info.SetFileVersion(fileVersion)
	info.ProductVersion = info.FileVersion
	productVersion := strings.TrimPrefix(strings.TrimPrefix(buildVersion, "studioctl/"), "v")
	info.Flags.Prerelease = strings.Contains(productVersion, "-preview.")
	for key, value := range map[string]string{
		winversion.CompanyName:      windowsCompany,
		winversion.ProductName:      windowsProduct,
		winversion.ProductVersion:   productVersion,
		winversion.FileDescription:  description,
		winversion.OriginalFilename: name + ".exe",
		winversion.InternalName:     name,
	} {
		if err := info.Set(winversion.LangNeutral, key, value); err != nil {
			return info, fmt.Errorf("set Windows %s: %w", key, err)
		}
	}
	return info, nil
}
