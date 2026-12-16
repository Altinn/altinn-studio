// Package proxy forwards apps' requests to the Altinn Platform's APIs, and adds what the platform requires of
// them: the app's APIM subscription key and a platform access token that names the app.
package proxy

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"log/slog"
	"net"
	"net/http"
	"net/http/httputil"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"

	"go.opentelemetry.io/otel"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/metric"
	"go.opentelemetry.io/otel/propagation"
	semconv "go.opentelemetry.io/otel/semconv/v1.43.0"
	"go.opentelemetry.io/otel/semconv/v1.43.0/httpconv"
	"go.opentelemetry.io/otel/trace"

	"altinn.studio/common/domain/app"
	commontelemetry "altinn.studio/common/telemetry"
	"altinn.studio/platform-proxy/internal/accesstoken"
	"altinn.studio/platform-proxy/internal/identity"
	"altinn.studio/platform-proxy/internal/subscriptionkey"
	"altinn.studio/platform-proxy/internal/telemetry"
	"altinn.studio/platform-proxy/internal/telemetry/attr"
)

// The error.type values for requests the proxy could not complete.
const (
	errorTokenUnavailable = "access_token_unavailable"
	// errorUnknownAPI means the request was not for one of the platform's APIs the proxy forwards to.
	errorUnknownAPI = "unknown_api"
	// errorCallerNotIdentified means the proxy could not tell which app sent the request.
	errorCallerNotIdentified = "caller_not_identified"
	// errorSubscriptionKeyMissing means the proxy has no subscription key for the app, and the app sent none.
	errorSubscriptionKeyMissing = "subscription_key_missing"
	// errorSubscriptionKeyNotLoaded means the proxy hasn't listed the subscription key Secrets yet.
	errorSubscriptionKeyNotLoaded = "subscription_key_not_loaded"
	// errorSubscriptionKeyInvalid means the app's subscription key Secret holds no valid key.
	errorSubscriptionKeyInvalid = "subscription_key_invalid"
	errorHopByHopHeader         = "hop_by_hop_header"
	// errorUpgrade means the request asked to switch protocols.
	errorUpgrade         = "upgrade"
	errorClientDropped   = "client_dropped"
	errorUpstreamTimeout = "upstream_timeout"
	// errorUpstreamUnreachable means the proxy could not connect to the platform.
	errorUpstreamUnreachable = "upstream_unreachable"
	// errorUpstreamCertificate means the platform's certificate did not verify.
	errorUpstreamCertificate = "upstream_certificate"
	errorUpstreamFailed      = "upstream_failed"
	// errorResponseAborted means the upstream's response failed after its status was sent, so the app got a
	// truncated response that the server aborted.
	errorResponseAborted = "response_aborted"
)

// warningInterval is how often the proxy logs that it refused requests from one caller for the same reason, so
// an app that keeps calling does not flood the logs. Every refusal is on the request's span and metrics.
const warningInterval = time.Minute

// TokenIssuer issues platform access tokens.
type TokenIssuer interface {
	// Token returns a token that names the app name.
	Token(name app.Name) (string, error)
}

// Identifier tells which app sent a request.
type Identifier interface {
	// Identify returns the caller whose Linkerd identity is clientID, the value of l5d-client-id.
	Identify(clientID string) identity.Caller
}

// SubscriptionKeys holds the apps' subscription keys.
type SubscriptionKeys interface {
	// Key returns the subscription key of the app id, subscriptionkey.ErrNoSecret when the app has none,
	// subscriptionkey.ErrNotLoaded before the keys are loaded, or another error when its Secret is broken.
	Key(id app.ID) (string, error)
}

// Proxy forwards requests to the platform.
type Proxy struct {
	logger   *slog.Logger
	issuer   TokenIssuer
	callers  Identifier
	keys     SubscriptionKeys
	reverse  *httputil.ReverseProxy
	tracer   trace.Tracer
	duration metric.Float64Histogram
	// warned is when the proxy last logged a refusal, by its reason and the caller's service account.
	warned   map[string]time.Time
	warnedMu sync.Mutex
}

