// Package app is the domain model of apps that Go services share: apps' names and IDs, the contract between an app
// and the runtime, and the record of the app spec Designer writes on a release's image. It reads no files: a host
// passes them in.
package app

import (
	"errors"
	"fmt"
	"slices"
	"strings"

	"altinn.studio/common/domain/serviceowner"
)

const (
	minNameLength = 3
	maxNameLength = 30
	// reserved is the repository a service owner keeps its shared data models in, which is not an app.
	reserved = "datamodels"
)

var (
	// ErrInvalidName means a value doesn't follow the rule for apps' names.
	ErrInvalidName = errors.New("not a valid app name")
	// ErrNotAnApp means a value names a repository that a service owner's apps share, such as ttd/ttd-content.
	ErrNotAnApp = errors.New("a repository that apps share, not an app")
	// ErrInvalidRelease means a value isn't an app's Helm release, <org>-<app>.
	ErrInvalidRelease = errors.New("not an app's release")
)

// Name is an app's name, such as apps-test, which is also the name of its repository.
//
// It follows the rule of AppName in Altinn.Studio.Common: the one Designer's routes use,
// ^(?!datamodels$)[a-z][a-z0-9-]{1,28}[a-z0-9]$, and no "--". An app gets the secrets in its service owner's vault
// whose names start with its name and "--", so with "--" in a name, the secrets of app claims--archive would also be
// secrets of app claims. The zero Name is no name: only ParseName makes one.
type Name struct {
	value string
}

// ParseName returns the app name in s, or ErrInvalidName when s doesn't follow the rule for apps' names.
func ParseName(s string) (Name, error) {
	if len(s) < minNameLength || len(s) > maxNameLength || s == reserved ||
		!isLower(s[0]) || !isLowerOrDigit(s[len(s)-1]) {
		return Name{}, fmt.Errorf("%w: %q", ErrInvalidName, s)
	}
	for i := 1; i < len(s)-1; i++ {
		if !isLowerOrDigit(s[i]) && s[i] != '-' {
			return Name{}, fmt.Errorf("%w: %q", ErrInvalidName, s)
		}
	}
	if strings.Contains(s, "--") {
		return Name{}, fmt.Errorf("%w: %q", ErrInvalidName, s)
	}
	return Name{value: s}, nil
}

// MustParseName returns the app name in s, and panics when s isn't one. It is for names known to be valid, such as
// in tests.
func MustParseName(s string) Name {
	name, err := ParseName(s)
	if err != nil {
		panic(err)
	}
	return name
}

// String returns the name, such as apps-test, or "" for the zero Name.
func (n Name) String() string {
	return n.value
}

// MarshalText writes the name as it is, so JSON holds it as a string.
func (n Name) MarshalText() ([]byte, error) {
	return []byte(n.value), nil
}

// UnmarshalText reads a name as ParseName does, and refuses what ParseName refuses.
func (n *Name) UnmarshalText(text []byte) error {
	name, err := ParseName(string(text))
	if err != nil {
		return err
	}
	*n = name
	return nil
}

// sharedSuffixes are what the names of the repositories a service owner's apps share add to its code: its data
// models, its content and its resources. An app's name may end in one too, so only the full name decides.
var sharedSuffixes = [...]string{"-datamodels", "-content", "-resources"}

// ID identifies an app as org/app, such as ttd/apps-test. NewID and ParseRelease make one, and refuse the repositories
// that a service owner's apps share, as AppIdentifier in Altinn.Studio.Common does.
type ID struct {
	Org  serviceowner.Code
	Name Name
}

// NewID returns the ID of the app with a name and a service owner, or ErrNotAnApp when they name a repository that the
// service owner's apps share.
func NewID(org serviceowner.Code, name Name) (ID, error) {
	id := ID{Org: org, Name: name}
	if suffix, ok := strings.CutPrefix(name.String(), org.String()); ok && slices.Contains(sharedSuffixes[:], suffix) {
		return ID{}, fmt.Errorf("%w: %q", ErrNotAnApp, id)
	}
	return id, nil
}

// ParseRelease returns the app whose Helm release is release, <org>-<app>, such as ttd-apps-test. A service owner's
// code has no hyphen, so the release splits at its first one.
func ParseRelease(release string) (ID, error) {
	org, name, ok := strings.Cut(release, "-")
	if !ok {
		return ID{}, fmt.Errorf("%w: %q", ErrInvalidRelease, release)
	}
	code, err := serviceowner.Parse(org)
	if err != nil {
		return ID{}, fmt.Errorf("%w %q: %w", ErrInvalidRelease, release, err)
	}
	appName, err := ParseName(name)
	if err != nil {
		return ID{}, fmt.Errorf("%w %q: %w", ErrInvalidRelease, release, err)
	}
	id, err := NewID(code, appName)
	if err != nil {
		return ID{}, fmt.Errorf("%w %q: %w", ErrInvalidRelease, release, err)
	}
	return id, nil
}

// MustParseRelease returns the app whose Helm release is release, and panics when it isn't an app's. It is for
// releases known to be valid, such as in tests.
func MustParseRelease(release string) ID {
	id, err := ParseRelease(release)
	if err != nil {
		panic(err)
	}
	return id
}

// Release returns the app's Helm release, <org>-<app>.
func (id ID) Release() string {
	return id.Org.String() + "-" + id.Name.String()
}

// String returns org/app.
func (id ID) String() string {
	return id.Org.String() + "/" + id.Name.String()
}

func isLower(c byte) bool { return c >= 'a' && c <= 'z' }

func isLowerOrDigit(c byte) bool { return isLower(c) || (c >= '0' && c <= '9') }
