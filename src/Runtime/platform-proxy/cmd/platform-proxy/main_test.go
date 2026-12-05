package main

import (
	"context"
	"errors"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestParseUpstream(t *testing.T) {
	valid := map[string]string{
		"https://platform.altinn.no":             "https://platform.altinn.no",
		"https://platform.tt02.altinn.no/":       "https://platform.tt02.altinn.no",
		"https://platform.at22.altinn.cloud:443": "https://platform.at22.altinn.cloud:443",
	}
	for value, want := range valid {
		upstream, err := parseUpstream(value)
		if err != nil {
			t.Errorf("parseUpstream(%q): %v", value, err)
			continue
		}
		if upstream.String() != want {
			t.Errorf("parseUpstream(%q) = %q, want %q", value, upstream, want)
		}
	}

	invalid := []string{
		"",
		"platform.altinn.no",
		"http://platform.altinn.no",
		"https://platform.altinn.no/storage",
		"https://platform.altinn.no?x=1",
		"https://platform.altinn.no#x",
		"https://user:secret@platform.altinn.no",
		"https://",
	}
	for _, value := range invalid {
		if _, err := parseUpstream(value); err == nil {
			t.Errorf("parseUpstream(%q) succeeded", value)
		}
	}
}

func TestReadConfigServiceOwner(t *testing.T) {
	t.Setenv(upstreamURLEnv, "https://platform.altinn.no")
	t.Setenv(namespaceEnv, "runtime-platform-proxy")
	for value, ok := range map[string]bool{"ttd": true, "digdir": true, "brg2": true, "": false, "TTD": false, "skd-2": false} {
		t.Setenv(serviceOwnerEnv, value)
		cfg, err := readConfig()
		if ok && (err != nil || cfg.serviceOwner.String() != value) {
			t.Errorf("readConfig with service owner %q: %v", value, err)
		}
		if !ok && err == nil {
			t.Errorf("readConfig accepted service owner %q", value)
		}
	}
}

func TestReadConfigNamespace(t *testing.T) {
	t.Setenv(upstreamURLEnv, "https://platform.altinn.no")
	t.Setenv(serviceOwnerEnv, "ttd")
	t.Setenv(namespaceEnv, "")
	if _, err := readConfig(); err == nil {
		t.Error("readConfig accepted no namespace")
	}
	t.Setenv(namespaceEnv, "runtime-platform-proxy")
	if cfg, err := readConfig(); err != nil || cfg.namespace != "runtime-platform-proxy" {
		t.Errorf("readConfig: %v", err)
	}
}

var errPlatformDown = errors.New("down")

func TestHealthHandler(t *testing.T) {
	ready := false
	var platformErr error
	platformCalls := 0
	h := healthHandler(
		slog.New(slog.DiscardHandler),
		func() bool { return ready },
		func(context.Context) error {
			platformCalls++
			return platformErr
		},
	)

	tests := []struct {
		platformErr error
		path        string
		wantStatus  int
		ready       bool
	}{
		{nil, livePath, http.StatusOK, false},
		{nil, readyPath, http.StatusServiceUnavailable, false},
		{nil, readyPath, http.StatusOK, true},
		{nil, platformPath, http.StatusServiceUnavailable, false},
		{errPlatformDown, platformPath, http.StatusServiceUnavailable, true},
		{nil, platformPath, http.StatusOK, true},
		// The health port forwards nothing.
		{nil, "/storage/api/v1/instances", http.StatusNotFound, true},
	}
	for _, tt := range tests {
		ready, platformErr = tt.ready, tt.platformErr
		w := httptest.NewRecorder()
		h.ServeHTTP(w, httptest.NewRequestWithContext(t.Context(), http.MethodGet, tt.path, nil))
		if w.Code != tt.wantStatus {
			t.Errorf("GET %s with ready=%v, platform %v: status %d, want %d",
				tt.path, tt.ready, tt.platformErr, w.Code, tt.wantStatus)
		}
	}
	// An unready pod does not call the platform for the gateway.
	if platformCalls != 2 {
		t.Errorf("the platform was called %d times, want 2", platformCalls)
	}
}
