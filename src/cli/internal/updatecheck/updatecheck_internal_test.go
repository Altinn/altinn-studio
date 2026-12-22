package updatecheck

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"gopkg.in/yaml.v3"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/ui"
)

var errFakeNetwork = errors.New("network down")

// cachedVersion is the newer release the tests record in the cache.
const cachedVersion = "v0.2.0"

type fakeResolver struct {
	err     error
	version string
	calls   int
}

func (f *fakeResolver) LatestStudioctlVersion(
	_ context.Context,
	_ install.LatestReleaseOptions,
) (string, error) {
	f.calls++
	return f.version, f.err
}

// enableEnv neutralizes ambient environment that would otherwise disable the
// check (CI markers, an opt-out, or terminal color affecting output assertions).
func enableEnv(t *testing.T) {
	t.Helper()
	t.Setenv(config.EnvCI, "")
	t.Setenv(EnvDisable, "")
	t.Setenv("NO_COLOR", "1")
}

// fakeStarter stands in for starting the detached refresh process.
type fakeStarter struct {
	err   error
	calls int
}

func (f *fakeStarter) start() error {
	f.calls++
	return f.err
}

func newTestChecker(
	t *testing.T,
	resolver versionResolver,
	current string,
	now time.Time,
) (*Checker, *fakeStarter, *bytes.Buffer) {
	t.Helper()
	var errBuf bytes.Buffer
	starter := &fakeStarter{}
	checker := &Checker{
		out:          ui.NewOutput(io.Discard, &errBuf, false),
		resolver:     resolver,
		now:          func() time.Time { return now },
		isTerminal:   func() bool { return true },
		startRefresh: starter.start,
		cachePath:    filepath.Join(t.TempDir(), "update-check.yaml"),
		current:      current,
		interval:     defaultInterval,
		timeout:      defaultTimeout,
		maxPages:     defaultMaxPages,
	}
	return checker, starter, &errBuf
}

func writeCache(t *testing.T, path string, cached cache) {
	t.Helper()
	data, err := yaml.Marshal(cached)
	if err != nil {
		t.Fatalf("marshal cache: %v", err)
	}
	if err := os.WriteFile(path, data, 0o644); err != nil {
		t.Fatalf("write cache: %v", err)
	}
}

func readCache(t *testing.T, path string) cache {
	t.Helper()
	data, err := os.ReadFile(path)
	if err != nil {
		t.Fatalf("read cache: %v", err)
	}
	var cached cache
	if err := yaml.Unmarshal(data, &cached); err != nil {
		t.Fatalf("unmarshal cache: %v", err)
	}
	return cached
}

// A stale cache gives the notice it records and starts a refresh in the background. The command looks nothing up
// itself, and records the attempt so that the next commands don't start another refresh.
func TestRun_StaleCacheStartsRefreshInBackground(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	resolver := &fakeResolver{version: "v9.9.9"}
	checker, starter, errBuf := newTestChecker(t, resolver, "v0.1.0", now)
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-48 * time.Hour),
		LatestVersion:  "v0.2.0",
		RunningVersion: checker.current,
	})

	checker.Run(context.Background())

	if resolver.calls != 0 {
		t.Fatalf("resolver calls = %d, want 0", resolver.calls)
	}
	if starter.calls != 1 {
		t.Fatalf("refreshes started = %d, want 1", starter.calls)
	}
	out := errBuf.String()
	if !strings.Contains(out, "v0.2.0") || !strings.Contains(out, "self update") {
		t.Fatalf("notice missing expected content: %q", out)
	}
	saved := readCache(t, checker.cachePath)
	if saved.LatestVersion != cachedVersion || !saved.LastCheck.Equal(now) {
		t.Fatalf("saved cache = %+v, want v0.2.0 recorded at %v", saved, now)
	}

	checker.Run(context.Background())
	if starter.calls != 1 {
		t.Fatalf("refreshes started after a second command = %d, want 1", starter.calls)
	}
}

func TestRun_NoCacheStartsRefreshWithoutNotice(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, starter, errBuf := newTestChecker(t, &fakeResolver{}, "v0.1.0", now)

	checker.Run(context.Background())

	if starter.calls != 1 {
		t.Fatalf("refreshes started = %d, want 1", starter.calls)
	}
	if out := errBuf.String(); out != "" {
		t.Fatalf("expected no notice, got %q", out)
	}
}

