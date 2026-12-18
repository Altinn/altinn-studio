package appsecrets

import (
	"fmt"
	"io"
	"log/slog"
)

const redacted = "[redacted]"

// Value is a secret's value. It prints, marshals and logs as [redacted], so that a value that reaches a log record, a
// span, an event or an error says nothing. It holds the value behind a pointer, because fmt prints a struct's
// unexported fields without calling their methods, but prints a pointer below the top level as its address.
type Value struct {
	value *string
}

func newValue(value string) Value { return Value{value: &value} }

func (v Value) reveal() string {
	if v.value == nil {
		return ""
	}
	return *v.value
}

// String returns [redacted].
func (Value) String() string { return redacted }

// Format writes [redacted] for every verb.
func (Value) Format(state fmt.State, _ rune) {
	_, _ = io.WriteString(state, redacted) //nolint:errcheck // A Formatter has no way to report it.
}

// MarshalJSON writes [redacted].
func (Value) MarshalJSON() ([]byte, error) { return []byte(`"` + redacted + `"`), nil }

// LogValue logs [redacted].
func (Value) LogValue() slog.Value { return slog.StringValue(redacted) }
