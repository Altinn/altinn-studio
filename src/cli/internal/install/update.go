package install

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/httpclient"
	"altinn.studio/studioctl/internal/osutil"
)

const (
	defaultUpdateRepo     = "Altinn/altinn-studio"
	githubAPIReposBaseURL = "https://api.github.com/repos"
	httpTimeout           = 5 * time.Minute
	studioctlTagPrefix    = "studioctl/v"
	releasePageSize       = 100
	releaseMaxPages       = 10
	versionCorePartCount  = 3
)

// releaseChannel is where a studioctl release sits in the sequence preview.N, rc.N, stable. studioctl accepts no
// other tags, and the exhaustive linter makes every switch on a channel handle each of them.
type releaseChannel string

const (
	channelStable  releaseChannel = ""
	channelPreview releaseChannel = "preview"
	channelRC      releaseChannel = "rc"
)

var (
	errInvalidReleaseVersion      = errors.New("invalid release version format")
	errUnsupportedPlatform        = errors.New("unsupported platform for self update")
	errUnsupportedArchitecture    = errors.New("unsupported architecture for self update")
	errChecksumVerificationFailed = errors.New("checksum verification failed")
	// ErrUpdateUnsupported is returned when self update cannot be performed on current OS.
	ErrUpdateUnsupported        = errors.New("self update not supported on this platform")
	errUninstallUnsupported     = errors.New("self uninstall not supported on this platform")
	errUnsafeHomeRemoval        = errors.New("unsafe studioctl home directory")
	errUnexpectedHTTPStatus     = errors.New("unexpected HTTP status")
	errStudioctlReleaseNotFound = errors.New("studioctl release not found")
)

// UpdateOptions controls self update behavior.
type UpdateOptions struct {
	Version      string
	SkipChecksum bool
}

// UninstallResult describes a completed self uninstall.
type UninstallResult struct {
	RemovedPath string
	RemovedDir  string
}

// ResolvedBundle describes a downloaded update bundle and its install target.
type ResolvedBundle struct {
	Cleanup func() error
	Bundle  Bundle
}

type resolvedUpdate struct {
	asset      string
	binaryBase string
	checksums  string
	targetPath string
	version    string
	skipCheck  bool
}

type httpDownloader struct {
	client   *http.Client
	version  config.Version
	maxPages int
}

func newHTTPDownloader(version config.Version) httpDownloader {
	return httpDownloader{
		version:  version,
		client:   &http.Client{Timeout: httpTimeout},
		maxPages: releaseMaxPages,
	}
}

// ResolveUpdateVersion resolves the release version an update would install
// without downloading any assets. It returns the version tag without the
// "studioctl/" prefix (for example "v0.1.0-preview.15"). When opts.Version is
// empty the newest available release is resolved from GitHub.
func (s *Service) ResolveUpdateVersion(ctx context.Context, opts UpdateOptions) (string, error) {
	version, err := normalizeReleaseVersion(opts.Version)
	if err != nil {
		return "", err
	}
	if version == "" {
		downloads := newHTTPDownloader(s.cfg.Version)
		version, err = downloads.resolveLatestStudioctlVersion(ctx, defaultUpdateRepo)
		if err != nil {
			return "", err
		}
	}
	return strings.TrimPrefix(version, "studioctl/"), nil
}

// LatestReleaseOptions tunes a newest-release lookup.
type LatestReleaseOptions struct {
	// Timeout bounds the total HTTP time for the lookup. Zero uses the default.
	Timeout time.Duration
	// MaxPages bounds how many GitHub release pages are scanned. Zero uses the default.
	MaxPages int
}

// LatestStudioctlVersion resolves the newest available studioctl release version
// from GitHub, returning it without the "studioctl/" prefix (for example
// "v0.1.0-preview.15"). Unlike ResolveUpdateVersion it accepts tuning options so
// lightweight callers such as the passive update notifier can keep the lookup
// fast (fewer pages, a shorter timeout) instead of the full self-update scan.
func (s *Service) LatestStudioctlVersion(ctx context.Context, opts LatestReleaseOptions) (string, error) {
	downloads := newHTTPDownloader(s.cfg.Version)
	if opts.Timeout > 0 {
		downloads.client.Timeout = opts.Timeout
	}
	if opts.MaxPages > 0 {
		downloads.maxPages = opts.MaxPages
	}

	version, err := downloads.resolveLatestStudioctlVersion(ctx, defaultUpdateRepo)
	if err != nil {
		return "", err
	}
	return strings.TrimPrefix(version, "studioctl/"), nil
}

