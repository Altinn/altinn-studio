package internal_test

import (
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"altinn.studio/releaser/internal"
	"altinn.studio/releaser/internal/version"
)

const (
	appTemplateDir     = "src/App/template/v9/src"
	appTemplateProject = appTemplateDir + "/App/App.csproj"
	appTemplateLayout  = appTemplateDir + "/App/ui/Task_1/layouts/Side1.json"
	appTemplateMeta    = appTemplateDir + "/App/config/applicationmetadata.json"
	appTemplateReadme  = appTemplateDir + "/README.md"
)

// appTemplateProjectWith returns a project shaped like the v9 template's, with both Altinn.App packages on the
// given version. The Using element also names Altinn.App, and must not count as a package reference.
func appTemplateProjectWith(packageVersion string) string {
	return `<Project Sdk="Microsoft.NET.Sdk.Web">
  <ItemGroup>
    <Using Include="Altinn.App.Core.Features" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Altinn.App.Api" Version="` + packageVersion + `">
      <CopyToOutputDirectory>lib\$(TargetFramework)\*.xml</CopyToOutputDirectory>
    </PackageReference>
    <PackageReference Include="Altinn.App.Core" Version="` + packageVersion + `" />
    <PackageReference Include="Altinn.Codelists" Version="1.2.3" />
  </ItemGroup>
</Project>
`
}

func appTemplateSchema(appDistVersion, schema string) string {
	return `{
  "$schema": "https://altinn.studio/designer/app-dist/` + appDistVersion + `/schemas/json/` + schema + `",
  "id": "ttd/app"
}
`
}

// newAppTemplate writes a v9 template on the given package version, with its schema URLs on an older one, and
// returns the repository root.
func newAppTemplate(t *testing.T, packageVersion string) string {
	t.Helper()
	root := t.TempDir()
	writeAppTemplateFiles(t, root, map[string]string{
		appTemplateProject: appTemplateProjectWith(packageVersion),
		appTemplateLayout:  appTemplateSchema("9.0.0-preview.10", "layout/layout.schema.v1.json"),
		appTemplateMeta:    appTemplateSchema("9.0.0-preview.10", "application/application-metadata.schema.v1.json"),
		// Only JSON files carry schema URLs that the app reads.
		appTemplateReadme: "See https://altinn.studio/designer/app-dist/9.0.0-preview.10/schemas/\n",
	})
	return root
}

func writeAppTemplateFiles(t *testing.T, root string, files map[string]string) {
	t.Helper()
	for path, content := range files {
		full := filepath.Join(root, filepath.FromSlash(path))
		if err := os.MkdirAll(filepath.Dir(full), 0o755); err != nil {
			t.Fatalf("create %s: %v", filepath.Dir(full), err)
		}
		if err := os.WriteFile(full, []byte(content), 0o644); err != nil {
			t.Fatalf("write %s: %v", path, err)
		}
	}
}

func readAppTemplateFile(t *testing.T, root, path string) string {
	t.Helper()
	content, err := os.ReadFile(filepath.Join(root, filepath.FromSlash(path)))
	if err != nil {
		t.Fatalf("read %s: %v", path, err)
	}
	return string(content)
}

// snapshotAppTemplate reads every fixture file, to check that a run left them all as they were.
func snapshotAppTemplate(t *testing.T, root string) map[string]string {
	t.Helper()
	snapshot := map[string]string{}
	for _, path := range []string{appTemplateProject, appTemplateLayout, appTemplateMeta, appTemplateReadme} {
		snapshot[path] = readAppTemplateFile(t, root, path)
	}
	return snapshot
}

func assertAppTemplateUnchanged(t *testing.T, root string, before map[string]string) {
	t.Helper()
	for path, content := range snapshotAppTemplate(t, root) {
		if content != before[path] {
			t.Errorf("%s changed:\n%s", path, content)
		}
	}
}

