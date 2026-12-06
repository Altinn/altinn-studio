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
func TestParseAppSpecReadsWhatDesignerRecords(t *testing.T) {
	files, err := filepath.Glob(filepath.Join(contractDirectory, "testdata", "app-yaml", "valid", "*.json"))
	if err != nil || len(files) == 0 {
		t.Fatalf("no fixtures: %v", err)
	}
	for _, file := range files {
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

func TestForEnvironmentReplacesEachSettingTheEnvironmentHas(t *testing.T) {
	spec := parseFixture(t, "environments.json").Spec

	production := spec.ForEnvironment("production")
	tt02 := spec.ForEnvironment("tt02")
	at22 := spec.ForEnvironment("at22")

	if production.Scaling.Horizontal.Fixed.Replicas != 3 || production.Scaling.Vertical != spec.Scaling.Vertical {
		t.Errorf("production scales as %+v", production.Scaling)
	}
	if production.Secrets.Names == nil || len(production.Secrets.Names) != 0 {
		t.Errorf("production reads the secrets %+v", production.Secrets)
	}
	if *tt02.Scaling.Horizontal.Autoscaling.CPUUtilization != 375 || tt02.Secrets != spec.Secrets {
		t.Errorf("tt02 has %+v", tt02)
	}
	if at22 != spec.Settings {
		t.Errorf("at22 has %+v", at22)
	}
	if spec.Scaling.Horizontal.Autoscaling == nil {
		t.Error("ForEnvironment changed the spec")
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

// Writing the spec back gives the same JSON, so the types hold every field.
func assertSameJSON(t *testing.T, expected []byte, spec Spec) {
	t.Helper()
	written, err := json.Marshal(spec)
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