// ResolveUpdateBundle downloads an update bundle and returns the current install target.
func (s *Service) ResolveUpdateBundle(
	ctx context.Context,
	opts UpdateOptions,
) (ResolvedBundle, error) {
	execPath, err := currentExecutablePath()
	if err != nil {
		return ResolvedBundle{}, fmt.Errorf("resolve current executable path: %w", err)
	}

	downloads := newHTTPDownloader(s.cfg.Version)
	resolved, err := downloads.resolveUpdateOptions(ctx, opts, execPath)
	if err != nil {
		return ResolvedBundle{}, err
	}

	tmpBinaryPath, cleanup, err := downloads.downloadUpdateBinary(ctx, resolved)
	if err != nil {
		if cleanup != nil {
			err = errors.Join(err, cleanup())
		}
		return ResolvedBundle{}, err
	}

	if !resolved.skipCheck {
		if verifyErr := downloads.verifyAssetChecksum(
			ctx,
			resolved.checksums,
			resolved.asset,
			tmpBinaryPath,
		); verifyErr != nil {
			if cleanup != nil {
				verifyErr = errors.Join(verifyErr, cleanup())
			}
			return ResolvedBundle{}, verifyErr
		}
	}

	return ResolvedBundle{
		Cleanup: cleanup,
		Bundle: Bundle{
			Version:              strings.TrimPrefix(resolved.version, "studioctl/"),
			BinaryPath:           tmpBinaryPath,
			ResourcesArchivePath: "",
			installPath:          resolved.targetPath,
		},
	}, nil
}

func (d httpDownloader) resolveUpdateOptions(
	ctx context.Context,
	opts UpdateOptions,
	execPath string,
) (resolvedUpdate, error) {
	version, err := normalizeReleaseVersion(opts.Version)
	if err != nil {
		return resolvedUpdate{}, err
	}
	if version == "" {
		version, err = d.resolveLatestStudioctlVersion(ctx, defaultUpdateRepo)
		if err != nil {
			return resolvedUpdate{}, err
		}
	}

	asset, err := defaultAssetName(runtime.GOOS, runtime.GOARCH)
	if err != nil {
		return resolvedUpdate{}, err
	}

	binaryBase, checksums := releaseURLs(defaultUpdateRepo, version)

	return resolvedUpdate{
		asset:      asset,
		binaryBase: binaryBase,
		checksums:  checksums,
		targetPath: execPath,
		version:    version,
		skipCheck:  opts.SkipChecksum,
	}, nil
}

func (d httpDownloader) resolveLatestStudioctlVersion(ctx context.Context, repo string) (string, error) {
	return d.resolveLatestStudioctlVersionFromBase(ctx, repo, githubAPIReposBaseURL)
}

type studioctlTagVersion struct {
	channel releaseChannel
	major   int
	minor   int
	patch   int
	// number is the prerelease number after the channel, such as 2 in rc.2.
	number int
}

func (v studioctlTagVersion) isPrerelease() bool {
	return v.channel != channelStable
}

// channelRank orders the versions of one core: preview.N, then rc.N, then the stable release.
func channelRank(channel releaseChannel) int {
	switch channel {
	case channelPreview:
		return 0
	case channelRC:
		return 1
	case channelStable:
		return 2
	}
	panic(fmt.Sprintf("install: unknown release channel %q", channel))
}

// TODO: Consolidate studioctl tag parsing/comparison with releaser into a shared package to prevent selection drift.
func parseStudioctlTagVersion(tag string) (studioctlTagVersion, bool) {
	var empty studioctlTagVersion
	if !strings.HasPrefix(tag, studioctlTagPrefix) {
		return empty, false
	}

	version := strings.TrimPrefix(tag, studioctlTagPrefix)
	core, prerelease, hasPrerelease := strings.Cut(version, "-")
	major, minor, patch, ok := parseVersionCore(core)
	if !ok {
		return empty, false
	}
	if !hasPrerelease {
		return studioctlTagVersion{channel: channelStable, major: major, minor: minor, patch: patch, number: 0}, true
	}

	name, rawNumber, _ := strings.Cut(prerelease, ".")
	channel := releaseChannel(name)
	if channel != channelPreview && channel != channelRC {
		return empty, false
	}
	number, ok := parseVersionNumber(rawNumber)
	if !ok {
		return empty, false
	}

	return studioctlTagVersion{channel: channel, major: major, minor: minor, patch: patch, number: number}, true
}

