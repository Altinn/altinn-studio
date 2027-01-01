package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
	"time"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	sdkmetric "go.opentelemetry.io/otel/sdk/metric"
	"go.opentelemetry.io/otel/sdk/metric/metricdata"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"

	"altinn.studio/pdf3/internal/config"
	ihttp "altinn.studio/pdf3/internal/http"
	"altinn.studio/pdf3/internal/serviceowner"
	"altinn.studio/pdf3/internal/telemetry"
	"altinn.studio/pdf3/internal/telemetry/attr"
	"altinn.studio/pdf3/internal/types"

	sharedserviceowner "altinn.studio/common/domain/serviceowner"
)

var errWorkerUnreachable = errors.New("worker unreachable")

type failingTransport struct{}

func (failingTransport) RoundTrip(*http.Request) (*http.Response, error) {
	return nil, errWorkerUnreachable
}

func TestCallWorker_LogsRetriesAtInfoAndExhaustionAtError(t *testing.T) {
	var logs bytes.Buffer
	logger := slog.New(slog.NewTextHandler(&logs, nil))
	client := &http.Client{Transport: failingTransport{}}
	r := httptest.NewRequestWithContext(t.Context(), http.MethodPost, "/pdf", nil)
	const maxRetries = 2

	w := httptest.NewRecorder()
	if done := callWorker(
		logger,
		t.Context(),
		client,
		"http://worker/generate",
		r,
		w,
		time.Now(),
		1,
		maxRetries,
		nil,
		sharedserviceowner.Code{},
	); done {
		t.Fatal("callWorker() = true on a retryable failure, want a retry")
	}
	if got := logs.String(); !strings.Contains(got, `level=INFO msg="Worker request failed, will retry"`) {
		t.Errorf("retry log = %q, want it at INFO", got)
	}

	logs.Reset()
	if done := callWorker(
		logger,
		t.Context(),
		client,
		"http://worker/generate",
		r,
		w,
		time.Now(),
		maxRetries,
		maxRetries,
		nil,
		sharedserviceowner.Code{},
	); !done {
		t.Fatal("callWorker() = false on the last attempt, want it to give up")
	}
	if got := logs.String(); !strings.Contains(got, `level=ERROR msg="Error calling PDF worker"`) {
		t.Errorf("last attempt log = %q, want an error", got)
	}
	if w.Code != http.StatusInternalServerError {
		t.Errorf("status = %d, want 500", w.Code)
	}
}

// queueFullTransport answers every worker request as a worker with a full queue does.
type queueFullTransport struct{}

func (queueFullTransport) RoundTrip(*http.Request) (*http.Response, error) {
	return &http.Response{
		StatusCode: http.StatusTooManyRequests,
		Header:     http.Header{},
		Body:       io.NopCloser(strings.NewReader("")),
	}, nil
}

func TestCallWorker_CountsRetriesByReason(t *testing.T) {
	reader := sdkmetric.NewManualReader()
	previous := otel.GetMeterProvider()
	otel.SetMeterProvider(sdkmetric.NewMeterProvider(sdkmetric.WithReader(reader)))
	t.Cleanup(func() { otel.SetMeterProvider(previous) })
	logger := slog.New(slog.DiscardHandler)
	r := httptest.NewRequestWithContext(t.Context(), http.MethodPost, "/pdf", nil)
	const maxRetries = 2

	call := func(transport http.RoundTripper, attempt int) {
		t.Helper()
		callWorker(
			logger, t.Context(), &http.Client{Transport: transport}, "http://worker/generate",
			r, httptest.NewRecorder(), time.Now(), attempt, maxRetries, nil, sharedserviceowner.Code{},
		)
	}
	call(failingTransport{}, 1)
	call(failingTransport{}, 1)
	call(queueFullTransport{}, 1)
	// The last attempt gives up instead of retrying.
	call(failingTransport{}, maxRetries)
	call(queueFullTransport{}, maxRetries)

	var data metricdata.ResourceMetrics
	if err := reader.Collect(t.Context(), &data); err != nil {
		t.Fatalf("Collect() error = %v", err)
	}
	got := map[string]int64{}
	for _, scope := range data.ScopeMetrics {
		for _, m := range scope.Metrics {
			sum, ok := m.Data.(metricdata.Sum[int64])
			if m.Name != telemetry.ProxyWorkerRetriesMetric || !ok {
				continue
			}
			for _, point := range sum.DataPoints {
				reason, _ := point.Attributes.Value(attribute.Key(attr.ErrorType))
				got[reason.AsString()] += point.Value
			}
		}
	}
	want := map[string]int64{telemetry.RetryTransportError: 2, telemetry.RetryQueueFull: 1}
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("%s = %v, want %v", telemetry.ProxyWorkerRetriesMetric, got, want)
	}
}

