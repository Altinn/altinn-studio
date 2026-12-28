package main

import (
	"testing"

	"altinn.studio/studioctl/internal/winmeta"
)

func TestWindowsVersionInfo(t *testing.T) {
	t.Parallel()
	got, err := windowsVersionInfo("studioctl-server", "Altinn Studio CLI Server", "studioctl/v1.2.3-preview.37")
	if err != nil {
		t.Fatal(err)
	}
	want := winmeta.VersionInfo{
		CompanyName:      "Digitaliseringsdirektoratet",
		ProductName:      "Altinn Studio",
		ProductVersion:   "1.2.3-preview.37",
		FileDescription:  "Altinn Studio CLI Server",
		OriginalFilename: "studioctl-server.exe",
		InternalName:     "studioctl-server",
		FileVersion:      [4]uint16{1, 2, 3, 37},
		Prerelease:       true,
	}
	if got != want {
		t.Errorf("got %+v, want %+v", got, want)
	}
	rc, err := windowsVersionInfo("studioctl", "Altinn Studio CLI", "v1.2.3-rc.1")
	if err != nil {
		t.Fatal(err)
	}
	if !rc.Prerelease || rc.ProductVersion != "1.2.3-rc.1" || rc.FileVersionString() != "1.2.3.32769" {
		t.Errorf("unexpected release candidate version: %+v", rc)
	}
	stable, err := windowsVersionInfo("studioctl", "Altinn Studio CLI", "v1.2.3")
	if err != nil {
		t.Fatal(err)
	}
	if stable.Prerelease || stable.ProductVersion != "1.2.3" || stable.FileVersionString() != "1.2.3.65535" {
		t.Errorf("unexpected stable version: %+v", stable)
	}
}
