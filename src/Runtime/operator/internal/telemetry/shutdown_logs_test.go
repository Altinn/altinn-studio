package telemetry

import (
	"context"
	"errors"
	"testing"
	"time"

	"github.com/go-logr/logr"
	"github.com/go-logr/zapr"
	otellog "go.opentelemetry.io/otel/log"
	sdklog "go.opentelemetry.io/otel/sdk/log"
	"go.uber.org/zap"
	"go.uber.org/zap/zapcore"
	"go.uber.org/zap/zaptest/observer"
	"k8s.io/client-go/rest"
	"sigs.k8s.io/controller-runtime/pkg/leaderelection"
	fakeleaderelection "sigs.k8s.io/controller-runtime/pkg/leaderelection/fake"
	"sigs.k8s.io/controller-runtime/pkg/manager"
	metricsserver "sigs.k8s.io/controller-runtime/pkg/metrics/server"
)

// errLeaderElectionLost has the text of the error controller-runtime sends.
var errLeaderElectionLost = errors.New(leaderElectionLostError)

func newExportingLogger() (logr.Logger, *observer.ObservedLogs, *recordingProcessor) {
	console, logged := observer.New(zapcore.DebugLevel)
	recorder := &recordingProcessor{}
	provider := sdklog.NewLoggerProvider(sdklog.WithProcessor(recorder))
	return zapr.NewLogger(zap.New(withOTelLogs(console, provider))), logged, recorder
}

func (p *recordingProcessor) bodies() []string {
	p.mu.Lock()
	defer p.mu.Unlock()
	bodies := make([]string, 0, len(p.records))
	for _, record := range p.records {
		bodies = append(bodies, record.Body().AsString())
	}
	return bodies
}

func TestWithOTelLogsLeavesTheManagerStopErrorOnTheConsole(t *testing.T) {
	t.Parallel()

	logger, logged, recorder := newExportingLogger()
	logger.WithName("manager").WithValues("controller", "test").
		Error(errLeaderElectionLost, stopSequenceErrorMessage)

	if bodies := recorder.bodies(); len(bodies) != 0 {
		t.Errorf("exported records = %q, want none", bodies)
	}
	if entries := logged.FilterMessage(stopSequenceErrorMessage).All(); len(entries) != 1 ||
		entries[0].Level != zapcore.ErrorLevel {
		t.Errorf("console entries = %v, want the error", entries)
	}
}

func TestWithOTelLogsExportsOtherErrors(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name string
		err  error
		msg  string
	}{
		{"other error after stop", context.DeadlineExceeded, stopSequenceErrorMessage},
		{"lease lost while running", errLeaderElectionLost, "problem running manager"},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			logger, _, recorder := newExportingLogger()
			logger.Error(tt.err, tt.msg)

			if bodies := recorder.bodies(); len(bodies) != 1 || bodies[0] != tt.msg {
				t.Errorf("exported records = %q, want %q", bodies, tt.msg)
			}
		})
	}
}

// TestManagerStopExportsNoError runs controller-runtime's manager with leader election and stops it,
// so a controller-runtime upgrade that changes the error it logs on stop fails here.
func TestManagerStopExportsNoError(t *testing.T) {
	t.Parallel()

	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	logger, logged, recorder := newExportingLogger()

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

	// The manager can log the error after Start returns, and can also drop it, when its error
	// drain sees the stop complete first.
	deadline := time.Now().Add(5 * time.Second)
	for logged.FilterLevelExact(zapcore.ErrorLevel).Len() == 0 && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}

	recorder.mu.Lock()
	defer recorder.mu.Unlock()
	for _, record := range recorder.records {
		if record.Severity() >= otellog.SeverityError {
			t.Errorf("exported error on stop: %q", record.Body().AsString())
		}
	}
}
