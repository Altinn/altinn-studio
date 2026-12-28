package appcontract

import "testing"

func TestRuntimeVersionsHasEachFile(t *testing.T) {
	if _, ok := RuntimeVersions()["9.json"]; !ok {
		t.Error("runtime-versions/9.json is missing")
	}
	if len(Contract) == 0 {
		t.Error("app-contract.json is empty")
	}
}
