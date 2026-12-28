// Command runner-org-sync runs one reconcile cycle: discover orgs from the
// Altinn CDN, mint missing per-org Gitea runner registration tokens, delete
// Secrets for orgs that fell out of the desired set, and project the runners
// ConfigMap. It is designed to run as a Kubernetes CronJob; each invocation
// is a fresh pod that reads what it needs, performs the work, and exits.
package main

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"os"
	"os/signal"
	"syscall"
	"time"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/metric"
	"go.opentelemetry.io/otel/trace"
	"k8s.io/client-go/kubernetes"
	"k8s.io/client-go/rest"
	"k8s.io/client-go/tools/clientcmd"

	commontelemetry "altinn.studio/common/telemetry"

	"altinn.studio/runner-org-sync/internal/cdn"
	"altinn.studio/runner-org-sync/internal/config"
	"altinn.studio/runner-org-sync/internal/gitea"
	"altinn.studio/runner-org-sync/internal/k8sclient"
	"altinn.studio/runner-org-sync/internal/keyvault"
	"altinn.studio/runner-org-sync/internal/reconcile"
	"altinn.studio/runner-org-sync/internal/telemetry"
)

const (
	telemetryShutdownTimeout = 10 * time.Second

	// The error.type of a run that failed before producing a complete report, and of a failed
	// apply of the KEDA Secret.
	reconcileErrorType  = "reconcile"
	kedaSecretErrorType = "apply_keda_secret" //nolint:gosec // An error.type value, not a credential.
)

func main() {
	if err := run(); err != nil {
		os.Exit(1)
	}
}

// run logs its own fatal error, so that one after telemetry is configured is exported before the
// deferred shutdown stops the exporters.
func run() error {
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()

	cfg, err := config.Load()
	if err != nil {
		err = fmt.Errorf("config: %w", err)
		slog.Error("fatal", telemetry.Error, err)
		return err
	}

	shutdown, err := telemetry.ConfigureOTel(ctx)
	if err != nil {
		err = fmt.Errorf("telemetry init: %w", err)
		slog.Error("fatal", telemetry.Error, err)
		return err
	}
	defer func() {
		sctx, scancel := context.WithTimeout(context.Background(), telemetryShutdownTimeout)
		defer scancel()
		if shutdownErr := shutdown(sctx); shutdownErr != nil {
			slog.Warn("telemetry shutdown returned error", telemetry.Error, shutdownErr)
		}
	}()

	if err := reconcileOnce(ctx, cfg); err != nil {
		slog.ErrorContext(ctx, "fatal", telemetry.Error, err)
		return err
	}
	return nil
}

