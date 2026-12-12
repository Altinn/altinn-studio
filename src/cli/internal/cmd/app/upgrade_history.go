package app

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"maps"
	"os"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
)

const upgradeHistoryLimit = 10

var (
	errTopicMissing      = errors.New("no findings for this topic")
	errReportMissing     = errors.New("no matching saved upgrade report in this checkout")
	errInvalidReport     = errors.New("invalid or unsupported upgrade report")
	errHistoryInsideApp  = errors.New("cannot store upgrade history inside the app")
	errInvalidHistoryDir = errors.New("upgrade history must use a private directory")
)

// SavedUpgrade holds the shareable report. Server output, diagnostics from
// legacy steps, and proposed file contents must never enter the cache.
type SavedUpgrade struct {
	SavedAt              time.Time                      `json:"savedAt"`
	Report               *studioctlserver.UpgradeReport `json:"report"`
	HasLegacyDiagnostics bool                           `json:"hasLegacyDiagnostics"`
}

// A checkout's location distinguishes two independent copies at the same commit.
func (s *Service) historyDir(checkout string) (string, error) {
	root, err := canonicalPath(checkout)
	if err != nil {
		return "", fmt.Errorf("resolve app: %w", err)
	}
	home, err := canonicalPath(s.cfg.Home)
	if err != nil {
		return "", fmt.Errorf("resolve home: %w", err)
	}
	dir := filepath.Join(home, "upgrade-reports", fmt.Sprintf("%x", sha256.Sum256([]byte(root))))
	if rel, relErr := filepath.Rel(root, dir); relErr == nil && filepath.IsLocal(rel) {
		return "", errHistoryInsideApp
	}
	// Do not follow an existing history directory link into the checkout.
	for _, path := range []string{filepath.Dir(dir), dir} {
		info, statErr := os.Lstat(path)
		if errors.Is(statErr, os.ErrNotExist) {
			break
		}
		if statErr != nil || !info.IsDir() {
			return "", errInvalidHistoryDir
		}
	}
	return dir, nil
}

func canonicalPath(path string) (string, error) {
	absolute, err := filepath.Abs(path)
	if err != nil {
		return "", fmt.Errorf("resolve absolute path: %w", err)
	}
	resolved, err := filepath.EvalSymlinks(absolute)
	if err != nil {
		return "", fmt.Errorf("resolve links: %w", err)
	}
	return resolved, nil
}

func validRunID(id string) bool {
	const guidLength = 32
	if len(id) != guidLength {
		return false
	}
	_, err := hex.DecodeString(id)
	return err == nil
}

// StoreUpgrade reports whether the run is available for later inspection.
// A request rejected before inspection (for example, a dirty checkout) must
// leave the last run intact. Keep failures with evidence.
func (s *Service) StoreUpgrade(checkout string, result studioctlserver.AppUpgradeResult) (bool, error) {
	report := result.Report
	if report == nil || (report.Outcome == failedStatus && report.SourceDigest == "" &&
		len(report.Changes) == 0 && len(report.Findings) == 0) {
		return false, nil
	}
	if !report.Valid() || !validRunID(report.RunID) {
		return false, errInvalidReport
	}
	dir, err := s.historyDir(checkout)
	if err != nil {
		return false, err
	}
	if err = os.MkdirAll(dir, osutil.DirPermOwnerOnly); err != nil {
		return false, fmt.Errorf("create report history: %w", err)
	}
	saved := SavedUpgrade{SavedAt: time.Now().UTC(), Report: report, HasLegacyDiagnostics: hasLegacyDiagnostics(result)}
	data, err := json.Marshal(saved)
	if err != nil {
		return false, fmt.Errorf("encode report: %w", err)
	}
	name := fmt.Sprintf("%019d-%s.json", saved.SavedAt.UnixNano(), report.RunID)
	err = osutil.WriteFileAtomic(
		filepath.Join(dir, name),
		data,
		osutil.AtomicWriteOptions{Perm: osutil.FilePermOwnerOnly, OwnerOnly: true},
	)
	if err != nil {
		return false, fmt.Errorf("save report: %w", err)
	}
	return true, pruneUpgradeHistory(dir)
}

