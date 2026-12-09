package app

import "testing"

// In the valid contract, d names the packaging label, and e, f and g the base image, its line and its revision.
func defaultPackagingLabels() map[string]string {
	return map[string]string{
		"d": "default",
		"e": "ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786",
		"f": "9-11.0",
		"g": "20261209135312",
	}
}

func TestReadDefaultPackagingReadsTheBaseImage(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}

	packaging, err := ReadDefaultPackaging(defaultPackagingLabels(), contract)
	if err != nil {
		t.Fatal(err)
	}

	want := DefaultPackaging{Base: BaseImage{
		Reference: "ghcr.io/altinn/altinn-studio/forms-app-dotnet:9-11.0.0-da2265c786",
		Line:      "9-11.0",
		Revision:  "20261209135312",
	}}
	if packaging == nil || *packaging != want {
		t.Errorf("ReadDefaultPackaging gives %+v", packaging)
	}
}

// An app's own Dockerfile, or an image built before the label, has no packaging label. Its base image's labels say
// nothing then, since the app's Dockerfile can set them.
func TestReadDefaultPackagingGivesNothingWithoutThePackagingLabel(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}
	labels := defaultPackagingLabels()
	delete(labels, "d")

	for name, labels := range map[string]map[string]string{"no labels": nil, "base image labels": labels} {
		t.Run(name, func(t *testing.T) {
			if packaging, err := ReadDefaultPackaging(labels, contract); packaging != nil || err != nil {
				t.Errorf("ReadDefaultPackaging gives %+v, %v", packaging, err)
			}
		})
	}
}

func TestReadDefaultPackagingRefusesWhatTheBuildNeverWrites(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}
	cases := map[string]struct{ label, value string }{
		"a packaging this build does not know": {"d", "custom"},
		"an empty packaging":                   {"d", ""},
		"a base image without a tag":           {"e", "ghcr.io/altinn/altinn-studio/forms-app-dotnet"},
		"a base image with a space":            {"e", "ghcr.io/altinn/altinn-studio/forms-app-dotnet:9 x"},
		"a line without the .NET version":      {"f", "9"},
		"a line of the .NET version only":      {"f", "11.0"},
		"a revision with separators":           {"g", "2026-12-09T13:53:12Z"},
		"a revision in seconds":                {"g", "1796824392"},
	}
	for name, change := range cases {
		t.Run(name, func(t *testing.T) {
			labels := defaultPackagingLabels()
			labels[change.label] = change.value
			if packaging, err := ReadDefaultPackaging(labels, contract); err == nil {
				t.Errorf("ReadDefaultPackaging gives %+v", packaging)
			}
		})
	}
	for _, missing := range []string{"e", "f", "g"} {
		t.Run("without "+missing, func(t *testing.T) {
			labels := defaultPackagingLabels()
			delete(labels, missing)
			if packaging, err := ReadDefaultPackaging(labels, contract); err == nil {
				t.Errorf("ReadDefaultPackaging gives %+v", packaging)
			}
		})
	}
}
