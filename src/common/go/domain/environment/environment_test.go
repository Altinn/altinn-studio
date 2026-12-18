package environment

import (
	"encoding/json"
	"errors"
	"testing"
)

// The cases of the rule itself are in src/common/domain-tests, which checks the .NET model against them too.
func TestParseRegistryNameRefusesProd(t *testing.T) {
	if _, err := ParseRegistryName("prod"); !errors.Is(err, ErrInvalidName) {
		t.Errorf("ParseRegistryName(prod) = %v, want ErrInvalidName", err)
	}
	for _, name := range []string{"production", "tt02"} {
		if parsed, err := ParseRegistryName(name); err != nil || parsed.String() != name {
			t.Errorf("ParseRegistryName(%s) = %q, %v", name, parsed, err)
		}
	}
}

func TestZeroRuntime(t *testing.T) {
	var zero Runtime
	if !zero.IsZero() || zero.Name() != "" || zero.RegistryName() != "" || zero.IsProduction() {
		t.Errorf("the zero Runtime is %+v", zero)
	}
}

// JSON holds an environment as deployment/app.yaml names it, and reading one refuses what ParseRegistryName refuses.
func TestRuntimeAsText(t *testing.T) {
	data, err := json.Marshal(struct {
		Environment Runtime `json:"environment"`
	}{Production})
	if err != nil || string(data) != `{"environment":"production"}` {
		t.Errorf("marshal: %s, %v", data, err)
	}
	var read struct {
		Environment Runtime `json:"environment"`
	}
	if err := json.Unmarshal(data, &read); err != nil || read.Environment != Production {
		t.Errorf("unmarshal: %v, %v", read.Environment, err)
	}
	if err := json.Unmarshal([]byte(`{"environment":"prod"}`), &read); !errors.Is(err, ErrInvalidName) {
		t.Errorf("unmarshal prod: %v", err)
	}
}

func TestMustParse(t *testing.T) {
	if got := MustParse("tt02"); got.Name() != "tt02" {
		t.Errorf("MustParse(tt02) = %q", got)
	}
	defer func() {
		if recover() == nil {
			t.Error("MustParse(Prod) didn't panic")
		}
	}()
	MustParse("Prod")
}
