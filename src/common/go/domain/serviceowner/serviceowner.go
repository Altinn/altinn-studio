// Package serviceowner holds what Go services know about service owners.
package serviceowner

import (
	"errors"
	"fmt"
)

const maxLength = 40

// ErrInvalidCode means a value doesn't follow the rule for service owner codes.
var ErrInvalidCode = errors.New("not a valid service owner code")

// Code is a service owner's code, also called an org code, such as ttd. It is the org in an app's ID, org/app.
//
// It follows the rule of ServiceOwnerCode in Altinn.Studio.Common: lowercase ASCII letters and digits, up to 40
// characters, as every code in the service owner registry is. A code has no hyphen, so the hyphen after it in a
// name such as a Helm release, <org>-<app>, is unambiguous. The zero Code is no code: only Parse makes one.
type Code struct {
	value string
}

// Parse returns the code in s, or ErrInvalidCode when s doesn't follow the rule for service owner codes.
func Parse(s string) (Code, error) {
	if s == "" || len(s) > maxLength {
		return Code{}, fmt.Errorf("%w: %q", ErrInvalidCode, s)
	}
	for i := range len(s) {
		if c := s[i]; (c < 'a' || c > 'z') && (c < '0' || c > '9') {
			return Code{}, fmt.Errorf("%w: %q", ErrInvalidCode, s)
		}
	}
	return Code{value: s}, nil
}

// MustParse returns the code in s, and panics when s isn't one. It is for codes known to be valid, such as in tests.
func MustParse(s string) Code {
	code, err := Parse(s)
	if err != nil {
		panic(err)
	}
	return code
}

// String returns the code, such as ttd, or "" for the zero Code.
func (c Code) String() string {
	return c.value
}

// IsZero reports whether c is the zero Code, which no parsing produced.
func (c Code) IsZero() bool {
	return c.value == ""
}

// MarshalText writes the code as it is, so JSON holds it as a string.
func (c Code) MarshalText() ([]byte, error) {
	return []byte(c.value), nil
}

// UnmarshalText reads a code as Parse does, and refuses what Parse refuses.
func (c *Code) UnmarshalText(text []byte) error {
	code, err := Parse(string(text))
	if err != nil {
		return err
	}
	*c = code
	return nil
}