// New returns a proxy to upstream, the platform's origin, such as https://platform.altinn.no. Requests keep
// their path and query, which the platform's APIs are under.
func New(
	logger *slog.Logger,
	upstream *url.URL,
	issuer TokenIssuer,
	callers Identifier,
	keys SubscriptionKeys,
) (*Proxy, error) {
	duration, err := httpconv.NewServerRequestDuration(telemetry.Meter())
	if err != nil {
		return nil, fmt.Errorf("create request duration histogram: %w", err)
	}
	p := &Proxy{
		logger:   logger,
		issuer:   issuer,
		callers:  callers,
		keys:     keys,
		tracer:   telemetry.Tracer(),
		duration: duration.Inst(),
		warned:   map[string]time.Time{},
	}
	p.reverse = &httputil.ReverseProxy{
		Rewrite: func(pr *httputil.ProxyRequest) {
			// Sets the Host header to the platform's. ReverseProxy has already removed any X-Forwarded
			// headers the app sent, and none are added: the platform has no use for pod addresses.
			pr.SetURL(upstream)
			// After ReverseProxy has removed the hop-by-hop headers.
			setCredentials(pr.Out.Header, requestFrom(pr.In.Context()))
			// Only the trace context, so the platform's spans join the request's trace. Baggage is sent
			// as the app sent it.
			propagation.TraceContext{}.Inject(pr.Out.Context(), propagation.HeaderCarrier(pr.Out.Header))
		},
		Transport:    newTransport(),
		ErrorHandler: p.handleError,
		// ReverseProxy's own messages quote errors that can hold the request or the response, such as a
		// malformed trailer. What they report, a response cut off on the way to the app, is in the request's
		// span and metrics as response_aborted.
		ErrorLog: log.New(io.Discard, "", 0),
	}
	return p, nil
}

// setCredentials removes Linkerd's headers and the credentials the app sent from header, the outgoing request's,
// and sets the proxy's. Linkerd's headers, such as the caller's identity, are for the proxy only. Exactly one token
// header leaves the proxy, since the platform rejects a request with more than one token. The app's key replaces
// any the app sent, and an API that takes no key gets none. Names are compared in any case, as the map can hold a
// name as it was set.
func setCredentials(header http.Header, req *request) {
	removeKey := req.subscriptionKey != "" || req.subscriptionKeyOutcome == attr.SubscriptionKeyNotUsed
	for name := range header {
		if strings.HasPrefix(strings.ToLower(name), "l5d-") ||
			strings.EqualFold(name, accesstoken.Header) ||
			strings.EqualFold(name, IntegrationPointTokenHeader) ||
			(removeKey && strings.EqualFold(name, SubscriptionKeyHeader)) {
			delete(header, name)
		}
	}
	if req.token != "" {
		header.Set(req.tokenHeader, req.token)
	}
	if req.subscriptionKey != "" {
		header.Set(SubscriptionKeyHeader, req.subscriptionKey)
	}
}

// newTransport has no overall timeout and no timeout for the response headers: an upload of a large data
// element can take minutes, and the app's own HttpClient timeout decides how long it waits.
func newTransport() *http.Transport {
	return &http.Transport{
		Proxy: http.ProxyFromEnvironment,
		DialContext: (&net.Dialer{
			Timeout:   5 * time.Second,
			KeepAlive: 30 * time.Second,
		}).DialContext,
		TLSHandshakeTimeout:   5 * time.Second,
		ExpectContinueTimeout: time.Second,
		ForceAttemptHTTP2:     true,
		MaxIdleConns:          256,
		MaxIdleConnsPerHost:   256,
		IdleConnTimeout:       90 * time.Second,
	}
}

// request is what the proxy learns about a request while it handles it, for its span and metrics.
type request struct {
	start time.Time
	// err is the proxy's own error, never one from the transport, whose message can hold request content.
	err error
	// caller is who sent the request, once the proxy has looked.
	caller identity.Caller
	// accessToken is one of the attr.AccessToken* values, or empty if the proxy did not get that far.
	accessToken string
	// subscriptionKeyOutcome is one of the attr.SubscriptionKey* values, or empty if the proxy did not get
	// that far.
	subscriptionKeyOutcome string
	// tokenHeader is the header the API reads the token from, and token the token the proxy puts there.
	tokenHeader string
	token       string
	// subscriptionKey is the key the proxy sets, if any.
	subscriptionKey string
	errorType       string
	method          string
	route           string
}

type requestKey struct{}

