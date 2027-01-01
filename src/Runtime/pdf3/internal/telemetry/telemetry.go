package telemetry

import (
	"context"
	"fmt"

	"go.opentelemetry.io/otel"
	otelmetric "go.opentelemetry.io/otel/metric"
	"go.opentelemetry.io/otel/sdk/metric"
	oteltrace "go.opentelemetry.io/otel/trace"

	commontelemetry "altinn.studio/common/telemetry"
)

const scopeName = "pdf3"

// serviceVersion is the build's version, the commit the deployment workflow builds from:
// go build -ldflags "-X altinn.studio/pdf3/internal/telemetry.serviceVersion=...".
var serviceVersion = "dev"

//nolint:ireturn // OpenTelemetry intentionally exposes interface-returning accessors.
func Tracer() oteltrace.Tracer {
	return otel.Tracer(scopeName)
}

//nolint:ireturn // OpenTelemetry intentionally exposes interface-returning accessors.
func Meter() otelmetric.Meter {
	return otel.Meter(scopeName)
}

// ConfigureOTel exports traces, metrics and logs when the deployment names a collector in
// OTEL_EXPORTER_OTLP_ENDPOINT, and none otherwise.
// pdf3 reports its environment itself, since in the DIS core cluster no router sets it.
// If it does not return an error, make sure to call shutdown for proper cleanup.
func ConfigureOTel(ctx context.Context, environment string) (func(context.Context) error, error) {
	shutdown, err := commontelemetry.Setup(ctx, commontelemetry.Config{
		InstrumentationName: scopeName,
		ServiceVersion:      serviceVersion,
		Environment:         environment,
		MetricViews:         []metric.View{httpDurationView},
	})
	if err != nil {
		return nil, fmt.Errorf("configure OpenTelemetry: %w", err)
	}
	return shutdown, nil
}

// Buckets tailored for the latencies of documents (from 0.025s) and pages (0.25s to 35s).
var httpDurationView = metric.NewView(
	metric.Instrument{
		Name: "http.server.request.duration",
		Kind: metric.InstrumentKindHistogram,
	},
	metric.Stream{
		Aggregation: metric.AggregationExplicitBucketHistogram{
			Boundaries: []float64{
				0.025, 0.05, 0.1, 0.25, 0.5, 0.75, 1, 1.5, 2, 2.5, 3, 5, 7.5,
				10, 12.5, 15, 17.5, 20, 22.5, 25, 27.5, 30, 32.5, 35,
			},
		},
	},
)
