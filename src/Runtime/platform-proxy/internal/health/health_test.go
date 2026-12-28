package health

import (
	"context"
	"crypto/x509"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"net/url"
	"sync/atomic"
	"testing"
)

func TestUpstream(t *testing.T) {
	var status atomic.Int32
	status.Store(http.StatusOK)
	var calls atomic.Int32
	platform := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		calls.Add(1)
		if r.URL.Path != platformCheckPath {
			t.Errorf("the check called %s", r.URL.Path)
		}
		w.WriteHeader(int(status.Load()))
	}))
	t.Cleanup(platform.Close)
	u := newTestUpstream(t, platform)

	if u.Reachable() {
		t.Error("Reachable before any check")
	}
	if err := u.Platform(t.Context()); err == nil {
		t.Error("Platform succeeded before the platform was reached")
	}
	u.platformAt = u.platformAt.AddDate(0, 0, -1)

	u.check(t.Context())
	if !u.Reachable() {
		t.Fatal("not Reachable after a check succeeded")
	}
	if err := u.Platform(t.Context()); err != nil {
		t.Errorf("Platform: %v", err)
	}
	// The answer is reused.
	status.Store(http.StatusInternalServerError)
	if err := u.Platform(t.Context()); err != nil || calls.Load() != 1 {
		t.Errorf("Platform called the platform again: %v, %d calls", err, calls.Load())
	}
	u.platformAt = u.platformAt.AddDate(0, 0, -1)
	if err := u.Platform(t.Context()); err == nil {
		t.Error("Platform succeeded when the platform answered 500")
	}

	// It takes failuresBeforeUnreachable failed checks in a row to count the platform as unreachable.
	platform.Close()
	for range failuresBeforeUnreachable - 1 {
		u.check(t.Context())
	}
	if !u.Reachable() {
		t.Error("unreachable before enough checks failed")
	}
	u.check(t.Context())
	if u.Reachable() {
		t.Error("still reachable after the checks failed")
	}
}

func newTestUpstream(t *testing.T, platform *httptest.Server) *Upstream {
	t.Helper()
	target, err := url.Parse(platform.URL)
	if err != nil {
		t.Fatalf("parse: %v", err)
	}
	u := NewUpstream(slog.New(slog.DiscardHandler), target)
	roots := x509.NewCertPool()
	roots.AddCert(platform.Certificate())
	u.dialer.Config.RootCAs = roots
	// The test server's certificate is for 127.0.0.1 and example.com.
	u.dialer.Config.ServerName = "example.com"
	u.client = platform.Client()
	return u
}

// A caller that gives up does not make the cached answer fail.
func TestPlatformIgnoresACallerThatGivesUp(t *testing.T) {
	platform := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.WriteHeader(http.StatusOK)
	}))
	t.Cleanup(platform.Close)
	u := newTestUpstream(t, platform)
	u.check(t.Context())

	ctx, cancel := context.WithCancel(t.Context())
	cancel()
	if err := u.Platform(ctx); err != nil {
		t.Errorf("Platform with a cancelled caller: %v", err)
	}
	if err := u.Platform(t.Context()); err != nil {
		t.Errorf("Platform after a cancelled caller: %v", err)
	}
}
