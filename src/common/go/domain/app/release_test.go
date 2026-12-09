package app

import "testing"

// Designer writes the library's label from a semantic version, as the .NET model's SemanticVersion reads it. That
// allows a pre-release number with a leading zero, since a pull request build ends in a commit hash.
func TestReadReleaseRecordReadsALibraryVersionOnlyInTheFormDesignerWritesIt(t *testing.T) {
	contract, err := ParseContract([]byte(validContract), map[string][]byte{"9.json": []byte(validSetup)})
	if err != nil {
		t.Fatal(err)
	}
	cases := map[string]bool{
		"8.11.0":                          true,
		"0.0.0":                           true,
		"9.0.0-rc.1":                      true,
		"1.2.3-x-y-z.--":                  true,
		"4.0.0+build.5":                   true,
		"1.2.3-rc.1+build":                true,
		"8.6.0-pr.1198.cleanData.0123456": true,
		"1.2.3-01":                        true,
		"nine":                            false,
		"-":                               false,
		"09.0.0":                          false,
		"9.00.0":                          false,
		"9.0":                             false,
		"9.0.0.0":                         false,
		"v9.0.0":                          false,
		"9.0.x":                           false,
		"9.0.0-":                          false,
		"9.0.0+":                          false,
		"9.0.0-a..b":                      false,
		"9.0.0-a_b":                       false,
		"9.0.0+a+b":                       false,
		"9.0.0 -a":                        false,
	}
	for version, valid := range cases {
		t.Run(version, func(t *testing.T) {
			labels := map[string]string{contract.ImageLabels.FormsAppLibraryVersion: version}
			if _, err := ReadReleaseRecord(labels, contract); (err == nil) != valid {
				t.Errorf("ReadReleaseRecord gives %v", err)
			}
		})
	}
}
