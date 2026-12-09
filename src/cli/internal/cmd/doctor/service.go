// Package doctor contains command-specific doctor application logic.
package doctor

import (
	"context"
	"errors"
	"fmt"
	"os/exec"
	"sort"
	"strings"

	"altinn.studio/devenv/pkg/container"
	"altinn.studio/devenv/pkg/processutil"
	"altinn.studio/studioctl/internal/auth"
	envlocaltest "altinn.studio/studioctl/internal/cmd/env/localtest"
	"altinn.studio/studioctl/internal/config"
	repocontext "altinn.studio/studioctl/internal/context"
)

const (
	minDotnetMajorVersion = 8
	hoursPerDay           = 24
	unknownValue          = "unknown"

	// minWindowsBuild is Windows 10 1803, first version with AF_UNIX support.
	minWindowsBuild = 17134

	// minWindowsVersionParts is the minimum number of parts in a Windows version string (major.minor.build).
	minWindowsVersionParts = 3

	// Disk check levels.
	diskLevelOK    = "ok"
	diskLevelInfo  = "info"
	diskLevelWarn  = "warn"
	diskLevelError = "error"
)

var (
	errDotnetVersionTooOld = errors.New("dotnet version too old")
	errNoContainerRuntime  = errors.New("no container runtime found")
	errPodmanVersionDiff   = errors.New("podman client/server version mismatch")
	errUnsupportedCommand  = errors.New("unsupported command")
	errWindowsVersionOld   = errors.New("windows version too old")
	errWindowsVersionUnk   = errors.New("windows version unknown")
)

// Service contains doctor application logic.
type Service struct {
	cfg             *config.Config
	debugf          func(format string, args ...any)
	lookPath        func(file string) (string, error)
	versionOutput   func(ctx context.Context, name string, args ...string) ([]byte, error)
	dotnetVersionIn func(ctx context.Context, dir string) ([]byte, error)
	containerDetect func(ctx context.Context) (container.ContainerClient, error)
}

// Report is the doctor application-layer output model.
type Report struct {
	CLI           *CLI                           `json:"cli"`
	Prerequisites *Prerequisites                 `json:"prerequisites"`
	Auth          *Auth                          `json:"auth"`
	App           *App                           `json:"app"`
	Disk          *Disk                          `json:"disk"`
	LocaltestEnv  *envlocaltest.DiagnosticReport `json:"localtestEnv"`
	System        *System                        `json:"system"`
}

// CLI contains CLI version metadata for doctor output.
type CLI struct {
	Version string `json:"version"`
}

// System contains environment and terminal metadata for doctor output.
type System struct {
	OS           string `json:"os"`
	Architecture string `json:"architecture"`
	OSName       string `json:"osName,omitempty"`
	OSVersion    string `json:"osVersion,omitempty"`
	Terminal     string `json:"terminal"`
	ColorEnabled bool   `json:"colorEnabled"`
	TTY          bool   `json:"tty"`
}

// Check represents a boolean check result with optional error text.
type Check struct {
	Error string `json:"error,omitempty"`
	OK    bool   `json:"ok"`
}

// Prerequisites contains prerequisite check details. Inside an app, Dotnet checks the SDK the app needs, which
// DotnetRequirement describes; outside one it checks the lowest SDK any app needs, and DotnetRequirement is nil.
type Prerequisites struct {
	DotnetValue       string             `json:"-"`
	ContainerValue    string             `json:"-"`
	WindowsValue      string             `json:"-"`
	ContainerResolved string             `json:"containerResolved,omitempty"`
	ContainerHost     string             `json:"containerHost,omitempty"`
	ContainerClient   string             `json:"containerClient,omitempty"`
	ContainerServer   string             `json:"containerServer,omitempty"`
	ContainerTools    []ContainerTool    `json:"containerTools,omitempty"`
	Windows           *Check             `json:"windows,omitempty"`
	DotnetRequirement *DotnetRequirement `json:"dotnetRequirement,omitempty"`
	// DotnetErr is why Dotnet failed, for the text output to tell the failures apart.
	DotnetErr error `json:"-"`
	Dotnet    Check `json:"dotnet"`
	Container Check `json:"container"`
}

// ContainerTool describes one detected container-related tool on PATH.
type ContainerTool struct {
	Name    string `json:"name"`
	Version string `json:"version,omitempty"`
}

// Auth contains authentication status summary for configured environments.
type Auth struct {
	Error        string    `json:"error,omitempty"`
	Environments []AuthEnv `json:"environments"`
	LoggedIn     bool      `json:"loggedIn"`
}

// AuthEnv contains credential summary for one environment.
type AuthEnv struct {
	Env      string `json:"env"`
	Host     string `json:"host"`
	Username string `json:"username"`
}

// App contains app detection result for the current working directory.
type App struct {
	Path        string `json:"path,omitempty"`
	DetectedVia string `json:"detectedVia,omitempty"`
	Error       string `json:"error,omitempty"`
	Found       bool   `json:"found"`
}

