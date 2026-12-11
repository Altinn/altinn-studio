//nolint:testpackage // These tests exercise the unexported dotnet probe without shelling out.
package doctor

import (
	"context"
	"errors"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

const (
	v9GlobalJSON = `{"sdk":{"version":"11.0.100","rollForward":"latestFeature","allowPrerelease":false}}`
	sdk10        = "10.0.401"
	sdk11        = "11.0.100"
	net11        = "net11.0"
)

// tempDir returns a temporary directory with symbolic links resolved, as dotnet reports the directories it searches
// on Linux and macOS, where the system's temporary directory can be a link.
func tempDir(t *testing.T) string {
	t.Helper()
	dir, err := filepath.EvalSymlinks(t.TempDir())
	if err != nil {
		t.Fatalf("resolve the temporary directory: %v", err)
	}
	return dir
}

// writeTestApp writes a v9 app with one project file targeting net11.0, and returns the app root.
func writeTestApp(t *testing.T) string {
	t.Helper()
	root := tempDir(t)
	project := `<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>`
	writeTestFile(t, filepath.Join(root, "App", "App.csproj"), project)
	return root
}

func writeTestFile(t *testing.T, path, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o750); err != nil {
		t.Fatalf("create %s: %v", filepath.Dir(path), err)
	}
	if err := os.WriteFile(path, []byte(content), 0o600); err != nil {
		t.Fatalf("write %s: %v", path, err)
	}
}

// dotnetService returns a service whose dotnet reports version in the app's project directory, or fails with err.
func dotnetService(t *testing.T, version string, err error) *Service {
	t.Helper()
	return &Service{
		debugf: func(string, ...any) {},
		versionOutput: func(context.Context, string, ...string) ([]byte, error) {
			t.Fatal("dotnet --version ran outside the app's project directory")
			return nil, errUnexpectedTool
		},
		dotnetVersionIn: func(_ context.Context, dir string) ([]byte, error) {
			if filepath.Base(dir) != "App" {
				t.Fatalf("dotnet --version ran in %s, want the app's project directory", dir)
			}
			if err != nil {
				return nil, err
			}
			return []byte(version + "\n"), nil
		},
	}
}

// exitCodeError is a dotnet that ran and exited with a status.
type exitCodeError int

func (e exitCodeError) Error() string { return "exit status " + strconv.Itoa(int(e)) }

func (e exitCodeError) ExitCode() int { return int(e) }

func foundApp(path string) *App {
	return &App{Path: path, DetectedVia: "applicationmetadata.json", Found: true}
}

func TestReadDotnetRequirement_TakesTheTargetFrameworkWhenNoGlobalJSONNamesAVersion(t *testing.T) {
	root := writeTestApp(t)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	want := DotnetRequirement{
		Project:         filepath.Join(root, "App", "App.csproj"),
		TargetFramework: net11,
		MinimumSDK:      "11.0",
	}
	if *requirement != want {
		t.Fatalf("readDotnetRequirement() = %#v, want %#v", *requirement, want)
	}
}

func TestReadDotnetRequirement_ReadsTheNearestGlobalJSON(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(filepath.Dir(root), "global.json"), `{"sdk":{"version":"8.0.100"}}`)
	writeTestFile(t, filepath.Join(root, "global.json"), v9GlobalJSON)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	if requirement.GlobalJSON != filepath.Join(root, "global.json") ||
		requirement.SDKVersion != sdk11 ||
		requirement.RollForward != "latestFeature" {
		t.Fatalf("readDotnetRequirement() = %#v, want the app root's global.json", *requirement)
	}
}

func TestReadDotnetRequirement_DefaultsRollForwardAsDotnetDoes(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), `{"sdk":{"version":"11.0.100"}}`)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	if requirement.RollForward != "patch" {
		t.Fatalf("readDotnetRequirement() RollForward = %q, want patch", requirement.RollForward)
	}
}