// reconcileOnce wires the dependencies and runs one reconcile with its telemetry. It returns an
// error only when it can't start the run; a failed run is reported through telemetry.
func reconcileOnce(ctx context.Context, cfg config.Config) error {
	metrics, err := telemetry.NewMetrics()
	if err != nil {
		return fmt.Errorf("telemetry metrics: %w", err)
	}

	logger := slog.Default()

	pat, patSource, err := loadSecretFromKV(ctx, cfg.GiteaPATOverride, cfg.KeyVaultName, cfg.KeyVaultSecretName)
	if err != nil {
		return fmt.Errorf("load admin PAT: %w", err)
	}
	logger.InfoContext(ctx, "pat.loaded", telemetry.PATScope, "admin", telemetry.PATSource, string(patSource))

	kedaPAT, kedaPATSource, err := loadSecretFromKV(
		ctx,
		cfg.KedaPATOverride,
		cfg.KeyVaultName,
		cfg.KedaPATKeyVaultSecretName,
	)
	if err != nil {
		return fmt.Errorf("load KEDA PAT: %w", err)
	}
	logger.InfoContext(ctx, "pat.loaded", telemetry.PATScope, "keda", telemetry.PATSource, string(kedaPATSource))

	k8sClient, err := buildK8sClient()
	if err != nil {
		return fmt.Errorf("build kubernetes client: %w", err)
	}
	namespaceClient := k8sclient.NewNamespacedClient(k8sClient, cfg.OutputNamespace)
	giteaClient := gitea.NewClient(cfg.GiteaURL, pat)
	cdnClient := cdn.NewClient(cfg.OrgsJSONURL)

	rec, err := reconcile.New(reconcile.Options{
		Source:        cdnClient,
		Minter:        giteaClient,
		Store:         namespaceClient,
		SecretNameFor: cfg.SecretNameFor,
		ConfigMapName: cfg.ConfigMapName,
		Whitelist:     cfg.WhitelistedOrgs,
		SyncAll:       cfg.SyncAll,
	})
	if err != nil {
		return fmt.Errorf("build reconciler: %w", err)
	}

	// The run's entry span: the counts and the outcome go on it, and failures for a service owner
	// are WARN records in its context.
	ctx, span := telemetry.Tracer().Start(ctx, "runner_org_sync.reconcile")
	defer span.End()

	start := time.Now()
	report, runErr := rec.Run(ctx)
	duration := time.Since(start)

	emitMetrics(ctx, metrics, report, duration)
	span.SetAttributes(reportAttributes(report)...)
	for _, f := range report.FailedOrgs {
		logger.WarnContext(ctx, "org.reconcile.failed",
			telemetry.ServiceOwner, f.Org, telemetry.ErrorType, f.Stage, telemetry.Error, f.Err)
	}

	// Independent of the per-org reconcile — runs even when its outcome is
	// "partial" or fatal because the KEDA Secret has its own lifecycle.
	// Both paths report failures through telemetry and retry on the next tick.
	applyKedaSecret(ctx, namespaceClient, cfg, kedaPAT, metrics, logger)

	if runErr != nil {
		commontelemetry.SetError(span, reconcileErrorType, runErr)
		logger.ErrorContext(ctx, "reconcile.failed", telemetry.ErrorType, reconcileErrorType, telemetry.Error, runErr)
		// A failed tick is not a failed CronJob. Keep the failure outcome in
		// telemetry, then let the deferred span end and exporter shutdown run.
		return nil
	}

	// A partial run leaves the span's status unset: the outcome attribute, the metric and a WARN
	// record for each failed service owner carry it.
	return nil
}

// loadSecretFromKV resolves a single Key Vault secret, honoring an env-var
// override for local development. When override is non-empty it
// short-circuits without constructing the Azure SDK client; otherwise it
// fetches from KV via Workload Identity (DefaultAzureCredential). Generic
// over the value type — used today for the two Gitea PATs; any other
// KV-stored credential could reuse it.
func loadSecretFromKV(
	ctx context.Context,
	override, vaultName, vaultSecretName string,
) (string, keyvault.Source, error) {
	var getter keyvault.Getter
	if override == "" {
		g, err := keyvault.NewAzureGetter(vaultName)
		if err != nil {
			return "", "", fmt.Errorf("build keyvault getter: %w", err)
		}
		getter = g
	}
	loader := keyvault.NewLoader(override, getter, vaultSecretName)
	value, source, err := loader.Load(ctx)
	if err != nil {
		return "", "", fmt.Errorf("load keyvault secret %s: %w", vaultSecretName, err)
	}
	return value, source, nil
}

// applyKedaSecret writes the KEDA read-only PAT into a single-key Opaque
// Secret in the output namespace and emits its own metric / span event /
// log line. Separated from the per-org reconcile because it has an
// independent lifecycle (sourced from KV, not from Gitea) and an
// independent failure model (non-fatal — next tick retries).
func applyKedaSecret(
	ctx context.Context,
	namespaceClient *k8sclient.NamespacedClient,
	cfg config.Config,
	value string,
	metrics *telemetry.Metrics,
	logger *slog.Logger,
) {
	changed, err := namespaceClient.ApplyOpaqueSecret(ctx, cfg.KedaPATSecretName, cfg.KedaPATSecretKey, value)
	attributes := []attribute.KeyValue{attribute.Bool(telemetry.Changed, changed)}
	if err != nil {
		attributes = append(attributes, attribute.String(telemetry.ErrorType, kedaSecretErrorType))
	}
	metrics.KedaSecretApplied.Add(ctx, 1, metric.WithAttributes(attributes...))
	if err != nil {
		logger.WarnContext(ctx, "keda.secret.apply.failed",
			telemetry.Secret, cfg.KedaPATSecretName, telemetry.ErrorType, kedaSecretErrorType, telemetry.Error, err)
		return
	}
	trace.SpanFromContext(ctx).SetAttributes(attribute.Bool(telemetry.KedaSecretChanged, changed))
	logger.InfoContext(ctx, "keda.secret.applied", telemetry.Secret, cfg.KedaPATSecretName, telemetry.Changed, changed)
}

