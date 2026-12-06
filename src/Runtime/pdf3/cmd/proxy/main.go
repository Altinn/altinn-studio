package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"net/http"
	"os"
	"runtime"
	"strings"
	"time"
	"unicode/utf8"

	sharedserviceowner "altinn.studio/common/domain/serviceowner"
	"altinn.studio/pdf3/internal/appurl"
	"altinn.studio/pdf3/internal/assert"
	"altinn.studio/pdf3/internal/auth"
	"altinn.studio/pdf3/internal/config"
	ihttp "altinn.studio/pdf3/internal/http"
	"altinn.studio/pdf3/internal/log"
	iruntime "altinn.studio/pdf3/internal/runtime"
	"altinn.studio/pdf3/internal/serviceowner"
	"altinn.studio/pdf3/internal/telemetry"
	"altinn.studio/pdf3/internal/telemetry/attr"
	"altinn.studio/pdf3/internal/testing"
	"altinn.studio/pdf3/internal/types"

	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"
	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/propagation"
	"go.opentelemetry.io/otel/trace"
)

//nolint:funlen // The proxy entrypoint still intentionally owns startup, probes, and shutdown wiring.
func main() {
	logger := log.NewComponent("proxy")

	logger.Info("Starting", attr.GoMaxProcs, runtime.GOMAXPROCS(0), attr.NumCPU, runtime.NumCPU())

	cfg := config.ReadConfig()
	otelShutdown, err := telemetry.ConfigureOTel(
		context.Background(),
		cfg.Environment,
		config.ResolveOTelSignals(cfg.Environment),
	)
	if err != nil {
		logger.Error("Failed to initialize telemetry", attr.Error, err)
		os.Exit(1)
	}

	apiKeys := loadAPIKeys(logger, cfg)

	hostParams := config.ResolveHostParametersForEnvironment(cfg.Environment)

	host := iruntime.NewHost(
		hostParams.ReadinessDrainDelay,
		hostParams.ShutdownPeriod,
		hostParams.ShutdownHardPeriod,
	)
	defer host.Stop()

	// Setup HTTP client for worker communication
	workerHTTPAddr := os.Getenv("PDF3_WORKER_HTTP_ADDR")
	if workerHTTPAddr == "" {
		workerHTTPAddr = "http://localhost:5031"
	}

	httpClient := &http.Client{
		Timeout:   types.RequestTimeout(),
		Transport: http.DefaultTransport,
	}

	// Setup HTTP server
	http.HandleFunc("/health/startup", func(w http.ResponseWriter, r *http.Request) {
		ihttp.WriteProbe(r.Context(), logger, w, !host.IsShuttingDown())
	})
	http.HandleFunc("/health/ready", func(w http.ResponseWriter, r *http.Request) {
		ihttp.WriteProbe(r.Context(), logger, w, !host.IsShuttingDown())
	})
	http.HandleFunc("/health/live", func(w http.ResponseWriter, r *http.Request) {
		ihttp.WriteText(r.Context(), logger, w, http.StatusOK, "OK")
	})

	pdfHandler := generatePdf(logger, httpClient, workerHTTPAddr, cfg.AppHostname, cfg.ServiceOwner)
	// Behind the API key like /pdf, so a relay's check also covers its key.
	healthHandler := workerHealth(logger, workerHTTPAddr, host.IsShuttingDown)
	if apiKeys != nil {
		go apiKeys.Watch(host.ServerContext(), auth.ReloadInterval)
		pdfHandler = auth.RequireAPIKey(logger, apiKeys, pdfHandler)
		healthHandler = auth.RequireAPIKey(logger, apiKeys, healthHandler)
	}
	http.Handle("/pdf", telemetry.WrapHandler("POST /pdf", pdfHandler))
	http.HandleFunc("/pdf/health", healthHandler)

	// Only register test output endpoint in test internals mode
	if iruntime.IsTestInternalsMode {
		http.HandleFunc("/testoutput/", forwardTestOutputRequest(logger, httpClient))
	}

	server := &http.Server{
		Addr:              ":5030",
		ReadHeaderTimeout: 5 * time.Second,
		BaseContext: func(_ net.Listener) context.Context {
			return host.ServerContext()
		},
	}

	go func() {
		logger.Info("Starting proxy HTTP server", attr.ListenAddress, server.Addr, attr.WorkerAddress, workerHTTPAddr)
		if listenErr := server.ListenAndServe(); listenErr != nil && !errors.Is(listenErr, http.ErrServerClosed) {
			logger.Error("HTTP server crashed", attr.Error, listenErr)
			os.Exit(1)
		}
	}()

	host.WaitForShutdownSignal()
	host.WaitForReadinessDrain()

	logger.Info("Shutting down HTTP server")
	err = server.Shutdown(host.ServerContext())
	if err != nil {
		logger.Warn("Failed to wait for ongoing requests to finish, waiting for forced cancellation")
		host.WaitForHardShutdown()
	} else {
		logger.Info("Gracefully shut down HTTP server")
	}

	logger.Info("Shutting down telemetry")
	telemetryShutdownTimeout := config.ResolveTelemetryShutdownTimeoutForEnvironment(cfg.Environment)
	if telemetryShutdownTimeout == 0 {
		logger.Info("Skipping graceful telemetry flush", attr.DeploymentEnvironmentName, cfg.Environment)
	} else {
		shutdownCtx, cancel := context.WithTimeout(context.Background(), telemetryShutdownTimeout)
		defer cancel()
		if err := otelShutdown(shutdownCtx); err != nil {
			logger.Warn("Failed to gracefully shut down telemetry", attr.Error, err)
		}
	}

	logger.Info("Server shut down gracefully")
}