func TestReadDotnetRequirement_IgnoresAGlobalJSONWithoutAVersion(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), `{"msbuild-sdks":{"Some.Sdk":"1.0.0"}}`)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	if requirement.GlobalJSON != "" || requirement.SDKVersion != "" {
		t.Fatalf("readDotnetRequirement() = %#v, want no global.json requirement", *requirement)
	}
}

func TestReadDotnetRequirement_TakesTheHighestOfSeveralTargetFrameworks(t *testing.T) {
	root := tempDir(t)
	writeTestFile(t, filepath.Join(root, "App", "App.csproj"), `<Project>
  <PropertyGroup>
    <TargetFrameworks>net8.0;net11.0;netstandard2.0</TargetFrameworks>
  </PropertyGroup>
</Project>`)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	if requirement.TargetFramework != net11 || requirement.MinimumSDK != "11.0" {
		t.Fatalf("readDotnetRequirement() = %#v, want net11.0", *requirement)
	}
}

func TestProbeDotnet_InsideAnApp_PassesAnSDKThatBuildsItsFramework(t *testing.T) {
	root := writeTestApp(t)

	for _, version := range []string{sdk11, "11.0.100-rc.2.26504.105", "12.0.100"} {
		value, requirement, err := dotnetService(t, version, nil).probeDotnet(t.Context(), foundApp(root))
		if err != nil {
			t.Fatalf("probeDotnet() with SDK %s error = %v", version, err)
		}
		if value != version || requirement == nil || requirement.TargetFramework != net11 {
			t.Fatalf("probeDotnet() with SDK %s = %q, %#v", version, value, requirement)
		}
	}
}

func TestProbeDotnet_InsideAnApp_FailsAnSDKOlderThanItsFramework(t *testing.T) {
	root := writeTestApp(t)

	value, requirement, err := dotnetService(t, sdk10, nil).probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, errDotnetTooOldForApp) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, errDotnetTooOldForApp)
	}
	if !strings.Contains(err.Error(), "net11.0 needs SDK 11.0 or later") {
		t.Fatalf("probeDotnet() error = %q, want it to name the SDK the app needs", err)
	}
	if value != sdk10 || requirement == nil {
		t.Fatalf("probeDotnet() = %q, %#v", value, requirement)
	}
}

func TestProbeDotnet_InsideAnApp_NamesTheGlobalJSONVersionNoSDKMatches(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), v9GlobalJSON)

	value, requirement, err := dotnetService(t, "", exitCodeError(155)).probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, ErrDotnetNoGlobalJSONMatch) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetNoGlobalJSONMatch)
	}
	if !strings.Contains(err.Error(), "requests 11.0.100 with rollForward latestFeature") {
		t.Fatalf("probeDotnet() error = %q, want it to name the requested version", err)
	}
	if value != "" || requirement == nil || requirement.SDKVersion != sdk11 {
		t.Fatalf("probeDotnet() = %q, %#v", value, requirement)
	}
}

func TestProbeDotnet_InsideAnApp_TellsWhyDotnetGaveNoVersion(t *testing.T) {
	tests := []struct {
		dotnetErr error
		wantErr   error
		name      string
	}{
		{
			name:      "not on PATH",
			dotnetErr: &exec.Error{Name: "dotnet", Err: exec.ErrNotFound},
			wantErr:   ErrDotnetNotFound,
		},
		{name: "resolver on Windows", dotnetErr: exitCodeError(0x8000809b), wantErr: ErrDotnetNoGlobalJSONMatch},
		{name: "other failure", dotnetErr: exitCodeError(1), wantErr: nil},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := writeTestApp(t)
			writeTestFile(t, filepath.Join(root, "global.json"), v9GlobalJSON)

			_, _, err := dotnetService(t, "", tt.dotnetErr).probeDotnet(t.Context(), foundApp(root))
			if err == nil {
				t.Fatal("probeDotnet() error = nil")
			}
			for _, known := range []error{ErrDotnetNotFound, ErrDotnetNoGlobalJSONMatch} {
				if errors.Is(err, known) != errors.Is(known, tt.wantErr) {
					t.Fatalf("probeDotnet() error = %v, want %v", err, tt.wantErr)
				}
			}
		})
	}
}

