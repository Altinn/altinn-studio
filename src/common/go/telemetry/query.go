package telemetry

import (
	"context"
	"strings"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/sdk/trace"
	semconv "go.opentelemetry.io/otel/semconv/v1.43.0"
)

// redactedValue replaces every query value in telemetry.
const redactedValue = "Redacted"

// redactQueryValues replaces the values in url.full's and url.query's query with redactedValue,
// keeping the names, as in q=Redacted&flag. Query values can identify a person or carry a secret,
// and otelhttp's client spans record the whole URL in url.full.
//
// It sees the attributes a span starts with, which is where instrumentation libraries such as
// otelhttp put them. An attribute set later, or on a span that isn't recorded, isn't redacted.
type redactQueryValues struct{}

func (redactQueryValues) OnStart(_ context.Context, span trace.ReadWriteSpan) {
	var redacted []attribute.KeyValue
	for _, kv := range span.Attributes() {
		switch kv.Key {
		case semconv.URLFullKey:
			if value := kv.Value.AsString(); strings.ContainsRune(value, '?') {
				redacted = append(redacted, semconv.URLFull(redactURLQuery(value)))
			}
		case semconv.URLQueryKey:
			redacted = append(redacted, semconv.URLQuery(redactQuery(kv.Value.AsString())))
		default:
		}
	}
	if len(redacted) > 0 {
		span.SetAttributes(redacted...)
	}
}

func (redactQueryValues) OnEnd(trace.ReadOnlySpan)         {}
func (redactQueryValues) Shutdown(context.Context) error   { return nil }
func (redactQueryValues) ForceFlush(context.Context) error { return nil }

// redactQuery returns query, without its leading ?, with every value replaced by redactedValue and
// the names kept: token=abc&flag becomes token=Redacted&flag.
func redactQuery(query string) string {
	if query == "" {
		return ""
	}
	parameters := strings.Split(query, "&")
	for i, parameter := range parameters {
		if name, _, found := strings.Cut(parameter, "="); found {
			parameters[i] = name + "=" + redactedValue
		}
	}
	return strings.Join(parameters, "&")
}

// redactURLQuery redacts the query values of an absolute URL and leaves out its fragment.
func redactURLQuery(url string) string {
	url, _, _ = strings.Cut(url, "#")
	base, query, found := strings.Cut(url, "?")
	if !found {
		return url
	}
	return base + "?" + redactQuery(query)
}
