package cmd

import (
	"context"
	"errors"
	"fmt"
	"strings"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// runtimeVersionFlagUsage is the help text of --runtime-version, which app run and app env share.
const runtimeVersionFlagUsage = "Give the app this runtime version's setup, without asking Studio's rules"

var (
	// ErrLocalRunRefused is an app whose runtime version is not clear, so that studioctl can't give it a setup.
	ErrLocalRunRefused     = errors.New("studioctl can't tell which setup the app gets")
	errUnknownLocalRunType = errors.New("studioctl-server answered with a setup studioctl doesn't know")
)

// localRunAcceptor asks studioctl-server for the setup of a local run.
type localRunAcceptor interface {
	AcceptLocalRun(ctx context.Context, appRoot string) (studioctlserver.LocalRunAcceptance, error)
}

// resolveLocalSetup is the setup a local run of the app in appRoot gets: the runtime version the developer names with
// --runtime-version, or else the one Studio's rules give the app, as Designer gives it to a release. What would refuse
// a release, but leaves the setup clear, is a warning. ensureServer starts studioctl-server when it is needed.
func resolveLocalSetup(
	ctx context.Context,
	out *ui.Output,
	acceptor localRunAcceptor,
	ensureServer func(context.Context) error,
	appRoot string,
	runtimeVersion int,
) (appsvc.LocalSetup, error) {
	if runtimeVersion != 0 {
		setup := appsvc.RuntimeVersionSetup(runtimeVersion)
		if _, err := setup.Find(); err != nil {
			return appsvc.LocalSetup{}, fmt.Errorf("--runtime-version: %w", err)
		}
		return setup, nil
	}

	if err := ensureServer(ctx); err != nil {
		return appsvc.LocalSetup{}, startStudioctlServerError(err)
	}
	acceptance, err := acceptor.AcceptLocalRun(ctx, appRoot)
	if err != nil {
		return appsvc.LocalSetup{}, fmt.Errorf("decide the app's setup: %w", err)
	}

	var setup appsvc.LocalSetup
	switch acceptance.Setup {
	case studioctlserver.LocalRunOnRuntimeVersion:
		setup = appsvc.RuntimeVersionSetup(acceptance.RuntimeVersion)
		if _, err := setup.Find(); err != nil {
			return appsvc.LocalSetup{}, fmt.Errorf("the app's setup: %w", err)
		}
	case studioctlserver.LocalRunWithoutRuntimeVersion:
		setup = appsvc.V8Setup()
	case studioctlserver.LocalRunRefused:
		return appsvc.LocalSetup{}, fmt.Errorf("%w: %s", ErrLocalRunRefused, describeRefusal(acceptance.Release))
	default:
		return appsvc.LocalSetup{}, fmt.Errorf("%w: %q", errUnknownLocalRunType, acceptance.Setup)
	}

	if acceptance.Release != nil {
		out.Warning("Studio will refuse to release the app as it is. " + describeRefusal(acceptance.Release))
	}
	return setup, nil
}

func describeRefusal(refusal *studioctlserver.ReleaseRefusal) string {
	if refusal == nil {
		return ""
	}
	lines := make([]string, 0, 1+len(refusal.Details))
	lines = append(lines, refusal.Reason)
	for _, detail := range refusal.Details {
		lines = append(lines, "  - "+detail)
	}
	return strings.Join(lines, "\n")
}

// ensureStudioctlServer starts studioctl-server for cfg's environment, unless it runs.
func ensureStudioctlServer(cfg *config.Config) func(context.Context) error {
	return func(ctx context.Context) error {
		return newStudioctlServerAccess(cfg).ensure(ctx)
	}
}
