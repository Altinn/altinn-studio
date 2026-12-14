// Package health tells whether the proxy can forward requests: whether it can reach the platform, and, for the
// runtime gateway, whether the platform answers.
package health

import (
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"net/http"
	"net/url"
	"sync"
	"time"

	"altinn.studio/platform-proxy/internal/telemetry/attr"
)

const (
	// checkInterval is how often the proxy connects to the platform.
	checkInterval = 10 * time.Second
	// checkTimeout bounds one check.
	checkTimeout = 5 * time.Second
	// failuresBeforeUnreachable is how many checks in a row must fail before the proxy counts the platform as
	// unreachable, so one slow handshake does not take a pod out of rotation.
	failuresBeforeUnreachable = 3
	// platformCheckPath is the platform's OpenID configuration: small, public and without side effects.
	// Storage's own health endpoint isn't exposed on the platform's host.
	platformCheckPath = "/authentication/api/v1/openid/.well-known/openid-configuration"
	// platformCheckCacheTime is how long an answer to the gateway's check is reused, so that callers of the
	// health port cannot make the proxy call the platform more often.
	platformCheckCacheTime = 10 * time.Second
	// maxCheckResponseSize bounds how much of the platform's answer the check reads.
	maxCheckResponseSize = 1 << 20
)

var errNotYetChecked = errors.New("the platform is not reachable")

// Upstream checks that the proxy can reach the platform: that it resolves the platform's host, connects to it
// and verifies its certificate. It doesn't depend on any one of the platform's APIs, so an API that is down
// doesn't take the proxy out of rotation for the others.
type Upstream struct {
	platformAt  time.Time
	platformErr error
	logger      *slog.Logger
	dialer      *tls.Dialer
	client      *http.Client
	address     string
	host        string
	checkURL    string
	// failures counts the checks in a row that failed, and reached whether one has ever succeeded. mu guards
	// them.
	failures int
	mu       sync.Mutex
	// platformMu guards platformAt and platformErr, the last answer to the gateway's check, and lets one call
	// to the platform run at a time.
	platformMu sync.Mutex
	reached    bool
}

// NewUpstream returns a check of upstream, the platform's https origin.
func NewUpstream(logger *slog.Logger, upstream *url.URL) *Upstream {
	port := upstream.Port()
	if port == "" {
		port = "443"
	}
	return &Upstream{
		logger:  logger,
		address: net.JoinHostPort(upstream.Hostname(), port),
		host:    upstream.Hostname(),
		dialer: &tls.Dialer{
			NetDialer: &net.Dialer{Timeout: checkTimeout},
			Config:    &tls.Config{ServerName: upstream.Hostname(), MinVersion: tls.VersionTLS12},
		},
		client:   &http.Client{Timeout: checkTimeout},
		checkURL: upstream.JoinPath(platformCheckPath).String(),
	}
}

// Run checks the platform until ctx is done.
func (u *Upstream) Run(ctx context.Context) {
	ticker := time.NewTicker(checkInterval)
	defer ticker.Stop()
	for {
		u.check(ctx)
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
	}
}

// Reachable reports whether the proxy can reach the platform: one check has succeeded, and fewer than
// failuresBeforeUnreachable have failed since.
func (u *Upstream) Reachable() bool {
	u.mu.Lock()
	defer u.mu.Unlock()
	return u.reached && u.failures < failuresBeforeUnreachable
}

func (u *Upstream) check(ctx context.Context) {
	ctx, cancel := context.WithTimeout(ctx, checkTimeout)
	defer cancel()
	conn, err := u.dialer.DialContext(ctx, "tcp", u.address)
	if err == nil {
		err = conn.Close()
	}

	u.mu.Lock()
	defer u.mu.Unlock()
	if err != nil {
		u.failures++
		if u.failures == failuresBeforeUnreachable {
			u.logger.ErrorContext(ctx, "The platform is unreachable",
				attr.UpstreamAddress, u.host, attr.Error, err)
		}
		return
	}
	if u.reached && u.failures >= failuresBeforeUnreachable {
		u.logger.WarnContext(ctx, "The platform is reachable again", attr.UpstreamAddress, u.host)
	}
	u.reached, u.failures = true, 0
}

// Platform checks that the platform answers the proxy. The runtime gateway calls it for the runtime cluster's
// health. The answer is reused for platformCheckCacheTime. A caller that gives up doesn't cut the call short, so
// it cannot make the answer fail for the callers after it.
func (u *Upstream) Platform(ctx context.Context) error {
	u.platformMu.Lock()
	defer u.platformMu.Unlock()
	if !u.platformAt.IsZero() && time.Since(u.platformAt) < platformCheckCacheTime {
		return u.platformErr
	}
	callCtx, cancel := context.WithTimeout(context.WithoutCancel(ctx), checkTimeout)
	defer cancel()
	u.platformErr = u.callPlatform(callCtx)
	u.platformAt = time.Now()
	return u.platformErr
}

func (u *Upstream) callPlatform(ctx context.Context) error {
	if !u.Reachable() {
		return errNotYetChecked
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodGet, u.checkURL, http.NoBody)
	if err != nil {
		return fmt.Errorf("create the platform check: %w", err)
	}
	response, err := u.client.Do(request)
	if err != nil {
		return fmt.Errorf("call the platform: %w", err)
	}
	// Read so the connection is reused.
	_, readErr := io.Copy(io.Discard, io.LimitReader(response.Body, maxCheckResponseSize))
	if closeErr := response.Body.Close(); readErr == nil {
		readErr = closeErr
	}
	if response.StatusCode != http.StatusOK {
		return fmt.Errorf("%w: %d", errPlatformAnswered, response.StatusCode)
	}
	if readErr != nil {
		return fmt.Errorf("read the platform's answer: %w", readErr)
	}
	return nil
}

var errPlatformAnswered = errors.New("the platform answered")