func TestProbeDotnet_InsideAnAppWithoutAGlobalJSONVersion_ReportsNoSDKAsNotFound(t *testing.T) {
	root := writeTestApp(t)

	_, _, err := dotnetService(t, "", exitCodeError(155)).probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, ErrDotnetNotFound) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetNotFound)
	}
}

func TestProbeDotnet_InsideAnApp_DoesNotRunAnSDKFromGlobalJSONPaths(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "App", "global.json"), `{"sdk":{"paths":[".dotnet","$host$"]}}`)
	svc := dotnetService(t, sdk10, nil)
	svc.dotnetVersionIn = func(context.Context, string) ([]byte, error) {
		t.Fatal("dotnet --version ran for a global.json with sdk.paths")
		return nil, errUnexpectedTool
	}

	_, requirement, err := svc.probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, ErrDotnetSDKPaths) || !strings.Contains(err.Error(), `lists ".dotnet"`) {
		t.Fatalf("probeDotnet() error = %v, want %v naming the path", err, ErrDotnetSDKPaths)
	}
	if requirement == nil || requirement.GlobalJSON != filepath.Join(root, "App", "global.json") {
		t.Fatalf("probeDotnet() requirement = %#v, want the global.json", requirement)
	}
}

func TestProbeDotnet_InsideAnApp_RunsDotnetWhenSDKPathsNameOnlyTheInstallation(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), `{"sdk":{"paths":["$host$"]}}`)

	value, _, err := dotnetService(t, sdk11, nil).probeDotnet(t.Context(), foundApp(root))
	if err != nil || value != sdk11 {
		t.Fatalf("probeDotnet() = %q, %v; want 11.0.100", value, err)
	}
}

func TestProbeDotnet_OutsideAnApp_DoesNotRunAnSDKFromGlobalJSONPaths(t *testing.T) {
	dir := tempDir(t)
	writeTestFile(t, filepath.Join(dir, "global.json"), `{"sdk":{"version":"11.0.100","paths":["sdk"]}}`)
	t.Chdir(dir)
	svc := &Service{
		debugf: func(string, ...any) {},
		versionOutput: func(context.Context, string, ...string) ([]byte, error) {
			t.Fatal("dotnet --version ran for a global.json with sdk.paths")
			return nil, errUnexpectedTool
		},
	}

	_, _, err := svc.probeDotnet(t.Context(), &App{Found: false})
	if !errors.Is(err, ErrDotnetSDKPaths) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetSDKPaths)
	}
}

func TestReadDotnetRequirement_ReadsATargetFrameworkFromDirectoryBuildProps(t *testing.T) {
	root := tempDir(t)
	writeTestFile(t, filepath.Join(root, "App", "App.csproj"), `<Project Sdk="Microsoft.NET.Sdk.Web" />`)
	writeTestFile(t, filepath.Join(root, "Directory.Build.props"), `<Project>
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
</Project>`)

	requirement, err := readDotnetRequirement(root)
	if err != nil {
		t.Fatalf("readDotnetRequirement() error = %v", err)
	}
	if requirement.TargetFramework != net11 || requirement.MinimumSDK != "11.0" {
		t.Fatalf("readDotnetRequirement() = %#v, want net11.0 from Directory.Build.props", *requirement)
	}
}

// noDotnet returns a service that fails the test if it runs dotnet.
func noDotnet(t *testing.T) *Service {
	t.Helper()
	return &Service{
		debugf: func(string, ...any) {},
		versionOutput: func(context.Context, string, ...string) ([]byte, error) {
			t.Fatal("dotnet --version ran")
			return nil, errUnexpectedTool
		},
		dotnetVersionIn: func(context.Context, string) ([]byte, error) {
			t.Fatal("dotnet --version ran")
			return nil, errUnexpectedTool
		},
	}
}

