package cmd

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"net/http"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"testing"

	selfcmd "altinn.studio/studioctl/internal/cmd/self"
	"altinn.studio/studioctl/internal/config"
	installpkg "altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/ui"
)

type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(req *http.Request) (*http.Response, error) {
	return f(req)
}

func TestSelfUninstallConfirmationRequiresYesWithoutTerminal(t *testing.T) {
	command := &SelfCommand{
		out: ui.NewOutput(io.Discard, io.Discard, false),
		interactiveInput: func() (io.Reader, func() error, error) {
			return nil, nil, io.ErrClosedPipe
		},
	}

	proceed, err := command.confirmUninstallIfNeeded(context.Background(), selfUninstallFlags{})
	if err == nil {
		t.Fatal("confirmUninstallIfNeeded() error = nil, want error")
	}
	if !errors.Is(err, ErrInvalidFlagValue) {
		t.Fatalf("confirmUninstallIfNeeded() error = %v, want %v", err, ErrInvalidFlagValue)
	}
	if !strings.Contains(err.Error(), "--yes is required when no terminal input is available") {
		t.Fatalf("confirmUninstallIfNeeded() error = %v, want --yes message", err)
	}
	if proceed {
		t.Fatal("confirmUninstallIfNeeded() proceed = true, want false")
	}
}

func TestIsSameReleaseVersion(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name    string
		current string
		target  string
		want    bool
	}{
		{name: "identical", current: "v0.1.0-preview.15", target: "v0.1.0-preview.15", want: true},
		{
			name:    "tolerates studioctl prefix",
			current: "studioctl/v0.1.0-preview.15",
			target:  "v0.1.0-preview.15",
			want:    true,
		},
		{name: "tolerates missing v prefix", current: "0.1.0-preview.15", target: "v0.1.0-preview.15", want: true},
		{name: "different version", current: "v0.1.0-preview.14", target: "v0.1.0-preview.15", want: false},
		{name: "empty current never matches", current: "", target: "v0.1.0-preview.15", want: false},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			if got := isSameReleaseVersion(tc.current, tc.target); got != tc.want {
				t.Fatalf("isSameReleaseVersion(%q, %q) = %v, want %v", tc.current, tc.target, got, tc.want)
			}
		})
	}
}

//nolint:paralleltest // Replaces http.DefaultTransport.
func TestResolveUpdateTargetInstallsOlderReleaseOnlyWhenNamed(t *testing.T) {
	tests := []struct {
		name        string
		current     string
		version     string
		published   string
		wantTarget  string
		wantOutput  []string
		wantProceed bool
	}{
		{
			name:        "newer release",
			current:     "v1.0.0-rc.1",
			published:   "v1.0.0-rc.2",
			wantTarget:  "v1.0.0-rc.2",
			wantOutput:  []string{"Updating to v1.0.0-rc.2..."},
			wantProceed: true,
		},
		{
			name:        "withdrawn release stays",
			current:     "v1.0.0-rc.2",
			published:   "v1.0.0-rc.1",
			wantTarget:  "v1.0.0-rc.1",
			wantOutput:  []string{"is newer than the latest version", "self update --version v1.0.0-rc.1"},
			wantProceed: false,
		},
		{
			name:        "blank --version names nothing",
			current:     "v1.0.0-rc.2",
			version:     " ",
			published:   "v1.0.0-rc.1",
			wantTarget:  "v1.0.0-rc.1",
			wantOutput:  []string{"Latest version: v1.0.0-rc.1", "is newer than the latest version"},
			wantProceed: false,
		},
		{
			name:        "older release named by --version",
			current:     "v1.0.0-rc.2",
			version:     "v1.0.0-rc.1",
			wantTarget:  "v1.0.0-rc.1",
			wantOutput:  []string{"Updating to v1.0.0-rc.1..."},
			wantProceed: true,
		},
		{
			name:        "development build",
			current:     "dev",
			published:   "v1.0.0-rc.1",
			wantTarget:  "v1.0.0-rc.1",
			wantOutput:  []string{"Updating to v1.0.0-rc.1..."},
			wantProceed: true,
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			oldTransport := http.DefaultTransport
			t.Cleanup(func() { http.DefaultTransport = oldTransport })
			http.DefaultTransport = roundTripFunc(func(req *http.Request) (*http.Response, error) {
				body := fmt.Sprintf(`[{"tag_name":"studioctl/%s","prerelease":true}]`, tc.published)
				return &http.Response{
					StatusCode: http.StatusOK,
					Body:       io.NopCloser(strings.NewReader(body)),
					Request:    req,
				}, nil
			})

			var out bytes.Buffer
			cfg := &config.Config{Version: config.NewVersion(tc.current)}
			command := &SelfCommand{
				cfg:     cfg,
				out:     ui.NewOutput(&out, &out, false),
				service: installpkg.NewService(cfg),
			}

			target, proceed, err := command.resolveUpdateTarget(
				t.Context(),
				installpkg.UpdateOptions{Version: tc.version, SkipChecksum: false},
			)
			if err != nil {
				t.Fatalf("resolveUpdateTarget() error = %v", err)
			}
			if target != tc.wantTarget || proceed != tc.wantProceed {
				t.Fatalf(
					"resolveUpdateTarget() = %q, %v, want %q, %v",
					target, proceed, tc.wantTarget, tc.wantProceed,
				)
			}
			for _, want := range tc.wantOutput {
				if !strings.Contains(out.String(), want) {
					t.Errorf("output = %q, want it to contain %q", out.String(), want)
				}
			}
		})
	}
}

