package app

import (
	"bytes"
	"io"
	"slices"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func renderedLines(t *testing.T, steps []studioctlserver.AppUpgradeStep) []string {
	t.Helper()
	t.Setenv("NO_COLOR", "1")

	var stdout bytes.Buffer
	renderRemainingSteps(ui.NewOutput(&stdout, io.Discard, false), steps, true)
	rendered := strings.TrimSuffix(strings.ReplaceAll(stdout.String(), "\r\n", "\n"), "\n")
	return strings.Split(rendered, "\n")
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

	// Each status has its own line. All the messages for one step share a heading.
	want := []string{
		"", "Project file",
		"  OK    Altinn.App packages set to 9.0.1",
		"", "Dockerfile",
		"  SKIP  Already targets net10.0",
		"", "Removed v9 C# APIs",
		"  INFO  Folder operations: 2 renamed",
		"  WARN  SqlClient stays pinned at 5.1.0",
		"  TODO  Validator.cs:42 implements IInstanceValidator",
		"", "Data processors",
		"  FAIL  Unexpected character at line 12",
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
		"", "Project file",
		"  TODO  first line",
		"        second line",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}
