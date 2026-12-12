package app

import (
	"os"
	"strings"

	"github.com/mattn/go-runewidth"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

const clearActivity = "\r\033[K"

// UpgradeProgress uses one replaceable terminal line. Logs get one milestone
// per phase, so redirecting the final report never captures cursor movement.
type UpgradeProgress struct {
	out   *ui.Output
	phase string
	live  bool
}

// NewUpgradeProgress selects interactive or log mode for this run.
func NewUpgradeProgress(out *ui.Output) UpgradeProgress {
	return UpgradeProgress{
		out:   out,
		phase: "",
		live:  out.IsTerminal() && ui.Colors() && !config.IsCI() && os.Getenv("TERM") != "dumb",
	}
}

// Update displays the latest phase and activity.
func (p *UpgradeProgress) Update(event studioctlserver.UpgradeProgress) {
	if p.live {
		width, _, ok := p.out.TerminalSize()
		if ok {
			line := runewidth.Truncate(event.Phase+"  "+event.Activity, max(0, width-1), "…")
			phase, activity, found := strings.Cut(line, "  ")
			if found {
				line = p.out.Styled(phase, ui.CellStyleInfo) + "  " + activity
			}
			p.out.Print(clearActivity + line)
			return
		}
	}
	if event.Phase != p.phase {
		p.phase = event.Phase
		p.out.Diagnostic(event.Phase+"  "+event.Activity, ui.CellStyleDefault)
	}
}

// Finish clears the transient line before printing the result.
func (p *UpgradeProgress) Finish() {
	if p.live {
		p.out.Print(clearActivity)
	}
}