func TestSelfUsageHidesInternalSubcommands(t *testing.T) {
	t.Parallel()

	command := &SelfCommand{}

	usage := command.Usage()
	if strings.Contains(usage, selfCompleteInstallSubcmd) {
		t.Fatalf("Usage() includes %s:\n%s", selfCompleteInstallSubcmd, usage)
	}
	if strings.Contains(usage, selfMigrateSubcmd) {
		t.Fatalf("Usage() includes %s:\n%s", selfMigrateSubcmd, usage)
	}
	if strings.Contains(usage, selfWindowsHelperSubcmd) {
		t.Fatalf("Usage() includes %s:\n%s", selfWindowsHelperSubcmd, usage)
	}
}

func TestSelfUpdateSubcommandNames(t *testing.T) {
	t.Parallel()

	for _, subcmd := range []string{selfUpdateSubcmd, selfUpgradeSubcmd} {
		t.Run(subcmd, func(t *testing.T) {
			t.Parallel()

			var stdout bytes.Buffer
			command := &SelfCommand{out: ui.NewOutput(&stdout, io.Discard, false)}

			if err := command.Run(context.Background(), []string{subcmd, "--help"}); err != nil {
				t.Fatalf("Run(%q, --help) error = %v", subcmd, err)
			}

			want := "self " + subcmd + " [options]"
			if !strings.Contains(stdout.String(), want) {
				t.Fatalf("Run(%q, --help) output = %q, want it to contain %q", subcmd, stdout.String(), want)
			}
		})
	}
}

func TestInstalledSelfCommandArgsIncludesConfigFlags(t *testing.T) {
	t.Parallel()

	command := &SelfCommand{
		cfg: &config.Config{
			Home:      "/tmp/studioctl-home",
			SocketDir: "/tmp/studioctl-socket",
			Verbose:   true,
		},
	}

	got := command.installedSelfCommandArgs(selfCompleteInstallSubcmd)
	want := []string{
		"--home", "/tmp/studioctl-home",
		"--socket-dir", "/tmp/studioctl-socket",
		"--verbose",
		"self", selfCompleteInstallSubcmd,
	}
	if strings.Join(got, "\x00") != strings.Join(want, "\x00") {
		t.Fatalf("installedSelfCommandArgs() = %#v, want %#v", got, want)
	}
}

func TestShouldBaselineMigrations(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name     string
		state    string
		baseline bool
	}{
		{name: "empty initialized home", state: "", baseline: true},
		{name: "installed resources", state: "bin/studioctl-server/studioctl-server", baseline: false},
		{name: "legacy state without migration file", state: "data/AltinnPlatformLocal/instance.json", baseline: false},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			home := t.TempDir()
			for _, dir := range []string{"bin", "data", "logs"} {
				if err := os.Mkdir(filepath.Join(home, dir), 0o755); err != nil {
					t.Fatalf("create initialized home directory: %v", err)
				}
			}
			if tc.state != "" {
				path := filepath.Join(home, tc.state)
				if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
					t.Fatalf("create state directory: %v", err)
				}
				if err := os.WriteFile(path, []byte("state"), 0o600); err != nil {
					t.Fatalf("write state: %v", err)
				}
			}

			baseline, err := shouldBaselineMigrations(home)
			if err != nil {
				t.Fatalf("shouldBaselineMigrations() error = %v", err)
			}
			if baseline != tc.baseline {
				t.Fatalf("shouldBaselineMigrations() = %v, want %v", baseline, tc.baseline)
			}
		})
	}
}

