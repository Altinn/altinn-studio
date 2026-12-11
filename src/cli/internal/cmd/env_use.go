package cmd

import (
	"context"
	"errors"
	"fmt"
	"os"

	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

var (
	errEnvironmentInUse = envlease.ErrInUse
	errCallerExited     = errors.New("the process that ran env use has exited")
)

func (c *EnvCommand) envUseUsage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s env use", osutil.CurrentBin()),
		"",
		"Mark the environment as in use until the process that ran env use exits, such as",
		"a test run or a terminal. Meanwhile env down, env reset and an env up that would",
		"change running containers refuse when other processes run them.",
	)
}

func (c *EnvCommand) runUse(ctx context.Context, args []string) error {
	if len(args) > 0 {
		if args[0] == "-h" || args[0] == flagHelp {
			c.out.Print(c.envUseUsage())
			return nil
		}
		return fmt.Errorf("%w: %s", ErrInvalidFlagValue, args[0])
	}

	dir, err := os.Getwd()
	if err != nil {
		return fmt.Errorf("get working directory: %w", err)
	}
	caller := os.Getppid()
	store := envlease.NewStore(c.cfg)
	lock, err := store.Lock(ctx)
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	defer closeLock(c.out, lock)
	if os.Getppid() != caller {
		return fmt.Errorf("%w: process %d exited before it could be marked", errCallerExited, caller)
	}
	lease, err := store.Take(caller, dir)
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	c.out.Printlnf("The environment is in use until process %d exits.", lease.PID)
	return nil
}

// refuseIfInUse fails when processes other than this one and its parent use the environment, unless force is set.
// Hold the environment lock while calling it and while changing the environment.
func (c *EnvCommand) refuseIfInUse(subcommand string, force bool) error {
	if force {
		return nil
	}
	if err := envlease.NewStore(c.cfg).Refuse("env "+subcommand, os.Getpid(), os.Getppid()); err != nil {
		return fmt.Errorf("%w", err)
	}
	return nil
}

// stopUnlessInUse stops a foreground environment that was interrupted, unless other processes use it.
func (c *EnvCommand) stopUnlessInUse(ctx context.Context, stop func(context.Context) error) error {
	lock, err := envlease.NewStore(c.cfg).Lock(ctx)
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	defer closeLock(c.out, lock)
	err = c.refuseIfInUse("down", false)
	if errors.Is(err, errEnvironmentInUse) {
		c.out.Println(err.Error())
		return nil
	}
	if err != nil {
		return err
	}
	return stop(ctx)
}

func closeLock(out *ui.Output, lock *osutil.FileLock) {
	if err := lock.Close(); err != nil {
		out.Verbosef("failed to release environment lock: %v", err)
	}
}
