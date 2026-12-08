package doctor

import (
	"bytes"
	"context"
	"encoding/json"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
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
	globalJSONFileName      = "global.json"
	directoryBuildPropsName = "Directory.Build.props"
	hostSDKPath             = "$host$"
	// defaultRollForward is the policy dotnet applies to a global.json that names a version and no policy: that
	// version when it is installed, else its newest patch.
	defaultRollForward = "patch"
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

	errDotnetTooOldForApp = errors.New(".NET SDK too old for the app")

	// targetFrameworkPattern matches the frameworks an SDK version maps to: net8.0, net11.0, net8.0-windows and the
	// older netcoreapp3.1. netstandard and .NET Framework monikers do not match.
	targetFrameworkPattern = regexp.MustCompile(`^net(?:coreapp)?(\d+)\.(\d+)`)
)

// DotnetRequirement is what the app in the current directory needs from the .NET SDK. dotnet selects the SDK by the
// first global.json it finds from the directory it runs in upwards, and `run` builds in the project's directory, so
// that is where doctor looks too. A v9 app gets no global.json from its template, so for most apps the target
// framework is the requirement.
type DotnetRequirement struct {
	Project         string `json:"project"`
	TargetFramework string `json:"targetFramework,omitempty"`
	// MinimumSDK is the lowest SDK major.minor that builds TargetFramework.
	MinimumSDK  string `json:"minimumSdk,omitempty"`
	GlobalJSON  string `json:"globalJson,omitempty"`
	SDKVersion  string `json:"sdkVersion,omitempty"`
	RollForward string `json:"rollForward,omitempty"`
	// sdkPaths lists the global.json's sdk.paths other than the dotnet installation itself.
	sdkPaths string
}

// probeDotnet checks the .NET SDK the app needs when doctor runs inside one, and the lowest SDK any app builds with
// otherwise. Inside an app it asks dotnet which SDK it selects in the project's directory rather than resolving
// global.json itself: dotnet applies the version, the roll-forward policy, prerelease handling and SDK paths the
// same way when it builds the app.
func (s *Service) probeDotnet(ctx context.Context, app *App) (string, *DotnetRequirement, error) {
	if app == nil || !app.Found {
		version, err := s.probeDotnetVersion(ctx)
		return version, nil, err
	}

	requirement, readErr := readDotnetRequirement(app.Path)
	if readErr != nil {
		s.debugf("reading the .NET SDK the app needs: %v", readErr)
	}
	if requirement == nil || (requirement.MinimumSDK == "" && requirement.GlobalJSON == "") {
		version, err := s.probeDotnetVersion(ctx)
		return version, nil, err
	}
	if requirement.sdkPaths != "" {
		return "", requirement, fmt.Errorf(
			"%w: %s lists %s",
			ErrDotnetSDKPaths,
			requirement.GlobalJSON,
			requirement.sdkPaths,
		)
	}

	output, err := s.runDotnetVersionIn(ctx, filepath.Dir(requirement.Project))
	if err != nil {
		return "", requirement, dotnetVersionError(err, requirement)
	}

	version := lastLine(output)
	if requirement.MinimumSDK != "" && !sdkBuildsFramework(version, requirement.MinimumSDK) {
		return version, requirement, fmt.Errorf(
			"%w: %s needs SDK %s or later, dotnet selects %s",
			errDotnetTooOldForApp,
			requirement.TargetFramework,
			requirement.MinimumSDK,
			version,
		)
	}
	return version, requirement, nil
}

