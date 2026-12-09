package appcontract_test

import (
	"bytes"
	"encoding/json"
	"os"
	"path"
	"path/filepath"
	"strconv"
	"strings"
	"testing"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/environment"
)

const (
	validDirectory     = "testdata/app-yaml/valid"
	environmentsSuffix = ".environments.json"
)

// Each valid deployment/app.yaml has its record beside it. Reading the record gives it back, the runtime version it
// sets, and the settings an environment it doesn't name gets, so the Go types hold every field.
func TestReadRecordReadsEachRecord(t *testing.T) {
	files := validFixtures(t, "*.json")
	for _, file := range files {
		if strings.HasSuffix(file, environmentsSuffix) {
			continue
		}
		t.Run(file, func(t *testing.T) {
			content, err := os.ReadFile(path.Join(validDirectory, file))
			if err != nil {
				t.Fatal(err)
			}
			var compact bytes.Buffer
			if compactErr := json.Compact(&compact, content); compactErr != nil {
				t.Fatal(compactErr)
			}

			spec, err := app.ReadRecord(compact.String())
			if err != nil {
				t.Fatal(err)
			}

			if spec.Record() != compact.String() {
				t.Errorf("Record() is %s", spec.Record())
			}
			var document struct {
				Spec map[string]json.RawMessage `json:"spec"`
			}
			if err = json.Unmarshal(content, &document); err != nil {
				t.Fatal(err)
			}
			version, ok := spec.RuntimeVersion()
			if declared, has := document.Spec["runtimeVersion"]; has != ok ||
				(ok && string(declared) != strconv.Itoa(int(version))) {
				t.Errorf("RuntimeVersion() is %d, %v", version, ok)
			}
			delete(document.Spec, "runtimeVersion")
			delete(document.Spec, "environments")
			settings, err := json.Marshal(document.Spec)
			if err != nil {
				t.Fatal(err)
			}
			assertSameJSON(t, settings, spec.ForEnvironment(environment.MustParse("at22")))
		})
	}
}

// Beside a valid file with environments is the settings each environment gets, and one the file doesn't name.
func TestForEnvironmentGivesTheSettingsInTheFixture(t *testing.T) {
	for _, file := range validFixtures(t, "*"+environmentsSuffix) {
		t.Run(file, func(t *testing.T) {
			spec := parseFixture(t, strings.TrimSuffix(file, environmentsSuffix)+".json")
			content, err := os.ReadFile(path.Join(validDirectory, file))
			if err != nil {
				t.Fatal(err)
			}
			var expected map[string]json.RawMessage
			if err = json.Unmarshal(content, &expected); err != nil {
				t.Fatal(err)
			}
			for name, settings := range expected {
				in, err := environment.ParseRegistryName(name)
				if err != nil {
					t.Fatal(err)
				}
				assertSameJSON(t, settings, spec.ForEnvironment(in))
			}
		})
	}
}

func validFixtures(t *testing.T, pattern string) []string {
	t.Helper()
	files, err := filepath.Glob(filepath.Join(validDirectory, pattern))
	if err != nil || len(files) == 0 {
		t.Fatalf("no fixtures: %v", err)
	}
	for i, file := range files {
		files[i] = filepath.Base(file)
	}
	return files
}

func parseFixture(t *testing.T, name string) app.Spec {
	t.Helper()
	content, err := os.ReadFile(path.Join(validDirectory, name))
	if err != nil {
		t.Fatal(err)
	}
	spec, err := app.ReadRecord(strings.TrimSpace(string(content)))
	if err != nil {
		t.Fatal(err)
	}
	return spec
}

// Writing the value back gives the same JSON as expected, so the types hold every field.
func assertSameJSON(t *testing.T, expected []byte, value any) {
	t.Helper()
	written, err := json.Marshal(value)
	if err != nil {
		t.Fatal(err)
	}
	var want, got any
	if err = json.Unmarshal(expected, &want); err != nil {
		t.Fatal(err)
	}
	if err = json.Unmarshal(written, &got); err != nil {
		t.Fatal(err)
	}
	wantJSON, err := json.Marshal(want)
	if err != nil {
		t.Fatal(err)
	}
	gotJSON, err := json.Marshal(got)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(wantJSON, gotJSON) {
		t.Errorf("the spec is written back as\n%s\nnot\n%s", gotJSON, wantJSON)
	}
}
