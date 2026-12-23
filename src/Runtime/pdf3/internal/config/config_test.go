package config

import (
	"testing"

	"altinn.studio/common/domain/serviceowner"
)

func TestPDFAConversionConfigEnabledFor(t *testing.T) {
	tests := []struct {
		name         string
		environment  string
		serviceOwner string
		cfg          PDFAConversionConfig
		want         bool
	}{
		{
			name:         "combo target enabled",
			environment:  "tt02",
			serviceOwner: "ikta",
			cfg:          defaultPDFAConversionConfig,
			want:         true,
		},
		{
			name:         "wrong service owner disabled",
			environment:  "tt02",
			serviceOwner: "ttd",
			cfg:          defaultPDFAConversionConfig,
			want:         false,
		},
		{
			name:         "wrong environment disabled",
			environment:  "proda",
			serviceOwner: "ikta",
			cfg:          defaultPDFAConversionConfig,
			want:         false,
		},
		{
			name:         "combo match ignores the environment's case and whitespace",
			environment:  " TT02 ",
			serviceOwner: "ikta",
			cfg:          defaultPDFAConversionConfig,
			want:         true,
		},
		{
			name:         "target can require environment and service owner together",
			environment:  "tt02",
			serviceOwner: "ikta",
			cfg: PDFAConversionConfig{
				Targets: []PDFATarget{
					{Environment: "tt02", ServiceOwner: "ikta"},
				},
			},
			want: true,
		},
		{
			name:         "combo target rejects partial match",
			environment:  "tt02",
			serviceOwner: "ttd",
			cfg: PDFAConversionConfig{
				Targets: []PDFATarget{
					{Environment: "tt02", ServiceOwner: "ikta"},
				},
			},
			want: false,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			got := tc.cfg.EnabledFor(tc.environment, serviceowner.MustParse(tc.serviceOwner))
			if got != tc.want {
				t.Fatalf("EnabledFor() = %v, want %v", got, tc.want)
			}
		})
	}
}

func TestReadConfigIncludesPDFAConfig(t *testing.T) {
	t.Run("combo target", func(t *testing.T) {
		t.Setenv("PDF3_ENVIRONMENT", "tt02")
		t.Setenv(ServiceOwnerEnv, "ikta")

		cfg := ReadConfig()
		if !cfg.PDFA.EnabledFor(cfg.Environment, cfg.ServiceOwner) {
			t.Fatalf("PDFA.EnabledFor(%q, %q) = false, want true", cfg.Environment, cfg.ServiceOwner)
		}
	})

	t.Run("wrong service owner disabled", func(t *testing.T) {
		t.Setenv("PDF3_ENVIRONMENT", "tt02")
		t.Setenv(ServiceOwnerEnv, "ttd")

		cfg := ReadConfig()
		if cfg.PDFA.EnabledFor(cfg.Environment, cfg.ServiceOwner) {
			t.Fatalf("PDFA.EnabledFor(%q, %q) = true, want false", cfg.Environment, cfg.ServiceOwner)
		}
	})
}

func TestReadConfigAppHostname(t *testing.T) {
	tests := map[string]string{
		"at22":      "at22.altinn.cloud",
		"at23":      "at23.altinn.cloud",
		"at24":      "at24.altinn.cloud",
		"yt01":      "yt01.altinn.cloud",
		"tt02":      "tt02.altinn.no",
		"prod":      "altinn.no",
		"local":     "",
		"localtest": "",
		"unknown":   "",
	}
	for environment, want := range tests {
		t.Run(environment, func(t *testing.T) {
			t.Setenv("PDF3_ENVIRONMENT", environment)
			if got := ReadConfig().AppHostname; got != want {
				t.Fatalf("AppHostname = %q, want %q", got, want)
			}
		})
	}
}

func TestReadConfigAPIKeysFile(t *testing.T) {
	t.Setenv("PDF3_ENVIRONMENT", "tt02")
	if got := ReadConfig().APIKeysFile; got != "" {
		t.Fatalf("APIKeysFile = %q without %s, want empty", got, APIKeysFileEnv)
	}
	t.Setenv(APIKeysFileEnv, "/mnt/api-keys/keys")
	if got := ReadConfig().APIKeysFile; got != "/mnt/api-keys/keys" {
		t.Fatalf("APIKeysFile = %q, want /mnt/api-keys/keys", got)
	}
}
