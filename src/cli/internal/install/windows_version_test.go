package install_test

import (
	"testing"

	"altinn.studio/studioctl/internal/install"
)

func TestWindowsFileVersion(t *testing.T) {
	t.Parallel()

	for input, want := range map[string][4]uint16{
		"v1.2.3-preview.0":               {1, 2, 3, 0},
		"studioctl/v1.2.3-preview.65534": {1, 2, 3, 65534},
		"v1.2.3":                         {1, 2, 3, 65535},
		"v1.2.4-preview.1":               {1, 2, 4, 1},
		"v0.0.0-preview.0":               {},
	} {
		got, err := install.WindowsFileVersion(input)
		if err != nil || got != want {
			t.Errorf("WindowsFileVersion(%q) = %v, %v, want %v", input, got, err, want)
		}
	}
	for _, input := range []string{"v1.2.3-preview.65535", "v1.65536.3", "v1.2.3-preview.bad"} {
		if _, err := install.WindowsFileVersion(input); err == nil {
			t.Errorf("WindowsFileVersion(%q) should fail", input)
		}
	}
}