func parseVersionCore(version string) (int, int, int, bool) {
	parts := strings.Split(version, ".")
	if len(parts) != versionCorePartCount {
		return 0, 0, 0, false
	}

	major, ok := parseVersionNumber(parts[0])
	if !ok {
		return 0, 0, 0, false
	}
	minor, ok := parseVersionNumber(parts[1])
	if !ok {
		return 0, 0, 0, false
	}
	patch, ok := parseVersionNumber(parts[2])
	if !ok {
		return 0, 0, 0, false
	}

	return major, minor, patch, true
}

func parseVersionNumber(raw string) (int, bool) {
	if raw == "" {
		return 0, false
	}
	for _, ch := range raw {
		if ch < '0' || ch > '9' {
			return 0, false
		}
	}

	value, err := strconv.Atoi(raw)
	if err != nil {
		return 0, false
	}
	return value, true
}

func compareCoreVersion(a, b studioctlTagVersion) int {
	if a.major != b.major {
		return compareInt(a.major, b.major)
	}
	if a.minor != b.minor {
		return compareInt(a.minor, b.minor)
	}
	return compareInt(a.patch, b.patch)
}

func compareVersion(a, b studioctlTagVersion) int {
	if cmp := compareCoreVersion(a, b); cmp != 0 {
		return cmp
	}
	if cmp := compareInt(channelRank(a.channel), channelRank(b.channel)); cmp != 0 {
		return cmp
	}
	return compareInt(a.number, b.number)
}

// IsNewerReleaseVersion reports whether candidate is a strictly newer studioctl
// release than current. Both accept optional "studioctl/" and "v" prefixes (for
// example "0.1.0-preview.0" or "v0.1.0-preview.15"). It returns false when either
// version cannot be parsed, so unknown or development builds never trigger a
// spurious "update available" signal.
func IsNewerReleaseVersion(current, candidate string) bool {
	cur, ok := parseStudioctlTagVersion(toStudioctlTag(current))
	if !ok {
		return false
	}
	cand, ok := parseStudioctlTagVersion(toStudioctlTag(candidate))
	if !ok {
		return false
	}

	return compareVersion(cand, cur) > 0
}

// IsReleaseVersion reports whether version parses as a studioctl release version
// (for example "0.1.0-preview.15" or "studioctl/v0.1.0"). Development or unknown
// builds such as "dev" return false, so callers can skip work that only makes
// sense for a real release.
func IsReleaseVersion(version string) bool {
	_, ok := parseStudioctlTagVersion(toStudioctlTag(version))
	return ok
}

// IsPrereleaseVersion reports whether version parses as a studioctl prerelease,
// such as "1.0.0-rc.1".
func IsPrereleaseVersion(version string) bool {
	parsed, ok := parseStudioctlTagVersion(toStudioctlTag(version))
	return ok && parsed.isPrerelease()
}

// toStudioctlTag normalizes a bare or partially-prefixed version into the
// "studioctl/vX.Y.Z" form expected by parseStudioctlTagVersion.
func toStudioctlTag(version string) string {
	version = strings.TrimSpace(version)
	version = strings.TrimPrefix(version, "studioctl/")
	if !strings.HasPrefix(version, "v") {
		version = "v" + version
	}
	return "studioctl/" + version
}

func compareInt(a, b int) int {
	if a > b {
		return 1
	}
	if a < b {
		return -1
	}
	return 0
}

func (d httpDownloader) resolveLatestStudioctlVersionFromBase(
	ctx context.Context,
	repo,
	baseURL string,
) (string, error) {
	var candidates releaseCandidates

	for page := 1; page <= d.maxPages; page++ {
		releases, err := d.fetchReleasesPage(ctx, repo, baseURL, page)
		if err != nil {
			return "", err
		}
		candidates.include(releases)
		if len(releases) < releasePageSize {
			break
		}
	}

	if tag, ok := candidates.resolveTag(d.version.String()); ok {
		return tag, nil
	}

	return "", fmt.Errorf("%w: repo=%s", errStudioctlReleaseNotFound, repo)
}

