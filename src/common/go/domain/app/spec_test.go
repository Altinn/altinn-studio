package app

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// Each valid deployment/app.yaml in testdata has beside it the JSON Altinn.Studio.Common records for it.
const environmentsSuffix = ".environments.json"

func TestParseAppSpecReadsWhatDesignerRecords(t *testing.T) {
	files, err := filepath.Glob(filepath.Join(contractDirectory, "testdata", "app-yaml", "valid", "*.json"))
	if err != nil || len(files) == 0 {
		t.Fatalf("no fixtures: %v", err)
	}
	for _, file := range files {
		if strings.HasSuffix(file, environmentsSuffix) {
			continue
		}
		t.Run(filepath.Base(file), func(t *testing.T) {
			content, err := os.ReadFile(file)
			if err != nil {
				t.Fatal(err)
			}
			var compact bytes.Buffer
			if compactErr := json.Compact(&compact, content); compactErr != nil {
				t.Fatal(compactErr)
			}

			spec, err := ParseAppSpec(compact.String())
			if err != nil {
				t.Fatal(err)
			}

			assertSameJSON(t, content, spec)
		})
	}
}

func TestParseAppSpecRefusesWhatDesignerDoesNotRecord(t *testing.T) {
	cases := map[string]string{
		"unknown field":         `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"replicaCount":2}}`,
		"unknown variant field": `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2,"x":1}}}}}`,
		"two variants":          `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2},"autoscaling":{"min":1,"max":2}}}}}`,
		"single with a field":   `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"single":{"replicas":1}}}}}`,
		"single and fixed":      `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"single":{},"fixed":{"replicas":1}}}}}`,
		"no variant":            `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{}}}}`,
		"no vertical variant":   `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"vertical":{}}}}`,
		"names and all":         `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"secrets":{"names":[],"all":true}}}`,
		"all false":             `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"secrets":{"all":false}}}`,
		"other api version":     `{"apiVersion":"altinn.studio/v2","kind":"App","spec":{}}`,
		"data after the object": `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}} {}`,
		"not JSON":              `apiVersion: altinn.studio/v1`,
	}
	for name, label := range cases {
		t.Run(name, func(t *testing.T) {
			if _, err := ParseAppSpec(label); err == nil {
				t.Errorf("ParseAppSpec(%s) gives no error", label)
			}
		})
	}
}

// Beside a valid file with environments is the settings each environment gets, and one the file doesn't name.
func TestForEnvironmentGivesTheSettingsInTheFixture(t *testing.T) {
	files, err := filepath.Glob(
		filepath.Join(contractDirectory, "testdata", "app-yaml", "valid", "*"+environmentsSuffix),
	)
	if err != nil || len(files) == 0 {
		t.Fatalf("no fixtures: %v", err)
	}
	for _, file := range files {
		t.Run(filepath.Base(file), func(t *testing.T) {
			spec := parseFixture(t, strings.TrimSuffix(filepath.Base(file), environmentsSuffix)+".json")
			before, err := json.Marshal(spec)
			if err != nil {
				t.Fatal(err)
			}
			content, err := os.ReadFile(file)
			if err != nil {
				t.Fatal(err)
			}
			var expected map[string]json.RawMessage
			if err = json.Unmarshal(content, &expected); err != nil {
				t.Fatal(err)
			}
			for environment, settings := range expected {
				assertSameJSON(t, settings, spec.Spec.ForEnvironment(environment))
			}
			after, err := json.Marshal(spec)
			if err != nil || !bytes.Equal(before, after) {
				t.Errorf("ForEnvironment changed the spec: %v", err)
			}
		})
	}
}

func parseFixture(t *testing.T, name string) Spec {
	t.Helper()
	content, err := os.ReadFile(filepath.Join(contractDirectory, "testdata", "app-yaml", "valid", name))
	if err != nil {
		t.Fatal(err)
	}
	spec, err := ParseAppSpec(strings.TrimSpace(string(content)))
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
