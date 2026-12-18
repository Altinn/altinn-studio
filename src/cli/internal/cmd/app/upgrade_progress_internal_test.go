package app

import (
	"bytes"
	"io"
	"strconv"
	"strings"
	"testing"
	"testing/synctest"
	"time"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func TestUpgradeProgressCoalescesMigrationsAndTicksDuringRestore(t *testing.T) {
	t.Parallel()
	synctest.Test(t, func(t *testing.T) {
		var output bytes.Buffer
		progress := NewUpgradeProgress(ui.NewOutput(&output, io.Discard, false))
		progress.Clear()
		defer progress.Clear()
		progress.Update(studioctlserver.AppUpgradeProgress{ID: "project.packages", State: "Started"})
		progress.Update(studioctlserver.AppUpgradeProgress{ID: "csharp.analysis", State: "Started"})
		for i := range 90 {
			id := "project." + strconv.Itoa(i)
			progress.Update(studioctlserver.AppUpgradeProgress{ID: id, State: "Started"})
			progress.Update(studioctlserver.AppUpgradeProgress{ID: id, State: "Skipped"})
		}
		time.Sleep(1100 * time.Millisecond)
		synctest.Wait()
		progress.Clear()
		time.Sleep(time.Second)

		got := output.String()
		if !strings.Contains(got, "Analyze C#") || !strings.Contains(got, "Resolve packages") ||
			!strings.Contains(got, "90 checked") || !strings.Contains(got, "1.1s") {
			t.Fatalf("expected concurrent phases, a migration count and an advancing timer, got %q", got)
		}
		if strings.Count(got, "Plan changes") != 11 {
			t.Fatalf("expected one frame per tick, got %q", got)
		}
		if !strings.HasSuffix(got, "\r\033[K"+strings.Repeat("\033[A\r\033[K", 2)) {
			t.Fatalf("expected to erase three lines and stop, got %q", got)
		}
	})
}

func TestUpgradePhasesKeepDurationsAndOmitSkippedPublication(t *testing.T) {
	t.Parallel()
	now := time.Now()
	phases := make(upgradePhases)
	update := func(id, state string) {
		phases.update(studioctlserver.AppUpgradeProgress{ID: id, State: state}, now)
		now = now.Add(time.Second)
	}
	update("checkout.check", "Started")
	update("checkout.check", "Skipped")
	update("app.read", "Started")
	update("app.read", "Completed")
	update("project.framework", "Started")
	update("project.framework", "Manual")
	update("upgrade.blocked", "Started")
	update("upgrade.blocked", "Manual")
	update("upgrade.verify", "Started")
	update("upgrade.verify", "Completed")
	update("workspace.apply", "Skipped")
	update("git.staging", "Skipped")
	rows := phases.rows(80, 24, now)
	if len(rows) != 3 || !strings.Contains(rows[0], "3.0s") ||
		!strings.Contains(rows[1], "!") || !strings.Contains(rows[1], "1 checked") ||
		!strings.Contains(rows[2], "Verify upgrade") || !strings.Contains(rows[2], "1.0s") {
		t.Fatalf("unexpected phases: %q", rows)
	}
}

func TestUpgradePhasesKeepActiveWorkVisibleInSmallTerminal(t *testing.T) {
	t.Parallel()
	now := time.Now()
	phases := make(upgradePhases)
	phases.update(studioctlserver.AppUpgradeProgress{ID: "app.read", State: "Completed"}, now)
	phases.update(studioctlserver.AppUpgradeProgress{ID: "project.packages", State: "Started"}, now)
	phases.update(studioctlserver.AppUpgradeProgress{ID: "project.framework", State: "Started"}, now)
	rows := phases.rows(16, 1, now)
	if len(rows) != 1 || ui.DisplayWidth(rows[0]) >= 16 || !strings.Contains(rows[0], "Resolve") {
		t.Fatalf("unexpected compact view: %q", rows)
	}
}
