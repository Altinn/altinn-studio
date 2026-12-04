package telemetry

import (
	"context"
	"errors"
	"path/filepath"
	"testing"
	"time"

	"github.com/go-logr/logr"
	"github.com/go-logr/zapr"
	"go.uber.org/zap"
	"go.uber.org/zap/zapcore"
	"go.uber.org/zap/zaptest/observer"
	"k8s.io/client-go/rest"
	"sigs.k8s.io/controller-runtime/pkg/leaderelection"
	fakeleaderelection "sigs.k8s.io/controller-runtime/pkg/leaderelection/fake"
	"sigs.k8s.io/controller-runtime/pkg/manager"
	metricsserver "sigs.k8s.io/controller-runtime/pkg/metrics/server"
)

const (
	shutdownInfoMessage = "leader election stopped with the manager"
	thisFile            = "shutdown_logs_test.go"
)

// errLeaderElectionLost has the text of the error controller-runtime sends.
var errLeaderElectionLost = errors.New(leaderElectionLostError)

func newObservedLogger(t *testing.T, shutdown <-chan struct{}) (logr.Logger, *observer.ObservedLogs) {
	t.Helper()
	core, logged := observer.New(zapcore.DebugLevel)
	return WithExpectedShutdownLogs(zapr.NewLogger(zap.New(core, zap.AddCaller())), shutdown), logged
}

func TestWithExpectedShutdownLogsKeepsTheCallerOfInfo(t *testing.T) {
	t.Parallel()

	logger, logged := newObservedLogger(t, make(chan struct{}))
	logger.Info("direct")
	logger.WithName("manager").WithValues("controller", "test").V(1).Info("derived")
	logger.WithCallDepth(0).Info("call depth")

	entries := logged.All()
	if len(entries) != 3 {
		t.Fatalf("entries = %d, want 3", len(entries))
	}
	for _, entry := range entries {
		if got := filepath.Base(entry.Caller.File); got != thisFile {
			t.Errorf("%q caller file = %q, want %s", entry.Message, got, thisFile)
		}
	}
}

func TestWithExpectedShutdownLogsLogsLeaderElectionLostAtInfoAfterShutdown(t *testing.T) {
	t.Parallel()

	shutdown := make(chan struct{})
	close(shutdown)
	logger, logged := newObservedLogger(t, shutdown)

	logger.WithName("manager").WithValues("controller", "test").
		Error(errLeaderElectionLost, stopSequenceErrorMessage)

	entries := logged.All()
	if len(entries) != 1 {
		t.Fatalf("entries = %d, want 1", len(entries))
	}
	entry := entries[0]
	if entry.Level != zapcore.InfoLevel || entry.Message != shutdownInfoMessage {
		t.Errorf("entry = %v %q, want %v %q", entry.Level, entry.Message, zapcore.InfoLevel, shutdownInfoMessage)
	}
	fields := entry.ContextMap()
	if fields["reason"] != leaderElectionLostError || fields["controller"] != "test" {
		t.Errorf("fields = %v, want reason=%q and controller=test", fields, leaderElectionLostError)
	}
	if entry.LoggerName != "manager" {
		t.Errorf("logger name = %q, want manager", entry.LoggerName)
	}
	if got := filepath.Base(entry.Caller.File); got != thisFile {
		t.Errorf("caller file = %q, want %s", got, thisFile)
	}
}

func TestWithExpectedShutdownLogsKeepsOtherErrors(t *testing.T) {
	t.Parallel()

	running := make(chan struct{})
	stopped := make(chan struct{})
	close(stopped)

	tests := []struct {
		name     string
		shutdown <-chan struct{}
		err      error
		msg      string
	}{
		{"lease lost before shutdown", running, errLeaderElectionLost, stopSequenceErrorMessage},
		{"other error after shutdown", stopped, context.DeadlineExceeded, stopSequenceErrorMessage},
		{"other message after shutdown", stopped, errLeaderElectionLost, "problem running manager"},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			logger, logged := newObservedLogger(t, tt.shutdown)
			logger.Error(tt.err, tt.msg)

			entries := logged.All()
			if len(entries) != 1 {
				t.Fatalf("entries = %d, want 1", len(entries))
			}
			if entries[0].Level != zapcore.ErrorLevel || entries[0].Message != tt.msg {
				t.Errorf("entry = %v %q, want %v %q", entries[0].Level, entries[0].Message, zapcore.ErrorLevel, tt.msg)
			}
			if got := filepath.Base(entries[0].Caller.File); got != thisFile {
				t.Errorf("caller file = %q, want %s", got, thisFile)
			}
		})
	}
}

// TestManagerShutdownLogsNoError runs controller-runtime's manager with leader election and stops it,
// so a controller-runtime upgrade that logs an error on shutdown again fails here.
func TestManagerShutdownLogsNoError(t *testing.T) {
	t.Parallel()

	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	logger, logged := newObservedLogger(t, ctx.Done())

	lock, err := fakeleaderelection.NewResourceLock(nil, nil, leaderelection.Options{})
	if err != nil {
		t.Fatalf("create the lock: %v", err)
	}
	mgr, err := manager.New(&rest.Config{Host: "http://127.0.0.1:1"}, manager.Options{
		Logger:                              logger,
		LeaderElection:                      true,
		LeaderElectionID:                    "test",
		LeaderElectionNamespace:             "default",
		LeaderElectionResourceLockInterface: lock,
		Metrics:                             metricsserver.Options{BindAddress: "0"},
		HealthProbeBindAddress:              "0",
	})
	if err != nil {
		t.Fatalf("create the manager: %v", err)
	}

	started := make(chan error, 1)
	go func() { started <- mgr.Start(ctx) }()

	select {
	case <-mgr.Elected():
	case err := <-started:
		t.Fatalf("Start returned before election: %v", err)
	case <-time.After(10 * time.Second):
		t.Fatal("the manager was not elected")
	}
	cancel()
	select {
	case err := <-started:
		if err != nil {
			t.Fatalf("Start = %v, want nil", err)
		}
	case <-time.After(10 * time.Second):
		t.Fatal("the manager did not stop")
	}

	// The manager can log the stopped leader election after Start returns.
	deadline := time.Now().Add(5 * time.Second)
	for logged.FilterMessage(shutdownInfoMessage).Len() == 0 &&
		logged.FilterMessage(stopSequenceErrorMessage).Len() == 0 &&
		time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	for _, entry := range logged.All() {
		if entry.Level >= zapcore.ErrorLevel {
			t.Errorf("error record on shutdown: %q %v", entry.Message, entry.ContextMap())
		}
	}
	// The manager can also drop the record, when its error drain sees the stop complete first.
	if n := logged.FilterMessage(shutdownInfoMessage).Len(); n > 1 {
		t.Errorf("%q records = %d, want at most 1", shutdownInfoMessage, n)
	}
}