func TestUpdateAppTemplate_MovesPackagesAndSchemas(t *testing.T) {
	root := newAppTemplate(t, "9.0.0-preview.15")
	readme := readAppTemplateFile(t, root, appTemplateReadme)

	update, err := internal.UpdateAppTemplate(root, "9.0.0-preview.18")
	if err != nil {
		t.Fatalf("UpdateAppTemplate() error = %v", err)
	}

	want := internal.AppTemplateUpdate{
		TemplateDir: appTemplateDir,
		From:        "9.0.0-preview.15",
		To:          "9.0.0-preview.18",
		Reason:      "",
		Changed:     true,
	}
	if update != want {
		t.Errorf("UpdateAppTemplate() = %+v, want %+v", update, want)
	}
	gotProject := readAppTemplateFile(t, root, appTemplateProject)
	if wantProject := appTemplateProjectWith("9.0.0-preview.18"); gotProject != wantProject {
		t.Errorf("project =\n%s\nwant\n%s", gotProject, wantProject)
	}
	if got, want := readAppTemplateFile(t, root, appTemplateLayout),
		appTemplateSchema("9.0.0-preview.18", "layout/layout.schema.v1.json"); got != want {
		t.Errorf("layout =\n%s\nwant\n%s", got, want)
	}
	if got, want := readAppTemplateFile(t, root, appTemplateMeta),
		appTemplateSchema("9.0.0-preview.18", "application/application-metadata.schema.v1.json"); got != want {
		t.Errorf("application metadata =\n%s\nwant\n%s", got, want)
	}
	if got := readAppTemplateFile(t, root, appTemplateReadme); got != readme {
		t.Errorf("README changed:\n%s", got)
	}
}

func TestUpdateAppTemplate_AcceptsVPrefix(t *testing.T) {
	root := newAppTemplate(t, "9.0.0-preview.15")

	update, err := internal.UpdateAppTemplate(root, "v9.0.0-preview.18")
	if err != nil {
		t.Fatalf("UpdateAppTemplate() error = %v", err)
	}
	if !update.Changed || update.To != "9.0.0-preview.18" {
		t.Errorf("UpdateAppTemplate() = %+v, want a change to 9.0.0-preview.18", update)
	}
	if got := readAppTemplateFile(t, root, appTemplateProject); !strings.Contains(got, `Version="9.0.0-preview.18"`) ||
		strings.Contains(got, "v9.0.0") {
		t.Errorf("project =\n%s\nwant versions without a v prefix", got)
	}
}

// A release from the template's major moves it, unless that would be a step back or from a release to a
// prerelease.
func TestUpdateAppTemplate_VersionRule(t *testing.T) {
	tests := []struct {
		name        string
		template    string
		release     string
		wantReason  string
		wantChanged bool
	}{
		{name: "newer prerelease", template: "9.0.0-preview.9", release: "9.0.0-preview.18", wantChanged: true},
		{name: "release after its prereleases", template: "9.0.0-rc.1", release: "9.0.0", wantChanged: true},
		{name: "patch after release", template: "9.0.0", release: "9.0.1", wantChanged: true},
		{
			name:       "same version",
			template:   "9.0.0-preview.18",
			release:    "9.0.0-preview.18",
			wantReason: "the template is already on 9.0.0-preview.18",
		},
		{
			name:       "older version",
			template:   "9.0.0-preview.18",
			release:    "9.0.0-preview.17",
			wantReason: "the template is already on 9.0.0-preview.18",
		},
		{
			name:       "patch of an older line",
			template:   "9.1.0",
			release:    "9.0.4",
			wantReason: "the template is already on 9.1.0",
		},
		{
			name:       "prerelease while the template is on a release",
			template:   "9.0.0",
			release:    "9.1.0-preview.1",
			wantReason: "the template stays on the release 9.0.0 rather than move to a prerelease",
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := newAppTemplate(t, tt.template)
			before := snapshotAppTemplate(t, root)

			update, err := internal.UpdateAppTemplate(root, tt.release)
			if err != nil {
				t.Fatalf("UpdateAppTemplate() error = %v", err)
			}
			if update.Changed != tt.wantChanged || update.Reason != tt.wantReason || update.From != tt.template {
				t.Errorf("UpdateAppTemplate() = %+v, want Changed %v, Reason %q, From %q",
					update, tt.wantChanged, tt.wantReason, tt.template)
			}
			if tt.wantChanged {
				if got := readAppTemplateFile(t, root, appTemplateProject); got != appTemplateProjectWith(tt.release) {
					t.Errorf("project =\n%s\nwant both packages on %s", got, tt.release)
				}
				return
			}
			assertAppTemplateUnchanged(t, root, before)
		})
	}
}

