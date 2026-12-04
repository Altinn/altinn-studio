package apprelease

import (
	"testing"

	appcontract "altinn.studio/app-contract"
)

func TestFromImageLabels(t *testing.T) {
	contract, err := appcontract.Load()
	if err != nil {
		t.Fatal(err)
	}
	runtimeLabel := contract.ImageLabels.RuntimeVersion.Name
	versionLabel := contract.ImageLabels.AltinnAppVersion.Name

	versions, err := FromImageLabels(contract, map[string]string{runtimeLabel: "9", versionLabel: "9.0.0"})
	if err != nil || versions.RuntimeVersion != 9 || versions.AltinnAppVersion != "9.0.0" {
		t.Errorf("labelled image: %+v, %v", versions, err)
	}

	versions, err = FromImageLabels(contract, nil)
	if err != nil || versions.RuntimeVersion != 0 {
		t.Errorf("an image without labels gets the legacy setup: %+v, %v", versions, err)
	}

	for _, value := range []string{"8", "10", "nine"} {
		if _, err := FromImageLabels(contract, map[string]string{runtimeLabel: value}); err == nil {
			t.Errorf("runtime version %q is accepted", value)
		}
	}
}
