package install

import (
	"io"
	"net/http"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/config"
)

type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(req *http.Request) (*http.Response, error) {
	return f(req)
}

// Self update and the update notice both choose the release for the running version.
//
//nolint:paralleltest // Replaces http.DefaultTransport.
func TestServiceLookupsUseRunningVersion(t *testing.T) {
	oldTransport := http.DefaultTransport
	t.Cleanup(func() { http.DefaultTransport = oldTransport })
	http.DefaultTransport = roundTripFunc(func(req *http.Request) (*http.Response, error) {
		body := `[{"tag_name":"studioctl/v1.1.0-rc.2","prerelease":true},{"tag_name":"studioctl/v1.0.0"}]`
		return &http.Response{StatusCode: http.StatusOK, Body: io.NopCloser(strings.NewReader(body)), Request: req}, nil
	})

	for _, running := range []string{"v1.1.0-rc.1", "1.1.0-rc.1"} {
		service := NewService(&config.Config{Version: config.NewVersion(running)})

		update, err := service.ResolveUpdateVersion(t.Context(), UpdateOptions{})
		if err != nil {
			t.Fatalf("ResolveUpdateVersion() error = %v", err)
		}
		if update != "v1.1.0-rc.2" {
			t.Errorf("ResolveUpdateVersion() running %s = %q, want v1.1.0-rc.2", running, update)
		}

		notice, err := service.LatestStudioctlVersion(t.Context(), LatestReleaseOptions{})
		if err != nil {
			t.Fatalf("LatestStudioctlVersion() error = %v", err)
		}
		if notice != "v1.1.0-rc.2" {
			t.Errorf("LatestStudioctlVersion() running %s = %q, want v1.1.0-rc.2", running, notice)
		}
	}
}