func TestProbeDotnet_InsideAnApp_ReportsAFrameworkDoctorCannotTellAsUnknown(t *testing.T) {
	const plainProject = `<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>`
	tests := []struct {
		files map[string]string
		name  string
	}{
		{name: "set for Release only", files: map[string]string{"App/App.csproj": `<Project>
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <PropertyGroup Condition="'$(Configuration)' == 'Release'"><TargetFramework>net11.0</TargetFramework></PropertyGroup>
</Project>`}},
		{name: "set for Debug only", files: map[string]string{"App/App.csproj": `<Project>
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <PropertyGroup><TargetFramework Condition="'$(Configuration)' == 'Debug'">net11.0</TargetFramework></PropertyGroup>
</Project>`}},
		{name: "set in a Choose", files: map[string]string{"App/App.csproj": `<Project>
  <Choose>
    <When Condition="'$(OS)' == 'Windows_NT'"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></When>
    <Otherwise><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Otherwise>
  </Choose>
</Project>`}},
		{name: "set through a property", files: map[string]string{"App/App.csproj": `<Project>
  <PropertyGroup><TargetFramework>$(AppTargetFramework)</TargetFramework></PropertyGroup>
</Project>`}},
		{name: "an import after it", files: map[string]string{"App/App.csproj": `<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <Import Project="framework.props" />
</Project>`}},
		{name: "a third-party MSBuild SDK", files: map[string]string{"App/App.csproj": `<Project Sdk="Some.Sdk/1.0.0">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>`}},
		{name: "Directory.Build.props imports another file", files: map[string]string{
			"App/App.csproj":        plainProject,
			"Directory.Build.props": `<Project><Import Project="../Directory.Build.props" /></Project>`,
		}},
		{name: "Directory.Build.targets sets it", files: map[string]string{
			"App/App.csproj":          plainProject,
			"Directory.Build.targets": `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>`,
		}},
		{name: "Directory.Build.targets sets it for Release only", files: map[string]string{
			"App/App.csproj": plainProject,
			"Directory.Build.targets": `<Project>
  <PropertyGroup Condition="'$(Configuration)' == 'Release'"><TargetFramework>net11.0</TargetFramework></PropertyGroup>
</Project>`,
		}},
		{name: "the project's user file sets it", files: map[string]string{
			"App/App.csproj":      plainProject,
			"App/App.csproj.user": `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>`,
		}},
		{name: "Directory.Build.rsp adds to the command line", files: map[string]string{
			"App/App.csproj":      plainProject,
			"Directory.Build.rsp": "-p:TargetFramework=net11.0",
		}},
		{
			name:  "set nowhere doctor reads",
			files: map[string]string{"App/App.csproj": `<Project Sdk="Microsoft.NET.Sdk.Web" />`},
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := tempDir(t)
			for name, content := range tt.files {
				writeTestFile(t, filepath.Join(root, filepath.FromSlash(name)), content)
			}

			value, requirement, err := dotnetService(t, sdk10, nil).probeDotnet(t.Context(), foundApp(root))
			if !errors.Is(err, ErrDotnetTargetFrameworkUnknown) {
				t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetTargetFrameworkUnknown)
			}
			if value != sdk10 || requirement == nil || requirement.TargetFramework != "" ||
				requirement.TargetFrameworkUnknown == "" {
				t.Fatalf("probeDotnet() = %q, %#v; want the SDK and why the framework is unknown", value, requirement)
			}
		})
	}
}

func TestProbeDotnet_InsideAnAppWithAnUnknownFramework_PassesAnSDKThatBuildsEveryAppVersion(t *testing.T) {
	root := tempDir(t)
	writeTestFile(t, filepath.Join(root, "App", "App.csproj"), `<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
  <Import Project="shared.targets" />
</Project>`)

	value, requirement, err := dotnetService(t, sdk11, nil).probeDotnet(t.Context(), foundApp(root))
	if err != nil {
		t.Fatalf("probeDotnet() error = %v, want nil", err)
	}
	if value != sdk11 || requirement == nil || requirement.TargetFrameworkUnknown == "" {
		t.Fatalf("probeDotnet() = %q, %#v; want the SDK and why the framework is unknown", value, requirement)
	}
}

