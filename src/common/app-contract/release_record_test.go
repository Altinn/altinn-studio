package appcontract_test

import (
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"altinn.studio/common/domain/app"
)

const releaseRecordDirectory = "testdata/release-record"

// Each valid case has the labels that Altinn.Studio.Common writes when it accepts the case's files, and its name starts
// with the kind of release. Reading the labels gives back that kind, with what the labels say.
func TestReadReleaseRecordReadsWhatDesignerWrites(t *testing.T) {
	contract := load(t)
	for _, name := range releaseCases(t, "valid", "*") {
		t.Run(name, func(t *testing.T) {
			labels := readLabels(t, filepath.Join(releaseRecordDirectory, "valid", name, "labels.json"))

			record, err := app.ReadReleaseRecord(labels, contract)
			if err != nil {
				t.Fatal(err)
			}

			switch release := record.(type) {
			case app.ReleaseWithoutRuntimeVersion:
				if !strings.HasPrefix(name, "without-runtime-version-") {
					t.Errorf("ReadReleaseRecord gives a release without a runtime version")
				}
			case app.ReleaseOnRuntimeVersion:
				if !strings.HasPrefix(name, "on-runtime-version-") {
					t.Errorf("ReadReleaseRecord gives runtime version %d", release.RuntimeVersion().Version)
				}
				if version := strconv.Itoa(
					release.RuntimeVersion().Version,
				); version != labels[contract.ImageLabels.RuntimeVersion] {
					t.Errorf("RuntimeVersion() is %s", version)
				}
				if release.Spec().Record() != labels[contract.ImageLabels.AppSpec] {
					t.Errorf("Spec() is %s", release.Spec().Record())
				}
			default:
				t.Fatalf("ReadReleaseRecord gives %T", record)
			}
			library, hasLibrary := record.LibraryVersion()
			expected, labelled := labels[contract.ImageLabels.FormsAppLibraryVersion]
			if hasLibrary != labelled || library != expected {
				t.Errorf("LibraryVersion() is %q, %v", library, hasLibrary)
			}
		})
	}
}

// Each invalid case is a set of labels that Designer never writes.
func TestReadReleaseRecordRefusesWhatDesignerDoesNotWrite(t *testing.T) {
	contract := load(t)
	for _, name := range releaseCases(t, "invalid", "*.json") {
		t.Run(name, func(t *testing.T) {
			labels := readLabels(t, filepath.Join(releaseRecordDirectory, "invalid", name))

			if _, err := app.ReadReleaseRecord(labels, contract); err == nil {
				t.Errorf("ReadReleaseRecord reads %v", labels)
			}
		})
	}
}

func releaseCases(t *testing.T, folder, pattern string) []string {
	t.Helper()
	paths, err := filepath.Glob(filepath.Join(releaseRecordDirectory, folder, pattern))
	if err != nil || len(paths) == 0 {
		t.Fatalf("no cases in %s: %v", folder, err)
	}
	names := make([]string, 0, len(paths))
	for _, path := range paths {
		names = append(names, filepath.Base(path))
	}
	return names
}

func readLabels(t *testing.T, path string) map[string]string {
	t.Helper()
	content, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var labels map[string]string
	if err := json.Unmarshal(content, &labels); err != nil {
		t.Fatal(err)
	}
	return labels
}
