package app_test

import (
	"bytes"
	"context"
	"errors"
	"io"
	"strings"
	"testing"

	appsvc "altinn.studio/studioctl/internal/cmd/app"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

var errNoAnswer = errors.New("no answer")

// localRuns answers for studioctl-server with a setup a test chooses, and keeps what it was asked.
type localRuns struct {
	err        error
	asked      *studioctlserver.LocalRun
	acceptance studioctlserver.LocalRunAcceptance
}

func (f localRuns) AcceptLocalRun(
	_ context.Context,
	run studioctlserver.LocalRun,
) (studioctlserver.LocalRunAcceptance, error) {
	if f.asked != nil {
		*f.asked = run
	}
	return f.acceptance, f.err
}

func resolve(t *testing.T, acceptance studioctlserver.LocalRunAcceptance) (appsvc.LocalSetup, string, error) {
	t.Helper()
	var stderr bytes.Buffer
	setup, err := appsvc.ResolveLocalSetup(
		t.Context(),
		ui.NewOutput(io.Discard, &stderr, false),
		localRuns{acceptance: acceptance, err: nil, asked: nil},
		"/app",
		0,
	)
	return setup, stderr.String(), err
}

// The runtime version the developer names goes to studioctl-server, which decides the setup with it.
func TestResolveLocalSetupAsksWithTheRuntimeVersionTheDeveloperNames(t *testing.T) {
	t.Parallel()

	var asked studioctlserver.LocalRun
	setup, err := appsvc.ResolveLocalSetup(
		t.Context(),
		ui.NewOutput(io.Discard, io.Discard, false),
		localRuns{
			acceptance: studioctlserver.LocalRunAcceptance{
				Setup:          studioctlserver.LocalRunOnRuntimeVersion,
				RuntimeVersion: 9,
			},
			err:   nil,
			asked: &asked,
		},
		"/app",
		9,
	)
	if err != nil {
		t.Fatalf("ResolveLocalSetup() error = %v", err)
	}

	if want := (studioctlserver.LocalRun{AppRoot: "/app", RuntimeVersion: 9}); asked != want {
		t.Errorf("asked = %+v, want %+v", asked, want)
	}
	if setup != appsvc.RuntimeVersionSetup(9) {
		t.Errorf("setup = %v, want runtime version 9", setup)
	}
}

// Go never picks a setup from the flag: studioctl-server's refusal stands.
func TestResolveLocalSetupRefusesWhatStudioctlServerRefusesWithARuntimeVersion(t *testing.T) {
	t.Parallel()

	_, err := appsvc.ResolveLocalSetup(
		t.Context(),
		ui.NewOutput(io.Discard, io.Discard, false),
		localRuns{
			acceptance: studioctlserver.LocalRunAcceptance{
				Setup: studioctlserver.LocalRunRefused,
				Release: &studioctlserver.ReleaseRefusal{
					Reason:  "--runtime-version 9 doesn't match Altinn.App.Api 8.11.0.",
					Details: nil,
				},
			},
			err:   nil,
			asked: nil,
		},
		"/app",
		9,
	)

	if !errors.Is(err, appsvc.ErrLocalRunRefused) || !strings.Contains(err.Error(), "Altinn.App.Api 8.11.0") {
		t.Fatalf("ResolveLocalSetup() error = %v, want the refusal", err)
	}
}

func TestResolveLocalSetupGivesTheSetupStudioctlServerDecides(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name       string
		acceptance studioctlserver.LocalRunAcceptance
		want       appsvc.LocalSetup
	}{
		{
			name: "runtime version 9",
			acceptance: studioctlserver.LocalRunAcceptance{
				Setup:          studioctlserver.LocalRunOnRuntimeVersion,
				RuntimeVersion: 9,
			},
			want: appsvc.RuntimeVersionSetup(9),
		},
		{
			name:       "v8",
			acceptance: studioctlserver.LocalRunAcceptance{Setup: studioctlserver.LocalRunWithoutRuntimeVersion},
			want:       appsvc.V8Setup(),
		},
	}
	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			setup, warnings, err := resolve(t, tc.acceptance)
			if err != nil {
				t.Fatalf("ResolveLocalSetup() error = %v", err)
			}
			if setup != tc.want {
				t.Errorf("setup = %v, want %v", setup, tc.want)
			}
			if warnings != "" {
				t.Errorf("warnings = %q, want none", warnings)
			}
		})
	}
}

