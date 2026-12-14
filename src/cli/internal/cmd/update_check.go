package cmd

import (
	"context"
	"fmt"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/ui"
	"altinn.studio/studioctl/internal/updatecheck"
)

// RefreshUpdateCheckCommand is the hidden command that records the newest studioctl release. A command whose
// cached result is stale starts it in the background, so that no command waits for the lookup.
type RefreshUpdateCheckCommand struct {
	checker *updatecheck.Checker
}

// NewRefreshUpdateCheckCommand creates the hidden update-check refresh command.
func NewRefreshUpdateCheckCommand(cfg *config.Config, out *ui.Output) *RefreshUpdateCheckCommand {
	return &RefreshUpdateCheckCommand{checker: updatecheck.New(cfg, out)}
}

// Name returns the command name.
func (c *RefreshUpdateCheckCommand) Name() string { return updatecheck.RefreshCommand }

// Synopsis returns a short description.
func (c *RefreshUpdateCheckCommand) Synopsis() string { return "Record the newest studioctl release" }

// Usage returns the full help text.
func (c *RefreshUpdateCheckCommand) Usage() string { return "" }

// SkipsUpdateCheck reports that the update check must not follow the refresh it is part of.
func (c *RefreshUpdateCheckCommand) SkipsUpdateCheck([]string) bool { return true }

// Run executes the command.
func (c *RefreshUpdateCheckCommand) Run(ctx context.Context, _ []string) error {
	if err := c.checker.Refresh(ctx); err != nil {
		return fmt.Errorf("refresh update check: %w", err)
	}
	return nil
}
