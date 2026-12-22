// Package updatecheck implements a passive, cached check that notifies the user
// when a newer studioctl release is available. A command only reads the cache:
// when the cached result is stale, it starts the lookup in a detached studioctl
// process and returns without waiting, so the result shows from the next command.
package updatecheck

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"time"

	"gopkg.in/yaml.v3"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

const (
	// EnvDisable disables the passive update check when set to a truthy value.
	EnvDisable = "STUDIOCTL_NO_UPDATE_CHECK"

	// RefreshCommand is the hidden command that looks up the newest release and
	// records it in the cache. A command starts it in the background.
	RefreshCommand = "__refresh-update-check"

	// defaultInterval is how long a cached result is trusted before the registry
	// is queried again. It governs how quickly a new release is noticed, not how
	// often the notice is shown (that happens on every command while a newer
	// version is cached). A few hours picks up new releases same-day while
	// staying far below GitHub's unauthenticated rate limit.
	defaultInterval = 3 * time.Hour

	// defaultTimeout bounds the registry lookup. No command waits for it, so it
	// only keeps a hung lookup from lingering in the background.
	defaultTimeout = 30 * time.Second

	// defaultMaxPages keeps the release scan lightweight; the newest studioctl
	// release is effectively always within the most recent releases page.
	defaultMaxPages = 3
)

// versionResolver resolves the newest available studioctl release version.
type versionResolver interface {
	LatestStudioctlVersion(ctx context.Context, opts install.LatestReleaseOptions) (string, error)
}

// cache is the on-disk record of the last registry lookup.
type cache struct {
	LastCheck     time.Time `yaml:"lastCheck"`
	LatestVersion string    `yaml:"latestVersion,omitempty"`
	// RunningVersion is the studioctl version LatestVersion was chosen for.
	RunningVersion string `yaml:"runningVersion,omitempty"`
}

// Checker performs the cached update check and prints a notice when a newer
// release is available.
type Checker struct {
	out        *ui.Output
	resolver   versionResolver
	now        func() time.Time
	isTerminal func() bool
	// startRefresh starts the refresh command in a process that outlives this one.
	startRefresh func() error
	cachePath    string
	current      string
	interval     time.Duration
	timeout      time.Duration
	maxPages     int
}

// New builds a Checker from the resolved config and output writer.
func New(cfg *config.Config, out *ui.Output) *Checker {
	cachePath := ""
	if cfg.Home != "" {
		cachePath = cfg.UpdateCheckCachePath()
	}

	return &Checker{
		out:          out,
		resolver:     install.NewService(cfg),
		now:          time.Now,
		isTerminal:   out.IsTerminal,
		startRefresh: func() error { return startDetachedRefresh(cfg.Home) },
		cachePath:    cachePath,
		current:      cfg.Version.String(),
		interval:     defaultInterval,
		timeout:      defaultTimeout,
		maxPages:     defaultMaxPages,
	}
}

// Run prints a notice when the cache records a newer release, and starts a
// refresh in the background when the cached result is stale. It never waits on
// the network. It is best-effort: any failure is silent (surfaced only under
// verbose output) so it never disrupts the command that triggered it.
func (c *Checker) Run(ctx context.Context) {
	if !c.enabled() || ctx.Err() != nil {
		return
	}

	var current cache
	loaded, err := c.load()
	if err != nil {
		c.out.Verbosef("update check: %v", err)
	} else {
		current = loaded
	}

	if c.due(current.LastCheck) {
		c.refreshInBackground(current)
	}

	c.notify(current.LatestVersion)
}

// Refresh looks up the newest release and records it in the cache. The hidden
// refresh command runs it. A failed lookup keeps the previously known version.
func (c *Checker) Refresh(ctx context.Context) error {
	if c.cachePath == "" || !install.IsReleaseVersion(c.current) {
		return nil
	}
	prior, err := c.load()
	if err != nil {
		// An unreadable cache is replaced by this lookup's result.
		c.out.Verbosef("update check: %v", err)
	}

	fetchCtx, cancel := context.WithTimeout(ctx, c.timeout)
	defer cancel()
	latest, err := c.resolver.LatestStudioctlVersion(fetchCtx, install.LatestReleaseOptions{
		Timeout:  c.timeout,
		MaxPages: c.maxPages,
	})
	if err != nil {
		err = fmt.Errorf("resolve latest version: %w", err)
	}

	updated := prior
	updated.LastCheck = c.now()
	if err == nil && latest != "" {
		updated.LatestVersion = latest
	}
	return errors.Join(err, c.save(updated))
}

