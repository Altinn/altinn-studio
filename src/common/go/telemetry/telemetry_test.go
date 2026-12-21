package telemetry

import (
	"context"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/sdk/resource"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"
	semconv "go.opentelemetry.io/otel/semconv/v1.43.0"
	oteltrace "go.opentelemetry.io/otel/trace"
)

func TestNewResource(t *testing.T) {
	t.Setenv("OTEL_RESOURCE_ATTRIBUTES", "k8s.pod.uid=pod")

	for _, environment := range []string{"prod", "tt02", "at22", "yt01", "local", "localtest"} {
		t.Run(environment, func(t *testing.T) {
			res, err := newResource(t.Context(), "build-1", environment)
			if err != nil {
				t.Fatalf("newResource() error = %v", err)
			}
			for key, want := range map[attribute.Key]string{
				semconv.ServiceVersionKey:            "build-1",
				semconv.ServiceInstanceIDKey:         processInstanceID,
				semconv.DeploymentEnvironmentNameKey: environment,
				semconv.K8SPodUIDKey:                 "pod",
			} {
				if got, _ := res.Set().Value(key); got.AsString() != want {
					t.Errorf("%s = %q, want %q", key, got.AsString(), want)
				}
			}
		})
	}
}

func TestNewResourceLeavesEnvironmentToTheRouter(t *testing.T) {
	t.Setenv("OTEL_RESOURCE_ATTRIBUTES", "")
	res, err := newResource(t.Context(), "build-1", "")
	if err != nil {
		t.Fatal(err)
	}
	if value, ok := res.Set().Value(semconv.DeploymentEnvironmentNameKey); ok {
		t.Errorf("deployment.environment.name = %q, want it unset", value.AsString())
	}
}

func TestNewResourceAllowsIdentityOverride(t *testing.T) {
	t.Setenv("OTEL_RESOURCE_ATTRIBUTES", "service.instance.id=explicit,service.version=build-42")
	res, err := newResource(t.Context(), "build-1", "local")
	if err != nil {
		t.Fatal(err)
	}
	for key, want := range map[attribute.Key]string{
		semconv.ServiceInstanceIDKey: "explicit",
		semconv.ServiceVersionKey:    "build-42",
	} {
		if got, _ := res.Set().Value(key); got.AsString() != want {
			t.Errorf("%s = %q, want %q", key, got.AsString(), want)
		}
	}
}

func TestSetupRequiresAnInstrumentationName(t *testing.T) {
	if _, err := Setup(t.Context(), Config{ServiceVersion: "build-1"}); err == nil {
		t.Fatal("Setup() without an instrumentation name succeeded")
	}
}

func TestSetupWithoutAnEndpointExportsNothing(t *testing.T) {
	t.Setenv("OTEL_EXPORTER_OTLP_ENDPOINT", "")
	// A signal's own endpoint doesn't turn exporting on.
	t.Setenv("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", "http://traces:4317")

	shutdown, err := Setup(t.Context(), Config{InstrumentationName: "service", ServiceVersion: "build-1"})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := shutdown(t.Context()); err != nil {
			t.Error(err)
		}
	})
	if _, ok := otel.GetTracerProvider().(*sdktrace.TracerProvider); ok {
		t.Error("Setup() installed a tracer provider without OTEL_EXPORTER_OTLP_ENDPOINT")
	}
}

func TestTracerProviderRecordsSpans(t *testing.T) {
	sampled := oteltrace.NewSpanContext(oteltrace.SpanContextConfig{
		TraceID:    oteltrace.TraceID{1},
		SpanID:     oteltrace.SpanID{1},
		TraceFlags: oteltrace.FlagsSampled,
	})
	unsampled := sampled.WithTraceFlags(0)

	for _, tc := range []struct {
		parent func(context.Context, oteltrace.Tracer) context.Context
		name   string
		want   bool
	}{
		{
			name:   "root",
			parent: func(ctx context.Context, _ oteltrace.Tracer) context.Context { return ctx },
			want:   true,
		},
		{
			name: "caller sampled",
			parent: func(ctx context.Context, _ oteltrace.Tracer) context.Context {
				return oteltrace.ContextWithRemoteSpanContext(ctx, sampled)
			},
			want: true,
		},
		{
			name: "caller did not sample",
			parent: func(ctx context.Context, _ oteltrace.Tracer) context.Context {
				return oteltrace.ContextWithRemoteSpanContext(ctx, unsampled)
			},
			want: true,
		},
		{
			name: "under a local span that isn't recorded",
			parent: func(ctx context.Context, _ oteltrace.Tracer) context.Context {
				return oteltrace.ContextWithSpanContext(ctx, unsampled)
			},
			want: false,
		},
	} {
		t.Run(tc.name, func(t *testing.T) {
			provider, _ := newTestTracerProvider(t)
			tracer := provider.Tracer("service")
			_, span := tracer.Start(tc.parent(t.Context(), tracer), "work")
			defer span.End()
			if got := span.IsRecording(); got != tc.want {
				t.Errorf("IsRecording() = %v, want %v", got, tc.want)
			}
		})
	}
}