func (p *Proxy) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	req := &request{start: time.Now(), method: requestMethod(r.Method), route: Route(r.URL.Path)}
	ctx := otel.GetTextMapPropagator().Extract(r.Context(), propagation.HeaderCarrier(r.Header))
	// The span has no URL path or query: a path can hold a national identity number, and the route says
	// which of the platform's APIs the request is for.
	ctx, span := p.tracer.Start(
		ctx,
		req.method+" "+req.route,
		trace.WithSpanKind(trace.SpanKindServer),
		trace.WithAttributes(semconv.HTTPRequestMethodKey.String(req.method), semconv.HTTPRoute(req.route)),
	)
	defer span.End()
	ctx = context.WithValue(ctx, requestKey{}, req)
	r = r.WithContext(ctx)

	recorder := &statusRecorder{ResponseWriter: w}
	// Deferred so that a response ReverseProxy aborts with a panic is recorded too.
	defer func() {
		recovered := recover()
		if recovered != nil && req.errorType == "" {
			req.errorType = errorResponseAborted
		}
		p.record(ctx, span, req, recorder.status)
		if recovered != nil {
			panic(recovered)
		}
	}()

	if p.prepare(ctx, recorder, r, req) {
		p.reverse.ServeHTTP(recorder, r)
	}
}

// prepare decides what the proxy adds to the request, and reports whether to forward it. If not, it has
// answered the request.
func (p *Proxy) prepare(ctx context.Context, w http.ResponseWriter, r *http.Request, req *request) bool {
	target, ok := lookup(r.URL.Path)
	if !ok {
		req.errorType = errorUnknownAPI
		writeProblem(ctx, p.logger, w, http.StatusNotFound, "The platform proxy forwards only to the platform's APIs")
		return false
	}
	req.tokenHeader = target.tokenHeader

	// No platform API switches protocols, and after a switch the proxy would no longer see what the app sends.
	if r.Header.Get("Upgrade") != "" || namesHopByHop(r.Header, "Upgrade") {
		req.errorType = errorUpgrade
		writeProblem(ctx, p.logger, w, http.StatusBadRequest, "The platform proxy does not switch protocols")
		return false
	}

	// ReverseProxy would remove a header that Connection names, so the platform would not get it.
	if namesHopByHop(r.Header, accesstoken.Header, IntegrationPointTokenHeader, SubscriptionKeyHeader) {
		req.errorType = errorHopByHopHeader
		writeProblem(ctx, p.logger, w, http.StatusBadRequest,
			"The Connection header must not name a credential header")
		return false
	}

	// Linkerd sets the header from the connection's mTLS identity and removes any value the app sent, so a
	// request has exactly one. Any other number means Linkerd did not handle the request.
	if clientIDs := r.Header.Values(identity.ClientIDHeader); len(clientIDs) == 1 {
		req.caller = p.callers.Identify(clientIDs[0])
	} else {
		req.caller = identity.Caller{Outcome: identity.NoIdentity}
	}
	if req.caller.Outcome != identity.Identified {
		req.errorType = errorCallerNotIdentified
		p.warnOnce(ctx, req.caller, "Refused a request from a caller that is not an app the proxy can identify")
		writeProblem(ctx, p.logger, w, http.StatusForbidden,
			"The platform proxy forwards only requests from apps it can identify")
		return false
	}

	if !p.prepareSubscriptionKey(ctx, w, r, req, target) {
		return false
	}

	// The token names the app the proxy identified. Any token the app sent is replaced, so that an app can't
	// send a token that names another app through the proxy.
	token, err := p.issuer.Token(req.caller.App.Name)
	if err != nil {
		req.errorType, req.err = errorTokenUnavailable, err
		p.logger.ErrorContext(ctx, "Failed to issue a platform access token", attr.Error, err)
		writeProblem(ctx, p.logger, w, http.StatusServiceUnavailable,
			"The platform proxy cannot sign access tokens")
		return false
	}
	req.token, req.accessToken = token, attr.AccessTokenAdded
	if hasValue(r.Header, accesstoken.Header) || hasValue(r.Header, IntegrationPointTokenHeader) {
		req.accessToken = attr.AccessTokenReplaced
	}
	return true
}

