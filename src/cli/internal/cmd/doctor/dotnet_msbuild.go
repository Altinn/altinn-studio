package doctor

import (
	"bytes"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
)

const (
	directoryBuildPropsName    = "Directory.Build.props"
	directoryPackagesPropsName = "Directory.Packages.props"
	directoryBuildTargetsName  = "Directory.Build.targets"
	directoryBuildRspName      = "Directory.Build.rsp"
	// userFileExtension ends the name of the file with a developer's own settings for a project, App.csproj.user,
	// which MSBuild imports after the project.
	userFileExtension = ".user"
	// netSDKPrefix starts the names of the MSBuild SDKs that ship with .NET, such as Microsoft.NET.Sdk.Web. They
	// leave the target framework to the project.
	netSDKPrefix = "microsoft.net.sdk"

	targetFrameworkElement  = "TargetFramework"
	targetFrameworksElement = "TargetFrameworks"
)

// targetFrameworkPattern matches the frameworks an SDK version maps to: net8.0, net11.0, net8.0-windows and the
// older netcoreapp3.1. netstandard and .NET Framework monikers do not match.
var targetFrameworkPattern = regexp.MustCompile(`^net(?:coreapp)?(\d+)\.(\d+)`)

// msbuildFile is what one MSBuild file sets of the target framework. MSBuild evaluates properties in file order, so
// the last value a file sets is the one that counts.
type msbuildFile struct {
	targetFramework  string
	targetFrameworks string
	// underConditionStack holds, for each element open while reading the file, whether it applies only under a
	// condition.
	underConditionStack []bool
	setsFramework       bool
	setsFrameworks      bool
	conditional         bool
	throughProperty     bool
	importsOtherFiles   bool
}

// readTargetFramework returns the framework the project builds for, or the highest of several, or why doctor cannot
// tell. Before the project file, MSBuild reads Directory.Build.props and Directory.Packages.props, and after it
// App.csproj.user and Directory.Build.targets; Directory.Build.rsp adds to the build's command line. Doctor reads the
// framework only when these set it plainly: not under a condition, not through a property, not after the project or
// on the command line, and with no other file imported that could set it too.
func readTargetFramework(project string) (string, string) {
	dir := filepath.Dir(project)
	if rsp, err := findUpwards(dir, directoryBuildRspName); err != nil {
		return "", err.Error()
	} else if rsp != "" {
		return "", directoryBuildRspName + " can change it"
	}

	var files []msbuildFile
	for _, name := range []string{directoryBuildPropsName, directoryPackagesPropsName, ""} {
		path := project
		if name != "" {
			found, err := findUpwards(dir, name)
			if err != nil {
				return "", err.Error()
			}
			if found == "" {
				continue
			}
			path = found
		}
		file, err := readMSBuildFile(path)
		if err != nil {
			return "", fmt.Sprintf("could not read %s: %v", filepath.Base(path), err)
		}
		if unknown := file.unknown(); unknown != "" {
			return "", unknown
		}
		files = append(files, file)
	}

	targets, err := findUpwards(dir, directoryBuildTargetsName)
	if err != nil {
		return "", err.Error()
	}
	for _, path := range []string{project + userFileExtension, targets} {
		if unknown := laterFileUnknown(path); unknown != "" {
			return "", unknown
		}
	}

	return highestTargetFramework(effectiveTargetFrameworks(files))
}

// laterFileUnknown says why a file MSBuild reads after the project keeps doctor from telling the framework: it sets
// the framework in any way, or imports another file. It says nothing when there is no such file.
func laterFileUnknown(path string) string {
	if path == "" {
		return ""
	}
	if _, err := os.Stat(path); errors.Is(err, os.ErrNotExist) {
		return ""
	}
	file, err := readMSBuildFile(path)
	if err != nil {
		return fmt.Sprintf("could not read %s: %v", filepath.Base(path), err)
	}
	if file.setsFramework || file.setsFrameworks || file.conditional || file.throughProperty || file.importsOtherFiles {
		return filepath.Base(path) + " can change it"
	}
	return ""
}

