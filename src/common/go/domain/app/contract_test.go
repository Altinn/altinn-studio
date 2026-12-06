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