// buildK8sClient returns a clientset that prefers in-cluster config and
// falls back to a local kubeconfig (KUBECONFIG / $HOME/.kube/config) so a
// developer can run the binary directly against a kind cluster.
func buildK8sClient() (kubernetes.Interface, error) {
	if cfg, err := rest.InClusterConfig(); err == nil {
		client, clientErr := kubernetes.NewForConfig(cfg)
		if clientErr != nil {
			return nil, fmt.Errorf("kubernetes client from in-cluster config: %w", clientErr)
		}
		return client, nil
	} else if !errors.Is(err, rest.ErrNotInCluster) {
		return nil, fmt.Errorf("in-cluster config: %w", err)
	}
	loading := clientcmd.NewDefaultClientConfigLoadingRules()
	kubeCfg, err := clientcmd.NewNonInteractiveDeferredLoadingClientConfig(
		loading,
		&clientcmd.ConfigOverrides{},
	).
		ClientConfig()
	if err != nil {
		return nil, fmt.Errorf("local kubeconfig: %w", err)
	}
	client, err := kubernetes.NewForConfig(kubeCfg)
	if err != nil {
		return nil, fmt.Errorf("kubernetes client from local kubeconfig: %w", err)
	}
	return client, nil
}

func emitMetrics(ctx context.Context, m *telemetry.Metrics, r reconcile.Report, d time.Duration) {
	outcomeAttr := attribute.String(telemetry.Outcome, string(r.Outcome))
	m.ReconcileDuration.Record(ctx, d.Seconds(), metric.WithAttributes(outcomeAttr))
	m.ReconcileRuns.Add(ctx, 1, metric.WithAttributes(outcomeAttr))
	m.OrgsDiscovered.Record(ctx, int64(r.Discovered))
	m.OrgsDesired.Record(ctx, int64(len(r.Desired)))
	m.RecordFiltered(ctx, reconcile.FilterReasonNoEnv, len(r.FilteredNoEnv))
	m.RecordFiltered(ctx, reconcile.FilterReasonWhitelist, len(r.FilteredWhitelist))

	for _, org := range r.SecretsCreated {
		m.SecretsCreated.Add(ctx, 1, metric.WithAttributes(attribute.String(telemetry.ServiceOwner, org)))
	}
	for _, org := range r.SecretsDeleted {
		m.SecretsDeleted.Add(ctx, 1, metric.WithAttributes(attribute.String(telemetry.ServiceOwner, org)))
	}
	m.SecretsSkipped.Add(ctx, int64(len(r.SecretsSkipped)))

	for _, f := range r.FailedOrgs {
		m.OrgReconcileErrors.Add(ctx, 1, metric.WithAttributes(
			attribute.String(telemetry.ServiceOwner, f.Org),
			attribute.String(telemetry.ErrorType, f.Stage),
		))
	}

	m.ConfigMapApplied.Add(ctx, 1, metric.WithAttributes(
		attribute.Bool(telemetry.Changed, r.ConfigMapChanged),
	))
}

// reportAttributes summarizes a run on its span. Which service owners changed is in the
// Secrets themselves and in the metrics, and each failure is a WARN record.
func reportAttributes(r reconcile.Report) []attribute.KeyValue {
	return []attribute.KeyValue{
		attribute.String(telemetry.Outcome, string(r.Outcome)),
		attribute.Int(telemetry.OrgsDiscovered, r.Discovered),
		attribute.Int(telemetry.OrgsDesired, len(r.Desired)),
		attribute.Int(telemetry.SecretsCreated, len(r.SecretsCreated)),
		attribute.Int(telemetry.SecretsDeleted, len(r.SecretsDeleted)),
		attribute.Int(telemetry.SecretsSkipped, len(r.SecretsSkipped)),
		attribute.Int(telemetry.OrgsFailed, len(r.FailedOrgs)),
		attribute.Bool(telemetry.ConfigMapChanged, r.ConfigMapChanged),
	}
}
