package app

import (
	"bytes"
	"errors"
	"io"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func TestUpgradeCompactGroupsDecisionsAndPreservesManualSteps(t *testing.T) {
	t.Parallel()
	result := studioctlserver.AppUpgradeResult{
		Report: &studioctlserver.UpgradeReport{
			Kind: "v9", Mode: "apply", Outcome: "manual",
			Findings: []studioctlserver.UpgradeFinding{
				{Topic: "C#", Severity: "info", Title: "Removed 99 redundant imports"},
				{
					Topic:    "Process",
					Severity: "manual",
					Title:    "Change handlers",
					Guidance: "Register replacement",
					Evidence: []studioctlserver.UpgradeEvidence{{Path: "App/Foo.cs", Line: 2, Symbol: "Handler"}},
				},
				{Topic: "Process", Severity: "manual", Title: "Change tasks"},
				{Topic: "Other", Severity: "manual", Title: "Legacy", Code: "legacy.manual"},
			},
		},
		Steps: []studioctlserver.AppUpgradeStep{
			{
				Name: "Legacy",
				Messages: []studioctlserver.AppUpgradeMessage{
					{Status: "TODO", Text: "Manual work"},
					{Status: "WARN", Text: "Read this"},
				},
			},
			{Name: "Skipped", Messages: []studioctlserver.AppUpgradeMessage{{Status: "SKIP", Text: "Not needed"}}},
		},
	}
	for range 99 {
		result.Steps = append(result.Steps, studioctlserver.AppUpgradeStep{Name: "Redundant imports", Structured: true,
			Messages: []studioctlserver.AppUpgradeMessage{{Status: "OK", Text: "Removed in /long/path"}}})
	}
	var stdout, stderr bytes.Buffer
	out := ui.NewOutput(&stdout, &stderr, false)
	PrintUpgrade(out, result, false, true)
	got := stdout.String()
	for _, text := range []string{"Legacy", "Read this", "Manual work", "Process", "Change tasks", "Change handlers", "1 location", "Removed 99 redundant imports"} {
		if strings.Count(got, text) != 1 {
			t.Fatalf("expected %q once in %s", text, got)
		}
	}
	for _, text := range []string{"App/Foo.cs", "Skipped", "/long/path", "Register replacement", "\x1b"} {
		if strings.Contains(got, text) {
			t.Fatalf("unexpected %q in %s", text, got)
		}
	}
	stdout.Reset()
	PrintUpgrade(out, result, false, false)
	if !strings.Contains(stdout.String(), "App/Foo.cs:2") || strings.Contains(stdout.String(), "app upgrade report") {
		t.Fatalf("lost evidence on cache failure: %s", stdout.String())
	}
	stdout.Reset()
	PrintUpgrade(out, result, true, true)
	if !strings.Contains(stdout.String(), "Register replacement") || !strings.Contains(stdout.String(), "Skipped") {
		t.Fatalf("lost verbose details: %s", stdout.String())
	}
}

func TestUpgradeProgressPipesOneLinePerPhase(t *testing.T) {
	t.Parallel()
	var stdout, stderr bytes.Buffer
	progress := NewUpgradeProgress(ui.NewOutput(&stdout, &stderr, false))
	for _, phase := range []string{"Inspect", "Inspect", "Analyze", "Analyze"} {
		progress.Update(studioctlserver.UpgradeProgress{Phase: phase, Activity: "running"})
	}
	progress.Finish()
	if stdout.Len() != 0 || stderr.String() != "Inspect  running\nAnalyze  running\n" {
		t.Fatalf("stdout %q, stderr %q", stdout.String(), stderr.String())
	}
}

func TestSavedReportLabelsLineNumbersOnce(t *testing.T) {
	t.Parallel()
	var stdout, stderr bytes.Buffer
	out := ui.NewOutput(&stdout, &stderr, false)
	saved := SavedUpgrade{Report: &studioctlserver.UpgradeReport{Findings: []studioctlserver.UpgradeFinding{
		{
			Topic:    "Process",
			Evidence: []studioctlserver.UpgradeEvidence{{Path: "App/A.cs", Line: 1}, {Path: "App/B.cs", Line: 2}},
		},
		{Topic: "Imports", Evidence: []studioctlserver.UpgradeEvidence{{Path: "App/C.cs"}}},
	}}}
	root := t.TempDir()
	saved.Print(out, root, "")
	if strings.Count(stdout.String(), "time of analysis") != 1 {
		t.Fatal(stdout.String())
	}
	stdout.Reset()
	selected, err := saved.ForTopic("Imports")
	if err != nil {
		t.Fatal(err)
	}
	selected.Print(out, root, "Imports")
	if len(saved.Report.Findings) != 2 {
		t.Fatal("topic selection mutated the saved report")
	}
	if strings.Contains(stdout.String(), "time of analysis") {
		t.Fatal(stdout.String())
	}
}

func TestBlockedUpgradeKeepsSupportingGuidanceAndSkipsNoise(t *testing.T) {
	t.Parallel()
	result := studioctlserver.AppUpgradeResult{
		Report: &studioctlserver.UpgradeReport{
			Kind:    "v9",
			Mode:    "apply",
			Outcome: "manual",
			Checks: []studioctlserver.UpgradeCheck{
				{Name: "migration", Status: "blocked", Reason: "No candidate could be applied"},
			},
			Findings: []studioctlserver.UpgradeFinding{
				{Code: "legacy.manual", Severity: "manual", Topic: "Other", Title: "Legacy rules"},
			},
		},
		Steps: []studioctlserver.AppUpgradeStep{
			{Name: "Legacy rules", Messages: []studioctlserver.AppUpgradeMessage{
				{Status: "TODO", Text: "Register both processors"},
				{Status: "INFO", Text: "Use this registration in Program.cs."},
				{Status: "SKIP", Text: "Unrelated skip"},
			}},
		},
	}
	var stdout, stderr bytes.Buffer
	PrintUpgrade(ui.NewOutput(&stdout, &stderr, false), result, false, true)
	for _, text := range []string{"blocked · manual follow-up required", "Legacy rules", "Register both processors", "Use this registration in Program.cs."} {
		if strings.Count(stdout.String(), text) != 1 {
			t.Errorf("expected %q once in %s", text, stdout.String())
		}
	}
	if strings.Contains(stdout.String(), "Unrelated skip") {
		t.Fatal(stdout.String())
	}
}

func TestUpgradePartialApplicationShowsReceiptAndOwners(t *testing.T) {
	t.Parallel()
	var stdout, stderr bytes.Buffer
	result := studioctlserver.AppUpgradeResult{
		Error: "Write conflict",
		Report: &studioctlserver.UpgradeReport{
			Mode: "apply", Kind: "v9", Outcome: "failed",
			Changes: []studioctlserver.UpgradeChange{
				{Path: "App/Program.cs", Applied: true, Owners: []string{"imports", "api"}},
				{Path: "App/Settings.json", Owners: []string{"task settings"}},
			},
		},
	}
	PrintUpgrade(ui.NewOutput(&stdout, &stderr, false), result, true, true)
	for _, text := range []string{"1 of 2 files changed", "0 staged", "App/Program.cs (applied)  imports, api", "App/Settings.json (not applied)  task settings"} {
		if !strings.Contains(stdout.String(), text) {
			t.Errorf("missing %q in %s", text, stdout.String())
		}
	}
	if strings.Contains(stdout.String(), "\x1b") || stderr.String() != "Write conflict\n" {
		t.Fatalf("unexpected pipe output: %q, %q", stdout.String(), stderr.String())
	}
}

func TestBindingDecisionsRenderWithoutServerText(t *testing.T) {
	t.Parallel()
	report := &studioctlserver.UpgradeReport{
		Kind: "v9", Mode: "preview", Outcome: "manual",
		Findings: []studioctlserver.UpgradeFinding{
			{Topic: "metadata", Code: "metadata.conflictingBinding", Severity: "manual", Disposition: "manual",
				Evidence: []studioctlserver.UpgradeEvidence{
					{
						Path: "App/config/applicationmetadata.json",
						Line: 4,
						Binding: &studioctlserver.TaskBindingLocation{
							DataTypeID: "model",
							TaskID:     "Task_1", TaskIDs: []string{"Task_2", "Task_3"},
							DiagnosticID: "ALTINNAPP0604",
						},
					},
				}},
			{Topic: "metadata", Code: "metadata.futureRule", Severity: "manual"},
		},
	}
	var stdout, stderr bytes.Buffer
	out := ui.NewOutput(&stdout, &stderr, false)
	printUpgradeSummary(out, report, compact)
	if got := stdout.String(); !strings.Contains(got, "Resolve conflicting task bindings") ||
		strings.Contains(got, "Task_1") ||
		!strings.Contains(got, "metadata.futureRule") {
		t.Fatalf("compact output %q", got)
	}
	stdout.Reset()
	printUpgradeSummary(out, report, offline)
	for _, want := range []string{"applicationmetadata.json:4", "model", `taskId="Task_1"`, `taskIds=["Task_2", "Task_3"]`, "ALTINNAPP0604", "Keep the intended tasks"} {
		if !strings.Contains(stdout.String(), want) {
			t.Errorf("missing %q in %q", want, stdout.String())
		}
	}
	if report.Findings[0].Title != "" {
		t.Error("rendering modified the structured result")
	}
}

func TestLegacyUpgradeResultIncludesTypedManualActionsWithoutChangingReport(t *testing.T) {
	t.Parallel()
	const rule = "app.dataTypeTaskIds"
	result := studioctlserver.AppUpgradeResult{
		Steps: []studioctlserver.AppUpgradeStep{{Name: "Task bindings", RuleID: rule, Structured: true}},
		Report: &studioctlserver.UpgradeReport{
			Findings: []studioctlserver.UpgradeFinding{{
				Code: "metadata.conflictingBinding", Disposition: "manual", RuleID: rule,
				Evidence: []studioctlserver.UpgradeEvidence{
					{
						Path: "App/config/applicationmetadata.json",
						Line: 3,
						Binding: &studioctlserver.TaskBindingLocation{
							DataTypeID:   "form",
							TaskID:       "Task_1",
							DiagnosticID: "ALTINNAPP0604",
						},
					},
				},
			}},
		},
	}
	legacy := LegacyUpgradeResult(result)
	step := legacy.Steps[0]
	if legacy.Report != nil || step.RuleID != "" || step.Structured || len(step.Messages) != 1 ||
		step.Messages[0].Status != "TODO" {
		t.Fatalf("lost the manual action: %+v", legacy)
	}
	for _, part := range []string{"Resolve conflicting task bindings", "applicationmetadata.json:3", "Task_1", "ALTINNAPP0604"} {
		if !strings.Contains(step.Messages[0].Text, part) {
			t.Fatalf("missing %q in %+v", part, step)
		}
	}
	if len(result.Steps[0].Messages) != 0 || !result.Steps[0].Structured || result.Report == nil {
		t.Fatal("mutated the original upgrade")
	}
}

type interruptedStream struct{ writes int }

func (s *interruptedStream) Write(_ []byte) (int, error) {
	s.writes++
	return 0, io.ErrClosedPipe
}

func TestStreamStopsWritingAfterProgressFailure(t *testing.T) {
	t.Parallel()
	var out interruptedStream
	stream := UpgradeStream{Out: ui.NewOutput(&out, io.Discard, false)}
	stream.Progress(studioctlserver.UpgradeProgress{RunID: "run", Sequence: 1, Phase: "Inspect", Activity: "Metadata"})
	err := stream.Finish(
		&studioctlserver.UpgradeReport{
			Kind:          "v9",
			SchemaVersion: 1,
			Mode:          "preview",
			Outcome:       "completed",
			RunID:         "run",
		},
	)
	if !errors.Is(err, io.ErrClosedPipe) || out.writes != 1 {
		t.Fatalf("writes %d, err %v", out.writes, err)
	}
}
