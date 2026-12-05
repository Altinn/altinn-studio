package serviceowner

import (
	"context"
	"testing"

	sharedserviceowner "altinn.studio/common/serviceowner"
)

func TestResolve(t *testing.T) {
	tests := []struct {
		name       string
		configured string
		header     string
		want       string
	}{
		{name: "config wins over header", configured: "ttd", header: "ikta", want: "ttd"},
		{name: "config without header", configured: "ikta", want: "ikta"},
		{name: "header without config", header: "ikta", want: "ikta"},
		{name: "invalid header is unknown", header: "IKTA", want: ""},
		{name: "header with spaces is unknown", header: " ikta", want: ""},
		{name: "neither", want: ""},
	}
	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			var configured sharedserviceowner.Code
			if tc.configured != "" {
				configured = mustCode(t, tc.configured)
			}
			if got := Resolve(configured, tc.header); got.String() != tc.want {
				t.Fatalf("Resolve(%q, %q) = %q, want %q", tc.configured, tc.header, got, tc.want)
			}
		})
	}
}

func TestContext(t *testing.T) {
	if got := FromContext(context.Background()); !got.IsZero() {
		t.Fatalf("FromContext() without a service owner = %q, want the zero Code", got)
	}
	if got := FromContext(WithContext(context.Background(), mustCode(t, "ikta"))); got.String() != "ikta" {
		t.Fatalf("FromContext() = %q, want ikta", got)
	}
}

func mustCode(t *testing.T, value string) sharedserviceowner.Code {
	t.Helper()
	code, err := sharedserviceowner.Parse(value)
	if err != nil {
		t.Fatalf("Parse(%q): %v", value, err)
	}
	return code
}