// headerRecorder answers every worker request with a PDF and records the request's headers.
type headerRecorder struct {
	got *http.Header
}

func (h headerRecorder) RoundTrip(r *http.Request) (*http.Response, error) {
	*h.got = r.Header.Clone()
	return &http.Response{
		StatusCode: http.StatusOK,
		Header:     http.Header{},
		Body:       io.NopCloser(strings.NewReader("%PDF-")),
	}, nil
}

func TestGeneratePdf_ServiceOwnerAndApp(t *testing.T) {
	t.Parallel()

	const appPage = "https://ttd.apps.tt02.altinn.no/ttd/my-app/instance/512345/0fc98a23?pdf=1"
	tests := []struct {
		name             string
		configured       sharedserviceowner.Code
		header           string
		appHostname      string
		url              string
		wantServiceOwner string
		wantApp          string
	}{
		{
			name:             "header and app page",
			header:           "ttd",
			appHostname:      "tt02.altinn.no",
			url:              appPage,
			wantServiceOwner: "ttd",
			wantApp:          "my-app",
		},
		{
			name:             "configured service owner wins over the header",
			configured:       sharedserviceowner.MustParse("ttd"),
			header:           "ikta",
			appHostname:      "tt02.altinn.no",
			url:              appPage,
			wantServiceOwner: "ttd",
			wantApp:          "my-app",
		},
		{
			name:             "configured service owner without a header",
			configured:       sharedserviceowner.MustParse("ttd"),
			appHostname:      "tt02.altinn.no",
			url:              appPage,
			wantServiceOwner: "ttd",
			wantApp:          "my-app",
		},
		{name: "no header", appHostname: "tt02.altinn.no", url: appPage, wantApp: "my-app"},
		{name: "invalid header", header: "TTD", appHostname: "tt02.altinn.no", url: appPage, wantApp: "my-app"},
		{name: "unknown app hostname", header: "ttd", url: appPage, wantServiceOwner: "ttd"},
		{name: "page that isn't an app's", appHostname: "tt02.altinn.no", url: "https://example.com/ttd/my-app/"},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			spans := tracetest.NewSpanRecorder()
			var workerHeader http.Header
			client := &http.Client{Transport: headerRecorder{got: &workerHeader}}
			handler := otelhttp.NewHandler(
				http.HandlerFunc(generatePdf(
					slog.New(slog.DiscardHandler),
					client,
					"http://worker",
					tt.appHostname,
					tt.configured,
				)),
				"POST /pdf",
				otelhttp.WithTracerProvider(sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(spans))),
			)
			r := httptest.NewRequestWithContext(
				t.Context(),
				http.MethodPost,
				"/pdf",
				strings.NewReader(`{"url":"`+tt.url+`"}`),
			)
			r.Header.Set("Content-Type", "application/json")
			if tt.header != "" {
				r.Header.Set(serviceowner.Header, tt.header)
			}
			w := httptest.NewRecorder()
			handler.ServeHTTP(w, r)

			if w.Code != http.StatusOK {
				t.Fatalf("status = %d, want 200", w.Code)
			}
			if got := workerHeader.Get(serviceowner.Header); got != tt.wantServiceOwner {
				t.Errorf("worker got %s %q, want %q", serviceowner.Header, got, tt.wantServiceOwner)
			}
			attrs := attribute.NewSet(spans.Ended()[0].Attributes()...)
			for key, want := range map[string]string{attr.ServiceOwner: tt.wantServiceOwner, attr.App: tt.wantApp} {
				got, found := attrs.Value(attribute.Key(key))
				if want == "" && found {
					t.Errorf("span %s = %q, want none", key, got.AsString())
				}
				if want != "" && got.AsString() != want {
					t.Errorf("span %s = %q, want %q", key, got.AsString(), want)
				}
			}
		})
	}
}

