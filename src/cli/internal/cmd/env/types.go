// Package env defines contracts shared by env command implementations.
package env

import (
	"context"
	"errors"
)

// ErrAlreadyStopped is returned when a runtime has no resources to stop.
var ErrAlreadyStopped = errors.New("environment already stopped")

// Env manages a development environment lifecycle.
type Env interface {
	Preflight(ctx context.Context, opts UpOptions) error
	Up(ctx context.Context, opts UpOptions) error
	Down(ctx context.Context) error
	Logs(ctx context.Context, opts LogsOptions) error
	Name() string
}

// Installer optionally extends Env with install-time local filesystem setup.
type Installer interface {
	OnInstall(ctx context.Context) error
}

// Resetter optionally extends Env with destructive persisted-data reset support.
type Resetter interface {
	Reset(ctx context.Context) error
}

// UpOptions configures environment startup.
type UpOptions struct {
	// Started, when set, is called once the environment runs, before a foreground env up streams its logs.
	Started func()
	// GuardStop, when set, decides whether a foreground env up that is interrupted stops the environment: it calls
	// stop, or leaves the environment running.
	GuardStop         func(ctx context.Context, stop func(context.Context) error) error
	Detach            bool
	DevWorkflowEngine bool
	Monitoring        bool
	OpenBrowser       bool
	PgAdmin           bool
	// Port is the host port to serve the environment on (env up --port). Zero keeps the port it was last started
	// with.
	Port int
}

// LogsOptions configures log streaming.
type LogsOptions struct {
	Component string
	Follow    bool
	JSON      bool
}