// Disk contains filesystem and local state validation results, and how much space that state takes.
type Disk struct {
	Checks    []DiskCheck `json:"checks"`
	Usage     []DiskUsage `json:"usage"`
	HasIssues bool        `json:"hasIssues"`
}

// DiskCheck is one disk/state check entry.
type DiskCheck struct {
	ID      string `json:"id"`
	Level   string `json:"level"`
	Path    string `json:"path,omitempty"`
	Message string `json:"message"`
}

// New creates a new doctor service. The prerequisites and the environment's diagnostics both use the container
// runtime client connect returns, which belongs to connect's owner.
func New(
	cfg *config.Config,
	debugf func(format string, args ...any),
	connect func(ctx context.Context) (container.ContainerClient, error),
) *Service {
	if debugf == nil {
		debugf = func(string, ...any) {}
	}
	return &Service{
		cfg:             cfg,
		debugf:          debugf,
		lookPath:        exec.LookPath,
		versionOutput:   commandVersionOutput,
		dotnetVersionIn: dotnetVersionInDir,
		containerDetect: connect,
	}
}

// BuildReport builds a doctor report from system state.
func (s *Service) BuildReport(ctx context.Context) Report {
	appReport := s.buildApp(ctx)
	return Report{
		CLI:           &CLI{Version: s.cfg.Version.String()},
		System:        buildSystem(ctx),
		Prerequisites: s.collectPrerequisites(ctx, appReport),
		Auth:          s.buildAuth(),
		App:           appReport,
		Disk:          s.buildDisk(appReport),
		LocaltestEnv:  s.buildLocaltestEnv(ctx),
	}
}

// HasIssues reports whether the report indicates actionable problems.
func (s *Service) HasIssues(report Report) bool {
	if report.Prerequisites == nil {
		return true
	}
	if !report.Prerequisites.Dotnet.OK || !report.Prerequisites.Container.OK {
		return true
	}
	if report.Prerequisites.Windows != nil && !report.Prerequisites.Windows.OK {
		return true
	}
	if report.App == nil {
		return true
	}
	if report.App.Error != "" {
		return true
	}
	if report.Disk != nil && report.Disk.HasIssues {
		return true
	}
	return report.LocaltestEnv == nil || report.LocaltestEnv.HasIssues
}

func (s *Service) lookupPath(file string) (string, error) {
	if s != nil && s.lookPath != nil {
		return s.lookPath(file)
	}

	path, err := exec.LookPath(file)
	if err != nil {
		return "", fmt.Errorf("lookup %s in PATH: %w", file, err)
	}
	return path, nil
}

func (s *Service) runVersionOutput(ctx context.Context, name string, args ...string) ([]byte, error) {
	switch name {
	case "dotnet", "docker", "podman", "colima":
		if len(args) == 0 {
			args = []string{"--version"}
		}
		if s != nil && s.versionOutput != nil {
			return s.versionOutput(ctx, name, args...)
		}
		return commandVersionOutput(ctx, name, args...)
	default:
		return nil, fmt.Errorf("%w: %s", errUnsupportedCommand, name)
	}
}

func commandVersionOutput(ctx context.Context, name string, args ...string) ([]byte, error) {
	output, err := processutil.CommandContext(ctx, name, args...).Output()
	if err != nil {
		return nil, fmt.Errorf("run %s %s: %w", name, strings.Join(args, " "), err)
	}
	return output, nil
}

func (s *Service) buildAuth() *Auth {
	var authReport Auth
	authReport.Environments = []AuthEnv{}

	creds, err := auth.LoadCredentials(s.cfg.Home)
	if err != nil {
		authReport.Error = fmt.Sprintf("error loading credentials: %v", err)
		return &authReport
	}

	envNames := creds.EnvNames()
	sort.Strings(envNames)
	envs := make([]AuthEnv, 0, len(envNames))
	for _, env := range envNames {
		envCreds, err := creds.Get(env)
		if err != nil {
			continue
		}
		envs = append(envs, AuthEnv{
			Env:      env,
			Host:     envCreds.Host,
			Username: envCreds.Username,
		})
	}

	authReport.Environments = envs
	authReport.LoggedIn = len(envs) > 0
	return &authReport
}

func (s *Service) buildApp(ctx context.Context) *App {
	var appReport App

	result, err := repocontext.DetectFromCwd(ctx, "")
	if err != nil {
		appReport.Error = fmt.Sprintf("detecting app: %v", err)
		return &appReport
	}
	if !result.InAppRepo {
		return &appReport
	}

	appReport.Found = true
	appReport.Path = result.AppRoot
	appReport.DetectedVia = result.AppDetectedFrom.String()
	return &appReport
}

func errorString(err error) string {
	if err == nil {
		return ""
	}
	return err.Error()
}