// TestGeneratePdf_OversizedBody pins how the proxy answers a request for a page that is over the limit. The relay passes
// such a request on, since it does not know what the request is for.
func TestGeneratePdf_OversizedBody(t *testing.T) {
	t.Parallel()

	oversized := `{"url":"https://ttd.apps.tt02.altinn.no/` + strings.Repeat("x", 64*1024) + `"}`
	tests := []struct {
		name          string
		contentType   string
		want          ihttp.ProblemDetails
		contentLength int64
	}{
		{
			name:          "with Content-Length",
			contentType:   "application/json",
			contentLength: int64(len(oversized)),
			want: ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.11",
				Title:  "Request Entity Too Large",
				Status: http.StatusRequestEntityTooLarge,
				Detail: "Request body too large (max 65536 bytes)",
			},
		},
		{
			name:          "chunked",
			contentType:   "application/json",
			contentLength: -1,
			want: ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.11",
				Title:  "Request Entity Too Large",
				Status: http.StatusRequestEntityTooLarge,
				Detail: "Request body too large (max 65536 bytes)",
			},
		},
		{
			name:          "not JSON",
			contentType:   "text/plain",
			contentLength: int64(len(oversized)),
			want: ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.13",
				Title:  "Unsupported Media Type",
				Status: http.StatusUnsupportedMediaType,
				Detail: "Content-Type must be application/json",
			},
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			handler := generatePdf(
				slog.New(slog.DiscardHandler),
				&http.Client{Transport: failingTransport{}},
				"http://worker",
				"",
				sharedserviceowner.Code{},
			)
			r := httptest.NewRequestWithContext(t.Context(), http.MethodPost, "/pdf", strings.NewReader(oversized))
			r.Header.Set("Content-Type", tt.contentType)
			r.ContentLength = tt.contentLength
			w := httptest.NewRecorder()
			handler(w, r)

			var got ihttp.ProblemDetails
			if err := json.Unmarshal(w.Body.Bytes(), &got); err != nil {
				t.Fatalf("Unmarshal(%q) error = %v", w.Body.String(), err)
			}
			if w.Code != tt.want.Status || !reflect.DeepEqual(got, tt.want) {
				t.Fatalf("response = %d %+v, want %+v", w.Code, got, tt.want)
			}
		})
	}
}

func postDocument(
	t *testing.T,
	logger *slog.Logger,
	client *http.Client,
	workerAddr string,
) *httptest.ResponseRecorder {
	t.Helper()
	body := strings.NewReader(`{"appUrl":"https://ttd.apps.tt02.altinn.no/ttd/my-app/","document":{"blocks":[]}}`)
	r := httptest.NewRequestWithContext(t.Context(), http.MethodPost, "/pdf", body)
	r.Header.Set("Content-Type", "application/json")
	w := httptest.NewRecorder()
	generatePdf(logger, client, workerAddr, "tt02.altinn.no", sharedserviceowner.Code{})(w, r)
	return w
}