// loadAPIKeys returns the API keys callers must present, or nil if PDF3_API_KEYS_FILE is not set
// and no API key is required. It exits if the keys can't be loaded, or if they are missing where
// they are required.
func loadAPIKeys(logger *slog.Logger, cfg *config.Config) *auth.KeyFile {
	if cfg.APIKeysFile == "" {
		// Without PDF3_SERVICEOWNER, a proxy in an environment is shared by all service owners and
		// reachable from the internet, so it must not start without API keys. Tenant clusters set
		// PDF3_SERVICEOWNER, and local clusters and localtest have no app hostname.
		if cfg.AppHostname != "" && cfg.ServiceOwner.IsZero() {
			logger.Error(
				"PDF3_API_KEYS_FILE must be set where PDF3_SERVICEOWNER is not, in a cluster shared by all service owners",
				attr.ConfigEnvVar,
				config.APIKeysFileEnv,
				attr.DeploymentEnvironmentName,
				cfg.Environment,
			)
			os.Exit(1)
		}
		return nil
	}
	keys, err := auth.Load(logger, cfg.APIKeysFile)
	if err != nil {
		logger.Error(
			"Failed to load API keys",
			attr.ConfigEnvVar, config.APIKeysFileEnv,
			attr.APIKeysFile, cfg.APIKeysFile,
			attr.Error, err,
		)
		os.Exit(1)
	}
	logger.Info("Requiring an API key", attr.APIKeysFile, cfg.APIKeysFile)
	return keys
}

