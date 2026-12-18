package app

import (
	"fmt"
	"strings"
	"time"

	"github.com/mattn/go-runewidth"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// UpgradeProgress displays concurrent phases until the final report is ready.
type UpgradeProgress struct {
	out    *ui.Output
	events chan studioctlserver.AppUpgradeProgress
	done   chan struct{}
}

// NewUpgradeProgress creates a temporary display for a terminal.
func NewUpgradeProgress(out *ui.Output) *UpgradeProgress {
	return &UpgradeProgress{out: out, events: nil, done: nil}
}

// Update receives events in stream order. Rendering on a timer keeps the clock
// moving during package restore and coalesces bursts of short migrations.
func (p *UpgradeProgress) Update(event studioctlserver.AppUpgradeProgress) {
	if p.events == nil {
		p.events = make(chan studioctlserver.AppUpgradeProgress)
		p.done = make(chan struct{})
		go p.run()
	}
	p.events <- event
}

// Clear stops the clock and removes the display before printing a result or an error.
func (p *UpgradeProgress) Clear() {
	if p.events != nil {
		close(p.events)
		<-p.done
		p.events = nil
	}
}

func (p *UpgradeProgress) run() {
	defer close(p.done)
	const refresh = 100 * time.Millisecond
	ticker := time.NewTicker(refresh)
	defer ticker.Stop()

	phases := make(upgradePhases)
	lines := 0
	for {
		select {
		case event, ok := <-p.events:
			if !ok {
				p.out.Print(eraseProgress(lines))
				return
			}
			phases.update(event, time.Now())
		case <-ticker.C:
			width, height, ok := p.out.TerminalSize()
			if !ok {
				const fallbackWidth = 80
				width, height = fallbackWidth, len(phases)
			}
			rows := phases.rows(width, height, time.Now())
			p.out.Print(eraseProgress(lines) + strings.Join(rows, osutil.LineBreak+"\r"))
			lines = len(rows)
		}
	}
}

const (
	checkApp        = "Check app"
	analyzeCode     = "Analyze C#"
	resolvePackages = "Resolve packages"
	planChanges     = "Plan changes"
	verifyUpgrade   = "Verify upgrade"
	applyChanges    = "Apply changes"
	stageChanges    = "Stage changes"
)

type upgradePhase struct {
	start, end time.Time
	finished   int
	failed     bool
	manual     bool
}

type upgradePhases map[string]upgradePhase

func upgradePhaseName(id string) string {
	switch id {
	case "service.wait", "checkout.check", "app.read":
		return checkApp
	case "csharp.analysis":
		return analyzeCode
	case "project.packages":
		return resolvePackages
	case "upgrade.verify", "project.lockFiles":
		return verifyUpgrade
	case "workspace.apply":
		return applyChanges
	case "git.staging":
		return stageChanges
	default:
		return planChanges
	}
}

func (phases upgradePhases) update(event studioctlserver.AppUpgradeProgress, now time.Time) {
	if event.ID == "upgrade.blocked" {
		return // A summary of other migrations.
	}
	name := upgradePhaseName(event.ID)
	phase := phases[name]
	if phase.start.IsZero() {
		if event.State == "Skipped" {
			return // The server omitted this phase, e.g. staging with --allow-dirty.
		}
		phase.start = now
	}

	// Migrations can wait on each other and on analysis. Verification starts
	// after all of them have finished.
	if event.State == "Started" {
		phase.end = time.Time{}
		if plan, ok := phases[planChanges]; ok && event.ID == "upgrade.verify" {
			plan.end = now
			phases[planChanges] = plan
		}
	} else {
		phase.finished++
		phase.failed = phase.failed || event.State == "Failed" || event.State == "Cancelled"
		phase.manual = phase.manual || event.State == "Manual" || event.State == "Blocked"
		// Preflight also belongs to Check app, between checkout and app.read.
		if name != planChanges && (name != checkApp || event.ID == "app.read") {
			phase.end = now
		}
	}
	phases[name] = phase
}

func (phases upgradePhases) rows(width, height int, now time.Time) []string {
	order := []string{checkApp, analyzeCode, resolvePackages, planChanges, verifyUpgrade, applyChanges, stageChanges}
	var rows []string
	omit := len(phases) - height
	for _, name := range order {
		phase, ok := phases[name]
		if !ok {
			continue
		}
		if omit > 0 && !phase.end.IsZero() {
			omit--
			continue
		}
		rows = append(rows, phase.row(name, width, now))
		if len(rows) == height {
			break
		}
	}
	return rows
}

func (phase upgradePhase) row(name string, width int, now time.Time) string {
	end := phase.end
	mark, color := "✓", ui.ColorGreen
	switch {
	case end.IsZero():
		end = now
		mark, color = "…", ui.ColorBlue
	case phase.failed:
		mark, color = "✗", ui.ColorRed
	case phase.manual:
		mark, color = "!", ui.ColorYellow
	}

	if name == checkApp && phase.finished == 0 {
		name = "Wait for service"
	}
	// Leave one spare cell to avoid wrapping the cursor onto the next line.
	prefix := "  " + mark + "  "
	available := width - ui.DisplayWidth(prefix) - 1
	if available <= 0 {
		return ""
	}
	if ui.Colors() {
		prefix = "  " + ui.ColorStyle(color).Render(mark) + "  "
	}
	const timerColumn = 25
	elapsed := fmt.Sprintf("%.1fs", end.Sub(phase.start).Seconds())
	label := name
	if padding := min(timerColumn, available) - len(name) - len(elapsed); padding >= 2 {
		label += strings.Repeat(" ", padding) + elapsed
	}
	if name == planChanges {
		label += fmt.Sprintf("   %d checked", phase.finished)
	}
	return prefix + runewidth.Truncate(label, available, "…")
}

func eraseProgress(lines int) string {
	if lines == 0 {
		return ""
	}
	const clearLine = "\r\033[K"
	return clearLine + strings.Repeat("\033[A"+clearLine, lines-1)
}