// effectiveTargetFrameworks returns the frameworks the files set together, the last value of each property counting.
// TargetFrameworks, when not empty, takes over from TargetFramework.
func effectiveTargetFrameworks(files []msbuildFile) string {
	framework, frameworks := "", ""
	for _, file := range files {
		if file.setsFramework {
			framework = file.targetFramework
		}
		if file.setsFrameworks {
			frameworks = file.targetFrameworks
		}
	}
	if strings.TrimSpace(frameworks) != "" {
		return frameworks
	}
	return framework
}

func highestTargetFramework(value string) (string, string) {
	if strings.TrimSpace(value) == "" {
		return "", "not set in the project file or " + directoryBuildPropsName
	}

	highest := ""
	highestMajor, highestMinor := -1, -1
	for framework := range strings.SplitSeq(value, ";") {
		framework = strings.TrimSpace(framework)
		major, minor, ok := targetFrameworkVersion(framework)
		if ok && (major > highestMajor || (major == highestMajor && minor > highestMinor)) {
			highest, highestMajor, highestMinor = framework, major, minor
		}
	}
	if highest == "" {
		return "", "no .NET framework doctor knows in " + strings.TrimSpace(value)
	}
	return highest, ""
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

// unknown says why the file keeps doctor from telling the framework, or nothing.
func (f *msbuildFile) unknown() string {
	switch {
	case f.conditional:
		return "set under a condition"
	case f.throughProperty:
		return "set through an MSBuild property"
	case f.importsOtherFiles:
		return "an MSBuild import can change it"
	}
	return ""
}

func readMSBuildFile(path string) (msbuildFile, error) {
	var file msbuildFile
	data, err := os.ReadFile(path) //nolint:gosec // The app's project file or a file MSBuild imports for it.
	if err != nil {
		return file, fmt.Errorf("read %s: %w", path, err)
	}

	decoder := xml.NewDecoder(bytes.NewReader(data))
	for {
		token, err := decoder.Token()
		if errors.Is(err, io.EOF) {
			return file, nil
		}
		if err != nil {
			return file, fmt.Errorf("read xml: %w", err)
		}

		switch element := token.(type) {
		case xml.EndElement:
			file.underConditionStack = file.underConditionStack[:len(file.underConditionStack)-1]
		case xml.StartElement:
			if err := file.start(decoder, element); err != nil {
				return file, err
			}
		}
	}
}

func (f *msbuildFile) start(decoder *xml.Decoder, element xml.StartElement) error {
	name := element.Name.Local
	underCondition := (len(f.underConditionStack) > 0 && f.underConditionStack[len(f.underConditionStack)-1]) ||
		hasCondition(element) ||
		name == "Otherwise"
	if name == "Import" || name == "Sdk" || (name == "Project" && importsOtherSDK(element)) {
		f.importsOtherFiles = true
	}
	if name != targetFrameworkElement && name != targetFrameworksElement {
		f.underConditionStack = append(f.underConditionStack, underCondition)
		return nil
	}

	var value string
	if err := decoder.DecodeElement(&value, &element); err != nil {
		return fmt.Errorf("read %s: %w", name, err)
	}
	switch {
	case underCondition:
		f.conditional = true
	case strings.ContainsAny(value, "$@%"):
		f.throughProperty = true
	case name == targetFrameworkElement:
		f.targetFramework, f.setsFramework = value, true
	default:
		f.targetFrameworks, f.setsFrameworks = value, true
	}
	return nil
}

// importsOtherSDK reports whether a Project element's Sdk attribute names an MSBuild SDK other than those that ship
// with .NET, which could set the target framework.
func importsOtherSDK(element xml.StartElement) bool {
	for _, attr := range element.Attr {
		if attr.Name.Local != "Sdk" {
			continue
		}
		for sdk := range strings.SplitSeq(attr.Value, ";") {
			name, _, _ := strings.Cut(strings.TrimSpace(sdk), "/")
			if name != "" && !strings.HasPrefix(strings.ToLower(name), netSDKPrefix) {
				return true
			}
		}
	}
	return false
}

func hasCondition(element xml.StartElement) bool {
	for _, attr := range element.Attr {
		if attr.Name.Local == "Condition" && strings.TrimSpace(attr.Value) != "" {
			return true
		}
	}
	return false
}