//nolint:funlen,gocognit // This request path keeps validation, retry policy, and response mapping in one handler.
func generatePdf(
	logger *slog.Logger,
	client *http.Client,
	workerAddr string,
	appHostname string,
	configuredServiceOwner sharedserviceowner.Code,
) func(http.ResponseWriter, *http.Request) {
	return func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		// The worker resolves it the same way, so the proxy's and the worker's spans agree.
		serviceOwner := serviceowner.Resolve(configuredServiceOwner, r.Header.Get(serviceowner.Header))
		if !serviceOwner.IsZero() {
			trace.SpanFromContext(r.Context()).
				SetAttributes(attribute.String(attr.ServiceOwner, serviceOwner.String()))
		}
		if r.Method != http.MethodPost {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusMethodNotAllowed, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.5",
				Title:  "Method Not Allowed",
				Status: http.StatusMethodNotAllowed,
				Detail: "Only POST method is allowed",
			})
			return
		}
		ct := strings.ToLower(r.Header.Get("Content-Type"))
		if !strings.HasPrefix(ct, "application/json") {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusUnsupportedMediaType, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.13",
				Title:  "Unsupported Media Type",
				Status: http.StatusUnsupportedMediaType,
				Detail: "Content-Type must be application/json",
			})
			return
		}
		const maxBodySize = 1024 * 64 // 64K should be plenty for the JSON request
		if r.ContentLength > maxBodySize {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusRequestEntityTooLarge, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.11",
				Title:  "Request Entity Too Large",
				Status: http.StatusRequestEntityTooLarge,
				Detail: fmt.Sprintf("Request body too large (max %d bytes)", maxBodySize),
			})
			return
		}
		if !iruntime.IsTestInternalsMode && r.Header.Get(testing.TestInputHeaderName) != "" {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusBadRequest, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.1",
				Title:  "Bad Request",
				Status: http.StatusBadRequest,
				Detail: "Illegal test internals mode header",
			})
			return
		}

		r.Body = http.MaxBytesReader(w, r.Body, maxBodySize)
		defer func() {
			if closeErr := r.Body.Close(); closeErr != nil {
				logger.WarnContext(r.Context(), "Failed to close request body", attr.Error, closeErr)
			}
		}()

		var req types.PdfRequest
		if err := json.NewDecoder(r.Body).Decode(&req); err != nil {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusBadRequest, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.1",
				Title:  "Bad Request",
				Status: http.StatusBadRequest,
				Detail: fmt.Sprintf("Invalid JSON payload: %v", err),
			})
			return
		}
		recordURLKind(r.Context(), appHostname, req.URL)
		recordApp(r.Context(), appHostname, req.URL)

		// Validate request
		if err := req.Validate(); err != nil {
			ihttp.WriteProblemDetails(logger, w, r, http.StatusBadRequest, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.5.1",
				Title:  "Bad Request",
				Status: http.StatusBadRequest,
				Detail: fmt.Sprintf("Validation error: %v", err),
			})
			return
		}

		// Start generating the PDF with some (rather dumb) retry logic
		// Retry logic:
		//   Max 40 retry attempts on 429 (queue full) errors,
		//   while waiting 250ms in between attempts
		//   means we might try to allocate a worker for 10 seconds before giving up.
		//   If the cluster has available capacity a pod can boot in 2-10 seconds
		const maxRetries = 40
		reqLogger := logger.With(attr.RequestURL, telemetry.RedactURL(req.URL), attr.MaxRetries, maxRetries)
		reqLogger.Info("Generating PDF")

		// Prepare request body
		reqBody, err := json.Marshal(req)
		if err != nil {
			ihttp.WriteProblemDetails(reqLogger, w, r, http.StatusInternalServerError, ihttp.ProblemDetails{
				Type:   "https://tools.ietf.org/html/rfc7231#section-6.6.1",
				Title:  "Internal Server Error",
				Status: http.StatusInternalServerError,
				Detail: fmt.Sprintf("Failed to marshal request: %v", err),
			})
			return
		}

		workerEndpoint := workerAddr + "/generate"

		attempt := 1
		for {
			assert.That(attempt <= maxRetries, "Overflowed retry attempts")

			ret := callWorker(
				reqLogger,
				r.Context(),
				client,
				workerEndpoint,
				r,
				w,
				start,
				attempt,
				maxRetries,
				reqBody,
				serviceOwner,
			)
			if ret {
				return
			}

			// Check if context is cancelled before retrying
			if r.Context().Err() != nil {
				return
			}

			attempt++
		}
	}
}

