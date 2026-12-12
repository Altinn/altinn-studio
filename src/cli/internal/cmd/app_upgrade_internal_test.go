package cmd

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"strings"
	"testing"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

type upgradeTestServer struct {
	*fakeStudioctlServerClient

	upgrade func(studioctlserver.AppUpgrade) studioctlserver.AppUpgradeResult
}

func (s *upgradeTestServer) UpgradeApp(
	_ context.Context,
	request studioctlserver.AppUpgrade,
) (studioctlserver.AppUpgradeResult, error) {
	return s.upgrade(request), nil
}

func newUpgradeTestApp(t *testing.T) string {
	t.Helper()
	root := t.TempDir()
	dir := filepath.Join(root, "App", "config")
	if err := os.MkdirAll(dir, osutil.DirPermOwnerOnly); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(
		filepath.Join(dir, "applicationmetadata.json"),
		[]byte("{}"),
		osutil.FilePermDefault,
	); err != nil {
		t.Fatal(err)
	}
	return root
}

func TestUpgradePreviewThenReport(t *testing.T) {
	t.Parallel()
	cfg := testConfig(t)
	root := newUpgradeTestApp(t)
	var stdout, stderr bytes.Buffer
	const id = "0123456789abcdef0123456789abcdef"
	server := &upgradeTestServer{upgrade: func(r studioctlserver.AppUpgrade) studioctlserver.AppUpgradeResult {
		if !r.Preview || r.Kind != "v9" || r.OnProgress == nil {
			t.Fatalf("preview request %+v", r)
		}
		r.OnProgress(studioctlserver.UpgradeProgress{Phase: "Analyze", Activity: "Compiling"})
		return studioctlserver.AppUpgradeResult{
			ExitCode: 3,
			Report: &studioctlserver.UpgradeReport{
				RunID: id, SchemaVersion: 1, Kind: "v9", Mode: "preview", Outcome: "manual",
				Findings: []studioctlserver.UpgradeFinding{
					{
						Topic:    "Process",
						Severity: "manual",
						Title:    "Update handlers",
						Guidance: "Register the new handlers",
						Evidence: []studioctlserver.UpgradeEvidence{{Path: "App/Program.cs", Line: 42}},
					},
					{Topic: "C#", Severity: "info", Title: "Clean imports"},
				},
			},
		}
	}}
	command := AppCommand{
		cfg:     cfg,
		service: appsvc.NewService(cfg),
		out:     ui.NewOutput(&stdout, &stderr, false),
		server:  studioctlServerAccess{client: server},
	}
	if err := command.Run(t.Context(), []string{"upgrade", "--dry-run", "-p", root}); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(stderr.String(), "Compiling") || strings.Contains(stdout.String(), "Compiling") ||
		!strings.Contains(stdout.String(), "Checkout unchanged") {
		t.Fatalf("out %q, err %q", stdout.String(), stderr.String())
	}
	// No server exists when the developer returns to the report.
	command.server = studioctlServerAccess{}
	stdout.Reset()
	if err := command.Run(t.Context(), []string{"upgrade", "report", "process", "--run", id, "-p", root}); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(stdout.String(), "App/Program.cs:42") || strings.Contains(stdout.String(), "Clean imports") {
		t.Fatal(stdout.String())
	}
	stdout.Reset()
	if err := command.Run(t.Context(), []string{"upgrade", "report", "--json", "-p", root}); err != nil {
		t.Fatal(err)
	}
	var report studioctlserver.UpgradeReport
	if err := json.Unmarshal(stdout.Bytes(), &report); err != nil || report.RunID != id || len(report.Findings) != 2 {
		t.Fatalf("report %v, error %v", report, err)
	}
	if err := command.Run(t.Context(), []string{"upgrade", "report", "missing", "-p", root}); err == nil {
		t.Fatal("expected unknown topic")
	}
}