// A refresh that cannot start is not retried on every command: the recorded attempt holds until the interval ends.
func TestRun_StartFailureKeepsTheAttempt(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, starter, errBuf := newTestChecker(t, &fakeResolver{}, "v0.1.0", now)
	starter.err = errFakeNetwork
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-48 * time.Hour),
		LatestVersion:  "v0.2.0",
		RunningVersion: checker.current,
	})

	checker.Run(context.Background())

	if out := errBuf.String(); !strings.Contains(out, "v0.2.0") {
		t.Fatalf("expected notice for cached version, got %q", out)
	}
	if saved := readCache(t, checker.cachePath); !saved.LastCheck.Equal(now) {
		t.Fatalf("saved LastCheck = %v, want %v", saved.LastCheck, now)
	}
}

func TestRun_FreshCacheDoesNotStartRefresh(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, starter, errBuf := newTestChecker(t, &fakeResolver{}, "v0.1.0", now)
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-time.Hour),
		LatestVersion:  "v0.2.0",
		RunningVersion: checker.current,
	})

	checker.Run(context.Background())

	if starter.calls != 0 {
		t.Fatalf("refreshes started = %d, want 0 (cache still fresh)", starter.calls)
	}
	if out := errBuf.String(); !strings.Contains(out, "v0.2.0") {
		t.Fatalf("expected notice for cached version, got %q", out)
	}
}

func TestRun_PrereleaseIsToldAboutNewerPrerelease(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, _, errBuf := newTestChecker(t, &fakeResolver{}, "v1.0.0-rc.1", now)
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-time.Hour),
		LatestVersion:  "v1.0.0-rc.2",
		RunningVersion: checker.current,
	})

	checker.Run(t.Context())

	if out := errBuf.String(); !strings.Contains(out, "v1.0.0-rc.1 -> v1.0.0-rc.2") {
		t.Fatalf("expected notice for newer prerelease, got %q", out)
	}
}

func TestRun_FreshCacheSameVersionNoNotice(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, _, errBuf := newTestChecker(t, &fakeResolver{}, "v0.2.0", now)
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-time.Hour),
		LatestVersion:  "v0.2.0",
		RunningVersion: checker.current,
	})

	checker.Run(context.Background())

	if out := errBuf.String(); out != "" {
		t.Fatalf("expected no notice, got %q", out)
	}
}

func TestRefresh_RecordsTheLatestRelease(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	resolver := &fakeResolver{version: "v0.2.0"}
	checker, _, errBuf := newTestChecker(t, resolver, "v0.1.0", now)

	if err := checker.Refresh(context.Background()); err != nil {
		t.Fatalf("Refresh() error = %v", err)
	}

	if resolver.calls != 1 {
		t.Fatalf("resolver calls = %d, want 1", resolver.calls)
	}
	saved := readCache(t, checker.cachePath)
	if saved.LatestVersion != cachedVersion || !saved.LastCheck.Equal(now) {
		t.Fatalf("saved cache = %+v, want v0.2.0 recorded at %v", saved, now)
	}
	if out := errBuf.String(); out != "" {
		t.Fatalf("expected no output from the refresh, got %q", out)
	}
}

func TestRun_NoticeAfterRefresh(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, _, errBuf := newTestChecker(t, &fakeResolver{version: cachedVersion}, "v0.1.0", now)

	if err := checker.Refresh(t.Context()); err != nil {
		t.Fatalf("Refresh() error = %v", err)
	}
	checker.Run(t.Context())

	if out := errBuf.String(); !strings.Contains(out, "v0.1.0 -> "+cachedVersion) {
		t.Fatalf("expected notice for the refreshed version, got %q", out)
	}
}

func TestRefresh_ResolverErrorKeepsPriorVersion(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	checker, _, _ := newTestChecker(t, &fakeResolver{err: errFakeNetwork}, "v0.1.0", now)
	writeCache(t, checker.cachePath, cache{
		LastCheck:      now.Add(-48 * time.Hour),
		LatestVersion:  "v0.2.0",
		RunningVersion: checker.current,
	})

	if err := checker.Refresh(context.Background()); !errors.Is(err, errFakeNetwork) {
		t.Fatalf("Refresh() error = %v, want %v", err, errFakeNetwork)
	}

	saved := readCache(t, checker.cachePath)
	if saved.LatestVersion != cachedVersion || !saved.LastCheck.Equal(now) {
		t.Fatalf("saved cache = %+v, want prior v0.2.0 recorded at %v", saved, now)
	}
}