func TestSelfUninstallRunRequiresConfirmationBeforePrepare(t *testing.T) {
	if runtime.GOOS == osutil.OSWindows {
		t.Skip("self uninstall exits before confirmation on Windows")
	}
	command := &SelfCommand{
		out: ui.NewOutput(io.Discard, io.Discard, false),
		interactiveInput: func() (io.Reader, func() error, error) {
			return nil, nil, io.ErrClosedPipe
		},
	}

	err := command.runUninstall(context.Background(), nil)
	if err == nil {
		t.Fatal("runUninstall() error = nil, want error")
	}
	if !errors.Is(err, ErrInvalidFlagValue) {
		t.Fatalf("runUninstall() error = %v, want %v", err, ErrInvalidFlagValue)
	}
}

func TestSelfUninstallConfirmationYesSkipsPrompt(t *testing.T) {
	command := &SelfCommand{
		out: ui.NewOutput(io.Discard, io.Discard, false),
		interactiveInput: func() (io.Reader, func() error, error) {
			t.Fatal("interactiveInput() called with --yes")
			return nil, nil, nil
		},
	}

	proceed, err := command.confirmUninstallIfNeeded(
		context.Background(),
		selfUninstallFlags{yes: true},
	)
	if err != nil {
		t.Fatalf("confirmUninstallIfNeeded() error = %v", err)
	}
	if !proceed {
		t.Fatal("confirmUninstallIfNeeded() proceed = false, want true")
	}
}

func TestSelfUninstallConfirmationCancel(t *testing.T) {
	cleanupCalled := false

	var out bytes.Buffer
	command := &SelfCommand{
		out: ui.NewOutput(&out, io.Discard, false),
		interactiveInput: func() (io.Reader, func() error, error) {
			return strings.NewReader("n\n"), func() error {
				cleanupCalled = true
				return nil
			}, nil
		},
	}

	proceed, err := command.confirmUninstallIfNeeded(context.Background(), selfUninstallFlags{})
	if err != nil {
		t.Fatalf("confirmUninstallIfNeeded() error = %v", err)
	}
	if proceed {
		t.Fatal("confirmUninstallIfNeeded() proceed = true, want false")
	}
	if !cleanupCalled {
		t.Fatal("interactive input cleanup was not called")
	}
	got := out.String()
	if !strings.Contains(got, " and delete local data? [y/N]: ") {
		t.Fatalf("output = %q, want confirmation prompt", got)
	}
	if !strings.Contains(got, "Uninstall cancelled") {
		t.Fatalf("output = %q, want cancellation message", got)
	}
}

func TestInstallLocationPickerUsesProvidedInput(t *testing.T) {
	t.Parallel()

	const installDir = "/tmp/studioctl-bin"
	out := ui.NewOutput(io.Discard, io.Discard, false)
	picker := selfcmd.NewPicker(
		out,
		strings.NewReader("\n"),
		[]selfcmd.Candidate{
			{
				Path:        installDir,
				Writable:    true,
				Recommended: true,
			},
		},
	)

	got, err := picker.Run(context.Background())
	if err != nil {
		t.Fatalf("installLocationPicker.Run() error = %v", err)
	}
	if got != installDir {
		t.Fatalf("installLocationPicker.Run() = %q, want %q", got, installDir)
	}
}

