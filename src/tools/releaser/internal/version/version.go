// Package version provides semantic version parsing per semver 2.0.
package version

import (
	"cmp"
	"errors"
	"fmt"
	"regexp"
	"strconv"
	"strings"
)

// ErrInvalidFormat indicates the version string is not in the expected format.
var ErrInvalidFormat = errors.New("invalid version format: expected vX.Y.Z or vX.Y.Z-<prerelease>")

// pattern matches vX.Y.Z or vX.Y.Z-<prerelease> per semver 2.0.
// Prerelease identifiers are dot-separated alphanumeric strings.
var pattern = regexp.MustCompile(`^v(\d+)\.(\d+)\.(\d+)(-([0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*))?$`)

// Version represents a parsed semantic version per semver 2.0.
type Version struct {
	Full         string // v1.2.3 or v1.2.3-preview.1
	Num          string // 1.2.3 or 1.2.3-preview.1 (without v prefix)
	Prerelease   string // prerelease identifier (e.g., "preview.1", "alpha", "rc.1")
	Major        int
	Minor        int
	Patch        int
	IsPrerelease bool
}

// Parse parses and validates a version string per semver 2.0 (vX.Y.Z or vX.Y.Z-<prerelease>).
func Parse(ver string) (*Version, error) {
	ver = strings.TrimSpace(ver)
	matches := pattern.FindStringSubmatch(ver)
	if matches == nil {
		return nil, fmt.Errorf("%w: %s", ErrInvalidFormat, ver)
	}

	// Safe to ignore errors - regex ensures these are valid integers
	major, _ := strconv.Atoi(matches[1]) //nolint:errcheck // regex validated
	minor, _ := strconv.Atoi(matches[2]) //nolint:errcheck // regex validated
	patch, _ := strconv.Atoi(matches[3]) //nolint:errcheck // regex validated
	prerelease := matches[5]             // group 5 is the prerelease without the leading hyphen
	isPrerelease := prerelease != ""

	var num string
	if isPrerelease {
		num = fmt.Sprintf("%d.%d.%d-%s", major, minor, patch, prerelease)
	} else {
		num = fmt.Sprintf("%d.%d.%d", major, minor, patch)
	}

	return &Version{
		Full:         "v" + num,
		Num:          num,
		Major:        major,
		Minor:        minor,
		Patch:        patch,
		Prerelease:   prerelease,
		IsPrerelease: isPrerelease,
	}, nil
}

// String returns the full version string with v prefix.
func (v *Version) String() string {
	return v.Full
}

// IsPatchRelease returns true if this is a patch release (patch > 0 for stable releases).
// Prerelease versions are never considered patch releases regardless of patch number.
func (v *Version) IsPatchRelease() bool {
	return !v.IsPrerelease && v.Patch > 0
}

// Compare orders two versions by semver 2.0 precedence. It returns a negative number when v
// precedes other, zero when they have the same precedence and a positive number otherwise.
func (v *Version) Compare(other *Version) int {
	if c := cmp.Compare(v.Major, other.Major); c != 0 {
		return c
	}
	if c := cmp.Compare(v.Minor, other.Minor); c != 0 {
		return c
	}
	if c := cmp.Compare(v.Patch, other.Patch); c != 0 {
		return c
	}
	return comparePrerelease(v.Prerelease, other.Prerelease)
}

// comparePrerelease orders prerelease identifiers, where a release without one comes last.
func comparePrerelease(a, b string) int {
	switch {
	case a == b:
		return 0
	case a == "":
		return 1
	case b == "":
		return -1
	}

	aParts := strings.Split(a, ".")
	bParts := strings.Split(b, ".")
	for i := range min(len(aParts), len(bParts)) {
		if c := compareIdentifier(aParts[i], bParts[i]); c != 0 {
			return c
		}
	}
	return cmp.Compare(len(aParts), len(bParts))
}

// compareIdentifier orders numeric identifiers numerically and below alphanumeric ones, which
// are ordered as ASCII text.
func compareIdentifier(a, b string) int {
	aIsNum := isNumericIdentifier(a)
	bIsNum := isNumericIdentifier(b)
	switch {
	case aIsNum && bIsNum:
		// Without leading zeros, which semver forbids, a longer number is a larger one. Comparing the
		// digits as text keeps numbers of any size exact.
		a = strings.TrimLeft(a, "0")
		b = strings.TrimLeft(b, "0")
		if c := cmp.Compare(len(a), len(b)); c != 0 {
			return c
		}
		return strings.Compare(a, b)
	case aIsNum:
		return -1
	case bIsNum:
		return 1
	default:
		return strings.Compare(a, b)
	}
}

// isNumericIdentifier reports whether a prerelease identifier holds only digits.
func isNumericIdentifier(identifier string) bool {
	return identifier != "" && strings.Trim(identifier, "0123456789") == ""
}
