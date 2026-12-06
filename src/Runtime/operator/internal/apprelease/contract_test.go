package apprelease

import (
	"testing"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
)

func TestFromImageLabels(t *testing.T) {
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	runtimeLabel := contract.ImageLabels.RuntimeVersion
	versionLabel := contract.ImageLabels.FormsAppLibraryVersion
	specLabel := contract.ImageLabels.AppSpec
	const spec = `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{}}`

	release, err := FromImageLabels(contract, map[string]string{
		runtimeLabel: "9",
		versionLabel: "9.0.0",
		specLabel:    "{\n  \"apiVersion\": \"altinn.studio/v1\", \"kind\": \"App\", \"spec\": {}\n}",
	})
	if err != nil || release.RuntimeVersion != 9 || release.FormsAppLibraryVersion != "9.0.0" ||
		string(release.AppSpec) != spec {
		t.Errorf("labelled image: %+v, %v", release, err)
	}

	release, err = FromImageLabels(contract, nil)
	if err != nil || release.RuntimeVersion != 0 || release.AppSpec != nil {
		t.Errorf("an image without labels gets the legacy setup: %+v, %v", release, err)
	}

	refused := map[string]map[string]string{
		"runtime version 8":  {runtimeLabel: "8", specLabel: spec},
		"runtime version 10": {runtimeLabel: "10", specLabel: spec},
		"not a number":       {runtimeLabel: "nine", specLabel: spec},
		"no app spec":        {runtimeLabel: "9"},
		"an unknown field": {
			runtimeLabel: "9",
			specLabel:    `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"replicas":2}}`,
		},
		"another version": {
			runtimeLabel: "9",
			specLabel:    `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"runtimeVersion":10}}`,
		},
	}
	for name, labels := range refused {
		if _, err := FromImageLabels(contract, labels); err == nil {
			t.Errorf("%s is accepted", name)
		}
	}
}