func TestResolveLocalSetupRefusesAnAppWithoutASetup(t *testing.T) {
	t.Parallel()

	_, _, err := resolve(t, studioctlserver.LocalRunAcceptance{
		Setup: studioctlserver.LocalRunRefused,
		Release: &studioctlserver.ReleaseRefusal{
			Reason:  "The app references Altinn.App.Api 9.*, which is not one exact version.",
			Details: []string{"/spec: The field colour does not belong here."},
		},
	})

	if !errors.Is(err, appsvc.ErrLocalRunRefused) {
		t.Fatalf("ResolveLocalSetup() error = %v, want %v", err, appsvc.ErrLocalRunRefused)
	}
	for _, want := range []string{"Altinn.App.Api 9.*", "  - /spec: The field colour does not belong here."} {
		if !strings.Contains(err.Error(), want) {
			t.Errorf("error = %q, want it to contain %q", err, want)
		}
	}
}

func TestResolveLocalSetupRefusesARuntimeVersionStudioctlDoesNotKnow(t *testing.T) {
	t.Parallel()

	_, _, err := resolve(t, studioctlserver.LocalRunAcceptance{
		Setup:          studioctlserver.LocalRunOnRuntimeVersion,
		RuntimeVersion: 10,
	})

	if !errors.Is(err, appsvc.ErrUnknownRuntimeVersion) {
		t.Fatalf("ResolveLocalSetup() error = %v, want %v", err, appsvc.ErrUnknownRuntimeVersion)
	}
}

func TestResolveLocalSetupRefusesASetupStudioctlDoesNotKnow(t *testing.T) {
	t.Parallel()

	_, _, err := resolve(t, studioctlserver.LocalRunAcceptance{Setup: "elsewhere"})

	if err == nil || !strings.Contains(err.Error(), `"elsewhere"`) {
		t.Fatalf("ResolveLocalSetup() error = %v, want the unknown setup", err)
	}
}

func TestResolveLocalSetupWarnsOfWhatWouldRefuseARelease(t *testing.T) {
	t.Parallel()

	setup, warnings, err := resolve(t, studioctlserver.LocalRunAcceptance{
		Setup:          studioctlserver.LocalRunOnRuntimeVersion,
		RuntimeVersion: 9,
		Release: &studioctlserver.ReleaseRefusal{
			Reason:  "A .gitattributes in the app sets an export attribute.",
			Details: []string{".gitattributes sets export-ignore."},
		},
	})
	if err != nil {
		t.Fatalf("ResolveLocalSetup() error = %v", err)
	}

	if setup != appsvc.RuntimeVersionSetup(9) {
		t.Errorf("setup = %v, want runtime version 9", setup)
	}
	if !strings.Contains(warnings, "Studio will refuse to release the app") ||
		!strings.Contains(warnings, ".gitattributes sets export-ignore.") {
		t.Errorf("warnings = %q, want the refusal", warnings)
	}
}

func TestResolveLocalSetupFailsWhenStudioctlServerDoesNotAnswer(t *testing.T) {
	t.Parallel()

	_, err := appsvc.ResolveLocalSetup(
		t.Context(),
		ui.NewOutput(io.Discard, io.Discard, false),
		localRuns{acceptance: studioctlserver.LocalRunAcceptance{}, err: errNoAnswer, asked: nil},
		"/app",
		0,
	)

	if !errors.Is(err, errNoAnswer) {
		t.Fatalf("ResolveLocalSetup() error = %v, want %v", err, errNoAnswer)
	}
}
