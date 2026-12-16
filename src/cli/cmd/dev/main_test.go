package main

import (
	"errors"
	"os"
	"path/filepath"
	"slices"
	"testing"
)

func TestAppDevelopmentSkillDirHasSkill(t *testing.T) {
	t.Parallel()

	// The dev command runs from the module root, two levels above this package.
	skillPath := filepath.Join("..", "..", appDevelopmentSkillDir, "SKILL.md")
	if _, err := os.Stat(skillPath); err != nil {
		t.Fatalf("shipped skill not found: %v", err)
	}
}

func TestValidateSigningOptions(t *testing.T) {
	t.Parallel()

	tests := map[string]struct {
		wantErr error
		opts    distOptions
	}{
		"no signing":      {opts: distOptions{}, wantErr: nil},
		"to-sign release": {opts: distOptions{Release: true, ToSignDir: "to-sign"}, wantErr: nil},
		"signed release":  {opts: distOptions{Release: true, SignedDir: "signed"}, wantErr: nil},
		"to-sign without -release": {
			opts:    distOptions{ToSignDir: "to-sign"},
			wantErr: errSigningNeedsRelease,
		},
		"both directories": {
			opts:    distOptions{Release: true, ToSignDir: "to-sign", SignedDir: "signed"},
			wantErr: errSigningDirsExclusive,
		},
	}
	for name, tt := range tests {
		t.Run(name, func(t *testing.T) {
			t.Parallel()
			if err := validateSigningOptions(tt.opts); !errors.Is(err, tt.wantErr) {
				t.Fatalf("validateSigningOptions() error = %v, want %v", err, tt.wantErr)
			}
		})
	}
}

func TestWindowsSigningPathsCoverWindowsPlatformsOnly(t *testing.T) {
	t.Parallel()

	platforms, err := resolveDistPlatforms("all")
	if err != nil {
		t.Fatalf("resolveDistPlatforms() error = %v", err)
	}

	got := windowsSigningPaths(platforms, "all")
	want := []string{
		"install.ps1",
		"studioctl-windows-amd64.exe",
		"staged-resources-windows-amd64/studioctl-server/studioctl-server.exe",
		"staged-resources-windows-amd64/studioctl-server/studioctl-server.dll",
		"staged-resources-windows-amd64/studioctl-server/Altinn.Studio.AppDist.dll",
		"staged-resources-windows-amd64/studioctl-server/Altinn.Studio.Common.dll",
		"studioctl-windows-arm64.exe",
		"staged-resources-windows-arm64/studioctl-server/studioctl-server.exe",
		"staged-resources-windows-arm64/studioctl-server/studioctl-server.dll",
		"staged-resources-windows-arm64/studioctl-server/Altinn.Studio.AppDist.dll",
		"staged-resources-windows-arm64/studioctl-server/Altinn.Studio.Common.dll",
	}
	if !slices.Equal(got, want) {
		t.Fatalf("windowsSigningPaths() = %v, want %v", got, want)
	}
}
