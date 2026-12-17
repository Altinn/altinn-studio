package internal

import (
	"errors"
	"fmt"
	"io/fs"
	"maps"
	"os"
	"path/filepath"
	"regexp"
	"slices"
	"strconv"
	"strings"

	semver "altinn.studio/releaser/internal/version"
)

var (
	errAppTemplatePackagesMissing  = errors.New("no Altinn.App package references found")
	errAppTemplatePackagesUnparsed = errors.New("an Altinn.App package reference is not in the form " +
		`<PackageReference Include="Altinn.App.<name>" Version="<version>"`)
	errAppTemplatePackagesDisagree = errors.New("the Altinn.App package references name different versions")
)

// appTemplatePackagePattern matches an Altinn.App package reference on one line, capturing its version. The
// workflow that runs UpdateAppTemplate finds the packages to wait for in the changed lines, so a reference split
// across lines is refused rather than updated.
var appTemplatePackagePattern = regexp.MustCompile(
	`(<PackageReference[ \t]+Include="Altinn\.App\.[^"]+"[ \t]+Version=")([^"]+)(")`,
)

// appTemplatePackageReferencePattern matches any Altinn.App package reference, whatever its form.
var appTemplatePackageReferencePattern = regexp.MustCompile(`<PackageReference\s[^>]*Include="Altinn\.App\.`)

// appTemplateSchemaPattern matches the version in a schema URL served from Designer's app-dist.
var appTemplateSchemaPattern = regexp.MustCompile(`(https://altinn\.studio/designer/app-dist/)([^/"]+)(/)`)

// AppTemplateUpdate says how UpdateAppTemplate left an app template.
type AppTemplateUpdate struct {
	// TemplateDir is the template's content folder, relative to the repository root.
	TemplateDir string
	// From is the version the template was on, or empty when there is no template for the major version.
	From string
	// To is the release, without a v prefix.
	To string
	// Reason says why the template was left as it was. It is empty when the template changed.
	Reason  string
	Changed bool
}

// UpdateAppTemplate moves the app template of the release's major version to the release: its Altinn.App
// package references and the app-dist schema URLs in its JSON files. It leaves the template as it is when
// the release is not newer than the template, or is a prerelease while the template is on a stable release.
func UpdateAppTemplate(repoRoot, release string) (AppTemplateUpdate, error) {
	ver, err := semver.Parse(normalizeVersionPrefix(release))
	if err != nil {
		return AppTemplateUpdate{}, fmt.Errorf("parse release version: %w", err)
	}

	templateDir := filepath.Join("src", "App", "template", "v"+strconv.Itoa(ver.Major), "src")
	update := AppTemplateUpdate{
		TemplateDir: filepath.ToSlash(templateDir),
		From:        "",
		To:          ver.Num,
		Reason:      "",
		Changed:     false,
	}
	projectPath := filepath.Join(repoRoot, templateDir, "App", "App.csproj")

	project, err := os.ReadFile(projectPath) //nolint:gosec // G304: path is built from the repository root.
	if errors.Is(err, fs.ErrNotExist) {
		update.Reason = fmt.Sprintf("there is no app template for v%d", ver.Major)
		return update, nil
	}
	if err != nil {
		return AppTemplateUpdate{}, fmt.Errorf("read app template project: %w", err)
	}

	current, err := appTemplatePackageVersion(string(project))
	if err != nil {
		return AppTemplateUpdate{}, fmt.Errorf("%s: %w", projectPath, err)
	}
	update.From = current.Num

	if reason := appTemplateSkipReason(current, ver); reason != "" {
		update.Reason = reason
		return update, nil
	}

	updatedProject := appTemplatePackagePattern.ReplaceAllString(string(project), "${1}"+ver.Num+"${3}")
	if err := writeFileKeepingMode(projectPath, updatedProject); err != nil {
		return AppTemplateUpdate{}, err
	}
	if err := updateAppTemplateSchemas(filepath.Join(repoRoot, templateDir), ver.Num); err != nil {
		return AppTemplateUpdate{}, err
	}

	update.Changed = true
	return update, nil
}

// appTemplatePackageVersion returns the version every Altinn.App package reference in the project names.
func appTemplatePackageVersion(project string) (*semver.Version, error) {
	matches := appTemplatePackagePattern.FindAllStringSubmatch(project, -1)
	if len(matches) == 0 {
		return nil, errAppTemplatePackagesMissing
	}
	// A reference the pattern misses would silently keep its old version.
	references := appTemplatePackageReferencePattern.FindAllStringIndex(project, -1)
	if len(references) != len(matches) {
		return nil, errAppTemplatePackagesUnparsed
	}

	versions := make(map[string]struct{}, len(matches))
	for _, match := range matches {
		versions[match[2]] = struct{}{}
	}
	if len(versions) > 1 {
		return nil, fmt.Errorf(
			"%w: %s",
			errAppTemplatePackagesDisagree,
			strings.Join(slices.Sorted(maps.Keys(versions)), ", "),
		)
	}

	current, err := semver.Parse(normalizeVersionPrefix(matches[0][2]))
	if err != nil {
		return nil, fmt.Errorf("parse template package version: %w", err)
	}
	return current, nil
}

// appTemplateSkipReason says why the template stays on its version, or returns empty to update it.
func appTemplateSkipReason(current, release *semver.Version) string {
	if release.Compare(current) <= 0 {
		return "the template is already on " + current.Num
	}
	if release.IsPrerelease && !current.IsPrerelease {
		return fmt.Sprintf("the template stays on the release %s rather than move to a prerelease", current.Num)
	}
	return ""
}

func updateAppTemplateSchemas(templateDir, version string) error {
	err := filepath.WalkDir(templateDir, func(path string, entry fs.DirEntry, walkErr error) error {
		if walkErr != nil {
			return walkErr
		}
		if entry.IsDir() || filepath.Ext(path) != ".json" {
			return nil
		}

		content, err := os.ReadFile(path) //nolint:gosec // G304: path comes from walking the template folder.
		if err != nil {
			return fmt.Errorf("read %s: %w", path, err)
		}
		updated := appTemplateSchemaPattern.ReplaceAllString(string(content), "${1}"+version+"${3}")
		if updated == string(content) {
			return nil
		}
		return writeFileKeepingMode(path, updated)
	})
	if err != nil {
		return fmt.Errorf("update app template schema URLs: %w", err)
	}
	return nil
}

func writeFileKeepingMode(path, content string) error {
	info, err := os.Stat(path)
	if err != nil {
		return fmt.Errorf("stat %s: %w", path, err)
	}
	//nolint:gosec // G703: path is a template file the caller found under the repository root.
	if err := os.WriteFile(path, []byte(content), info.Mode().Perm()); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}
