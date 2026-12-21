// Package telemetry sets up OpenTelemetry for a Studio service written in Go: the resource every
// process reports, the per-process identity and start time, the sampler, the redaction of query
// values, the export settings and the WARN floor for exported logs.
//
// A service keeps its own metric names, views, instrumentation and log bridge. This package only
// owns what has to be the same in every service.
package telemetry

import (
	"context"
	"errors"
	"fmt"
	"os"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/exporters/otlp/otlplog/otlploggrpc"
	"go.opentelemetry.io/otel/exporters/otlp/otlpmetric/otlpmetricgrpc"
	"go.opentelemetry.io/otel/exporters/otlp/otlptrace/otlptracegrpc"
	"go.opentelemetry.io/otel/propagation"
	sdklog "go.opentelemetry.io/otel/sdk/log"
	"go.opentelemetry.io/otel/sdk/metric"
	"go.opentelemetry.io/otel/sdk/resource"
	"go.opentelemetry.io/otel/sdk/trace"
	semconv "go.opentelemetry.io/otel/semconv/v1.43.0"
)

const otlpEndpointVariable = "OTEL_EXPORTER_OTLP_ENDPOINT"

var errNoInstrumentationName = errors.New("telemetry: Config.InstrumentationName is required")

// Config describes the process to Setup.
type Config struct {
	// InstrumentationName names the meter the process's start time is reported on. Pass the name
	// the service gives its own tracer and meter, such as "pdf3".
	InstrumentationName string
	// ServiceVersion is the build's version, reported as service.version. Services set it from
	// the commit the image is built from.
	ServiceVersion string
	// Environment is reported as deployment.environment.name when set. Leave it empty where the
	// cluster's router sets the attribute. Only a service running outside such a cluster sets it.
	Environment string
	// MetricViews change how the service's instruments aggregate, such as histogram boundaries.
	MetricViews []metric.View
}

// Setup configures the global propagator and, when the deployment sets OTEL_EXPORTER_OTLP_ENDPOINT,
// the global providers for traces, metrics and logs, exporting over OTLP/gRPC. Without the endpoint
// the providers stay no-ops, so a service runs without a collector and logs no export errors. The
// per-signal endpoint variables don't turn exporting on.
//
// Every span is recorded, also when the caller decided not to sample, since the collectors sample.
// The exporters read the endpoint, the protocol and the other OTEL_* settings themselves, and the
// deployment sets the export interval for metrics with OTEL_METRIC_EXPORT_INTERVAL, never the code.
// The process reports altinn.workload.start_time, and only logs at WARN and above are exported.
//
// If Setup returns no error, call shutdown before the process exits so buffered telemetry is sent.
func Setup(ctx context.Context, cfg Config) (shutdown func(context.Context) error, err error) {
	if cfg.InstrumentationName == "" {
		return nil, errNoInstrumentationName
	}

	otel.SetTextMapPropagator(propagation.NewCompositeTextMapPropagator(
		propagation.TraceContext{},
		propagation.Baggage{},
	))

	if os.Getenv(otlpEndpointVariable) == "" {
		return func(context.Context) error { return nil }, nil
	}

	res, err := newResource(ctx, cfg.ServiceVersion, cfg.Environment)
	if err != nil {
		return nil, err
	}

	var shutdownFuncs []func(context.Context) error
	shutdown = func(ctx context.Context) error {
		var shutdownErr error
		for _, fn := range shutdownFuncs {
			shutdownErr = errors.Join(shutdownErr, fn(ctx))
		}
		shutdownFuncs = nil
		return shutdownErr
	}
	fail := func(inErr error) (func(context.Context) error, error) {
		return nil, errors.Join(inErr, shutdown(ctx))
	}

	traceExporter, err := otlptracegrpc.New(ctx)
	if err != nil {
		return fail(fmt.Errorf("create trace exporter: %w", err))
	}
	tracerProvider := newTracerProvider(res, traceExporter)
	shutdownFuncs = append(shutdownFuncs, tracerProvider.Shutdown)
	otel.SetTracerProvider(tracerProvider)

	metricExporter, err := otlpmetricgrpc.New(ctx)
	if err != nil {
		return fail(fmt.Errorf("create metric exporter: %w", err))
	}
	// No interval here: one set in code overrides OTEL_METRIC_EXPORT_INTERVAL.
	meterProvider := newMeterProvider(res, metric.NewPeriodicReader(metricExporter), cfg.MetricViews)
	shutdownFuncs = append(shutdownFuncs, meterProvider.Shutdown)
	otel.SetMeterProvider(meterProvider)
	if err = registerStartTime(meterProvider.Meter(cfg.InstrumentationName), processStartTime); err != nil {
		return fail(err)
	}

	logExporter, err := otlploggrpc.New(ctx)
	if err != nil {
		return fail(fmt.Errorf("create log exporter: %w", err))
	}
	loggerProvider := newLoggerProvider(res, sdklog.NewBatchProcessor(logExporter))
	shutdownFuncs = append(shutdownFuncs, loggerProvider.Shutdown)
	otel.SetLoggerProvider(loggerProvider)

	return shutdown, nil
}

// newResource describes the build, the process and, if given, the environment it runs in, as the
// platform names it (prod, tt02, at22, ...). OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES set the
// rest of the service's identity, and take precedence.
func newResource(ctx context.Context, serviceVersion string, environment string) (*resource.Resource, error) {
	attributes := []resource.Option{
		resource.WithAttributes(
			semconv.ServiceVersion(serviceVersion),
			semconv.ServiceInstanceID(processInstanceID),
		),
	}
	if environment != "" {
		attributes = append(
			attributes,
			resource.WithAttributes(semconv.DeploymentEnvironmentNameKey.String(environment)),
		)
	}
	res, err := resource.New(ctx, append(attributes, resource.WithFromEnv())...)
	if err != nil {
		return nil, fmt.Errorf("create resource: %w", err)
	}
	return res, nil
}

func newTracerProvider(res *resource.Resource, exporter trace.SpanExporter) *trace.TracerProvider {
	return trace.NewTracerProvider(
		trace.WithResource(res),
		trace.WithSampler(newSampler()),
		trace.WithBatcher(redactingExporter{SpanExporter: exporter}),
	)
}

// newSampler records every span, also when the caller decided not to sample, except under a local
// span that isn't recorded: its children would otherwise be exported without their parent. A
// sampler set in code replaces OTEL_TRACES_SAMPLER, so the deployment can't turn sampling on here.
//
//nolint:ireturn // The SDK's samplers are only available as the interface.
func newSampler() trace.Sampler {
	return trace.ParentBased(
		trace.AlwaysSample(),
		trace.WithRemoteParentNotSampled(trace.AlwaysSample()),
	)
}

func newMeterProvider(res *resource.Resource, reader metric.Reader, views []metric.View) *metric.MeterProvider {
	return metric.NewMeterProvider(
		metric.WithReader(reader),
		metric.WithResource(res),
		metric.WithView(views...),
	)
}

func newLoggerProvider(res *resource.Resource, processor sdklog.Processor) *sdklog.LoggerProvider {
	return sdklog.NewLoggerProvider(
		sdklog.WithResource(res),
		sdklog.WithProcessor(newMinSeverityProcessor(processor)),
	)
}
