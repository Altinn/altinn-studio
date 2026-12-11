package doctor

import (
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"

	"altinn.studio/devenv/pkg/processutil"
	appsvc "altinn.studio/studioctl/internal/cmd/app"
)

// The lowest .NET SDK each major version of the app libraries builds with. Doctor states them outside an app, where
// it cannot tell which version the developer will work on.
const (
	DotnetSDKForV8Apps = "8.0"
	DotnetSDKForV9Apps = "11.0"
)

const (
	// sdkResolveFailure is the status dotnet exits with when no installed SDK matches global.json, or none is
	// installed. Windows passes the whole status on as the exit code, other platforms its lowest byte.
	sdkResolveFailure        = 0x8000809b
	sdkResolveFailureLowByte = sdkResolveFailure & 0xff
)

var (
	// ErrDotnetNotFound is returned when dotnet is not on PATH, or has no SDK installed.
	ErrDotnetNotFound = errors.New("no .NET SDK found")
	// ErrDotnetNoGlobalJSONMatch is returned when no installed SDK matches the version global.json asks for.
	ErrDotnetNoGlobalJSONMatch = errors.New("no installed .NET SDK matches global.json")
	// ErrDotnetSDKPaths is returned when global.json selects SDKs from its own sdk.paths. Asking dotnet which SDK
	// that is would run the SDK, which then comes from the checkout rather than from the developer's installation.
	ErrDotnetSDKPaths = errors.New("global.json selects SDKs from sdk.paths, which doctor does not run")
	// ErrDotnetGlobalJSONUnreadable is returned when doctor cannot read global.json, so it cannot tell whether
	// global.json selects SDKs from sdk.paths, and does not run dotnet.
	ErrDotnetGlobalJSONUnreadable = errors.New("could not read global.json, so doctor does not run dotnet")
	// ErrDotnetTargetFrameworkUnknown is returned when doctor cannot tell which framework the app builds for and
	// dotnet selects an SDK that builds v8 apps but not v9 apps, so it cannot tell whether that SDK builds the app.
	ErrDotnetTargetFrameworkUnknown = errors.New("could not tell which framework the app targets")

	errDotnetTooOldForApp = errors.New(".NET SDK too old for the app")
)

// DotnetRequirement is what the app in the current directory needs from the .NET SDK. dotnet selects the SDK by the
// first global.json it finds from the directory it runs in upwards, and `run` builds in the project's directory, so
// that is where doctor looks too. A v9 app gets no global.json from its template, so for most apps the target
// framework is the requirement.
type DotnetRequirement struct {
	// globalJSONErr is why doctor does not run dotnet under GlobalJSON: it wraps ErrDotnetSDKPaths or
	// ErrDotnetGlobalJSONUnreadable.
	globalJSONErr   error
	Project         string `json:"project"`
	TargetFramework string `json:"targetFramework,omitempty"`
	// TargetFrameworkUnknown says why doctor could not tell which framework the app targets.
	TargetFrameworkUnknown string `json:"targetFrameworkUnknown,omitempty"`
	// MinimumSDK is the lowest SDK major.minor that builds TargetFramework.
	MinimumSDK  string `json:"minimumSdk,omitempty"`
	GlobalJSON  string `json:"globalJson,omitempty"`
	SDKVersion  string `json:"sdkVersion,omitempty"`
	RollForward string `json:"rollForward,omitempty"`
}

// probeDotnet checks the .NET SDK the app needs when doctor runs inside one, and the lowest SDK any app builds with
// otherwise. Inside an app it asks dotnet which SDK it selects in the project's directory rather than resolving
// global.json itself: dotnet applies the version, the roll-forward policy and prerelease handling the same way when
// it builds the app. Where doctor cannot tell which framework the app targets, an SDK that builds both v8 and v9 apps
// passes: the developer could only clear a warning by changing the app's build files.
func (s *Service) probeDotnet(ctx context.Context, app *App) (string, *DotnetRequirement, error) {
	if app == nil || !app.Found {
		version, err := s.probeDotnetVersion(ctx)
		return version, nil, err
	}

	requirement, err := readDotnetRequirement(app.Path)
	if err != nil {
		s.debugf("reading the .NET SDK the app needs: %v", err)
		version, probeErr := s.probeDotnetVersion(ctx)
		return version, nil, probeErr
	}
	if requirement.globalJSONErr != nil {
		return "", requirement, requirement.globalJSONErr
	}

	output, err := s.runDotnetVersionIn(ctx, filepath.Dir(requirement.Project))
	if err != nil {
		return "", requirement, dotnetVersionError(err, requirement)
	}

	version := lastLine(output)
	switch {
	case requirement.MinimumSDK != "" && !sdkBuildsFramework(version, requirement.MinimumSDK):
		return version, requirement, fmt.Errorf(
			"%w: %s needs SDK %s or later, dotnet selects %s",
			errDotnetTooOldForApp,
			requirement.TargetFramework,
			requirement.MinimumSDK,
			version,
		)
	case requirement.MinimumSDK == "" && !sdkBuildsFramework(version, DotnetSDKForV8Apps):
		return version, requirement, fmt.Errorf("%w: %s", errDotnetVersionTooOld, version)
	case requirement.MinimumSDK == "" && !sdkBuildsFramework(version, DotnetSDKForV9Apps):
		return version, requirement, fmt.Errorf(
			"%w: %s",
			ErrDotnetTargetFrameworkUnknown,
			requirement.TargetFrameworkUnknown,
		)
	}
	return version, requirement, nil
}