func TestGeneratePdf_PassesOnWhyADocumentIsNotPrintedWithoutTryingAgain(t *testing.T) {
	const reason = "a picture is damaged"
	for status, title := range map[int]string{
		http.StatusUnprocessableEntity: "Unprocessable Entity",
		http.StatusFailedDependency:    "Failed Dependency",
	} {
		var logs bytes.Buffer
		calls := 0
		worker := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
			calls++
			ihttp.WriteText(t.Context(), slog.New(slog.DiscardHandler), w, status, reason)
		}))
		w := postDocument(t, slog.New(slog.NewTextHandler(&logs, nil)), worker.Client(), worker.URL)
		worker.Close()

		var got ihttp.ProblemDetails
		if err := json.Unmarshal(w.Body.Bytes(), &got); err != nil {
			t.Fatalf("Unmarshal(%q) error = %v", w.Body.String(), err)
		}
		if w.Code != status || got.Status != status || got.Title != title || got.Detail != reason || calls != 1 {
			t.Errorf("answer after %d calls = %d %+v, want %d with the reason after 1", calls, w.Code, got, status)
		}
		if strings.Contains(logs.String(), "level=ERROR") {
			t.Errorf("logs = %s, want no error", logs.String())
		}
	}
}

// deadlineRecorder answers with a PDF, and records how long the proxy would have waited for it.
type deadlineRecorder struct{ got *time.Duration }

func (d deadlineRecorder) RoundTrip(r *http.Request) (*http.Response, error) {
	deadline, _ := r.Context().Deadline()
	*d.got = time.Until(deadline)
	return &http.Response{StatusCode: http.StatusOK, Header: http.Header{}, Body: http.NoBody}, nil
}

func TestGeneratePdf_WaitsLongerForADocumentThanTheWorkerDoes(t *testing.T) {
	var waits time.Duration
	client := &http.Client{Timeout: types.RequestTimeout(), Transport: deadlineRecorder{&waits}}
	if postDocument(t, slog.New(slog.DiscardHandler), client, "http://worker"); waits <= types.DocumentTimeout {
		t.Errorf("the proxy waits for %v, want more than %v", waits, types.DocumentTimeout)
	}
}

// loadAPIKeysEnv makes the test binary run loadAPIKeys, so TestLoadAPIKeys sees whether it exits.
const loadAPIKeysEnv = "PDF3_TEST_LOAD_API_KEYS"

// TestLoadAPIKeys checks that a proxy shared by all service owners, one in an environment without
// PDF3_SERVICEOWNER, refuses to start without API keys, and that every other proxy starts as before.
func TestLoadAPIKeys(t *testing.T) {
	t.Parallel()
	if os.Getenv(loadAPIKeysEnv) != "" {
		loadAPIKeys(slog.New(slog.NewTextHandler(os.Stderr, nil)), config.ReadConfig())
		return
	}

	keyFile := filepath.Join(t.TempDir(), "keys")
	if err := os.WriteFile(keyFile, []byte("core-key\n"), 0o600); err != nil {
		t.Fatalf("WriteFile() error = %v", err)
	}
	tests := []struct {
		name         string
		environment  string
		serviceOwner string
		apiKeysFile  string
		wantExit     bool
	}{
		{name: "shared cluster without keys", environment: "tt02", wantExit: true},
		{name: "shared cluster with keys", environment: "tt02", apiKeysFile: keyFile},
		{name: "tenant cluster", environment: "tt02", serviceOwner: "ttd"},
		{name: "local cluster", environment: "local"},
		{name: "localtest", environment: config.EnvironmentLocaltest},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			cmd := exec.CommandContext(t.Context(), os.Args[0], "-test.run=^TestLoadAPIKeys$")
			cmd.Env = append(
				os.Environ(),
				loadAPIKeysEnv+"=1",
				"PDF3_ENVIRONMENT="+tt.environment,
				config.ServiceOwnerEnv+"="+tt.serviceOwner,
				config.APIKeysFileEnv+"="+tt.apiKeysFile,
			)
			output, err := cmd.CombinedOutput()
			var exitErr *exec.ExitError
			exited := errors.As(err, &exitErr) && exitErr.ExitCode() == 1
			if exited != tt.wantExit || (!tt.wantExit && err != nil) {
				t.Fatalf("exited = %v (%v), want %v; output: %s", exited, err, tt.wantExit, output)
			}
			if tt.wantExit && !strings.Contains(string(output), "level=ERROR msg=\"PDF3_API_KEYS_FILE must be set") {
				t.Fatalf("output = %s, want the error logged", output)
			}
		})
	}
}
