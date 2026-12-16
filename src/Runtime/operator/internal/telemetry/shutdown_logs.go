package telemetry

import (
	"go.uber.org/zap/zapcore"
)

// controller-runtime's manager logs this error, in pkg/manager/internal.go, on every stop with
// leader election enabled: cancelling leader election runs its OnStoppedLeading callback, which
// reports the lease as lost even though the manager gave it up.
const (
	stopSequenceErrorMessage = "error received after stop sequence was engaged"
	leaderElectionLostError  = "leader election lost"
)

// withoutManagerStopError leaves that error out of the export. The manager logs it only after it
// has started to stop. A lease lost while the manager runs is returned by Manager.Start instead,
// and main logs and exits on it.
type withoutManagerStopError struct {
	zapcore.Core
}

//nolint:ireturn // zapcore.Core's With returns the interface.
func (c withoutManagerStopError) With(fields []zapcore.Field) zapcore.Core {
	return withoutManagerStopError{Core: c.Core.With(fields)}
}

func (c withoutManagerStopError) Check(entry zapcore.Entry, checked *zapcore.CheckedEntry) *zapcore.CheckedEntry {
	if c.Enabled(entry.Level) {
		return checked.AddCore(entry, c)
	}
	return checked
}

//nolint:wrapcheck // The wrapped core's error passes through unchanged.
func (c withoutManagerStopError) Write(entry zapcore.Entry, fields []zapcore.Field) error {
	if entry.Message == stopSequenceErrorMessage && hasError(fields, leaderElectionLostError) {
		return nil
	}
	return c.Core.Write(entry, fields)
}

func hasError(fields []zapcore.Field, text string) bool {
	for _, field := range fields {
		if err, ok := field.Interface.(error); ok && field.Type == zapcore.ErrorType && err.Error() == text {
			return true
		}
	}
	return false
}