// prepareSubscriptionKey decides the subscription key the request carries, and reports whether to forward it.
// The app's own key, from its Secret, replaces any the app sent, so APIM counts the request for the app the
// proxy identified. Without a Secret, a key the app sent is passed on, as v8 apps send their own. A Secret that
// holds no valid key refuses the request, rather than letting a key the app sent count against its subscription.
func (p *Proxy) prepareSubscriptionKey(
	ctx context.Context,
	w http.ResponseWriter,
	r *http.Request,
	req *request,
	target api,
) bool {
	if !target.subscriptionKeyFor(r.URL.Path) {
		req.subscriptionKeyOutcome = attr.SubscriptionKeyNotUsed
		return true
	}
	sent := hasValue(r.Header, SubscriptionKeyHeader)
	key, err := p.keys.Key(req.caller.App)
	switch {
	case err == nil:
		req.subscriptionKey = key
		req.subscriptionKeyOutcome = attr.SubscriptionKeyAdded
		if sent {
			req.subscriptionKeyOutcome = attr.SubscriptionKeyReplaced
		}
		return true
	case errors.Is(err, subscriptionkey.ErrNotLoaded):
		req.subscriptionKeyOutcome = attr.SubscriptionKeyNotLoaded
		req.errorType = errorSubscriptionKeyNotLoaded
		writeProblem(ctx, p.logger, w, http.StatusServiceUnavailable,
			"The platform proxy has not loaded the subscription keys yet")
		return false
	case !errors.Is(err, subscriptionkey.ErrNoSecret):
		req.subscriptionKeyOutcome = attr.SubscriptionKeyInvalid
		req.errorType = errorSubscriptionKeyInvalid
		p.warnOnce(ctx, req.caller, "Refused a request from an app whose subscription key Secret holds no valid key")
		writeProblem(ctx, p.logger, w, http.StatusServiceUnavailable,
			"The platform proxy has no valid subscription key for the app")
		return false
	case sent:
		req.subscriptionKeyOutcome = attr.SubscriptionKeyFromApp
		return true
	}
	req.subscriptionKeyOutcome = attr.SubscriptionKeyMissing
	req.errorType = errorSubscriptionKeyMissing
	p.warnOnce(ctx, req.caller, "Refused a request from an app that has no subscription key")
	writeProblem(ctx, p.logger, w, http.StatusServiceUnavailable,
		"The platform proxy has no subscription key for the app")
	return false
}

// warnOnce logs message for caller at most once per warningInterval.
func (p *Proxy) warnOnce(ctx context.Context, caller identity.Caller, message string) {
	key := message + "\x00" + caller.ServiceAccount
	now := time.Now()
	p.warnedMu.Lock()
	last, seen := p.warned[key]
	due := !seen || now.Sub(last) >= warningInterval
	if due {
		p.warned[key] = now
	}
	p.warnedMu.Unlock()
	if !due {
		return
	}
	attributes := []any{attr.CallerOutcome, string(caller.Outcome), attr.CallerServiceAccount, caller.ServiceAccount}
	if caller.Outcome == identity.Identified {
		attributes = append(attributes, attr.App, caller.App.Name.String())
	}
	p.logger.WarnContext(ctx, message, attributes...)
}

// hasValue reports whether header has a value for name that is not empty.
func hasValue(header http.Header, name string) bool {
	for _, value := range header.Values(name) {
		if value != "" {
			return true
		}
	}
	return false
}

// namesHopByHop reports whether the Connection header names one of names, which makes it a hop-by-hop header
// that a proxy removes.
func namesHopByHop(header http.Header, names ...string) bool {
	for _, value := range header.Values("Connection") {
		for name := range strings.SplitSeq(value, ",") {
			for _, credential := range names {
				if strings.EqualFold(strings.TrimSpace(name), credential) {
					return true
				}
			}
		}
	}
	return false
}

// handleError answers a request that got no response from the platform. It logs and records only what kind
// of failure it was: the error's message can quote the request or the response, such as a malformed header.
func (p *Proxy) handleError(w http.ResponseWriter, r *http.Request, err error) {
	req := requestFrom(r.Context())
	status, errorType := classify(err)
	level, message := slog.LevelError, "Failed to forward a request to the platform"
	// An app that gave up is not the proxy's error.
	if r.Context().Err() != nil {
		status, errorType = http.StatusBadGateway, errorClientDropped
		level, message = slog.LevelInfo, "The app gave up before the platform responded"
	}
	req.errorType = errorType
	p.logger.Log(r.Context(), level, message, attr.HTTPRoute, req.route, attr.ErrorType, errorType)
	writeProblem(r.Context(), p.logger, w, status, "The platform did not respond")
}

// classify returns the status to answer and the error.type for err, a failure to get a response from the
// platform.
func classify(err error) (int, string) {
	var netErr net.Error
	var opErr *net.OpError
	var certErr *tls.CertificateVerificationError
	switch {
	case errors.As(err, &netErr) && netErr.Timeout():
		return http.StatusGatewayTimeout, errorUpstreamTimeout
	case errors.As(err, &certErr):
		return http.StatusBadGateway, errorUpstreamCertificate
	case errors.As(err, &opErr) && opErr.Op == "dial":
		return http.StatusBadGateway, errorUpstreamUnreachable
	default:
		return http.StatusBadGateway, errorUpstreamFailed
	}
}