func TestProbeDotnet_InsideAnAppWithAnUnknownFramework_FailsAnSDKOlderThanAnyAppNeeds(t *testing.T) {
	root := tempDir(t)
	writeTestFile(t, filepath.Join(root, "App", "App.csproj"), `<Project Sdk="Microsoft.NET.Sdk.Web" />`)

	_, _, err := dotnetService(t, "7.0.410", nil).probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, errDotnetVersionTooOld) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, errDotnetVersionTooOld)
	}
}

func TestReadDotnetRequirement_TakesTheLastValueMSBuildSets(t *testing.T) {
	tests := []struct {
		files map[string]string
		name  string
		want  string
	}{
		{name: "set twice in the project", want: "net10.0", files: map[string]string{"App/App.csproj": `<Project>
  <PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup>
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
</Project>`}},
		{name: "project over Directory.Build.props", want: "net10.0", files: map[string]string{
			"App/App.csproj":        `<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>`,
			"Directory.Build.props": `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>`,
		}},
		{name: "Directory.Packages.props over Directory.Build.props", want: net11, files: map[string]string{
			"App/App.csproj":           `<Project Sdk="Microsoft.NET.Sdk.Web" />`,
			"Directory.Build.props":    `<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>`,
			"Directory.Packages.props": `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>`,
		}},
		{name: "a user file that leaves the framework alone", want: net11, files: map[string]string{
			"App/App.csproj":      `<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>`,
			"App/App.csproj.user": `<Project><PropertyGroup><ActiveDebugProfile>http</ActiveDebugProfile></PropertyGroup></Project>`,
		}},
		{
			name: "TargetFrameworks from Directory.Build.props over TargetFramework",
			want: net11,
			files: map[string]string{
				"App/App.csproj":        `<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>`,
				"Directory.Build.props": `<Project><PropertyGroup><TargetFrameworks>net8.0;net11.0</TargetFrameworks></PropertyGroup></Project>`,
			},
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := tempDir(t)
			for name, content := range tt.files {
				writeTestFile(t, filepath.Join(root, filepath.FromSlash(name)), content)
			}

			requirement, err := readDotnetRequirement(root)
			if err != nil {
				t.Fatalf("readDotnetRequirement() error = %v", err)
			}
			if requirement.TargetFramework != tt.want {
				t.Fatalf("readDotnetRequirement() = %#v, want %s", *requirement, tt.want)
			}
		})
	}
}