type githubRelease struct {
	TagName    string `json:"tag_name"` //nolint:tagliatelle // upstream field name
	Draft      bool   `json:"draft"`
	Prerelease bool   `json:"prerelease"`
}

func (d httpDownloader) fetchReleasesPage(
	ctx context.Context,
	repo,
	baseURL string,
	page int,
) ([]githubRelease, error) {
	releasesURL := fmt.Sprintf(
		"%s/%s/releases?per_page=%d&page=%d",
		baseURL,
		repo,
		releasePageSize,
		page,
	)
	data, err := d.downloadToMemory(ctx, releasesURL)
	if err != nil {
		return nil, err
	}

	var releases []githubRelease
	if err := json.Unmarshal(data, &releases); err != nil {
		return nil, fmt.Errorf("parse release metadata: %w", err)
	}
	return releases, nil
}

type releaseCandidates struct {
	bestStableTag     string
	bestPrereleaseTag string
	bestStable        studioctlTagVersion
	bestPrerelease    studioctlTagVersion
}

func (c *releaseCandidates) include(releases []githubRelease) {
	for _, rel := range releases {
		if rel.Draft {
			continue
		}

		tag, ok := parseStudioctlTagVersion(rel.TagName)
		if !ok {
			continue
		}
		if !tag.isPrerelease() && rel.Prerelease {
			continue
		}

		if tag.isPrerelease() {
			if c.bestPrereleaseTag == "" || compareVersion(tag, c.bestPrerelease) > 0 {
				c.bestPrerelease = tag
				c.bestPrereleaseTag = rel.TagName
			}
			continue
		}

		if c.bestStableTag == "" || compareCoreVersion(tag, c.bestStable) > 0 {
			c.bestStable = tag
			c.bestStableTag = rel.TagName
		}
	}
}

// resolveTag returns the newest stable release, or the newest prerelease when there is no stable release or running
// is a prerelease newer than it: 1.1.0-rc.1 gets 1.1.0-rc.2 rather than 1.0.0.
func (c *releaseCandidates) resolveTag(running string) (string, bool) {
	if c.bestStableTag == "" {
		return c.bestPrereleaseTag, c.bestPrereleaseTag != ""
	}

	aheadOfStable := IsPrereleaseVersion(running) && IsNewerReleaseVersion(c.bestStableTag, running)
	if aheadOfStable && compareVersion(c.bestPrerelease, c.bestStable) > 0 {
		return c.bestPrereleaseTag, true
	}
	return c.bestStableTag, true
}

func (d httpDownloader) downloadUpdateBinary(
	ctx context.Context,
	plan resolvedUpdate,
) (binaryPath string, cleanup func() error, err error) {
	tmpDir, err := os.MkdirTemp("", "studioctl-self-update-*")
	if err != nil {
		return "", nil, fmt.Errorf("create temp dir: %w", err)
	}

	cleanup = func() error {
		if removeErr := os.RemoveAll(tmpDir); removeErr != nil {
			return fmt.Errorf("remove temp dir %q: %w", tmpDir, removeErr)
		}
		return nil
	}

	binaryPath = filepath.Join(tmpDir, "studioctl-download")
	if runtime.GOOS == osutil.OSWindows {
		binaryPath += exeSuffix
	}

	if err := d.downloadToFile(ctx, plan.binaryBase+"/"+plan.asset, binaryPath); err != nil {
		return "", cleanup, err
	}

	if runtime.GOOS != osutil.OSWindows {
		if err := os.Chmod(binaryPath, executablePerm); err != nil {
			return "", cleanup, fmt.Errorf("make downloaded binary executable: %w", err)
		}
	}

	return binaryPath, cleanup, nil
}

// UninstallBinary removes the current executable from disk.
func (s *Service) UninstallBinary() (UninstallResult, error) {
	execPath, err := currentExecutablePath()
	if err != nil {
		return UninstallResult{}, fmt.Errorf("resolve current executable path: %w", err)
	}

	return s.UninstallBinaryAt(execPath)
}