func pruneUpgradeHistory(dir string) error {
	files, err := historyFiles(dir)
	if err != nil {
		return err
	}
	for _, file := range files[:max(0, len(files)-upgradeHistoryLimit)] {
		if err := osutil.RemoveIfExists(filepath.Join(dir, file)); err != nil {
			return fmt.Errorf("prune reports: %w", err)
		}
	}
	return nil
}

func historyFiles(dir string) ([]string, error) {
	entries, err := os.ReadDir(dir)
	if errors.Is(err, os.ErrNotExist) {
		return nil, errReportMissing
	}
	if err != nil {
		return nil, fmt.Errorf("list reports: %w", err)
	}
	var files []string
	for _, entry := range entries {
		prefix, tail, ok := strings.Cut(entry.Name(), "-")
		const timestampWidth = 19
		if _, parseErr := strconv.ParseInt(prefix, 10, 64); parseErr != nil || len(prefix) != timestampWidth {
			continue
		}
		if ok && entry.Type().IsRegular() && strings.HasSuffix(tail, ".json") &&
			validRunID(strings.TrimSuffix(tail, ".json")) {
			files = append(files, entry.Name())
		}
	}
	return files, nil
}

// LoadUpgrade returns the latest local result unless the user named a run.
func (s *Service) LoadUpgrade(checkout, runID string) (SavedUpgrade, error) {
	dir, err := s.historyDir(checkout)
	if err != nil {
		return SavedUpgrade{}, err
	}
	files, err := historyFiles(dir)
	if err != nil {
		return SavedUpgrade{}, err
	}
	for _, name := range slices.Backward(files) {
		if runID != "" && !strings.HasSuffix(name, "-"+runID+".json") {
			continue
		}
		//nolint:gosec // Regular file enumerated in the checkout's report directory.
		data, err := os.ReadFile(filepath.Join(dir, name))
		if err != nil {
			return SavedUpgrade{}, fmt.Errorf("read report: %w", err)
		}
		var saved SavedUpgrade
		if err := json.Unmarshal(data, &saved); err != nil {
			return SavedUpgrade{}, fmt.Errorf("read report: %w", err)
		}
		report := saved.Report
		if !report.Valid() || !strings.HasSuffix(name, "-"+report.RunID+".json") {
			return SavedUpgrade{}, errInvalidReport
		}
		return saved, nil
	}
	return SavedUpgrade{}, errReportMissing
}

// ForTopic returns a report with just the requested actions. File counts and
// outcome still describe the entire run. The original report stays intact.
func (s SavedUpgrade) ForTopic(topic string) (SavedUpgrade, error) {
	if topic == "" {
		return s, nil
	}
	report := *s.Report
	report.Findings = nil
	for _, f := range s.Report.Findings {
		if strings.EqualFold(f.Topic, topic) {
			report.Findings = append(report.Findings, f)
		}
	}
	if len(report.Findings) == 0 {
		return SavedUpgrade{}, fmt.Errorf("%w: %s", errTopicMissing, topic)
	}
	s.Report = &report
	return s, nil
}

// Stale checks the expected working copy, including locations that required
// manual work and were never edited. A partial application can contain both
// original and new files. The recorded write receipt determines which to use.
func (s SavedUpgrade) Stale(checkout string) bool {
	root, err := os.OpenRoot(checkout)
	if err != nil {
		return true
	}
	expected := make(map[string]string, len(s.Report.Changes)+len(s.Report.EvidenceHashes))
	maps.Copy(expected, s.Report.EvidenceHashes)
	for _, change := range s.Report.Changes {
		hash := change.BeforeHash
		if change.Applied {
			hash = change.AfterHash
		}
		if hash == nil {
			expected[change.Path] = ""
		} else {
			expected[change.Path] = *hash
		}
	}
	stale := false
	for path, hash := range expected {
		if !matchesFile(root, path, hash) {
			stale = true
			break
		}
	}
	return root.Close() != nil || stale
}

func matchesFile(root *os.Root, path, hash string) bool {
	if !filepath.IsLocal(path) {
		return false
	}
	info, err := root.Lstat(path)
	if hash == "" {
		return errors.Is(err, os.ErrNotExist)
	}
	if err != nil || !info.Mode().IsRegular() {
		return false
	}
	file, err := root.Open(path)
	if err != nil {
		return false
	}
	sum := sha256.New()
	_, err = io.Copy(sum, file)
	return file.Close() == nil && err == nil && hex.EncodeToString(sum.Sum(nil)) == hash
}
