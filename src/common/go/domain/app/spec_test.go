package app

import (
	"encoding/json"
	"testing"
)

func TestReadRecordRefusesWhatTheControlPlaneDoesNotRecord(t *testing.T) {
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
			if _, err := ReadRecord(label); err == nil {
				t.Errorf("ReadRecord(%s) gives no error", label)
			}
			var spec Spec
			if err := json.Unmarshal([]byte(label), &spec); err == nil {
				t.Errorf("json.Unmarshal(%s) gives no error", label)
			}
		})
	}
}

func TestSpecIsPartOfOtherJSONAsItsRecord(t *testing.T) {
	record := `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}`
	spec, err := ReadRecord(record)
	if err != nil {
		t.Fatal(err)
	}
	type annotation struct {
		Spec Spec `json:"spec"`
	}

	written, err := json.Marshal(annotation{Spec: spec})
	if err != nil || string(written) != `{"spec":`+record+`}` {
		t.Fatalf("json.Marshal gives %s, %v", written, err)
	}
	var read annotation
	if err := json.Unmarshal(written, &read); err != nil || read.Spec.Record() != record {
		t.Errorf("json.Unmarshal gives %s, %v", read.Spec.Record(), err)
	}
}

func TestChangingTheSettingsForAnEnvironmentDoesNotChangeTheSpec(t *testing.T) {
	spec, err := ReadRecord(
		`{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}`,
	)
	if err != nil {
		t.Fatal(err)
	}

	spec.ForEnvironment("tt02").Scaling.Horizontal.Fixed.Replicas = 5

	if replicas := spec.ForEnvironment("tt02").Scaling.Horizontal.Fixed.Replicas; replicas != 2 {
		t.Errorf("the spec has %d replicas after a caller changed its settings", replicas)
	}
}