func TestUpdateAppTemplate_NoTemplateForMajor(t *testing.T) {
	root := newAppTemplate(t, "9.0.0-preview.18")
	before := snapshotAppTemplate(t, root)

	update, err := internal.UpdateAppTemplate(root, "10.0.0-preview.1")
	if err != nil {
		t.Fatalf("UpdateAppTemplate() error = %v", err)
	}
	if update.Changed || update.Reason != "there is no app template for v10" ||
		update.TemplateDir != "src/App/template/v10/src" {
		t.Errorf("UpdateAppTemplate() = %+v, want no change for v10", update)
	}
	assertAppTemplateUnchanged(t, root, before)
}

// The rewrite changes only the versions, so a project's byte order mark and line endings survive it.
func TestUpdateAppTemplate_KeepsEncodingAndLineEndings(t *testing.T) {
	root := t.TempDir()
	const bom = "\ufeff"
	project := bom + strings.ReplaceAll(appTemplateProjectWith("9.0.0-preview.15"), "\n", "\r\n")
	writeAppTemplateFiles(t, root, map[string]string{appTemplateProject: project})

	if _, err := internal.UpdateAppTemplate(root, "9.0.0-preview.18"); err != nil {
		t.Fatalf("UpdateAppTemplate() error = %v", err)
	}

	want := bom + strings.ReplaceAll(appTemplateProjectWith("9.0.0-preview.18"), "\n", "\r\n")
	if got := readAppTemplateFile(t, root, appTemplateProject); got != want {
		t.Errorf("project = %q, want %q", got, want)
	}
}

func TestUpdateAppTemplate_RefusesProjectItCannotRead(t *testing.T) {
	tests := []struct {
		name    string
		project string
	}{
		{
			name:    "no Altinn.App package",
			project: `<Project><ItemGroup><PackageReference Include="Altinn.Codelists" Version="1.0.0" /></ItemGroup></Project>`,
		},
		{
			name: "packages on different versions",
			project: `<Project><ItemGroup>
<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.15" />
<PackageReference Include="Altinn.App.Core" Version="9.0.0-preview.17" />
</ItemGroup></Project>`,
		},
		{
			// The pattern would miss this reference and leave it on its old version.
			name: "version before include",
			project: `<Project><ItemGroup>
<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.15" />
<PackageReference Version="9.0.0-preview.15" Include="Altinn.App.Core" />
</ItemGroup></Project>`,
		},
		{
			name: "include and version on separate lines",
			project: `<Project><ItemGroup>
<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.15" />
<PackageReference Include="Altinn.App.Core"
                  Version="9.0.0-preview.15" />
</ItemGroup></Project>`,
		},
		{
			// MSBuild reads XML, so single quotes name the same package; the guard must see it too.
			name: "attributes in single quotes",
			project: `<Project><ItemGroup>
<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.15" />
<PackageReference Include='Altinn.App.Core' Version='9.0.0-preview.15' />
</ItemGroup></Project>`,
		},
		{
			name: "spaces around the equals sign",
			project: `<Project><ItemGroup>
<PackageReference Include="Altinn.App.Api" Version="9.0.0-preview.15" />
<PackageReference Include = "Altinn.App.Core" Version = "9.0.0-preview.15" />
</ItemGroup></Project>`,
		},
		{
			name:    "version that is not semver",
			project: `<Project><ItemGroup><PackageReference Include="Altinn.App.Api" Version="9.*" /></ItemGroup></Project>`,
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := t.TempDir()
			writeAppTemplateFiles(t, root, map[string]string{appTemplateProject: tt.project})

			if _, err := internal.UpdateAppTemplate(root, "9.0.0-preview.18"); err == nil {
				t.Fatal("UpdateAppTemplate() error = nil, want an error")
			}
			if got := readAppTemplateFile(t, root, appTemplateProject); got != tt.project {
				t.Errorf("project changed:\n%s", got)
			}
		})
	}
}

func TestUpdateAppTemplate_RefusesInvalidVersion(t *testing.T) {
	root := newAppTemplate(t, "9.0.0-preview.15")
	before := snapshotAppTemplate(t, root)

	for _, release := range []string{"", "9", "9.0", "latest", "9.0.0-preview.1; rm -rf /", "../9.0.0"} {
		if _, err := internal.UpdateAppTemplate(root, release); !errors.Is(err, version.ErrInvalidFormat) {
			t.Errorf("UpdateAppTemplate(%q) error = %v, want %v", release, err, version.ErrInvalidFormat)
		}
	}
	assertAppTemplateUnchanged(t, root, before)
}
