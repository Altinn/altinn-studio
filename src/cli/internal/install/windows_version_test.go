package install_test

import (
	"testing"

	"altinn.studio/studioctl/internal/install"
)

func TestWindowsFileVersion(t *testing.T) {
	t.Parallel()

	for input, want := range map[string]string{
		"v1.2.3-preview.0":               "1.2.3.0",
		"studioctl/v1.2.3-preview.65534": "1.2.3.65534",
		"v1.2.3":                         "1.2.3.65535",
		"v1.2.4-preview.1":               "1.2.4.1",
		"v1.2.3-preview.65535":           "",
		"v1.65536.3":                     "",
		"v1.2.3-preview.bad":             "",
	} {
		got, err := install.WindowsFileVersion(input)
		if (err == nil && got.String() != want) || (err != nil) != (want == "") {
			t.Errorf("WindowsFileVersion(%q) = %q, %v, want %q", input, got, err, want)
		}
	}
}
