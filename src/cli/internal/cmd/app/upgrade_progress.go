package app

import (
	"fmt"
	"slices"
	"strings"
	"unicode"

	"github.com/mattn/go-runewidth"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// UpgradeProgress keeps the running work and the latest finding visible until the
// server returns the full report. Parallel migrations can finish in any order.
type UpgradeProgress struct {
	out    *ui.Output
	latest string
	active []studioctlserver.AppUpgradeProgress
	steps  int
	lines  int
}

// NewUpgradeProgress creates a temporary display for a terminal.
func NewUpgradeProgress(out *ui.Output) *UpgradeProgress {
	return &UpgradeProgress{out: out, latest: "", active: nil, steps: 0, lines: 0}
}

// Update redraws the display when a stage starts or ends.
func (p *UpgradeProgress) Update(event studioctlserver.AppUpgradeProgress) {
	if event.State == "Started" {
		p.active = append(p.active, event)
	} else {
		p.active = slices.DeleteFunc(p.active, func(active studioctlserver.AppUpgradeProgress) bool {
			return active.ID == event.ID
		})
	}
	if event.Step != nil {
		p.steps++
		for _, message := range slices.Backward(event.Step.Messages) {
			if message.Status != studioctlserver.AppUpgradeStatusSkip {
				p.latest = fmt.Sprintf(" %s  %s  %s", message.Status, event.Name, message.Text)
				break
			}
		}
	}

	width, height, ok := p.out.TerminalSize()
	if !ok {
		const fallbackWidth = 80
		width, height = fallbackWidth, 2
	}
	p.out.Print(p.frame(width, height))
}

// Clear removes the transient display before printing a result or an error.
func (p *UpgradeProgress) Clear() {
	if p.lines != 0 {
		p.out.Print(p.erase())
		p.lines = 0
	}
}

const clearProgressLine = "\r\033[K"

func (p *UpgradeProgress) frame(width, height int) string {
	status := "Planning upgrade"
	if len(p.active) != 0 {
		status = p.active[0].Name
		if len(p.active) > 1 {
			status += fmt.Sprintf(" (+%d more)", len(p.active)-1)
		}
	}
	if p.steps != 0 {
		status = fmt.Sprintf("Steps: %d  %s", p.steps, status)
	}
	frame := p.erase() + progressLine(status, width)
	p.lines = 1
	if p.latest != "" && height > 1 {
		frame += osutil.LineBreak + "\r" + progressLine(p.latest, width)
		p.lines++
	}
	return frame
}

// Keep findings, which may include multiline diagnostics, within a single terminal row.
func progressLine(text string, width int) string {
	if width <= 1 {
		return ""
	}
	line := strings.Map(func(r rune) rune {
		if unicode.IsControl(r) {
			return ' '
		}
		return r
	}, text)
	return runewidth.Truncate(line, width-1, "…")
}

func (p *UpgradeProgress) erase() string {
	switch p.lines {
	case 0:
		return ""
	case 1:
		return clearProgressLine
	default:
		return clearProgressLine + "\033[A" + clearProgressLine
	}
}