// UninstallBinaryAt removes a studioctl executable from disk.
func (s *Service) UninstallBinaryAt(execPath string) (UninstallResult, error) {
	if runtime.GOOS == osutil.OSWindows {
		// Windows user installs live in a dedicated studioctl directory, so the
		// platform cleanup also removes managed update artifacts and the directory
		// itself when no unmanaged files remain. Other platforms install into
		// shared PATH directories and only remove the studioctl binary.
		return uninstallBinaryAtWindows(execPath)
	}

	if err := os.Remove(execPath); err != nil {
		return UninstallResult{}, fmt.Errorf("remove binary %q: %w", execPath, err)
	}

	return UninstallResult{RemovedPath: execPath, RemovedDir: ""}, nil
}

// RemoveHome removes the studioctl home directory.
func (s *Service) RemoveHome() (string, error) {
	home, err := safeHomeRemovalPath(s.cfg.Home)
	if err != nil {
		return "", err
	}
	if err := os.RemoveAll(home); err != nil {
		return "", fmt.Errorf("remove home directory %q: %w", home, err)
	}
	return home, nil
}

// ValidateHomeRemoval checks whether the studioctl home directory can be removed safely.
func (s *Service) ValidateHomeRemoval() error {
	_, err := safeHomeRemovalPath(s.cfg.Home)
	return err
}

func safeHomeRemovalPath(home string) (string, error) {
	if strings.TrimSpace(home) == "" {
		return "", fmt.Errorf("%w: empty path", errUnsafeHomeRemoval)
	}

	absHome, err := filepath.Abs(home)
	if err != nil {
		return "", fmt.Errorf("resolve home directory: %w", err)
	}
	cleanHome := filepath.Clean(absHome)
	if isPathRoot(cleanHome) {
		return "", fmt.Errorf("%w: %s", errUnsafeHomeRemoval, cleanHome)
	}

	userHome, err := os.UserHomeDir()
	if err != nil {
		return "", fmt.Errorf("%w: resolve user home directory: %w", errUnsafeHomeRemoval, err)
	}
	if samePath(cleanHome, userHome) {
		return "", fmt.Errorf("%w: %s", errUnsafeHomeRemoval, cleanHome)
	}
	userConfigDir, err := os.UserConfigDir()
	if err != nil {
		return "", fmt.Errorf("%w: resolve user config directory: %w", errUnsafeHomeRemoval, err)
	}
	if samePath(cleanHome, userConfigDir) {
		return "", fmt.Errorf("%w: %s", errUnsafeHomeRemoval, cleanHome)
	}
	cwd, err := os.Getwd()
	if err != nil {
		return "", fmt.Errorf("%w: resolve current directory: %w", errUnsafeHomeRemoval, err)
	}
	if pathContains(cleanHome, cwd) {
		return "", fmt.Errorf("%w: %s contains current directory %s", errUnsafeHomeRemoval, cleanHome, cwd)
	}

	return cleanHome, nil
}

func isPathRoot(path string) bool {
	volume := filepath.VolumeName(path)
	root := volume + string(os.PathSeparator)
	return path == root
}

func samePath(left, right string) bool {
	left = filepath.Clean(left)
	right = filepath.Clean(right)
	if runtime.GOOS == osutil.OSWindows {
		return strings.EqualFold(left, right)
	}
	return left == right
}

func pathContains(parent, child string) bool {
	parent = filepath.Clean(parent)
	child = filepath.Clean(child)
	if samePath(parent, child) {
		return true
	}
	rel, err := filepath.Rel(parent, child)
	if err != nil {
		return false
	}
	return rel != ".." && !strings.HasPrefix(rel, ".."+string(os.PathSeparator))
}

func currentExecutablePath() (string, error) {
	execPath, err := os.Executable()
	if err != nil {
		return "", fmt.Errorf("get executable path: %w", err)
	}

	resolvedPath, err := filepath.EvalSymlinks(execPath)
	if err != nil {
		return "", fmt.Errorf("resolve executable symlinks: %w", err)
	}

	return resolvedPath, nil
}

