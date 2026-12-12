package app

import (
	"bytes"
	"crypto/sha256"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"testing"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
)

func TestUpgradeHistoryIsBoundedAndLocal(t *testing.T) {
	t.Parallel()
	service := NewService(&config.Config{Home: t.TempDir()})
	checkout := t.TempDir()
	id := func(n int) string { return fmt.Sprintf("%032x", n) }
	for i := range upgradeHistoryLimit + 1 {
		result := studioctlserver.AppUpgradeResult{
			Report: &studioctlserver.UpgradeReport{SchemaVersion: 1, RunID: id(i)},
			Output: "private log",
			Error:  "private error",
			Steps: []studioctlserver.AppUpgradeStep{
				{Messages: []studioctlserver.AppUpgradeMessage{{Status: "TODO", Text: "private value"}}},
			},
		}
		if err := service.StoreUpgrade(checkout, result); err != nil {
			t.Fatal(err)
		}
	}
	latest, err := service.LoadUpgrade(checkout, "")
	if err != nil || latest.Report.RunID != id(upgradeHistoryLimit) || !latest.HasLegacyDiagnostics {
		t.Fatalf("latest %+v: %v", latest, err)
	}
	older, err := service.LoadUpgrade(checkout, id(1))
	if err != nil || older.Report.RunID != id(1) {
		t.Fatalf("older %+v: %v", older, err)
	}
	if _, err := service.LoadUpgrade(checkout, id(0)); !errors.Is(err, errReportMissing) {
		t.Fatalf("pruned: %v", err)
	}
	if _, err := service.LoadUpgrade(t.TempDir(), ""); !errors.Is(err, errReportMissing) {
		t.Fatalf("other checkout: %v", err)
	}
	checkHistoryContents(t, service, checkout)
}

func checkHistoryContents(t *testing.T, service *Service, checkout string) {
	t.Helper()
	dir, err := service.historyDir(checkout)
	if err != nil {
		t.Fatal(err)
	}
	files, err := historyFiles(dir)
	if err != nil || len(files) != upgradeHistoryLimit {
		t.Fatalf("files %v: %v", files, err)
	}
	path := filepath.Join(dir, files[0])
	data, err := os.ReadFile(path)
	if err != nil || bytes.Contains(data, []byte("private")) {
		t.Fatalf("legacy diagnostics cached: %v", err)
	}
	info, err := os.Stat(path)
	if err != nil || (runtime.GOOS != "windows" && info.Mode().Perm() != osutil.FilePermOwnerOnly) {
		t.Fatalf("file info %v, err %v", info, err)
	}
}

func TestSavedUpgradeUsesExpectedFileState(t *testing.T) {
	t.Parallel()
	checkout := t.TempDir()
	path := filepath.Join(checkout, "file.cs")
	digest := func(value string) string { return fmt.Sprintf("%x", sha256.Sum256([]byte(value))) }
	report := SavedUpgrade{Report: &studioctlserver.UpgradeReport{Changes: []studioctlserver.UpgradeChange{
		{Path: "file.cs", BeforeHash: digest("before"), AfterHash: digest("after")},
		{Path: "added.cs", AfterHash: digest("added")},
		{Path: "removed.cs", Applied: true, BeforeHash: digest("removed")},
	}}}
	if err := os.WriteFile(path, []byte("before"), osutil.FilePermDefault); err != nil {
		t.Fatal(err)
	}
	if report.Stale(checkout) {
		t.Fatal("preview used candidate bytes")
	}
	report.Report.Changes[0].Applied = true
	if !report.Stale(checkout) {
		t.Fatal("missed a difference after apply")
	}
	if err := os.WriteFile(path, []byte("after"), osutil.FilePermDefault); err != nil {
		t.Fatal(err)
	}
	if report.Stale(checkout) {
		t.Fatal("applied edit used original bytes")
	}
	report.Report.Changes[0].Path = "../file.cs"
	if !report.Stale(checkout) {
		t.Fatal("accepted escaping path")
	}
}

func TestUpgradeHistoryCannotWriteIntoCheckout(t *testing.T) {
	t.Parallel()
	checkout := t.TempDir()
	service := NewService(&config.Config{Home: checkout})
	result := studioctlserver.AppUpgradeResult{
		Report: &studioctlserver.UpgradeReport{SchemaVersion: 1, RunID: "0123456789abcdef0123456789abcdef"},
	}
	if err := service.StoreUpgrade(checkout, result); !errors.Is(err, errHistoryInsideApp) {
		t.Fatalf("home inside app: %v", err)
	}
	home := t.TempDir()
	service = NewService(&config.Config{Home: home})
	if err := os.Symlink(checkout, filepath.Join(home, "upgrade-reports")); err != nil {
		t.Skipf("symlinks unavailable: %v", err)
	}
	if err := service.StoreUpgrade(checkout, result); !errors.Is(err, errInvalidHistoryDir) {
		t.Fatalf("link to checkout: %v", err)
	}
}

func TestSavedUpgradeChecksEvidenceAndPartialReceipt(t *testing.T) {
	t.Parallel()
	checkout := t.TempDir()
	digest := func(value string) string { return fmt.Sprintf("%x", sha256.Sum256([]byte(value))) }
	write := func(path, value string) {
		t.Helper()
		if err := os.WriteFile(filepath.Join(checkout, path), []byte(value), osutil.FilePermOwnerOnly); err != nil {
			t.Fatal(err)
		}
	}
	write("first.cs", "installed")
	write("second.cs", "unmodified")
	write("settings.json", "manual")
	saved := SavedUpgrade{Report: &studioctlserver.UpgradeReport{
		EvidenceHashes: map[string]string{"settings.json": digest("manual"), "first.cs": digest("old")},
		Changes: []studioctlserver.UpgradeChange{
			{Path: "first.cs", BeforeHash: digest("old"), AfterHash: digest("installed"), Applied: true},
			{Path: "second.cs", BeforeHash: digest("unmodified"), AfterHash: digest("planned")},
		},
	}}
	if saved.Stale(checkout) {
		t.Fatal("partial receipt failed to supersede original evidence")
	}
	write("settings.json", "edited by hand")
	if !saved.Stale(checkout) {
		t.Fatal("missing stale warning for an unmodified file cited by a finding")
	}
}