//nolint:funlen,gocognit,gocyclo // Worker retry/error mapping is easier to audit when kept as one flow.
func callWorker(
	logger *slog.Logger,
	ctx context.Context,
	client *http.Client,
	workerEndpoint string,
	r *http.Request,
	w http.ResponseWriter,
	start time.Time,
	attempt int,
	maxRetries int,
	reqBody []byte,
	serviceOwner sharedserviceowner.Code,
) bool {
	// Call worker via HTTP
	//nolint:gosec // workerEndpoint comes from trusted runtime configuration, not an external client input.
	httpReq, err := http.NewRequestWithContext(ctx, http.MethodPost, workerEndpoint, bytes.NewReader(reqBody))
	if err != nil {
		ihttp.WriteProblemDetails(logger, w, r, http.StatusInternalServerError, ihttp.ProblemDetails{
			Type:   "https://tools.ietf.org/html/rfc7231#section-6.6.1",
			Title:  "Internal Server Error",
			Status: http.StatusInternalServerError,
			Detail: fmt.Sprintf("Failed to create worker request: %v", err),
		})
		return true
	}
	httpReq.Header.Set("Content-Type", "application/json")
	// Propagate trace context so the worker spans link to the proxy's parent span.
	// Done manually because we don't use otelhttp.NewTransport (it would mark each
	// retried 429 response as a span error, creating false error noise).
	otel.GetTextMapPropagator().Inject(ctx, propagation.HeaderCarrier(httpReq.Header))
	if !serviceOwner.IsZero() {
		httpReq.Header.Set(serviceowner.Header, serviceOwner.String())
	}
	if iruntime.IsTestInternalsMode && testing.HasTestHeader(r.Header) {
		testing.CopyTestInput(httpReq.Header, r.Header)
	}

	//nolint:gosec // workerEndpoint is derived from trusted runtime configuration.
	resp, err := client.Do(httpReq)
	workerId := ""
	workerIP := ""
	if resp != nil {
		workerId = resp.Header.Get("X-Worker-Id")
		workerIP = resp.Header.Get("X-Worker-Ip")
		logger = logger.With(
			attr.WorkerID, workerId,
			attr.Attempt, attempt,
		)
	} else {
		logger = logger.With(
			attr.Attempt, attempt,
		)
	}
	if err != nil {
		if attempt < maxRetries && ctx.Err() == nil {
			// This is an error condition that may hit if the worker
			// crashes or similar. Worthwhile to retry here. Retries are logged at INFO, so they
			// are not exported; they are counted, and running out of them is logged as an error below.
			telemetry.CountRetry(ctx, telemetry.ProxyWorkerRetriesMetric, telemetry.RetryTransportError)
			logger.InfoContext(
				ctx,
				"Worker request failed, will retry",
				attr.ElapsedMs, time.Since(start).Milliseconds(),
				attr.Error, err,
			)
			select {
			case <-time.After(250 * time.Millisecond):
			case <-ctx.Done():
			}
			return false
		}
		ihttp.WriteProblemDetails(logger, w, r, http.StatusInternalServerError, ihttp.ProblemDetails{
			Type:   "https://tools.ietf.org/html/rfc7231#section-6.6.1",
			Title:  "Internal Server Error",
			Status: http.StatusInternalServerError,
			Detail: fmt.Sprintf("Failed to communicate with PDF worker: %v", err),
		})
		logger.ErrorContext(
			ctx,
			"Error calling PDF worker",
			attr.ElapsedMs, time.Since(start).Milliseconds(),
			attr.Error, err,
		)
		return true
	}
	defer func() {
		if closeErr := resp.Body.Close(); closeErr != nil {
			logger.WarnContext(ctx, "Failed to close worker response body", attr.Error, closeErr)
		}
	}()

	// Check if generation was successful
	if resp.StatusCode == http.StatusOK {
		// In test internals mode, pass back the worker IP to the client
		// so they can route test output requests to the correct worker pod
		if iruntime.IsTestInternalsMode && testing.HasTestHeader(r.Header) {
			assert.That(workerIP != "", "Worker IP should always be set in test internals mode")
			w.Header().Set("X-Worker-Ip", workerIP)
			w.Header().Set("X-Worker-Id", workerId)
			logger.Debug("Returning worker info", attr.WorkerIP, workerIP)
		}

		// Success - return PDF data
		w.Header().Set("Content-Type", "application/pdf")

		w.WriteHeader(http.StatusOK)
		if _, copyErr := io.Copy(w, resp.Body); copyErr != nil {
			logger.ErrorContext(ctx, "Failed to write PDF response data", attr.Error, copyErr)
		}
		logger.Info("Successfully generated PDF",
			attr.ElapsedMs, time.Since(start).Milliseconds(),
		)
		return true
	}

	// Check if this is a retryable error (429 - queue full)
	if resp.StatusCode == http.StatusTooManyRequests && attempt < maxRetries {
		telemetry.CountRetry(ctx, telemetry.ProxyWorkerRetriesMetric, telemetry.RetryQueueFull)
		logger.InfoContext(
			ctx,
			"Worker queue full, retrying",
			attr.ElapsedMs, time.Since(start).Milliseconds(),
		)
		select {
		case <-time.After(250 * time.Millisecond):
		case <-ctx.Done():
		}
		return false
	}

	// Non-retryable error or max retries reached
	statusCode := resp.StatusCode
	errorDetailBytes, err := io.ReadAll(resp.Body)
	errorDetail := ""
	if err != nil {
		logger.ErrorContext(ctx, "Error reading PDF worker response body", attr.Error, err)
	}
	if !utf8.Valid(errorDetailBytes) {
		logger.WarnContext(ctx, "Worker didn't return valid response body")
	} else {
		errorDetail = string(errorDetailBytes)
	}

	problemType := "https://tools.ietf.org/html/rfc7231#section-6.6.1"
	problemTitle := "Internal Server Error"
	if statusCode == http.StatusTooManyRequests {
		problemType = "https://tools.ietf.org/html/rfc6585#section-4"
		problemTitle = "Too Many Requests"
	} else if statusCode >= 400 && statusCode < 500 {
		problemType = "https://tools.ietf.org/html/rfc7231#section-6.5.1"
		problemTitle = "Bad Request"
	}

	// In test internals mode, pass back the worker IP even on errors
	// so tests can still fetch test output from the correct worker
	if iruntime.IsTestInternalsMode && testing.HasTestHeader(r.Header) {
		assert.That(workerIP != "", "Worker IP should always be set in test internals mode")
		w.Header().Set("X-Worker-Ip", workerIP)
		w.Header().Set("X-Worker-Id", workerId)
	}

	ihttp.WriteProblemDetails(logger, w, r, statusCode, ihttp.ProblemDetails{
		Type:   problemType,
		Title:  problemTitle,
		Status: statusCode,
		Detail: errorDetail,
	})
	logger.ErrorContext(
		ctx,
		"Error during generation",
		attr.ElapsedMs, time.Since(start).Milliseconds(),
		attr.HTTPResponseStatusCode, statusCode,
		attr.ErrorDetail, errorDetail,
	)
	return true
}

