package telemetry

import (
	"github.com/go-logr/logr"
)

// controller-runtime's manager logs these, in pkg/manager/internal.go, on every stop with leader
// election enabled: cancelling leader election runs its OnStoppedLeading callback, which reports
// the lease as lost even though the manager gave it up.
const (
	stopSequenceErrorMessage = "error received after stop sequence was engaged"
	leaderElectionLostError  = "leader election lost"
)

// WithExpectedShutdownLogs returns logger for the manager. After shutdown closes, it logs
// controller-runtime's "leader election lost" error at Info rather than Error, so a normal
// shutdown doesn't export an error.
//
// A lease lost while running still reaches Manager.Start's caller as an error. Every other
// error logs at Error as before.
func WithExpectedShutdownLogs(logger logr.Logger, shutdown <-chan struct{}) logr.Logger {
	sink := logger.GetSink()
	if sink == nil {
		return logger
	}
	// The wrapper adds a frame between the caller and the wrapped sink.
	if withCallDepth, ok := sink.(logr.CallDepthLogSink); ok {
		sink = withCallDepth.WithCallDepth(1)
	}
	return logger.WithSink(shutdownLogSink{LogSink: sink, shutdown: shutdown})
}

type shutdownLogSink struct {
	logr.LogSink

	shutdown <-chan struct{}
}

// Init does nothing, because the wrapped sink was initialized with its own logger.
func (shutdownLogSink) Init(logr.RuntimeInfo) {}

// Info forwards explicitly, because a promoted method adds no stack frame to match the call depth
// WithExpectedShutdownLogs adds.
func (s shutdownLogSink) Info(level int, msg string, keysAndValues ...any) {
	s.LogSink.Info(level, msg, keysAndValues...)
}

func (s shutdownLogSink) Error(err error, msg string, keysAndValues ...any) {
	if s.isExpectedOnShutdown(err, msg) {
		if s.Enabled(0) {
			fields := make([]any, 0, len(keysAndValues)+2)
			fields = append(fields, keysAndValues...)
			fields = append(fields, "reason", err.Error())
			s.LogSink.Info(0, "leader election stopped with the manager", fields...)
		}
		return
	}
	s.LogSink.Error(err, msg, keysAndValues...)
}

func (s shutdownLogSink) isExpectedOnShutdown(err error, msg string) bool {
	if err == nil || msg != stopSequenceErrorMessage || err.Error() != leaderElectionLostError {
		return false
	}
	select {
	case <-s.shutdown:
		return true
	default:
		return false
	}
}

//nolint:ireturn // logr.LogSink's WithValues returns the interface.
func (s shutdownLogSink) WithValues(keysAndValues ...any) logr.LogSink {
	return shutdownLogSink{LogSink: s.LogSink.WithValues(keysAndValues...), shutdown: s.shutdown}
}

//nolint:ireturn // logr.LogSink's WithName returns the interface.
func (s shutdownLogSink) WithName(name string) logr.LogSink {
	return shutdownLogSink{LogSink: s.LogSink.WithName(name), shutdown: s.shutdown}
}

//nolint:ireturn // logr.CallDepthLogSink's WithCallDepth returns the interface.
func (s shutdownLogSink) WithCallDepth(depth int) logr.LogSink {
	withCallDepth, ok := s.LogSink.(logr.CallDepthLogSink)
	if !ok {
		return s
	}
	return shutdownLogSink{LogSink: withCallDepth.WithCallDepth(depth), shutdown: s.shutdown}
}
