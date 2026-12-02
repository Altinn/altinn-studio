package cmd

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"strings"
	"time"

	"altinn.studio/studioctl/internal/envlease"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

const (
	envLeasePollInterval = time.Second
	envUseCommandGrace   = 30 * time.Second
)

var errEnvironmentInUse = errors.New("the environment is in use")

func (c *EnvCommand) envUseUsage() string {
	return joinLines(
		fmt.Sprintf("Usage: %s env use [-- command [args...]]", osutil.CurrentBin()),
		"",
		"Mark the environment as in use, so that env down, env reset and an env up that",
		"recreates containers in another terminal wait or refuse instead of pulling it away.",
		"",
		"With a command, the environment is in use until the command exits, and the",
		"command's exit code is returned. Without one, it is in use until the process",
		"that ran env use exits.",
	)
}

func (c *EnvCommand) runUse(ctx context.Context, args []string) error {
	if len(args) > 0 && args[0] != "--" {
		if args[0] == "-h" || args[0] == flagHelp {
			c.out.Print(c.envUseUsage())
			return nil
		}
		return fmt.Errorf("%w: %s; put the command after --", ErrInvalidFlagValue, args[0])
	}
	var command []string
	if len(args) > 1 {
		command = args[1:]
	}

	dir, err := os.Getwd()
	if err != nil {
		return fmt.Errorf("get working directory: %w", err)
	}

	pid := os.Getppid()
	if len(command) > 0 {
		pid = os.Getpid()
	}

	store := envlease.NewStore(c.cfg)
	lock, err := store.Lock(ctx)
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	lease, err := store.Take(pid, dir, strings.Join(command, " "))
	closeLock(c.out, lock)
	if err != nil {
		return fmt.Errorf("%w", err)
	}

	if len(command) == 0 {
		c.out.Printlnf("The environment is in use until process %d exits.", pid)
		return nil
	}

	defer func() {
		if err := store.Release(lease.ID); err != nil {
			c.out.Warningf("%v", err)
		}
	}()
	return runLeasedCommand(ctx, command, lease.ID)
}

func runLeasedCommand(ctx context.Context, command []string, leaseID string) error {
	//nolint:gosec // G204: env use runs the command its user gave it.
	cmd := exec.CommandContext(ctx, command[0], command[1:]...)
	cmd.Stdin = os.Stdin
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	cmd.Env = append(os.Environ(), envlease.EnvVar+"="+leaseID)
	cmd.Cancel = func() error {
		return cmd.Process.Signal(os.Interrupt)
	}
	cmd.WaitDelay = envUseCommandGrace

	err := cmd.Run()
	if exitErr, ok := errors.AsType[*exec.ExitError](err); ok {
		return exitCodeError{code: exitErr.ExitCode()}
	}
	if err != nil {
		return fmt.Errorf("run %s: %w", command[0], err)
	}
	return nil
}

// refuseIfInUse fails when processes other than this one's own use the environment, unless force is set. Hold the
// environment lock while calling it and while changing the environment.
func (c *EnvCommand) refuseIfInUse(subcommand string, force bool) error {
	if force {
		return nil
	}
	leases, err := envlease.NewStore(c.cfg).Active()
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	_, others := envlease.CurrentOwner().Split(leases)
	if len(others) == 0 {
		return nil
	}
	var holders strings.Builder
	for _, lease := range others {
		holders.WriteString("\n  " + envlease.Describe(lease))
	}
	return fmt.Errorf(
		"%w by %s; run '%s env %s --force' to go ahead anyway%s",
		errEnvironmentInUse, processCount(len(others)), osutil.CurrentBin(), subcommand, holders.String(),
	)
}

// envChangeWaiter waits, between attempts, for the processes that use the environment to finish, so that env up
// can recreate it. The caller holds no lock while it waits.
type envChangeWaiter struct {
	store     *envlease.Store
	out       *ui.Output
	owner     envlease.Owner
	waiting   []string
	announced bool
}

func newEnvChangeWaiter(c *EnvCommand, out *ui.Output) *envChangeWaiter {
	return &envChangeWaiter{
		store:     envlease.NewStore(c.cfg),
		out:       out,
		owner:     envlease.CurrentOwner(),
		waiting:   nil,
		announced: false,
	}
}

// blocked reports whether others use the environment, and if so marks this process as waiting. Hold the environment
// lock while calling it.
func (w *envChangeWaiter) blocked() (bool, error) {
	leases, err := w.store.Active()
	if err != nil {
		return false, fmt.Errorf("%w", err)
	}
	blockers := w.owner.Blockers(leases)
	if len(blockers) == 0 {
		return false, w.done()
	}
	if !w.announced {
		w.out.Printlnf("Waiting for %s using the environment to finish:", processCount(len(blockers)))
		for _, lease := range blockers {
			w.out.Println("  " + envlease.Describe(lease))
		}
		w.announced = true
	}
	own, _ := w.owner.Split(leases)
	w.waiting = envlease.IDs(own)
	if err := w.store.SetWaiting(w.waiting, true); err != nil {
		return true, fmt.Errorf("%w", err)
	}
	return true, nil
}

func (w *envChangeWaiter) pause(ctx context.Context) error {
	timer := time.NewTimer(envLeasePollInterval)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return errors.Join(ctx.Err(), w.done())
	case <-timer.C:
		return nil
	}
}

func (w *envChangeWaiter) done() error {
	if len(w.waiting) == 0 {
		return nil
	}
	err := w.store.SetWaiting(w.waiting, false)
	w.waiting = nil
	if err != nil {
		return fmt.Errorf("%w", err)
	}
	return nil
}

func processCount(n int) string {
	if n == 1 {
		return "1 other process"
	}
	return fmt.Sprintf("%d other processes", n)
}

func closeLock(out *ui.Output, lock *osutil.FileLock) {
	if err := lock.Close(); err != nil {
		out.Verbosef("failed to release environment lock: %v", err)
	}
}

func renderEnvLeases(out *ui.Output, leases []envlease.Lease) {
	if len(leases) == 0 {
		return
	}
	out.Println("")
	out.Println("In use by:")
	for _, lease := range leases {
		out.Println("  " + envlease.Describe(lease))
	}
}
