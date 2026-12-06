package app

import (
	"testing"
)

func TestParseContractRefusesAFileNotNamedForARuntimeVersion(t *testing.T) {
	_, err := ParseContract([]byte("{}"), map[string][]byte{"v9.json": []byte("{}")})
	if err == nil {
		t.Error("ParseContract reads v9.json")
	}
}

func TestParseContractRefusesARouteOrHealthCheckToNoPort(t *testing.T) {
	for name, version := range map[string]string{
		"route":  `{"ports":[{"name":"http","port":5005}],"routes":[{"path":"/","port":"web"}],"health":{"startup":{"port":"http"},"readiness":{"port":"http"},"liveness":{"port":"http"}}}`,
		"health": `{"ports":[{"name":"http","port":5005}],"routes":[{"path":"/","port":"http"}],"health":{"startup":{"port":"http"},"readiness":{"port":"web"},"liveness":{"port":"http"}}}`,
	} {
		t.Run(name, func(t *testing.T) {
			if _, err := ParseContract([]byte("{}"), map[string][]byte{"9.json": []byte(version)}); err == nil {
				t.Error("ParseContract reads a version whose " + name + " names no port")
			}
		})
	}
}
