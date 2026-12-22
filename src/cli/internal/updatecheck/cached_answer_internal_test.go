package updatecheck

import (
	"bytes"
	"io"
	"net/http"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/ui"
)

type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(req *http.Request) (*http.Response, error) {
	return f(req)
}

// The cache outlives the studioctl that wrote it. What was looked up for one version must not be offered to another,
// for which `self update` may pick a different release.
//
//nolint:paralleltest // Replaces http.DefaultTransport.
func TestRun_NoticeAgreesWithSelfUpdateAfterVersionChange(t *testing.T) {
	const previewNextLine = `{"tag_name":"studioctl/v1.2.0-preview.1","prerelease":true}`
	const candidate = `{"tag_name":"studioctl/v1.1.0-rc.1","prerelease":true}`
	const previewAfterNext = `{"tag_name":"studioctl/v1.3.0-preview.1","prerelease":true}`
	const stable10 = `{"tag_name":"studioctl/v1.0.0"}`
	const stable11 = `{"tag_name":"studioctl/v1.1.0"}`

	tests := []struct {
		name            string
		before          string
		after           string
		wantUpdate      string
		publishedBefore string
		publishedAfter  string
	}{
		{
			name:            "self update from a release candidate to its stable release",
			before:          "v1.1.0-rc.1",
			after:           "v1.1.0",
			wantUpdate:      "v1.1.0",
			publishedBefore: previewNextLine + "," + candidate + "," + stable10,
			publishedAfter:  stable11 + "," + previewNextLine + "," + candidate + "," + stable10,
		},
		{
			name:            "back to stable with self update --version",
			before:          "v1.1.0-rc.1",
			after:           "v1.0.0",
			wantUpdate:      "v1.0.0",
			publishedBefore: candidate + "," + stable10,
			publishedAfter:  candidate + "," + stable10,
		},
		{
			name:            "back to an older prerelease with self update --version",
			before:          "v1.2.0-rc.1",
			after:           "v1.1.0-rc.1",
			wantUpdate:      "v1.1.0",
			publishedBefore: previewAfterNext + "," + stable11 + "," + candidate,
			publishedAfter:  previewAfterNext + "," + stable11 + "," + candidate,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			enableEnv(t)
			published := tc.publishedBefore
			oldTransport := http.DefaultTransport
			t.Cleanup(func() { http.DefaultTransport = oldTransport })
			http.DefaultTransport = roundTripFunc(func(req *http.Request) (*http.Response, error) {
				return &http.Response{
					StatusCode: http.StatusOK,
					Body:       io.NopCloser(strings.NewReader("[" + published + "]")),
					Request:    req,
				}, nil
			})

			now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
			cachePath := filepath.Join(t.TempDir(), "update-check.yaml")
			studioctl := func(version string) (*Checker, *install.Service, *bytes.Buffer) {
				service := install.NewService(&config.Config{Version: config.NewVersion(version)})
				checker, _, errBuf := newTestChecker(t, service, version, now)
				checker.cachePath = cachePath
				checker.out = ui.NewOutput(io.Discard, errBuf, false)
				return checker, service, errBuf
			}

			before, _, _ := studioctl(tc.before)
			if err := before.Refresh(t.Context()); err != nil {
				t.Fatalf("Refresh() error = %v", err)
			}

			published = tc.publishedAfter
			now = now.Add(time.Hour)
			after, service, errBuf := studioctl(tc.after)
			target, err := service.ResolveUpdateVersion(t.Context(), install.UpdateOptions{})
			if err != nil {
				t.Fatalf("ResolveUpdateVersion() error = %v", err)
			}
			if target != tc.wantUpdate {
				t.Fatalf("self update resolves %q, want %q", target, tc.wantUpdate)
			}

			after.Run(t.Context())
			if out := errBuf.String(); out != "" {
				t.Fatalf("self update picks %s, but the notice says %q", tc.wantUpdate, out)
			}
		})
	}
}
