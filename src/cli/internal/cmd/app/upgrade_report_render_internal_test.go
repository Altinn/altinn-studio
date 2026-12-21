package app

import (
	"bytes"
	"io"
	"slices"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func renderedLines(t *testing.T, steps []studioctlserver.AppUpgradeStep) []string {
	t.Helper()
	t.Setenv("NO_COLOR", "1")

	var stdout bytes.Buffer
	renderUpgradeSteps(ui.NewOutput(&stdout, io.Discard, false), steps)
	rendered := strings.TrimSuffix(stdout.String(), osutil.LineBreak)
	return strings.Split(rendered, osutil.LineBreak)
}

func TestRenderUpgradeStepsRendersStatusLabels(t *testing.T) {
	got := renderedLines(t, []studioctlserver.AppUpgradeStep{
		{
			Name: "Project file",
			Messages: []studioctlserver.AppUpgradeMessage{
				{Text: "Altinn.App packages set to 9.0.1", Status: studioctlserver.AppUpgradeStatusOK},
			},
		},
		{
			Name: "Dockerfile",
			Messages: []studioctlserver.AppUpgradeMessage{
				{Text: "Updated base image", Status: studioctlserver.AppUpgradeStatusOK},
				{Text: "Already targets net10.0", Status: studioctlserver.AppUpgradeStatusSkip},
			},
		},
		{
			Name: "Removed v9 C# APIs",
			Messages: []studioctlserver.AppUpgradeMessage{
				{Text: "Folder operations: 2 renamed", Status: studioctlserver.AppUpgradeStatusInfo},
				{Text: "SqlClient stays pinned at 5.1.0", Status: studioctlserver.AppUpgradeStatusWarn},
				{Text: "Validator.cs:42 implements IInstanceValidator", Status: studioctlserver.AppUpgradeStatusTodo},
			},
		},
		{
			Name: "Data processors",
			Messages: []studioctlserver.AppUpgradeMessage{
				{Text: "Unexpected character at line 12", Status: studioctlserver.AppUpgradeStatusFail},
			},
		},
	})

	// The step name is a column of its own, repeated on every message the step reported, so each line
	// stands on its own and the statuses line up down the left edge.
	want := []string{
		" OK    Project file        Altinn.App packages set to 9.0.1",
		" OK    Dockerfile          Updated base image",
		" SKIP  Dockerfile          Already targets net10.0",
		" INFO  Removed v9 C# APIs  Folder operations: 2 renamed",
		" WARN  Removed v9 C# APIs  SqlClient stays pinned at 5.1.0",
		" TODO  Removed v9 C# APIs  Validator.cs:42 implements IInstanceValidator",
		" FAIL  Data processors     Unexpected character at line 12",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestRenderUpgradeStepsKeepsMultilineTextAligned(t *testing.T) {
	got := renderedLines(t, []studioctlserver.AppUpgradeStep{
		{
			Name: "Project file",
			Messages: []studioctlserver.AppUpgradeMessage{
				{Text: "first line\nsecond line\n", Status: studioctlserver.AppUpgradeStatusTodo},
			},
		},
	})

	// Exception text can be multi-line: the breaks are kept, and continuation lines align under the
	// first, with the label and the step name only on the first row.
	want := []string{
		" TODO  Project file  first line",
		"                     second line",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestRenderUpgradeStepsShowsLocationsUnderActionableMessages(t *testing.T) {
	sites := []studioctlserver.AppUpgradeLocation{
		{Path: "App/Program.cs", Line: 12, Symbol: "Configure"},
		{Path: "App/Startup.cs", Line: 7},
		{Path: "App/App.csproj"},
	}
	got := renderedLines(t, []studioctlserver.AppUpgradeStep{{
		Name: "APIs",
		Messages: []studioctlserver.AppUpgradeMessage{
			{Text: "Replace this API. Found at:", Status: studioctlserver.AppUpgradeStatusTodo, Evidence: sites},
			{Text: "Review", Status: studioctlserver.AppUpgradeStatusWarn, Evidence: sites[1:2]},
			{Text: "Failed", Status: studioctlserver.AppUpgradeStatusFail, Evidence: sites[2:]},
			{Text: "Check App/App.csproj", Status: studioctlserver.AppUpgradeStatusWarn, Evidence: sites[2:]},
			{Text: "Staged", Status: studioctlserver.AppUpgradeStatusOK, Evidence: sites},
		},
	}})
	want := []string{
		" TODO  APIs  Replace this API. Found at:",
		"               App/Program.cs:12  Configure",
		"               App/Startup.cs:7",
		"               App/App.csproj",
		" WARN  APIs  Review",
		"               App/Startup.cs:7",
		" FAIL  APIs  Failed",
		"               App/App.csproj",
		" WARN  APIs  Check App/App.csproj",
		" OK    APIs  Staged",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestRenderUpgradeStepsSummarizesSkippedSteps(t *testing.T) {
	skip := studioctlserver.AppUpgradeMessage{Text: "No change", Status: studioctlserver.AppUpgradeStatusSkip}
	skipped := studioctlserver.AppUpgradeStep{
		Name:     "Skipped",
		Messages: []studioctlserver.AppUpgradeMessage{skip, skip},
	}
	got := renderedLines(t, []studioctlserver.AppUpgradeStep{skipped})
	if !slices.Equal(got, []string{"1 step had nothing to change"}) {
		t.Errorf("one skipped step: %q", got)
	}
	changed := studioctlserver.AppUpgradeStep{
		Name:     "Project",
		Messages: []studioctlserver.AppUpgradeMessage{{Text: "Updated", Status: studioctlserver.AppUpgradeStatusOK}},
	}
	got = renderedLines(t, []studioctlserver.AppUpgradeStep{skipped, changed, skipped})
	want := []string{" OK    Project  Updated", "2 steps had nothing to change"}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestManualUpgradeShowsTheServerVerdict(t *testing.T) {
	var output bytes.Buffer
	result := studioctlserver.AppUpgradeResult{
		ExitCode: studioctlserver.AppUpgradeExitManualRequired,
		Message:  "Finish the work and run 'studioctl app upgrade v9' again.",
	}
	PrintUpgradeResult(ui.NewOutput(&output, &output, false), result, false)
	if !strings.Contains(output.String(), result.Message) {
		t.Errorf("missing verdict in %q", output.String())
	}
}

func TestUpgradeReportPutsBlockersBeforeFilesAndKeepsDetailsOptIn(t *testing.T) {
	t.Setenv("NO_COLOR", "1")
	result := studioctlserver.AppUpgradeResult{
		ExitCode: studioctlserver.AppUpgradeExitManualRequired,
		Steps: []studioctlserver.AppUpgradeStep{
			{
				Name: "Project file",
				Messages: []studioctlserver.AppUpgradeMessage{
					{Text: "Individual edit", Status: studioctlserver.AppUpgradeStatusOK},
				},
			},
		},
		Report: &studioctlserver.AppUpgradeReport{
			Kind: "v9", Outcome: "Manual", SourceVersion: "8.0.0", TargetVersion: "9.0.0",
			Retry: true, BlockedBy: []string{"layout"}, Staged: true,
			Findings: []studioctlserver.AppUpgradeFinding{
				{Kind: "Warning", Message: "Check the policy"},
				{Kind: "Manual", StepID: "layout", Message: "Fix the layout",
					Evidence: []studioctlserver.AppUpgradeLocation{{Path: "layout.json", Line: 42}}},
			},
			Changes: []studioctlserver.AppUpgradeChange{{
				Path: "App/App.csproj", Operation: "Replace", Applied: true, Steps: []string{"Packages", "net11.0"},
			}},
		},
	}
	var output bytes.Buffer
	out := ui.NewOutput(&output, io.Discard, false)
	PrintUpgradeResult(out, result, false)
	got := output.String()
	for _, want := range []string{
		"Upgrade blocked", "8.0.0 → 9.0.0", "1 file staged", "Blocking issues", "Fix the layout",
		"layout.json:42", "Check the policy", "App/App.csproj  Packages, net11.0",
		"git diff --cached", "studioctl app upgrade v9",
	} {
		if !strings.Contains(got, want) {
			t.Errorf("missing %q in %q", want, got)
		}
	}
	if strings.Index(got, "Fix the layout") > strings.Index(got, "Check the policy") ||
		strings.Index(got, "Check the policy") > strings.Index(got, "App/App.csproj") ||
		strings.Count(got, "App/App.csproj") != 1 || strings.Contains(got, "Individual edit") {
		t.Errorf("unexpected report order or duplication in %q", got)
	}
	output.Reset()
	PrintUpgradeResult(out, result, true)
	if !strings.Contains(output.String(), "Individual edit") {
		t.Errorf("missing migration details in %q", output.String())
	}
}

func TestUpgradeFindingKeepsDifferentSymbolsOnTheSameLine(t *testing.T) {
	var output bytes.Buffer
	renderFinding(ui.NewOutput(&output, io.Discard, false), studioctlserver.AppUpgradeFinding{
		Message: "Replace these calls. Found at:",
		Evidence: []studioctlserver.AppUpgradeLocation{
			{Path: "App/Program.cs", Line: 12, Symbol: "First"},
			{Path: "App/Program.cs", Line: 12, Symbol: "Second"},
			{Path: "App/App.csproj"},
		},
	})
	want := strings.Join([]string{
		"  • Replace these calls. Found at:",
		"    App/Program.cs:12  First",
		"    App/Program.cs:12  Second",
		"    App/App.csproj",
		"",
	}, osutil.LineBreak)
	if got := output.String(); got != want {
		t.Errorf("finding = %q, want %q", got, want)
	}
}

func TestUpgradeSummaryDistinguishesPlannedAndAppliedFiles(t *testing.T) {
	t.Parallel()
	report := &studioctlserver.AppUpgradeReport{
		Outcome: "Completed", Kind: "frontend-v4", DryRun: true, SourceVersion: "3", TargetVersion: "4",
		Changes: []studioctlserver.AppUpgradeChange{{Path: "a", Operation: "Create"}, {Path: "b", Operation: "Delete"}},
	}
	var output bytes.Buffer
	out := ui.NewOutput(&output, io.Discard, false)
	renderUpgradeReport(out, report, false)
	if got := output.String(); !strings.Contains(got, "App frontend 3 → 4") ||
		!strings.Contains(got, "2 files planned") || !strings.Contains(got, "No files changed") ||
		strings.Contains(got, "staged") || strings.Contains(got, "\x1b") {
		t.Errorf("unexpected preview %q", got)
	}
	output.Reset()
	report.Outcome = "Failed"
	report.DryRun = false
	report.Changes[0].Applied = true
	renderUpgradeReport(out, report, false)
	if got := output.String(); !strings.Contains(got, "1 of 2 files changed") ||
		!strings.Contains(got, "planned D  b") || strings.Contains(got, "git diff --cached") {
		t.Errorf("unexpected partial result %q", got)
	}
}
