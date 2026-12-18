package app

import (
	"context"
	"errors"
	"fmt"
	"strings"

	"altinn.studio/studioctl/internal/appimage"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var (
	// ErrLocalRunRefused is an app whose runtime version is not clear, so that studioctl can't give it a setup.
	ErrLocalRunRefused     = errors.New("studioctl can't tell which setup the app gets")
	errUnknownLocalRunType = errors.New("studioctl-server answered with a setup studioctl doesn't know")
	// ErrNoDockerfile is an app without a Dockerfile at its root that Studio's default doesn't build.
	ErrNoDockerfile = errors.New(
		"the app has no Dockerfile at its root, and Studio doesn't build it with its default; add a Dockerfile",
	)
)

// LocalRunAcceptor asks studioctl-server for the setup of a local run.
type LocalRunAcceptor interface {
	AcceptLocalRun(ctx context.Context, run studioctlserver.LocalRun) (studioctlserver.LocalRunAcceptance, error)
}

// LocalRun is what a local run of an app gets from Studio's rules.
type LocalRun struct {
	// DefaultDockerfile is Studio's default Dockerfile, which a release of the app is built with, or nil when a
	// release is built with the app's own Dockerfile or is refused.
	DefaultDockerfile *appimage.DefaultDockerfile
	// Setup is the setup the app gets.
	Setup LocalSetup
}

// ResolveLocalSetup is the setup a local run of the app in appRoot gets, as ResolveLocalRun gives it.
func ResolveLocalSetup(
	ctx context.Context,
	out *ui.Output,
	acceptor LocalRunAcceptor,
	appRoot string,
	runtimeVersion int,
) (LocalSetup, error) {
	run, err := ResolveLocalRun(ctx, out, acceptor, appRoot, runtimeVersion)
	return run.Setup, err
}

// ResolveLocalRun is what a local run of the app in appRoot gets: the setup Studio's rules give the app, as Designer
// gives it to a release, and the Dockerfile a release is built with when it is Studio's default. runtimeVersion is
// the runtime version of the app's libraries that the developer names, or zero; the rules decide with it, for an app
// whose files don't show it. What would refuse a release, but leaves the setup clear, is a warning. studioctl-server
// must run.
func ResolveLocalRun(
	ctx context.Context,
	out *ui.Output,
	acceptor LocalRunAcceptor,
	appRoot string,
	runtimeVersion int,
) (LocalRun, error) {
	acceptance, err := acceptor.AcceptLocalRun(
		ctx,
		studioctlserver.LocalRun{AppRoot: appRoot, RuntimeVersion: runtimeVersion},
	)
	if err != nil {
		return LocalRun{}, fmt.Errorf("decide the app's setup: %w", err)
	}

	var setup LocalSetup
	switch acceptance.Setup {
	case studioctlserver.LocalRunOnRuntimeVersion:
		setup = RuntimeVersionSetup(acceptance.RuntimeVersion)
		if _, err := setup.Find(); err != nil {
			return LocalRun{}, fmt.Errorf("the app's setup: %w", err)
		}
	case studioctlserver.LocalRunWithoutRuntimeVersion:
		setup = V8Setup()
	case studioctlserver.LocalRunRefused:
		return LocalRun{}, fmt.Errorf("%w: %s", ErrLocalRunRefused, describeRefusal(acceptance.Release))
	default:
		return LocalRun{}, fmt.Errorf("%w: %q", errUnknownLocalRunType, acceptance.Setup)
	}

	if acceptance.Release != nil {
		out.Warning("Studio will refuse to release the app as it is. " + describeRefusal(acceptance.Release))
	}
	return LocalRun{DefaultDockerfile: defaultDockerfile(acceptance.DefaultDockerfile), Setup: setup}, nil
}

// ResolveDefaultDockerfile is Studio's default Dockerfile for the app in appRoot, which has no Dockerfile of its own,
// as a release of the app is built with it. An app whose release is not built with the default gets an error that
// says why. studioctl-server must run.
func ResolveDefaultDockerfile(
	ctx context.Context,
	out *ui.Output,
	acceptor LocalRunAcceptor,
	appRoot string,
) (*appimage.DefaultDockerfile, error) {
	run, err := ResolveLocalRun(ctx, out, acceptor, appRoot, 0)
	if err != nil {
		return nil, err
	}
	if run.DefaultDockerfile == nil {
		return nil, ErrNoDockerfile
	}
	return run.DefaultDockerfile, nil
}

func defaultDockerfile(dockerfile *studioctlserver.DefaultDockerfile) *appimage.DefaultDockerfile {
	if dockerfile == nil {
		return nil
	}
	return &appimage.DefaultDockerfile{
		Line:         dockerfile.Line,
		Dockerfile:   dockerfile.Dockerfile,
		Dockerignore: dockerfile.Dockerignore,
	}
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
