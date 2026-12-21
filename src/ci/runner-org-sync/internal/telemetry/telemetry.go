// Package telemetry sets up OpenTelemetry and the default slog logger for runner-org-sync, and
// exposes package-level Tracer/Meter accessors.
//
// Callers invoke ConfigureOTel once at startup, defer the returned shutdown, and use
// telemetry.Tracer() / telemetry.Meter() anywhere they need an instrument.
package telemetry

import (
	"context"
	"fmt"
	"log/slog"
	"os"

	"go.opentelemetry.io/contrib/bridges/otelslog"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/metric"
	"go.opentelemetry.io/otel/trace"

	commontelemetry "altinn.studio/common/telemetry"
)

const scopeName = "runner-org-sync"

// serviceVersion is the build's version, the commit the deployment workflow builds from:
// go build -ldflags "-X altinn.studio/runner-org-sync/internal/telemetry.serviceVersion=...".
var serviceVersion = "dev"

// Tracer returns the package's tracer. Safe to call before ConfigureOTel: the global provider is
// a no-op until one is installed.
//
//nolint:ireturn // OpenTelemetry intentionally exposes interface-returning accessors.
func Tracer() trace.Tracer {
	return otel.Tracer(scopeName)
}

// Meter returns the package's meter. Same semantics as Tracer.
//
//nolint:ireturn // OpenTelemetry intentionally exposes interface-returning accessors.
func Meter() metric.Meter {
	return otel.Meter(scopeName)
}

// ConfigureOTel exports traces, metrics and logs when the deployment names a collector in
// OTEL_EXPORTER_OTLP_ENDPOINT, as the shared setup in src/common/go/telemetry does for every Go
// service. The router in the cluster sets deployment.environment.name.
//
// It also sets the default slog logger, which writes every record as JSON to stdout and, through
// the OpenTelemetry log bridge, exports WARN and above with their trace context. Log with the
// run's context (WarnContext, ErrorContext) so a record links to the run's trace.
//
// Always defer the returned shutdown with a bounded context, so the run's telemetry is sent before
// the process exits.
func ConfigureOTel(ctx context.Context) (func(context.Context) error, error) {
	slog.SetDefault(slog.New(slog.NewMultiHandler(
		slog.NewJSONHandler(os.Stdout, nil),
		otelslog.NewHandler(scopeName),
	)))

	shutdown, err := commontelemetry.Setup(ctx, commontelemetry.Config{
		InstrumentationName: scopeName,
		ServiceVersion:      serviceVersion,
	})
	if err != nil {
		return nil, fmt.Errorf("configure OpenTelemetry: %w", err)
	}
	return shutdown, nil
}
