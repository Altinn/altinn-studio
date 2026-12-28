// The platform proxy runs in each runtime cluster and forwards apps' requests to the Altinn Platform's APIs.
// It tells which app sent a request from the app's identity in the service mesh, and adds the app's APIM
// subscription key and a platform access token that names the app, signed with the cluster's certificate.
package main

import (
	"context"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"net"
	"net/http"
	"os"
	"os/signal"
	"sync/atomic"
	"syscall"
	"time"

	"k8s.io/client-go/kubernetes"
	"k8s.io/client-go/rest"

	"altinn.studio/platform-proxy/internal/accesstoken"
	"altinn.studio/platform-proxy/internal/health"
	"altinn.studio/platform-proxy/internal/identity"
	"altinn.studio/platform-proxy/internal/log"
	"altinn.studio/platform-proxy/internal/proxy"
	"altinn.studio/platform-proxy/internal/signingsecret"
	"altinn.studio/platform-proxy/internal/subscriptionkey"
	"altinn.studio/platform-proxy/internal/telemetry"
	"altinn.studio/platform-proxy/internal/telemetry/attr"
)

const (
	// listenAddress serves apps' requests. Only the apps' namespace may reach it.
	listenAddress = ":5040"
	// healthAddress serves the probes and the runtime gateway's check, and forwards nothing.
	healthAddress = ":5041"
	livePath      = "/health/live"
	readyPath     = "/health/ready"
	// platformPath answers whether the platform answers through the proxy, for the runtime gateway.
	platformPath = "/health/platform"
	// readinessDrainDelay is how long the proxy keeps serving after it is told to stop and reports itself not
	// ready, while Kubernetes and Linkerd stop sending it requests.
	readinessDrainDelay = 5 * time.Second
	// shutdownTimeout is how long requests in flight get to finish, such as uploads of large data elements.
	// The Deployment's terminationGracePeriodSeconds covers the drain delay, this and Linkerd's shutdown.
	shutdownTimeout = 45 * time.Second
	// telemetryShutdownTimeout bounds the flush of buffered telemetry at exit.
	telemetryShutdownTimeout = 5 * time.Second
)

func main() {
	logger := log.NewComponent("main")
	if err := run(logger); err != nil {
		logger.Error("The platform proxy failed", attr.Error, err)
		os.Exit(1)
	}
}

func run(logger *slog.Logger) error {
	cfg, err := readConfig()
	if err != nil {
		return err
	}

	shutdownTelemetry, err := telemetry.Configure(context.Background())
	if err != nil {
		return fmt.Errorf("start: %w", err)
	}
	defer func() {
		ctx, cancel := context.WithTimeout(context.Background(), telemetryShutdownTimeout)
		defer cancel()
		if shutdownErr := shutdownTelemetry(ctx); shutdownErr != nil {
			logger.Warn("Failed to flush telemetry", attr.Error, shutdownErr)
		}
	}()

	kubeConfig, err := rest.InClusterConfig()
	if err != nil {
		return fmt.Errorf("configure the Kubernetes client: %w", err)
	}
	clientset, err := kubernetes.NewForConfig(kubeConfig)
	if err != nil {
		return fmt.Errorf("create the Kubernetes client: %w", err)
	}

	backgroundCtx, stopBackground := context.WithCancel(context.Background())
	defer stopBackground()
	components, err := start(backgroundCtx, cfg, clientset)
	if err != nil {
		return fmt.Errorf("start: %w", err)
	}
	return serve(logger, cfg, components)
}

// components are the parts of the proxy that run in the background, and the proxy itself.
type components struct {
	issuer   *accesstoken.Issuer
	apps     *identity.Apps
	keys     *subscriptionkey.Keys
	upstream *health.Upstream
	proxy    *proxy.Proxy
}