// probeDotnetVersion checks the SDK dotnet selects in the current directory against the lowest any app needs.
func (s *Service) probeDotnetVersion(ctx context.Context) (string, error) {
	dir, err := os.Getwd()
	if err != nil {
		return "", fmt.Errorf("%w: find the current directory: %w", ErrDotnetGlobalJSONUnreadable, err)
	}
	if _, globalJSONErr := checkGlobalJSON(dir); globalJSONErr != nil {
		return "", globalJSONErr
	}

	output, err := s.runVersionOutput(ctx, "dotnet")
	if err != nil {
		return "", dotnetVersionError(err, nil)
	}

	version := strings.TrimSpace(string(output))
	major := extractMajorVersion(version)
	if major < minDotnetMajorVersion {
		return version, errDotnetVersionTooOld
	}

	return version, nil
}

// dotnetVersionError tells why `dotnet --version` gave no version: dotnet is missing, it found no SDK for the
// version global.json asks for, or it failed some other way.
func dotnetVersionError(err error, requirement *DotnetRequirement) error {
	var exitErr interface{ ExitCode() int }
	resolveFailed := errors.As(err, &exitErr) &&
		(exitErr.ExitCode() == sdkResolveFailureLowByte || int64(exitErr.ExitCode()) == sdkResolveFailure)
	switch {
	case errors.Is(err, exec.ErrNotFound):
		return fmt.Errorf("%w: %w", ErrDotnetNotFound, err)
	case resolveFailed && requirement != nil && requirement.SDKVersion != "":
		return fmt.Errorf(
			"%w: %s requests %s with rollForward %s",
			ErrDotnetNoGlobalJSONMatch,
			requirement.GlobalJSON,
			requirement.SDKVersion,
			requirement.RollForward,
		)
	case resolveFailed:
		return fmt.Errorf("%w: %w", ErrDotnetNotFound, err)
	default:
		return fmt.Errorf("checking dotnet version: %w", err)
	}
}

func (s *Service) runDotnetVersionIn(ctx context.Context, dir string) ([]byte, error) {
	if s != nil && s.dotnetVersionIn != nil {
		return s.dotnetVersionIn(ctx, dir)
	}
	return dotnetVersionInDir(ctx, dir)
}

func dotnetVersionInDir(ctx context.Context, dir string) ([]byte, error) {
	cmd := processutil.CommandContext(ctx, "dotnet", "--version")
	cmd.Dir = dir
	output, err := cmd.Output()
	if err != nil {
		return nil, fmt.Errorf("run dotnet --version in %s: %w", dir, err)
	}
	return output, nil
}

// readDotnetRequirement reads the framework the app's project builds for and the global.json dotnet uses for it. It
// fails only when it finds no project; what it cannot read of the rest, the requirement says.
func readDotnetRequirement(appRoot string) (*DotnetRequirement, error) {
	project, err := appsvc.ProjectPath(appRoot)
	if err != nil {
		return nil, fmt.Errorf("find app project: %w", err)
	}

	requirement := &DotnetRequirement{
		globalJSONErr:          nil,
		Project:                project,
		TargetFramework:        "",
		TargetFrameworkUnknown: "",
		MinimumSDK:             "",
		GlobalJSON:             "",
		SDKVersion:             "",
		RollForward:            "",
	}

	framework, unknown := readTargetFramework(project)
	if major, minor, ok := targetFrameworkVersion(framework); ok {
		requirement.TargetFramework = framework
		requirement.MinimumSDK = strconv.Itoa(major) + "." + strconv.Itoa(minor)
	} else {
		requirement.TargetFrameworkUnknown = unknown
	}

	file, err := checkGlobalJSON(filepath.Dir(project))
	requirement.globalJSONErr = err
	if file.path != "" && (err != nil || file.version != "") {
		requirement.GlobalJSON = file.path
		requirement.SDKVersion = file.version
		requirement.RollForward = file.rollForward
	}
	return requirement, nil
}

// sdkBuildsFramework reports whether an SDK version, such as 11.0.100 or 11.0.100-rc.2.25502.107, builds a target
// framework whose lowest SDK is minimum, such as 11.0. An SDK builds its own framework version and every older one.
func sdkBuildsFramework(version, minimum string) bool {
	sdkMajor, sdkMinor, ok := majorMinor(version)
	if !ok {
		return false
	}
	minMajor, minMinor, ok := majorMinor(minimum)
	if !ok {
		return false
	}
	return sdkMajor > minMajor || (sdkMajor == minMajor && sdkMinor >= minMinor)
}

func majorMinor(version string) (int, int, bool) {
	parts := strings.Split(version, ".")
	if len(parts) < 2 {
		return 0, 0, false
	}
	major, majorErr := strconv.Atoi(parts[0])
	minor, minorErr := strconv.Atoi(parts[1])
	if majorErr != nil || minorErr != nil {
		return 0, 0, false
	}
	return major, minor, true
}

func lastLine(output []byte) string {
	lines := strings.Split(strings.TrimSpace(string(output)), "\n")
	return strings.TrimSpace(lines[len(lines)-1])
}