const (
	// urlKindKey is what the request's URL renders, see appurl.Kind. It is on the request's
	// HTTP server span and metrics.
	urlKindKey = attribute.Key(attr.URLKind)
	// urlRejectionKey is why the URL is not an app URL, on the span only.
	urlRejectionKey = attribute.Key(attr.URLRejection)
)

// recordURLKind records what rawURL renders on the request's HTTP server span and metrics. It
// records nothing where the environment's app hostname is not known, as in localtest. The
// request is served the same either way.
func recordURLKind(ctx context.Context, appHostname string, rawURL string) {
	if appHostname == "" {
		return
	}
	kind, reason := appurl.Classify(rawURL, appHostname)
	kindAttr := urlKindKey.String(string(kind))
	labeler, _ := otelhttp.LabelerFromContext(ctx)
	labeler.Add(kindAttr)

	span := trace.SpanFromContext(ctx)
	span.SetAttributes(kindAttr)
	if reason != "" {
		span.SetAttributes(urlRejectionKey.String(reason))
	}
}

// recordApp records the app whose page rawURL is on the request's HTTP server span, not on its
// metrics. It records nothing if rawURL isn't an app's page or the environment's app hostname is
// not known.
func recordApp(ctx context.Context, appHostname string, rawURL string) {
	app, err := appurl.Parse(rawURL, appHostname)
	if err != nil {
		return
	}
	trace.SpanFromContext(ctx).SetAttributes(attribute.String(attr.App, app.App))
}

func forwardTestOutputRequest(logger *slog.Logger, client *http.Client) func(http.ResponseWriter, *http.Request) {
	return func(w http.ResponseWriter, r *http.Request) {
		assert.That(
			iruntime.IsTestInternalsMode,
			"Test output endpoint should only be registered in test internals mode",
		)

		// Extract test ID from URL path: /testoutput/{id}
		testID := strings.TrimPrefix(r.URL.Path, "/testoutput/")

		// Client should provide the worker IP via header to ensure we hit the right pod
		targetWorkerIP := r.Header.Get("X-Target-Worker-Ip")
		assert.That(targetWorkerIP != "", "X-Target-Worker-IP header is required in test internals mode")
		assert.That(net.ParseIP(targetWorkerIP) != nil, "X-Target-Worker-IP must be a valid IP address")

		// Route directly to the specified worker pod IP
		workerEndpoint := "http://" + net.JoinHostPort(targetWorkerIP, "5031") + r.URL.Path
		logger.Debug("Routing test output request", attr.TestID, testID, attr.WorkerIP, targetWorkerIP)

		//nolint:gosec // targetWorkerIP is validated as an IP address and only used for internal test routing.
		httpReq, err := http.NewRequestWithContext(r.Context(), r.Method, workerEndpoint, nil)
		if err != nil {
			ihttp.WriteText(r.Context(), logger, w, http.StatusInternalServerError, "Failed to create worker request")
			return
		}

		//nolint:gosec // targetWorkerIP is validated as an IP address and only used for internal test routing.
		resp, err := client.Do(httpReq)
		if err != nil {
			ihttp.WriteText(
				r.Context(),
				logger,
				w,
				http.StatusInternalServerError,
				fmt.Sprintf("Failed to communicate with worker: %v", err),
			)
			return
		}
		defer func() {
			if closeErr := resp.Body.Close(); closeErr != nil {
				logger.Warn("Failed to close forwarded response body", attr.Error, closeErr)
			}
		}()

		// Copy response headers and status
		for key, values := range resp.Header {
			for _, value := range values {
				w.Header().Add(key, value)
			}
		}
		w.WriteHeader(resp.StatusCode)

		// Copy response body
		if _, err := io.Copy(w, resp.Body); err != nil {
			logger.Error("Failed to write test output response", attr.Error, err)
		}
	}
}