// start creates the proxy and starts what it needs in the background, until ctx is done.
func start(ctx context.Context, cfg *config, clientset kubernetes.Interface) (*components, error) {
	issuer := accesstoken.NewIssuer(cfg.serviceOwner)
	if err := signingsecret.RegisterMetrics(telemetry.Meter(), issuer); err != nil {
		return nil, fmt.Errorf("register the signing certificate's metrics: %w", err)
	}
	apps, err := identity.NewApps(clientset, cfg.serviceOwner)
	if err != nil {
		return nil, fmt.Errorf("watch the apps: %w", err)
	}
	keys, err := subscriptionkey.New(clientset, cfg.namespace)
	if err != nil {
		return nil, fmt.Errorf("watch the subscription keys: %w", err)
	}
	upstream := health.NewUpstream(log.NewComponent("health"), cfg.upstream)
	platformProxy, err := proxy.New(log.NewComponent("proxy"), cfg.upstream, issuer, apps, keys)
	if err != nil {
		return nil, fmt.Errorf("create the proxy: %w", err)
	}

	go signingsecret.NewWatcher(log.NewComponent("signingsecret"), clientset.CoreV1(), issuer).Run(ctx)
	go apps.Run(ctx)
	go keys.Run(ctx)
	go upstream.Run(ctx)
	return &components{issuer: issuer, apps: apps, keys: keys, upstream: upstream, proxy: platformProxy}, nil
}

// serve answers apps' requests and the probes until the process is told to stop.
func serve(logger *slog.Logger, cfg *config, c *components) error {
	var shuttingDown atomic.Bool
	// Ready once the proxy can sign tokens the platform accepts, identify apps and reach the platform, and no
	// longer once it is stopping. A certificate that is not valid yet or has expired makes it unready, so that
	// during a rotation a new pod doesn't replace one that still signs with a valid certificate.
	ready := func() bool {
		return c.issuer.Valid() && c.apps.Synced() && c.keys.Synced() && c.upstream.Reachable() &&
			!shuttingDown.Load()
	}
	server := &http.Server{
		Addr:              listenAddress,
		Handler:           c.proxy,
		ReadHeaderTimeout: 10 * time.Second,
		IdleTimeout:       2 * time.Minute,
		ErrorLog:          slog.NewLogLogger(logger.Handler(), slog.LevelInfo),
	}
	healthServer := &http.Server{
		Addr:              healthAddress,
		Handler:           healthHandler(logger, ready, c.upstream.Platform),
		ReadHeaderTimeout: 5 * time.Second,
		ErrorLog:          slog.NewLogLogger(logger.Handler(), slog.LevelInfo),
	}
	listener, err := (&net.ListenConfig{}).Listen(context.Background(), "tcp", listenAddress)
	if err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	healthListener, err := (&net.ListenConfig{}).Listen(context.Background(), "tcp", healthAddress)
	if err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	logger.Info(
		"Forwarding requests to the platform",
		attr.UpstreamAddress, cfg.upstream.String(),
		attr.ServiceOwner, cfg.serviceOwner.String(),
	)
	serveErr := make(chan error, 2)
	go func() { serveErr <- server.Serve(listener) }()
	go func() { serveErr <- healthServer.Serve(healthListener) }()

	signals, stopSignals := signal.NotifyContext(context.Background(), syscall.SIGINT, syscall.SIGTERM)
	defer stopSignals()
	select {
	case err := <-serveErr:
		return fmt.Errorf("serve: %w", err)
	case <-signals.Done():
	}

	shuttingDown.Store(true)
	time.Sleep(readinessDrainDelay)
	ctx, cancel := context.WithTimeout(context.Background(), shutdownTimeout)
	defer cancel()
	if err := server.Shutdown(ctx); err != nil && !errors.Is(err, http.ErrServerClosed) {
		logger.Warn("Requests were still in flight when the platform proxy stopped", attr.Error, err)
	}
	if err := healthServer.Close(); err != nil {
		logger.Info("Failed to close the health server", attr.Error, err)
	}
	return nil
}

// healthHandler answers the probes and the runtime gateway's check. It forwards nothing, so the gateway, which
// may reach this port, cannot get requests signed as the service owner.
func healthHandler(logger *slog.Logger, ready func() bool, platform func(context.Context) error) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case livePath:
			writeProbe(logger, w, r, true)
		case readyPath:
			writeProbe(logger, w, r, ready())
		case platformPath:
			// Whether apps can reach the platform through the proxy: this pod is ready, and the platform
			// answers it.
			writeProbe(logger, w, r, ready() && platform(r.Context()) == nil)
		default:
			http.NotFound(w, r)
		}
	})
}

func writeProbe(logger *slog.Logger, w http.ResponseWriter, r *http.Request, ok bool) {
	status, body := http.StatusOK, "OK"
	if !ok {
		status, body = http.StatusServiceUnavailable, "Not ready"
	}
	w.Header().Set("Content-Type", "text/plain; charset=utf-8")
	w.WriteHeader(status)
	if _, err := io.WriteString(w, body); err != nil {
		logger.InfoContext(r.Context(), "Failed to answer a probe", attr.Error, err)
	}
}