// enabled reports whether the check should run in the current environment.
func (c *Checker) enabled() bool {
	switch {
	case c.cachePath == "":
		return false
	case !install.IsReleaseVersion(c.current):
		// Development or unknown builds can never resolve to a newer release, so
		// skip the registry lookup entirely rather than querying it for nothing.
		return false
	case config.IsCI():
		return false
	case config.IsTruthyEnv(os.Getenv(EnvDisable)):
		return false
	case !c.isTerminal():
		return false
	default:
		return true
	}
}

// due reports whether the cached result is stale and should be refreshed. A
// time in the future, as after a clock change, counts as stale.
func (c *Checker) due(lastCheck time.Time) bool {
	age := c.now().Sub(lastCheck)
	return age < 0 || age >= c.interval
}

// refreshInBackground records the attempt time first, so that commands running
// at the same time, and those after, do not start another refresh within the
// interval. It then starts the refresh and returns without waiting for it.
func (c *Checker) refreshInBackground(prior cache) {
	claimed := prior
	claimed.LastCheck = c.now()
	if err := c.save(claimed); err != nil {
		c.out.Verbosef("update check: %v", err)
		return
	}
	if err := c.startRefresh(); err != nil {
		c.out.Verbosef("update check: start refresh: %v", err)
	}
}

// startDetachedRefresh starts the refresh command for home in a process of its
// own, detached from this command's terminal, and does not wait for it.
func startDetachedRefresh(home string) error {
	executable, err := os.Executable()
	if err != nil {
		return fmt.Errorf("resolve studioctl executable: %w", err)
	}
	cmd := exec.Command(executable, "--home", home, RefreshCommand) //nolint:gosec,noctx // Outlives this command.
	osutil.ApplyDetachedAttrs(cmd)
	if err := cmd.Start(); err != nil {
		return fmt.Errorf("start %s: %w", RefreshCommand, err)
	}
	if err := cmd.Process.Release(); err != nil {
		return fmt.Errorf("release %s: %w", RefreshCommand, err)
	}
	return nil
}

// notify prints the update notice when latest is a strictly newer release.
func (c *Checker) notify(latest string) {
	if latest == "" || !install.IsNewerReleaseVersion(c.current, latest) {
		return
	}

	bin := osutil.CurrentBin()
	c.out.Warning("")
	c.out.Warninglnf("A new version of %s is available: %s -> %s", bin, c.current, latest)
	c.out.Warninglnf("Run '%s self update' to upgrade.", bin)
}

// load reads the cache file, returning a zero cache when it does not exist. It
// leaves out a release that was chosen for another studioctl version.
func (c *Checker) load() (cache, error) {
	var cached cache

	data, err := os.ReadFile(c.cachePath)
	if err != nil {
		if os.IsNotExist(err) {
			return cached, nil
		}
		return cached, fmt.Errorf("read update check cache: %w", err)
	}
	if err := yaml.Unmarshal(data, &cached); err != nil {
		return cached, fmt.Errorf("parse update check cache: %w", err)
	}
	if cached.RunningVersion != c.current {
		cached.LatestVersion = ""
	}
	return cached, nil
}

// save replaces the cache file in one step, so that a command reading it while
// the background refresh writes it sees either the previous record or the new one.
func (c *Checker) save(cached cache) error {
	cached.RunningVersion = c.current
	data, err := yaml.Marshal(cached)
	if err != nil {
		return fmt.Errorf("marshal update check cache: %w", err)
	}
	if err := osutil.WriteFileAtomic(c.cachePath, data, osutil.AtomicWriteOptions{
		Perm:      osutil.FilePermDefault,
		OwnerOnly: false,
	}); err != nil {
		return fmt.Errorf("write update check cache: %w", err)
	}
	return nil
}