func normalizeReleaseVersion(raw string) (string, error) {
	version := strings.TrimSpace(raw)
	if version == "" {
		return "", nil
	}

	if strings.EqualFold(version, "latest") {
		return "", fmt.Errorf("%w: expected vX.Y.Z or studioctl/vX.Y.Z", errInvalidReleaseVersion)
	}

	version = strings.TrimPrefix(version, "studioctl/")
	if !strings.HasPrefix(version, "v") {
		return "", fmt.Errorf("%w: expected vX.Y.Z or studioctl/vX.Y.Z", errInvalidReleaseVersion)
	}
	return "studioctl/" + version, nil
}

func defaultAssetName(goos, goarch string) (string, error) {
	return assetNameWithBase("studioctl", goos, goarch)
}

func assetNameWithBase(baseName, goos, goarch string) (string, error) {
	asset, err := baseAssetName(baseName, goos, goarch)
	if err != nil {
		return "", err
	}
	if goos == osutil.OSWindows {
		asset += exeSuffix
	}
	return asset, nil
}

func baseAssetName(baseName, goos, goarch string) (string, error) {
	var osPart string
	switch goos {
	case osutil.OSLinux:
		osPart = osutil.OSLinux
	case osutil.OSDarwin:
		osPart = osutil.OSDarwin
	case osutil.OSWindows:
		osPart = osutil.OSWindows
	default:
		return "", fmt.Errorf("%w: %s", errUnsupportedPlatform, goos)
	}

	var archPart string
	switch goarch {
	case "amd64":
		archPart = "amd64"
	case "arm64":
		archPart = "arm64"
	default:
		return "", fmt.Errorf("%w: %s", errUnsupportedArchitecture, goarch)
	}

	return baseName + "-" + osPart + "-" + archPart, nil
}

func releaseURLs(repo, version string) (binaryBaseURL, checksumsURL string) {
	base := "https://github.com/" + repo + "/releases/download/" + version
	return base, base + "/" + checksumAssetName
}

func (d httpDownloader) downloadToFile(ctx context.Context, url, path string) (err error) {
	resp, err := d.get(ctx, url)
	if err != nil {
		return err
	}
	defer func() {
		err = errors.Join(err, closeWithError(resp.Body, "close response body", nil))
	}()

	//nolint:gosec // G304: path points to a temp file path under process control.
	file, err := os.OpenFile(path, os.O_CREATE|os.O_TRUNC|os.O_WRONLY, osutil.FilePermDefault)
	if err != nil {
		return fmt.Errorf("create download file %q: %w", path, err)
	}
	defer func() {
		err = errors.Join(err, closeWithError(file, "close download file", nil))
	}()

	if _, err := io.Copy(file, resp.Body); err != nil {
		return fmt.Errorf("write download file %q: %w", path, err)
	}

	return nil
}

func (d httpDownloader) verifyAssetChecksum(
	ctx context.Context,
	checksumsURL,
	asset,
	binaryPath string,
) error {
	checksums, err := d.downloadToMemory(ctx, checksumsURL)
	if err != nil {
		return err
	}

	expected, err := checksumForAsset(checksums, asset)
	if err != nil {
		return err
	}

	actual, err := fileSHA256(binaryPath)
	if err != nil {
		return err
	}

	if expected != actual {
		return fmt.Errorf(
			"%w: expected %s, got %s",
			errChecksumVerificationFailed,
			expected,
			actual,
		)
	}
	return nil
}

func (d httpDownloader) downloadToMemory(ctx context.Context, url string) (data []byte, err error) {
	resp, err := d.get(ctx, url)
	if err != nil {
		return nil, err
	}
	defer func() {
		err = errors.Join(err, closeWithError(resp.Body, "close response body", nil))
	}()

	data, err = io.ReadAll(resp.Body)
	if err != nil {
		return nil, fmt.Errorf("read response body: %w", err)
	}
	return data, nil
}

func (d httpDownloader) get(ctx context.Context, url string) (*http.Response, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
	if err != nil {
		return nil, fmt.Errorf("create request: %w", err)
	}
	httpclient.SetUserAgent(req, d.version)

	resp, err := d.client.Do(req)
	if err != nil {
		return nil, fmt.Errorf("download %q: %w", url, err)
	}

	if resp.StatusCode != http.StatusOK {
		statusErr := fmt.Errorf("%w: GET %s returned %d", errUnexpectedHTTPStatus, url, resp.StatusCode)
		return nil, errors.Join(statusErr, closeWithError(resp.Body, "close response body", nil))
	}

	return resp, nil
}
