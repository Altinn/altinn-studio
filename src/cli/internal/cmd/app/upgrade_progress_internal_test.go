package app

import (
	"bytes"
	"io"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func TestUpgradeProgressShowsParallelWorkAndLatestFindingUntilCleared(t *testing.T) {
	t.Parallel()

	var output bytes.Buffer
	progress := NewUpgradeProgress(ui.NewOutput(&output, io.Discard, false))
	progress.Clear()
	if output.Len() != 0 {
		t.Fatalf("clearing an unused display wrote %q", output.String())
	}
	progress.Update(studioctlserver.AppUpgradeProgress{ID: "restore", Name: "Restoring packages", State: "Started"})
	progress.Update(studioctlserver.AppUpgradeProgress{ID: "project", Name: "Project file", State: "Started"})
	if !strings.Contains(output.String(), "Restoring packages (+1 more)") {
		t.Fatalf("parallel work missing from %q", output.String())
	}

	output.Reset()
	progress.Update(studioctlserver.AppUpgradeProgress{
		ID: "project", Name: "Project file", State: "Completed",
		Step: &studioctlserver.AppUpgradeStep{Messages: []studioctlserver.AppUpgradeMessage{
			{Status: studioctlserver.AppUpgradeStatusOK, Text: "Moved to net11.0"},
		}},
	})
	if !strings.Contains(output.String(), "Restoring packages") ||
		!strings.Contains(output.String(), "Moved to net11.0") {
		t.Fatalf("running work or finding missing from %q", output.String())
	}

	output.Reset()
	progress.Update(studioctlserver.AppUpgradeProgress{
		ID: "restore", Name: "Restoring packages", State: "Skipped",
		Step: &studioctlserver.AppUpgradeStep{Messages: []studioctlserver.AppUpgradeMessage{
			{Status: studioctlserver.AppUpgradeStatusSkip, Text: "Nothing to do"},
		}},
	})
	if !strings.Contains(output.String(), "Moved to net11.0") ||
		strings.Contains(output.String(), "Restoring packages") {
		t.Fatalf("unexpected display after skipped step %q", output.String())
	}

	output.Reset()
	progress.Clear()
	if got := output.String(); got != "\r\033[K\033[A\r\033[K" {
		t.Errorf("Clear() wrote %q, want both lines erased", got)
	}
}

func TestUpgradeProgressKeepsDiagnosticsOnOneTerminalRow(t *testing.T) {
	t.Parallel()

	got := progressLine("Ａ\n\t\033[2J\rmore text", 12)
	if ui.DisplayWidth(got) >= 12 || strings.ContainsAny(got, "\r\n\t\033") || !strings.HasPrefix(got, "Ａ") {
		t.Errorf("unexpected diagnostic %q", got)
	}
}
