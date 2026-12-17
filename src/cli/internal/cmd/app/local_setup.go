package app

import (
	"context"
	"errors"
	"fmt"
	"strings"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var (
	// ErrLocalRunRefused is an app whose runtime version is not clear, so that studioctl can't give it a setup.
	ErrLocalRunRefused     = errors.New("studioctl can't tell which setup the app gets")
	errUnknownLocalRunType = errors.New("studioctl-server answered with a setup studioctl doesn't know")
)

// LocalRunAcceptor asks studioctl-server for the setup of a local run.
type LocalRunAcceptor interface {
	AcceptLocalRun(ctx context.Context, run studioctlserver.LocalRun) (studioctlserver.LocalRunAcceptance, error)
}

// ResolveLocalSetup is the setup a local run of the app in appRoot gets: the one Studio's rules give the app, as
// Designer gives it to a release. runtimeVersion is the runtime version of the app's libraries that the developer
// names, or zero; the rules decide with it, for an app whose files don't show it. What would refuse a release, but
// leaves the setup clear, is a warning. studioctl-server must run.
func ResolveLocalSetup(
	ctx context.Context,
	out *ui.Output,
	acceptor LocalRunAcceptor,
	appRoot string,
	runtimeVersion int,
) (LocalSetup, error) {
	acceptance, err := acceptor.AcceptLocalRun(
		ctx,
		studioctlserver.LocalRun{AppRoot: appRoot, RuntimeVersion: runtimeVersion},
	)
	if err != nil {
		return LocalSetup{}, fmt.Errorf("decide the app's setup: %w", err)
	}

	var setup LocalSetup
	switch acceptance.Setup {
	case studioctlserver.LocalRunOnRuntimeVersion:
		setup = RuntimeVersionSetup(acceptance.RuntimeVersion)
		if _, err := setup.Find(); err != nil {
			return LocalSetup{}, fmt.Errorf("the app's setup: %w", err)
		}
	case studioctlserver.LocalRunWithoutRuntimeVersion:
		setup = V8Setup()
	case studioctlserver.LocalRunRefused:
		return LocalSetup{}, fmt.Errorf("%w: %s", ErrLocalRunRefused, describeRefusal(acceptance.Release))
	default:
		return LocalSetup{}, fmt.Errorf("%w: %q", errUnknownLocalRunType, acceptance.Setup)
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