func TestTracerProviderRedactsQueryValues(t *testing.T) {
	for _, tc := range []struct {
		attribute attribute.KeyValue
		want      string
	}{
		{semconv.URLFull("https://host/path?token=abc&flag&q=x%20y#frag"), "https://host/path?token=Redacted&flag&q=Redacted"},
		{semconv.URLFull("https://host/path?token=Redacted"), "https://host/path?token=Redacted"},
		{semconv.URLFull("https://host/path"), "https://host/path"},
		{semconv.URLFull("https://host/path?"), "https://host/path?"},
		{semconv.URLQuery("token=abc&flag"), "token=Redacted&flag"},
	} {
		t.Run(tc.attribute.Value.AsString(), func(t *testing.T) {
			provider, exporter := newTestTracerProvider(t)
			_, span := provider.Tracer("service").
				Start(t.Context(), "GET", oteltrace.WithSpanKind(oteltrace.SpanKindClient))
			// After the span starts, as otelhttp's transport sets url.full.
			span.SetAttributes(tc.attribute)
			span.End()
			if err := provider.ForceFlush(t.Context()); err != nil {
				t.Fatal(err)
			}

			spans := exporter.GetSpans()
			if len(spans) != 1 {
				t.Fatalf("exported %d spans, want 1", len(spans))
			}
			if got := attributeValue(spans[0].Attributes, tc.attribute.Key); got != tc.want {
				t.Errorf("%s = %q, want %q", tc.attribute.Key, got, tc.want)
			}
		})
	}
}

func TestTracerProviderRedactsQueryValuesOfOtelhttpSpans(t *testing.T) {
	provider, exporter := newTestTracerProvider(t)
	server := httptest.NewServer(otelhttp.NewHandler(
		http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) { w.WriteHeader(http.StatusNoContent) }),
		"GET /path",
		otelhttp.WithTracerProvider(provider),
	))
	t.Cleanup(server.Close)
	client := &http.Client{
		Transport: otelhttp.NewTransport(http.DefaultTransport, otelhttp.WithTracerProvider(provider)),
	}

	request, err := http.NewRequestWithContext(t.Context(), http.MethodGet, server.URL+"/path?token=secret&flag", nil)
	if err != nil {
		t.Fatal(err)
	}
	response, err := client.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	if err := response.Body.Close(); err != nil {
		t.Fatal(err)
	}
	if err := provider.ForceFlush(t.Context()); err != nil {
		t.Fatal(err)
	}

	var clientSpans int
	for _, span := range exporter.GetSpans() {
		for _, kv := range span.Attributes {
			if strings.Contains(kv.Value.String(), "secret") {
				t.Errorf("%s span exports %s = %q", span.SpanKind, kv.Key, kv.Value.String())
			}
		}
		if span.SpanKind == oteltrace.SpanKindClient {
			clientSpans++
			want := server.URL + "/path?token=Redacted&flag"
			if got := attributeValue(span.Attributes, semconv.URLFullKey); got != want {
				t.Errorf("url.full = %q, want %q", got, want)
			}
		}
	}
	if clientSpans != 1 {
		t.Errorf("exported %d client spans, want 1", clientSpans)
	}
}

func attributeValue(attributes []attribute.KeyValue, key attribute.Key) string {
	for _, kv := range attributes {
		if kv.Key == key {
			return kv.Value.AsString()
		}
	}
	return ""
}

func newTestTracerProvider(t *testing.T) (*sdktrace.TracerProvider, *tracetest.InMemoryExporter) {
	t.Helper()
	exporter := tracetest.NewInMemoryExporter()
	provider := newTracerProvider(resource.Empty(), exporter)
	t.Cleanup(func() {
		if err := provider.Shutdown(context.Background()); err != nil {
			t.Error(err)
		}
	})
	return provider, exporter
}