func TestUpgradeJSONPreservesExistingShape(t *testing.T) {
	t.Parallel()
	var stdout, stderr bytes.Buffer
	cfg := testConfig(t)
	command := AppCommand{out: ui.NewOutput(&stdout, &stderr, false), cfg: cfg, service: appsvc.NewService(cfg)}
	result := studioctlserver.AppUpgradeResult{
		Report: &studioctlserver.UpgradeReport{
			RunID:         "0123456789abcdef0123456789abcdef",
			SchemaVersion: 1,
			Kind:          "v9",
			Mode:          "apply",
			Outcome:       "completed",
		},
		Steps: []studioctlserver.AppUpgradeStep{{Name: "Check", Structured: true}},
	}
	if err := command.finishUpgrade(appUpgradeFlags{jsonOutput: true}, t.TempDir(), result); err != nil {
		t.Fatal(err)
	}
	const want = `{"message":"","output":"","error":"","steps":[{"name":"Check","messages":null}],"exitCode":0}`
	if got := strings.TrimSpace(stdout.String()); got != want || stderr.Len() != 0 {
		t.Fatalf("unexpected output %q, stderr %q", got, stderr.String())
	}
}

func TestPreviewRejectsOlderUpgrades(t *testing.T) {
	t.Parallel()
	for _, args := range [][]string{{"frontend-v4", "--dry-run"}, {"--dry-run", "backend-v8"}} {
		if _, _, err := (&AppCommand{}).parseAppUpgradeFlags(args); !errors.Is(err, ErrInvalidFlagValue) {
			t.Fatalf("%v: %v", args, err)
		}
	}
}

func TestPreviewJSONIncludesReportAndSteps(t *testing.T) {
	t.Parallel()
	cfg := testConfig(t)
	var stdout, stderr bytes.Buffer
	command := AppCommand{out: ui.NewOutput(&stdout, &stderr, false), cfg: cfg, service: appsvc.NewService(cfg)}
	flags, _, err := command.parseAppUpgradeFlags([]string{"v9", "--dry-run", "--json", "--verbose"})
	if err != nil || !flags.jsonOutput || !flags.verbose || !flags.preview {
		t.Fatalf("flags %+v, err %v", flags, err)
	}
	result := studioctlserver.AppUpgradeResult{
		Report: &studioctlserver.UpgradeReport{
			RunID:         "0123456789abcdef0123456789abcdef",
			SchemaVersion: 1,
			Mode:          "preview",
			Kind:          "v9",
			Outcome:       "completed",
		},
		Steps: []studioctlserver.AppUpgradeStep{{Name: "Check", Structured: true}},
	}
	if err := command.finishUpgrade(flags, t.TempDir(), result); err != nil {
		t.Fatal(err)
	}
	var got studioctlserver.AppUpgradeResult
	if err := json.Unmarshal(
		stdout.Bytes(),
		&got,
	); err != nil || got.Report == nil || got.Report.Mode != "preview" || len(got.Steps) != 1 ||
		!got.Steps[0].Structured {
		t.Fatalf("unexpected preview output %q, err %v", stdout.String(), err)
	}
}

func TestRejectedUpgradePreservesLastReport(t *testing.T) {
	t.Parallel()
	var stdout, stderr bytes.Buffer
	cfg := testConfig(t)
	command := AppCommand{out: ui.NewOutput(&stdout, &stderr, false), cfg: cfg, service: appsvc.NewService(cfg)}
	root := t.TempDir()
	const previousID = "0123456789abcdef0123456789abcdef"
	result := studioctlserver.AppUpgradeResult{
		ExitCode: studioctlserver.AppUpgradeExitError,
		Report: &studioctlserver.UpgradeReport{
			RunID:         previousID,
			SchemaVersion: 1,
			Kind:          "v9",
			Mode:          "apply",
			Outcome:       "failed",
			SourceDigest:  "inspected",
		},
	}
	if err := command.finishUpgrade(appUpgradeFlags{}, root, result); err != nil {
		t.Fatal(err)
	}
	stdout.Reset()
	stderr.Reset()
	result.Report.RunID = "1123456789abcdef0123456789abcdef"
	result.Report.SourceDigest = ""
	result.Error = "The checkout has local changes."
	if err := command.finishUpgrade(appUpgradeFlags{}, root, result); err != nil {
		t.Fatal(err)
	}
	if strings.Contains(stdout.String(), "Details") || !strings.Contains(stderr.String(), result.Error) {
		t.Fatalf("stdout %q, stderr %q", stdout.String(), stderr.String())
	}
	saved, err := command.service.LoadUpgrade(root, "")
	if err != nil || saved.Report.RunID != previousID {
		t.Fatalf("expected previous report, got %+v, err %v", saved, err)
	}
	if _, err := command.service.LoadUpgrade(root, result.Report.RunID); err == nil {
		t.Fatal("rejected request entered history")
	}
}