func TestDefaultInstallLocation(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name       string
		want       string
		candidates []selfcmd.Candidate
		wantOK     bool
	}{
		{
			name: "uses recommended writable candidate",
			candidates: []selfcmd.Candidate{
				{Path: "/not-selected", Writable: true},
				{Path: "/selected", Writable: true, Recommended: true},
			},
			want:   "/selected",
			wantOK: true,
		},
		{
			name: "falls back to first writable candidate",
			candidates: []selfcmd.Candidate{
				{Path: "/not-writable", Writable: false, Recommended: true},
				{Path: "/selected", Writable: true},
			},
			want:   "/selected",
			wantOK: true,
		},
		{
			name: "returns false when no writable candidates exist",
			candidates: []selfcmd.Candidate{
				{Path: "/not-writable", Writable: false, Recommended: true},
			},
		},
	}

	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			got, ok := selfcmd.DefaultInstallLocation(tc.candidates)
			if ok != tc.wantOK {
				t.Fatalf("defaultInstallLocation() ok = %v, want %v", ok, tc.wantOK)
			}
			if got != tc.want {
				t.Fatalf("defaultInstallLocation() = %q, want %q", got, tc.want)
			}
		})
	}
}

func TestAddToPathOrExplainWarnsOnlyWhenDirectoryIsNotOnPath(t *testing.T) {
	dir := t.TempDir()
	tests := []struct {
		name        string
		path        string
		wantWarning bool
	}{
		{name: "on PATH", path: dir, wantWarning: false},
		{name: "not on PATH", path: t.TempDir(), wantWarning: true},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Setenv("PATH", tt.path)
			var stderr bytes.Buffer
			command := &SelfCommand{out: ui.NewOutput(io.Discard, &stderr, false)}

			command.addToPathOrExplain(applyBundleOptions{
				TargetDir:  dir,
				Candidates: nil,
				WarnPath:   true,
				AddToPath:  false,
			})

			if got := strings.Contains(stderr.String(), "not in your PATH"); got != tt.wantWarning {
				t.Fatalf("warned = %v, want %v; stderr = %q", got, tt.wantWarning, stderr.String())
			}
		})
	}
}

var errAddToUserPathTest = errors.New("registry unavailable")

func TestAddToPathOrExplainOnWindows(t *testing.T) {
	if runtime.GOOS != osutil.OSWindows {
		t.Skip("only Windows adds to the user PATH")
	}

	dir := t.TempDir()
	tests := []struct {
		err        error
		name       string
		wantStdout string
		wantStderr string
		inPath     bool
		added      bool
	}{
		{name: "added", inPath: false, added: true, err: nil, wantStdout: "Added", wantStderr: ""},
		{
			name:       "saved but not in this session",
			inPath:     false,
			added:      false,
			err:        nil,
			wantStdout: "already on your PATH",
			wantStderr: "",
		},
		{name: "saved and in this session", inPath: true, added: false, err: nil, wantStdout: "", wantStderr: ""},
		{
			name:       "write failed",
			inPath:     false,
			added:      false,
			err:        errAddToUserPathTest,
			wantStdout: "to your PATH",
			wantStderr: "not in your PATH",
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			path := t.TempDir()
			if tt.inPath {
				path = dir
			}
			t.Setenv("PATH", path)
			var stdout, stderr bytes.Buffer
			command := &SelfCommand{
				out: ui.NewOutput(&stdout, &stderr, false),
				addToUserPath: func(string, *ui.Output) (bool, error) {
					return tt.added, tt.err
				},
			}

			command.addToPathOrExplain(applyBundleOptions{
				TargetDir:  dir,
				Candidates: nil,
				WarnPath:   true,
				AddToPath:  true,
			})

			if !containsOrEmpty(stdout.String(), tt.wantStdout) || !containsOrEmpty(stderr.String(), tt.wantStderr) {
				t.Fatalf(
					"stdout = %q, stderr = %q; want %q and %q",
					stdout.String(),
					stderr.String(),
					tt.wantStdout,
					tt.wantStderr,
				)
			}
		})
	}
}

// containsOrEmpty reports whether got contains want, or is empty when want is.
func containsOrEmpty(got, want string) bool {
	if want == "" {
		return got == ""
	}
	return strings.Contains(got, want)
}

func TestInstallLocationPathInstructionsWindowsUsesTrailingBackslash(t *testing.T) {
	t.Parallel()
	if runtime.GOOS != osutil.OSWindows {
		t.Skip("windows-specific PATH instructions")
	}

	const dir = `C:\Users\alice\AppData\Roaming\altinn-studio\bin`

	got := selfcmd.LocationPathInstructions(dir)
	if !strings.Contains(got, dir+`\`) {
		t.Fatalf("installLocationPathInstructions() = %q, want trailing backslash for %q", got, dir)
	}
}
