package app

import (
	"errors"
	"fmt"
	"os"
	"strconv"
	"strings"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"

	"altinn.studio/studioctl/internal/osutil"
)

// LocalSetup is the setup a local run gives an app: the one v8 apps have, or a runtime version's, as a deploy of the
// same app would get it. An app gets exactly one.
type LocalSetup struct {
	// RuntimeVersion is the runtime version, or zero for the setup v8 apps have.
	RuntimeVersion app.RuntimeVersion
}

// V8Setup is the setup of an app without a runtime version.
func V8Setup() LocalSetup { return LocalSetup{RuntimeVersion: 0} }

// RuntimeVersionSetup is the setup of an app on runtime version n.
func RuntimeVersionSetup(n int) LocalSetup { return LocalSetup{RuntimeVersion: app.RuntimeVersion(n)} }

// IsV8 is whether the setup is the one v8 apps have.
func (s LocalSetup) IsV8() bool { return s.RuntimeVersion == 0 }

// String names the setup for a person.
func (s LocalSetup) String() string {
	if s.IsV8() {
		return "the setup of an app without a runtime version (v8)"
	}
	return "runtime version " + strconv.Itoa(int(s.RuntimeVersion))
}

var (
	// ErrUnknownRuntimeVersion is a runtime version this studioctl's contract does not have.
	ErrUnknownRuntimeVersion = errors.New("this studioctl doesn't know the runtime version; update studioctl")
	errUnknownStartupValue   = errors.New("this studioctl can't choose a startup value; update studioctl")
)

// Find returns the contract's setup of the runtime version.
func (s LocalSetup) Find() (app.RuntimeVersionSetup, error) {
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		return app.RuntimeVersionSetup{}, fmt.Errorf("read the app contract: %w", err)
	}
	setup, ok := contract.Find(s.RuntimeVersion)
	if !ok {
		return app.RuntimeVersionSetup{}, fmt.Errorf("%w: %d", ErrUnknownRuntimeVersion, s.RuntimeVersion)
	}
	return setup, nil
}

// localChoices are the values studioctl chooses for a run, where the contract leaves a startup value to it.
type localChoices struct {
	runtimeDir   string
	keysDir      string
	otlpEndpoint string
	// kestrelURL is where the app listens: on the loopback address in a native run, and on every interface in a
	// container, on the port studioctl leads to it.
	kestrelURL string
}

// The startup values the contract leaves to studioctl in a local run.
const (
	envRuntimeDirectory = "ALTINN_RUNTIME_DIRECTORY"
	envOTLPEndpointName = envOTLPEndpoint
)

// value is what studioctl chooses for a startup value, and false when it leaves it unset.
func (c localChoices) value(name string) (string, bool, error) {
	switch name {
	case envRuntimeDirectory:
		return c.runtimeDir, true, nil
	case EnvKeysDirectory:
		return c.keysDir, c.keysDir != "", nil
	case envOTLPEndpointName:
		return c.otlpEndpoint, c.otlpEndpoint != "", nil
	case envKestrelURL:
		return c.kestrelURL, c.kestrelURL != "", nil
	default:
		return "", false, fmt.Errorf("%w: %s", errUnknownStartupValue, name)
	}
}

// newRuntimeVersionRunEnv builds the environment an app on a runtime version is started with: the startup values of
// its setup, from the contract's local run values, and the variables studioctl sets on every run. A startup value
// from the contract overrides the shell, since the setup is the contract's to state, apart from the OTLP endpoint,
// which the shell may choose as it may for a v8 app.
func newRuntimeVersionRunEnv(
	current []string,
	setup app.RuntimeVersionSetup,
	appID string,
	choices localChoices,
) ([]string, error) {
	env := newAppEnv(current)
	env.values[envAppRun] = "1"
	if shell := env.values[envOTLPEndpoint]; shell != "" {
		choices.otlpEndpoint = shell
	}

	org, appName, _ := strings.Cut(appID, "/")
	placeholders := strings.NewReplacer(
		"{org}", org,
		"{app}", appName,
		"{appVersion}", localAppVersion,
		"{runtimeVersion}", strconv.Itoa(int(setup.Version)),
	)
	for _, startup := range setup.StartupValues {
		source := startup.LocalRun
		if source == nil {
			continue
		}
		switch {
		case source.Value != nil:
			env.values[startup.Name] = *source.Value
		case source.Format != nil:
			env.values[startup.Name] = placeholders.Replace(*source.Format)
		case source.Attributes != nil:
			attributes := make([]string, 0, len(source.Attributes))
			for _, attribute := range source.Attributes {
				attributes = append(attributes, attribute.Name+"="+placeholders.Replace(attribute.Value))
			}
			env.values[startup.Name] = strings.Join(attributes, ",")
		case source.Studioctl != nil:
			value, ok, err := choices.value(startup.Name)
			switch {
			case err != nil && !source.Studioctl.Optional:
				return nil, err
			case ok:
				env.values[startup.Name] = value
			case !source.Studioctl.Optional:
				return nil, fmt.Errorf("%w: %s", errUnknownStartupValue, startup.Name)
			}
		}
	}
	return env.entries(), nil
}

// localAppVersion is the app's version in a local run, which has no release.
const localAppVersion = "local"

// ensureKeysDir creates the directory studioctl keeps the app's data-protection keys in, and returns it, or "" when
// studioctl has no home to keep it in.
func ensureKeysDir(dir string) (string, error) {
	if dir == "" {
		return "", nil
	}
	if err := os.MkdirAll(dir, osutil.DirPermOwnerOnly); err != nil {
		return "", fmt.Errorf("create the app's keys directory: %w", err)
	}
	return dir, nil
}
