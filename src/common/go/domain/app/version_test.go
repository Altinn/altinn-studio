package app

import (
	"encoding/json"
	"math"
	"os"
	"testing"
)

// The pairs in library-versions.json are in the order NuGet gives them, which a .NET test checks against NuGet itself.
// Go reads only semantic versions, so it compares the pairs that are both.
func TestCompareOrdersAsNuGetDoes(t *testing.T) {
	content, err := os.ReadFile("../../../app-contract/testdata/library-versions.json")
	if err != nil {
		t.Fatal(err)
	}
	var table struct {
		Comparisons []struct {
			Left  string `json:"left"`
			Right string `json:"right"`
			Order int    `json:"order"`
		} `json:"comparisons"`
	}
	if err = json.Unmarshal(content, &table); err != nil {
		t.Fatal(err)
	}
	compared := 0
	for _, pair := range table.Comparisons {
		left, leftOK := parseLibraryVersion(pair.Left)
		right, rightOK := parseLibraryVersion(pair.Right)
		if !leftOK || !rightOK {
			continue
		}
		compared++
		if got := left.compare(right); got != pair.Order {
			t.Errorf("%s against %s gives %d, want %d", pair.Left, pair.Right, got, pair.Order)
		}
		if got := right.compare(left); got != -pair.Order {
			t.Errorf("%s against %s gives %d, want %d", pair.Right, pair.Left, got, -pair.Order)
		}
	}
	if compared < 15 {
		t.Fatalf("compared only %d pairs", compared)
	}
}

func TestParseLibraryVersionReadsNumbersAnIntDoesNotHold(t *testing.T) {
	version, ok := parseLibraryVersion("9223372036854775807.0.0")
	if !ok || version.numbers[0] != math.MaxInt64 {
		t.Fatalf("got %v, %v", version, ok)
	}
	if _, ok = parseLibraryVersion("9223372036854775808.0.0"); ok {
		t.Fatal("a number past int64 is read")
	}
}