func TestProbeDotnet_InsideAnApp_DoesNotRunDotnetForAGlobalJSONItReadsDifferentlyFromDotnet(t *testing.T) {
	tests := []struct {
		wantErr    error
		name       string
		globalJSON string
	}{
		{
			name:       "comments",
			globalJSON: "{ // local SDK\n  \"sdk\": { /* here */ \"paths\": [\".dotnet\"] } }",
			wantErr:    ErrDotnetSDKPaths,
		},
		{
			name:       "text after the object",
			globalJSON: `{"sdk":{"paths":[".dotnet"]}} not json`,
			wantErr:    ErrDotnetSDKPaths,
		},
		{
			name:       "a later sdk member that only names the installation",
			globalJSON: `{"sdk":{"paths":[".dotnet"]},"sdk":{"paths":["$host$"]}}`,
			wantErr:    ErrDotnetSDKPaths,
		},
		{name: "other letter case", globalJSON: `{"SDK":{"Paths":[".dotnet"]}}`, wantErr: ErrDotnetSDKPaths},
		{name: "spaces around $host$", globalJSON: `{"sdk":{"paths":[" $host$ "]}}`, wantErr: ErrDotnetSDKPaths},
		{
			name:       "an empty entry, the global.json's own directory",
			globalJSON: `{"sdk":{"paths":[""]}}`,
			wantErr:    ErrDotnetSDKPaths,
		},
		{name: "an escaped member name", globalJSON: `{"sdk":{"pa\u0074hs":[".dotnet"]}}`, wantErr: ErrDotnetSDKPaths},
		{
			name:       "a byte order mark",
			globalJSON: "\xef\xbb\xbf" + `{"sdk":{"paths":[".dotnet"]}}`,
			wantErr:    ErrDotnetSDKPaths,
		},
		{name: "paths that are not a list", globalJSON: `{"sdk":{"paths":".dotnet"}}`, wantErr: ErrDotnetSDKPaths},
		{
			name:       "a trailing comma",
			globalJSON: `{"sdk":{"paths":[".dotnet"],}}`,
			wantErr:    ErrDotnetGlobalJSONUnreadable,
		},
		{name: "a comment that is not closed", globalJSON: `{"sdk":{} /* `, wantErr: ErrDotnetGlobalJSONUnreadable},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			root := writeTestApp(t)
			writeTestFile(t, filepath.Join(root, "global.json"), tt.globalJSON)

			_, requirement, err := noDotnet(t).probeDotnet(t.Context(), foundApp(root))
			if !errors.Is(err, tt.wantErr) {
				t.Fatalf("probeDotnet() error = %v, want %v", err, tt.wantErr)
			}
			if requirement == nil || requirement.GlobalJSON != filepath.Join(root, "global.json") {
				t.Fatalf("probeDotnet() requirement = %#v, want the global.json", requirement)
			}
		})
	}
}

func TestReadDotnetRequirement_ReadsAGlobalJSONWithCommentsAsDotnetDoes(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), "\xef\xbb\xbf"+`{
  // The SDK the app builds with.
  "sdk": { "version": "11.0.100", /* and newer */ "rollForward": "latestFeature", "paths": ["$host$"] },
  "Sdk": { "version": "8.0.100" }
}`)

	requirement, err := readDotnetRequirement(root)
	if err != nil || requirement.globalJSONErr != nil {
		t.Fatalf("readDotnetRequirement() = %#v, %v", requirement, err)
	}
	if requirement.SDKVersion != sdk11 || requirement.RollForward != "latestFeature" {
		t.Fatalf("readDotnetRequirement() = %#v, want the version of the first sdk member", *requirement)
	}
}

// linkedApp writes an app in a repository whose global.json selects SDKs from sdk.paths, and returns a path to the
// app through a symbolic link from outside the repository.
func linkedApp(t *testing.T) string {
	t.Helper()
	base := tempDir(t)
	repo := filepath.Join(base, "repo")
	writeTestFile(t, filepath.Join(repo, "global.json"), `{"sdk":{"paths":[".dotnet"]}}`)
	writeTestFile(t, filepath.Join(repo, "app", "App", "App.csproj"), `<Project Sdk="Microsoft.NET.Sdk.Web" />`)
	link := filepath.Join(base, "links", "app")
	if err := os.MkdirAll(filepath.Dir(link), 0o750); err != nil {
		t.Fatalf("create %s: %v", filepath.Dir(link), err)
	}
	if err := os.Symlink(filepath.Join(repo, "app"), link); err != nil {
		t.Skipf("cannot create a symbolic link here: %v", err)
	}
	return link
}

func TestProbeDotnet_InsideAnAppOpenedThroughASymbolicLink_ChecksTheGlobalJSONDotnetFinds(t *testing.T) {
	_, _, err := noDotnet(t).probeDotnet(t.Context(), foundApp(linkedApp(t)))
	if !errors.Is(err, ErrDotnetSDKPaths) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetSDKPaths)
	}
}

