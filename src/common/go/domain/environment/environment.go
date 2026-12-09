// Package environment holds what Go services know about the environments apps run in.
package environment

import (
	"errors"
	"fmt"
)

const (
	// productionName is what the runtime calls production: the gateway, the operator, and the clusters and resource
	// groups.
	productionName = "prod"
	// productionRegistryName is what deployment/app.yaml, the app contract, Designer and the registries on Altinn's
	// CDN call production.
	productionRegistryName = "production"
)

// ErrInvalidName means a value isn't an environment's name.
var ErrInvalidName = errors.New("not an environment's name")

// Production is production.
var Production = Runtime{name: productionName}

// Runtime is an environment that apps run in, such as production or tt02.
//
// It follows the rule of RuntimeEnvironment in Altinn.Studio.Common: production has two names, prod and production,
// and a test environment is lowercase letters followed by digits, such as tt02. The zero Runtime is no environment:
// only parsing makes one.
type Runtime struct {
	name string
}

// Parse returns the environment that s names: prod or production, or a test environment such as tt02.
func Parse(s string) (Runtime, error) {
	if s == productionName || s == productionRegistryName {
		return Production, nil
	}
	if !isTestEnvironmentName(s) {
		return Runtime{}, fmt.Errorf("%w: %q", ErrInvalidName, s)
	}
	return Runtime{name: s}, nil
}

// ParseRegistryName returns the environment that s names as deployment/app.yaml, the app contract and Designer do:
// production rather than prod.
func ParseRegistryName(s string) (Runtime, error) {
	if s == productionName {
		return Runtime{}, fmt.Errorf(
			"%w: %q is production's name in the runtime, not in an app's files",
			ErrInvalidName,
			s,
		)
	}
	return Parse(s)
}

// MustParse returns the environment that s names, and panics when it names none. It is for names known to be valid,
// such as in tests.
func MustParse(s string) Runtime {
	environment, err := Parse(s)
	if err != nil {
		panic(err)
	}
	return environment
}

// Name returns the runtime's name, such as prod or tt02, or "" for the zero Runtime.
func (r Runtime) Name() string {
	return r.name
}

// RegistryName returns the name deployment/app.yaml, the app contract and Designer use, which is production for
// production and Name for every other environment, or "" for the zero Runtime.
func (r Runtime) RegistryName() string {
	if r.IsProduction() {
		return productionRegistryName
	}
	return r.name
}

// String returns RegistryName, the name an app sees, such as in ALTINN_ENVIRONMENT.
func (r Runtime) String() string {
	return r.RegistryName()
}

// IsProduction reports whether r is production.
func (r Runtime) IsProduction() bool {
	return r.name == productionName
}

// IsZero reports whether r is the zero Runtime, which no parsing produced.
func (r Runtime) IsZero() bool {
	return r.name == ""
}

// MarshalText writes RegistryName, so JSON holds the environment as deployment/app.yaml names it.
func (r Runtime) MarshalText() ([]byte, error) {
	return []byte(r.RegistryName()), nil
}

// UnmarshalText reads a name as ParseRegistryName does, and refuses what it refuses.
func (r *Runtime) UnmarshalText(text []byte) error {
	environment, err := ParseRegistryName(string(text))
	if err != nil {
		return err
	}
	*r = environment
	return nil
}

// isTestEnvironmentName reports whether s is lowercase ASCII letters followed by ASCII digits, one or more of each.
func isTestEnvironmentName(s string) bool {
	letters := 0
	for letters < len(s) && s[letters] >= 'a' && s[letters] <= 'z' {
		letters++
	}
	if letters == 0 || letters == len(s) {
		return false
	}
	for i := letters; i < len(s); i++ {
		if s[i] < '0' || s[i] > '9' {
			return false
		}
	}
	return true
}
