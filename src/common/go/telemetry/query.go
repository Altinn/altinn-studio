package telemetry

import (
	"context"
	"fmt"
	"slices"
	"strings"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/sdk/trace"
	semconv "go.opentelemetry.io/otel/semconv/v1.43.0"
)

// redactedValue replaces every query value in telemetry.
const redactedValue = "Redacted"

// redactingExporter replaces the values in url.full's and url.query's query with redactedValue
// before the spans reach the exporter, keeping the names, as in q=Redacted&flag. Query values can
// identify a person or carry a secret, and otelhttp's client spans record the whole URL in url.full.
//
// It redacts on export rather than when a span starts, since otelhttp's transport sets url.full
// after starting the span, and an attribute can be set at any time before the span ends.
type redactingExporter struct {
	trace.SpanExporter
}

func (e redactingExporter) ExportSpans(ctx context.Context, spans []trace.ReadOnlySpan) error {
	redacted := spans
	copied := false
	for i, span := range spans {
		attributes, changed := redactQueryAttributes(span.Attributes())
		if !changed {
			continue
		}
		if !copied {
			// Copy before the first change: the slice belongs to the span processor.
			redacted, copied = slices.Clone(spans), true
		}
		redacted[i] = redactedSpan{ReadOnlySpan: span, attributes: attributes}
	}
	if err := e.SpanExporter.ExportSpans(ctx, redacted); err != nil {
		return fmt.Errorf("export spans: %w", err)
	}
	return nil
}

// redactedSpan is a span with its attributes replaced.
type redactedSpan struct {
	trace.ReadOnlySpan

	attributes []attribute.KeyValue
}

func (s redactedSpan) Attributes() []attribute.KeyValue {
	return s.attributes
}

// redactQueryAttributes returns attributes with the query values in url.full and url.query
// redacted, and whether that changed any. It doesn't change attributes.
func redactQueryAttributes(attributes []attribute.KeyValue) ([]attribute.KeyValue, bool) {
	var redacted []attribute.KeyValue
	for i, kv := range attributes {
		var value string
		switch kv.Key {
		case semconv.URLFullKey:
			value = redactURLQuery(kv.Value.AsString())
		case semconv.URLQueryKey:
			value = redactQuery(kv.Value.AsString())
		default:
			continue
		}
		if value == kv.Value.AsString() {
			continue
		}
		if redacted == nil {
			redacted = slices.Clone(attributes)
		}
		redacted[i] = kv.Key.String(value)
	}
	if redacted == nil {
		return attributes, false
	}
	return redacted, true
}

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
