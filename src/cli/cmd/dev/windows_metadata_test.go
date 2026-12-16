package main

import (
	"testing"

	winversion "github.com/tc-hib/winres/version"
)

func TestWindowsVersionInfo(t *testing.T) {
	t.Parallel()

	for _, name := range []string{"studioctl", "studioctl-server"} {
		t.Run(name, func(t *testing.T) {
			t.Parallel()

			info, err := windowsVersionInfo(name, "description", "v0.1.0-preview.37")
			if err != nil {
				t.Fatal(err)
			}
			decoded, err := winversion.FromBytes(info.Bytes())
			if err != nil {
				t.Fatal(err)
			}
			want := [4]uint16{0, 1, 0, 37}
			if decoded.FileVersion != want || decoded.ProductVersion != want || !decoded.Flags.Prerelease {
				t.Fatalf("unexpected version resource: %+v", decoded)
			}
			fields := decoded.Table().GetMainTranslation()
			for key, value := range map[string]string{
				winversion.CompanyName:      "Digitaliseringsdirektoratet",
				winversion.ProductName:      "Altinn Studio",
				winversion.OriginalFilename: name + ".exe",
				winversion.InternalName:     name,
				winversion.FileDescription:  "description",
				winversion.FileVersion:      "0.1.0.37",
				winversion.ProductVersion:   "0.1.0-preview.37",
			} {
				if fields[key] != value {
					t.Errorf("%s = %q, want %q", key, fields[key], value)
				}
			}
		})
	}
}