func (p *Proxy) record(ctx context.Context, span trace.Span, req *request, status int) {
	attributes := []attribute.KeyValue{
		semconv.HTTPRequestMethodKey.String(req.method),
		semconv.HTTPRoute(req.route),
		// Apps reach the proxy over plain HTTP inside the cluster, where Linkerd encrypts it.
		semconv.URLScheme("http"),
	}
	if status != 0 {
		attributes = append(attributes, semconv.HTTPResponseStatusCode(status))
	}
	if req.accessToken != "" {
		attributes = append(attributes, attribute.String(attr.AccessToken, req.accessToken))
	}
	if req.subscriptionKeyOutcome != "" {
		attributes = append(attributes, attribute.String(attr.SubscriptionKey, req.subscriptionKeyOutcome))
	}
	if req.caller.Outcome != "" {
		attributes = append(attributes, attribute.String(attr.CallerOutcome, string(req.caller.Outcome)))
	}
	errorType := req.errorType
	// A 5xx from the platform is a failed request too, as the semantic conventions count it.
	if errorType == "" && status >= http.StatusInternalServerError {
		errorType = strconv.Itoa(status)
	}
	span.SetAttributes(attributes...)
	// The app and its service account only on the span: a cluster can run a thousand apps, too many for
	// the histogram's series.
	if req.caller.Outcome == identity.Identified {
		span.SetAttributes(attribute.String(attr.App, req.caller.App.Name.String()))
	}
	if req.caller.ServiceAccount != "" {
		span.SetAttributes(attribute.String(attr.CallerServiceAccount, req.caller.ServiceAccount))
	}
	if errorType != "" {
		commontelemetry.SetError(span, errorType, req.err)
		attributes = append(attributes, semconv.ErrorTypeKey.String(errorType))
	}
	p.duration.Record(ctx, time.Since(req.start).Seconds(), metric.WithAttributes(attributes...))
}

// requestFrom returns the request ServeHTTP put in ctx. ReverseProxy only calls back with requests that
// ServeHTTP passed it, so it is always there.
func requestFrom(ctx context.Context) *request {
	req, ok := ctx.Value(requestKey{}).(*request)
	if !ok {
		panic("the platform proxy's request state is missing from the context")
	}
	return req
}

// requestMethod returns method if the semantic conventions know it, and _OTHER otherwise, so an unknown
// method does not add a series.
func requestMethod(method string) string {
	switch method {
	case http.MethodGet, http.MethodHead, http.MethodPost, http.MethodPut, http.MethodPatch,
		http.MethodDelete, http.MethodOptions, http.MethodConnect, http.MethodTrace:
		return method
	default:
		return "_OTHER"
	}
}

// problemDetails is an RFC 9457 problem. Its type is about:blank, so its title is the status's.
type problemDetails struct {
	Type   string `json:"type"`
	Title  string `json:"title"`
	Detail string `json:"detail"`
	Status int    `json:"status"`
}

func writeProblem(ctx context.Context, logger *slog.Logger, w http.ResponseWriter, status int, detail string) {
	w.Header().Set("Content-Type", "application/problem+json")
	w.WriteHeader(status)
	err := json.NewEncoder(w).Encode(problemDetails{
		Type:   "about:blank",
		Title:  http.StatusText(status),
		Detail: detail,
		Status: status,
	})
	if err != nil {
		logger.InfoContext(ctx, "Failed to write an error response", attr.Error, err)
	}
}

// statusRecorder remembers the status of the response. Unwrap lets ReverseProxy flush and hijack the
// connection through http.ResponseController.
type statusRecorder struct {
	http.ResponseWriter

	status int
}

func (s *statusRecorder) WriteHeader(status int) {
	// An informational response, such as 100 Continue, comes before the final one.
	if s.status == 0 && status >= http.StatusOK {
		s.status = status
	}
	s.ResponseWriter.WriteHeader(status)
}

func (s *statusRecorder) Write(b []byte) (int, error) {
	if s.status == 0 {
		s.status = http.StatusOK
	}
	n, err := s.ResponseWriter.Write(b)
	if err != nil {
		return n, fmt.Errorf("write response: %w", err)
	}
	return n, nil
}

func (s *statusRecorder) Unwrap() http.ResponseWriter {
	return s.ResponseWriter
}