func TestRefresh_DevelopmentBuildLooksNothingUp(t *testing.T) {
	enableEnv(t)
	resolver := &fakeResolver{version: "v0.2.0"}
	checker, _, _ := newTestChecker(t, resolver, "dev", time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC))

	if err := checker.Refresh(context.Background()); err != nil {
		t.Fatalf("Refresh() error = %v", err)
	}
	if resolver.calls != 0 {
		t.Fatalf("resolver calls = %d, want 0", resolver.calls)
	}
}

func TestRun_Disabled(t *testing.T) {
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)

	tests := []struct {
		prepare func(t *testing.T, c *Checker)
		name    string
	}{
		{
			name: "opt-out env",
			prepare: func(t *testing.T, _ *Checker) {
				t.Helper()
				t.Setenv(config.EnvCI, "")
				t.Setenv(EnvDisable, "1")
			},
		},
		{
			name: "ci",
			prepare: func(t *testing.T, _ *Checker) {
				t.Helper()
				t.Setenv(EnvDisable, "")
				t.Setenv(config.EnvCI, "true")
			},
		},
		{
			name: "not a terminal",
			prepare: func(t *testing.T, c *Checker) {
				t.Helper()
				t.Setenv(config.EnvCI, "")
				t.Setenv(EnvDisable, "")
				c.isTerminal = func() bool { return false }
			},
		},
		{
			name: "no cache path",
			prepare: func(t *testing.T, c *Checker) {
				t.Helper()
				t.Setenv(config.EnvCI, "")
				t.Setenv(EnvDisable, "")
				c.cachePath = ""
			},
		},
		{
			name: "development build",
			prepare: func(t *testing.T, c *Checker) {
				t.Helper()
				t.Setenv(config.EnvCI, "")
				t.Setenv(EnvDisable, "")
				c.current = "dev"
			},
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			resolver := &fakeResolver{version: "v0.2.0"}
			checker, starter, errBuf := newTestChecker(t, resolver, "v0.1.0", now)
			tc.prepare(t, checker)

			checker.Run(context.Background())

			if resolver.calls != 0 || starter.calls != 0 {
				t.Fatalf("resolver calls = %d, refreshes started = %d, want 0", resolver.calls, starter.calls)
			}
			if out := errBuf.String(); out != "" {
				t.Fatalf("expected no notice, got %q", out)
			}
		})
	}
}

func TestRun_CancelledContext(t *testing.T) {
	enableEnv(t)
	now := time.Date(2026, 7, 3, 12, 0, 0, 0, time.UTC)
	resolver := &fakeResolver{version: "v0.2.0"}
	checker, starter, errBuf := newTestChecker(t, resolver, "v0.1.0", now)

	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	checker.Run(ctx)

	if resolver.calls != 0 || starter.calls != 0 {
		t.Fatalf("resolver calls = %d, refreshes started = %d, want 0", resolver.calls, starter.calls)
	}
	if out := errBuf.String(); out != "" {
		t.Fatalf("expected no notice, got %q", out)
	}
}

func TestNew_EmptyHomeDisablesCache(t *testing.T) {
	t.Parallel()
	cfg := &config.Config{Version: config.NewVersion("studioctl/v0.1.0")}
	checker := New(cfg, ui.NewOutput(io.Discard, io.Discard, false))
	if checker.cachePath != "" {
		t.Fatalf("cachePath = %q, want empty for unset home", checker.cachePath)
	}
	if checker.enabled() {
		t.Fatalf("expected checker to be disabled with empty cache path")
	}
}

func TestNew_UsesConfigCachePath(t *testing.T) {
	t.Parallel()
	cfg := &config.Config{
		Home:    filepath.Join("some", "home"),
		Version: config.NewVersion("studioctl/v0.1.0"),
	}
	checker := New(cfg, ui.NewOutput(io.Discard, io.Discard, false))
	if want := cfg.UpdateCheckCachePath(); checker.cachePath != want {
		t.Fatalf("cachePath = %q, want %q", checker.cachePath, want)
	}
}