// probeDotnetVersion checks the SDK dotnet selects in the current directory against the lowest any app needs.
func (s *Service) probeDotnetVersion(ctx context.Context) (string, error) {
	if dir, err := os.Getwd(); err == nil {
		if file, readErr := readGlobalJSON(dir); readErr == nil && file.sdkPaths != "" {
			return "", fmt.Errorf("%w: %s lists %s", ErrDotnetSDKPaths, file.path, file.sdkPaths)
		}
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

// readDotnetRequirement reads the target framework the app's project builds for and the SDK version from the
// global.json dotnet uses for it. A field it cannot read is left empty, and the check skips it.
func readDotnetRequirement(appRoot string) (*DotnetRequirement, error) {
	project, err := appsvc.ProjectPath(appRoot)
	if err != nil {
		return nil, fmt.Errorf("find app project: %w", err)
	}

	requirement := &DotnetRequirement{
		Project:         project,
		TargetFramework: "",
		MinimumSDK:      "",
		GlobalJSON:      "",
		SDKVersion:      "",
		RollForward:     "",
		sdkPaths:        "",
	}

	var errs []error
	framework, err := readTargetFramework(project)
	if err != nil {
		errs = append(errs, err)
	} else if major, minor, ok := targetFrameworkVersion(framework); ok {
		requirement.TargetFramework = framework
		requirement.MinimumSDK = strconv.Itoa(major) + "." + strconv.Itoa(minor)
	}

	file, err := readGlobalJSON(filepath.Dir(project))
	if err != nil {
		errs = append(errs, err)
	} else if file.version != "" || file.sdkPaths != "" {
		requirement.GlobalJSON = file.path
		requirement.SDKVersion = file.version
		requirement.RollForward = file.rollForward
		requirement.sdkPaths = file.sdkPaths
	}

	return requirement, errors.Join(errs...)
}

// readTargetFramework returns the framework the project builds for, or the highest of several. It reads the project
// file, and the Directory.Build.props MSBuild imports for it when the project file sets none. It returns none when
// the value depends on a condition or an MSBuild property, since which framework that is depends on the build.
func readTargetFramework(project string) (string, error) {
	frameworks, found, err := fileTargetFrameworks(project)
	if err != nil {
		return "", err
	}
	if !found {
		props, err := findUpwards(filepath.Dir(project), directoryBuildPropsName)
		if err != nil || props == "" {
			return "", err
		}
		if frameworks, _, err = fileTargetFrameworks(props); err != nil {
			return "", err
		}
	}

	highest := ""
	highestMajor, highestMinor := -1, -1
	for _, framework := range frameworks {
		major, minor, ok := targetFrameworkVersion(framework)
		if ok && (major > highestMajor || (major == highestMajor && minor > highestMinor)) {
			highest, highestMajor, highestMinor = framework, major, minor
		}
	}
	return highest, nil
}

// fileTargetFrameworks returns the frameworks an MSBuild file sets, and whether it sets any. It returns no
// frameworks for a file that sets them in a way doctor cannot evaluate.
func fileTargetFrameworks(path string) ([]string, bool, error) {
	data, err := os.ReadFile(path) //nolint:gosec // The app's project file or the props MSBuild imports for it.
	if err != nil {
		return nil, false, fmt.Errorf("read %s: %w", path, err)
	}
	frameworks, literal, err := projectTargetFrameworks(data)
	if err != nil {
		return nil, false, fmt.Errorf("parse %s: %w", path, err)
	}
	if !literal {
		return nil, true, nil
	}
	return frameworks, len(frameworks) > 0, nil
}

// projectTargetFrameworks returns every framework an MSBuild file's TargetFramework and TargetFrameworks name, and
// whether they are all plain values that apply to every build: none set under a condition or through a property.
func projectTargetFrameworks(data []byte) ([]string, bool, error) {
	decoder := xml.NewDecoder(bytes.NewReader(data))
	reader := frameworkReader{frameworks: nil, conditional: nil, literal: true}
	for {
		token, err := decoder.Token()
		if errors.Is(err, io.EOF) {
			return reader.frameworks, reader.literal, nil
		}
		if err != nil {
			return nil, false, fmt.Errorf("read xml: %w", err)
		}

		switch element := token.(type) {
		case xml.EndElement:
			reader.conditional = reader.conditional[:len(reader.conditional)-1]
		case xml.StartElement:
			if err := reader.start(decoder, element); err != nil {
				return nil, false, err
			}
		}
	}
}

// frameworkReader collects target frameworks while projectTargetFrameworks walks an MSBuild file. conditional holds,
// for each open element, whether it applies only under a condition.
type frameworkReader struct {
	frameworks  []string
	conditional []bool
	literal     bool
}

func (r *frameworkReader) start(decoder *xml.Decoder, element xml.StartElement) error {
	underCondition := (len(r.conditional) > 0 && r.conditional[len(r.conditional)-1]) ||
		hasCondition(element) ||
		element.Name.Local == "Otherwise"
	if element.Name.Local != "TargetFramework" && element.Name.Local != "TargetFrameworks" {
		r.conditional = append(r.conditional, underCondition)
		return nil
	}

	var value string
	if err := decoder.DecodeElement(&value, &element); err != nil {
		return fmt.Errorf("read %s: %w", element.Name.Local, err)
	}
	if underCondition || strings.Contains(value, "$(") {
		r.literal = false
	}
	for framework := range strings.SplitSeq(value, ";") {
		if framework = strings.TrimSpace(framework); framework != "" {
			r.frameworks = append(r.frameworks, framework)
		}
	}
	return nil
}

func hasCondition(element xml.StartElement) bool {
	for _, attr := range element.Attr {
		if attr.Name.Local == "Condition" && strings.TrimSpace(attr.Value) != "" {
			return true
		}
	}
	return false
}

func targetFrameworkVersion(framework string) (int, int, bool) {
	match := targetFrameworkPattern.FindStringSubmatch(strings.ToLower(framework))
	if match == nil {
		return 0, 0, false
	}
	major, majorErr := strconv.Atoi(match[1])
	minor, minorErr := strconv.Atoi(match[2])
	if majorErr != nil || minorErr != nil {
		return 0, 0, false
	}
	return major, minor, true
}

// globalJSON is what a global.json asks of the SDK. A global.json without a version leaves the choice to dotnet,
// which then takes the newest SDK, and has no version here.
type globalJSON struct {
	path        string
	version     string
	rollForward string
	// sdkPaths lists the directories it selects SDKs from other than the dotnet installation itself.
	sdkPaths string
}

// readGlobalJSON reads the global.json dotnet uses in dir, the first one from dir upwards. It returns an empty path
// when there is none.
func readGlobalJSON(dir string) (globalJSON, error) {
	path, err := findUpwards(dir, globalJSONFileName)
	if err != nil || path == "" {
		return globalJSON{path: "", version: "", rollForward: "", sdkPaths: ""}, err
	}
	data, err := os.ReadFile(path) //nolint:gosec // The path is a fixed file name in a parent of the app project.
	if err != nil {
		return globalJSON{path: path, version: "", rollForward: "", sdkPaths: ""}, fmt.Errorf("read %s: %w", path, err)
	}
	file, err := parseGlobalJSON(data)
	file.path = path
	if err != nil {
		return file, fmt.Errorf("parse %s: %w", path, err)
	}
	return file, nil
}

// findUpwards returns the first file with the given name in dir or a parent of it, or an empty path.
func findUpwards(dir, name string) (string, error) {
	for current := dir; ; {
		path := filepath.Join(current, name)
		_, err := os.Stat(path)
		switch {
		case err == nil:
			return path, nil
		case !errors.Is(err, os.ErrNotExist):
			return "", fmt.Errorf("stat %s: %w", path, err)
		}

		parent := filepath.Dir(current)
		if parent == current {
			return "", nil
		}
		current = parent
	}
}

func parseGlobalJSON(data []byte) (globalJSON, error) {
	var file struct {
		SDK struct {
			Version     string   `json:"version"`
			RollForward string   `json:"rollForward"`
			Paths       []string `json:"paths"`
		} `json:"sdk"`
	}
	if err := json.Unmarshal(data, &file); err != nil {
		return globalJSON{
			path:        "",
			version:     "",
			rollForward: "",
			sdkPaths:    "",
		}, fmt.Errorf(
			"decode global.json: %w",
			err,
		)
	}

	var sdkPaths []string
	for _, path := range file.SDK.Paths {
		if path = strings.TrimSpace(path); path != hostSDKPath {
			sdkPaths = append(sdkPaths, path)
		}
	}
	result := globalJSON{path: "", version: "", rollForward: "", sdkPaths: strings.Join(sdkPaths, ", ")}

	result.version = strings.TrimSpace(file.SDK.Version)
	if result.version == "" {
		return result, nil
	}
	result.rollForward = strings.TrimSpace(file.SDK.RollForward)
	if result.rollForward == "" {
		result.rollForward = defaultRollForward
	}
	return result, nil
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