func TestProbeDotnet_OutsideAnAppInAFolderOpenedThroughASymbolicLink_ChecksTheGlobalJSONDotnetFinds(t *testing.T) {
	t.Chdir(linkedApp(t))

	_, _, err := noDotnet(t).probeDotnet(t.Context(), &App{Found: false})
	if !errors.Is(err, ErrDotnetSDKPaths) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetSDKPaths)
	}
}

func TestProbeDotnet_OutsideAnApp_DoesNotRunDotnetForAGlobalJSONItCannotRead(t *testing.T) {
	dir := tempDir(t)
	writeTestFile(t, filepath.Join(dir, "global.json"), `{"sdk":{"paths":[".dotnet"],}}`)
	t.Chdir(dir)

	_, _, err := noDotnet(t).probeDotnet(t.Context(), &App{Found: false})
	if !errors.Is(err, ErrDotnetGlobalJSONUnreadable) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, ErrDotnetGlobalJSONUnreadable)
	}
}

func TestProbeDotnet_InsideAnApp_FailsAGlobalJSONThatSelectsAnSDKTooOldForTheFramework(t *testing.T) {
	root := writeTestApp(t)
	writeTestFile(t, filepath.Join(root, "global.json"), `{"sdk":{"version":"`+sdk10+`"}}`)

	_, requirement, err := dotnetService(t, sdk10, nil).probeDotnet(t.Context(), foundApp(root))
	if !errors.Is(err, errDotnetTooOldForApp) {
		t.Fatalf("probeDotnet() error = %v, want %v", err, errDotnetTooOldForApp)
	}
	if requirement == nil || requirement.SDKVersion != sdk10 {
		t.Fatalf("probeDotnet() requirement = %#v, want the global.json version", requirement)
	}
}

func TestProbeDotnet_OutsideAnApp_ChecksTheLowestSDKAnyAppNeeds(t *testing.T) {
	for version, wantOK := range map[string]bool{"7.0.410": false, "8.0.100": true, sdk10: true} {
		svc := &Service{
			debugf: func(string, ...any) {},
			versionOutput: func(_ context.Context, name string, _ ...string) ([]byte, error) {
				if name != dotnetTool {
					return nil, errUnexpectedTool
				}
				return []byte(version), nil
			},
			dotnetVersionIn: func(context.Context, string) ([]byte, error) {
				t.Fatal("dotnet --version ran in a project directory outside an app")
				return nil, errUnexpectedTool
			},
		}

		value, requirement, err := svc.probeDotnet(t.Context(), &App{Found: false})
		if (err == nil) != wantOK {
			t.Fatalf("probeDotnet() with SDK %s error = %v, want ok %t", version, err, wantOK)
		}
		if value != version || requirement != nil {
			t.Fatalf("probeDotnet() with SDK %s = %q, %#v", version, value, requirement)
		}
	}
}

func TestProbeDotnet_InsideAnAppWithoutAReadableProject_FallsBackToTheGeneralCheck(t *testing.T) {
	root := tempDir(t)
	svc := &Service{
		debugf: func(string, ...any) {},
		versionOutput: func(context.Context, string, ...string) ([]byte, error) {
			return []byte(sdk10), nil
		},
	}

	value, requirement, err := svc.probeDotnet(t.Context(), foundApp(root))
	if err != nil || value != sdk10 || requirement != nil {
		t.Fatalf("probeDotnet() = %q, %#v, %v; want the general check", value, requirement, err)
	}
}

func TestSdkBuildsFramework(t *testing.T) {
	tests := []struct {
		version string
		minimum string
		want    bool
	}{
		{sdk11, "11.0", true},
		{"11.0.100-rc.2.26504.105", "11.0", true},
		{sdk10, "11.0", false},
		{"8.0.416", "8.0", true},
		{sdk10, "8.0", true},
		{"garbage", "11.0", false},
	}
	for _, tt := range tests {
		if got := sdkBuildsFramework(tt.version, tt.minimum); got != tt.want {
			t.Errorf("sdkBuildsFramework(%q, %q) = %t, want %t", tt.version, tt.minimum, got, tt.want)
		}
	}
}
