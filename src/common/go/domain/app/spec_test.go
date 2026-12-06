package app

import (
	"testing"
)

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
