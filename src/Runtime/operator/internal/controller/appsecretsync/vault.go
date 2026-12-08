package appsecretsync

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"sync/atomic"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	"go.opentelemetry.io/otel/attribute"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/event"

	commontelemetry "altinn.studio/common/telemetry"

	"altinn.studio/operator/internal/apprelease"
	"altinn.studio/operator/internal/appsecrets"
	rt "altinn.studio/operator/internal/runtime"
	"altinn.studio/operator/internal/telemetry"
)

const vaultControllerName = "appsecretsync_vault"

// The Secret every runtime cluster has for v8 apps that read Key Vault, with the service principal of the service
// owner's vault. v9 app pods do not mount it.
const (
	credentialSecretName = "altinn-appsettings-secret"      //nolint:gosec // The name of a Secret.
	credentialSecretKey  = "altinn-appsettings-secret.json" //nolint:gosec // The name of a key in it.
)

// ClientFactory makes a client of the vault a credential reads.
type ClientFactory func(appsecrets.Credential) (appsecrets.SecretsClient, error)

// The named cases a refresh fails with, besides the vault's in package appsecrets, and a run without a listing.
var (
	errNoCredential         = errors.New("the cluster has no vault credential")
	errCredentialUnreadable = errors.New("the operator cannot read the vault credential")
	// errNoListing is a run without a listing of the vault, because the refresher has none yet or its latest refresh
	// failed. The refresher reports why, and runs the app again once it has a listing.
	errNoListing = errors.New("the operator has no listing of the vault")
)

// refresher lists the service owner's vault every poll interval, with the credential the cluster has then, and
// publishes the outcome for the runs to read. It is the only one that reads the credential and calls the vault, so the
// runs never wait for the vault. When the outcome changes, it runs every v9 app again.
type refresher struct {
	k8sClient client.Client
	runtime   rt.Runtime
	newClient ClientFactory
	events    chan event.TypedGenericEvent[*helmv2.HelmRelease]
	// latest is the latest refresh's outcome, which the runs and the vault age metric read from other goroutines.
	latest atomic.Pointer[vaultState]
	// The rest is the refresher's own. queued is the outcome the apps were last run for, and vault reads the vault of
	// the credential whose hash is credentialHash.
	queued         *vaultState
	vault          *appsecrets.Vault
	credentialHash string
}

// vaultState is the outcome of a refresh: the vault's listing, or why there is none. It does not change once
// published.
type vaultState struct {
	listing *appsecrets.Listing
	err     error
	// lastListed is when the latest successful refresh started. A failed refresh keeps the one before it.
	lastListed time.Time
}

func newRefresher(runtime rt.Runtime, k8sClient client.Client, newClient ClientFactory) *refresher {
	return &refresher{
		k8sClient: k8sClient,
		runtime:   runtime,
		newClient: newClient,
		events:    make(chan event.TypedGenericEvent[*helmv2.HelmRelease], 1024),
	}
}

func (rf *refresher) NeedLeaderElection() bool { return true }

// Start refreshes the listing at once, and then every poll interval until ctx ends.
func (rf *refresher) Start(ctx context.Context) error {
	interval := rf.pollInterval()
	ticker := rf.runtime.GetClock().NewTicker(interval)
	defer ticker.Stop()
	for {
		rf.refresh(ctx)
		select {
		case <-ctx.Done():
			return nil
		case <-ticker.Chan():
		}
		if next := rf.pollInterval(); next != interval {
			interval = next
			ticker.Reset(interval)
		}
	}
}

func (rf *refresher) pollInterval() time.Duration {
	return rf.runtime.GetConfigMonitor().Get().AppSecretSyncController.PollInterval
}

// refresh lists the vault and publishes the outcome. When the outcome differs from the one the apps last ran for, it
// runs every v9 app again.
func (rf *refresher) refresh(ctx context.Context) {
	ctx, span := telemetry.StartRun(ctx, vaultControllerName, "appsecretsync.RefreshVault")
	defer span.End()

	next := &vaultState{}
	if previous := rf.latest.Load(); previous != nil {
		next.lastListed = previous.lastListed
	}
	started := rf.runtime.GetClock().Now()
	next.listing, next.err = rf.list(ctx)
	if ctx.Err() != nil {
		// A refresh the operator's shutdown stopped says nothing about the vault.
		return
	}
	if next.err != nil {
		commontelemetry.SetError(span, errorType(next.err), next.err)
	} else {
		next.lastListed = started
		span.SetAttributes(attribute.Int("altinn.operator.appsecretsync.vault_secrets", len(next.listing.Names())))
		if failed := next.listing.Failed(); len(failed) > 0 {
			span.SetAttributes(attribute.StringSlice("altinn.operator.appsecretsync.unreadable", failed))
		}
	}
	rf.latest.Store(next)

	if !next.changedFrom(rf.queued) {
		return
	}
	if err := rf.runApps(ctx); err != nil {
		// The next refresh tries again, since the apps have not run for this outcome.
		if next.err == nil {
			commontelemetry.SetError(span, "list_helmreleases", err)
		}
		return
	}
	rf.queued = next
}

// list reads the cluster's credential, makes a client of it when it changed, and lists the vault.
func (rf *refresher) list(ctx context.Context) (*appsecrets.Listing, error) {
	credential, err := rf.credential(ctx)
	if err != nil {
		return nil, err
	}
	if credentialHash := hash(credential); rf.vault == nil || credentialHash != rf.credentialHash {
		read, readErr := appsecrets.ReadCredential(credential)
		if readErr != nil {
			return nil, fmt.Errorf("read %s: %w", credentialSecretName, readErr)
		}
		vaultClient, clientErr := rf.newClient(read)
		if clientErr != nil {
			return nil, clientErr
		}
		rf.vault, rf.credentialHash = appsecrets.NewVault(vaultClient), credentialHash
	}
	listing, err := rf.vault.List(ctx)
	if err != nil {
		return nil, fmt.Errorf("list the vault: %w", err)
	}
	return listing, nil
}

// credential reads the cluster's vault credential from the manager's cache, as it is now, rotated or not.
func (rf *refresher) credential(ctx context.Context) ([]byte, error) {
	secret := &corev1.Secret{}
	key := client.ObjectKey{Namespace: namespace, Name: credentialSecretName}
	err := rf.k8sClient.Get(ctx, key, secret)
	switch {
	case apierrors.IsNotFound(err):
		return nil, errNoCredential
	case err != nil:
		return nil, fmt.Errorf("%w: %w", errCredentialUnreadable, err)
	}
	content, ok := secret.Data[credentialSecretKey]
	if !ok {
		return nil, fmt.Errorf("%w: %s has no %s", appsecrets.ErrCredentialInvalid, credentialSecretName,
			credentialSecretKey)
	}
	return content, nil
}

// changedFrom tells whether a run writes anything else from the state than from previous: when there was none, when
// the vault has failed or answered again since, or when the listing changed.
func (s *vaultState) changedFrom(previous *vaultState) bool {
	switch {
	case previous == nil:
		return true
	case (s.err == nil) != (previous.err == nil):
		return true
	case s.err != nil:
		return false
	default:
		return !s.listing.Equal(previous.listing)
	}
}

// runApps queues a run of every v9 app.
func (rf *refresher) runApps(ctx context.Context) error {
	releases := &helmv2.HelmReleaseList{}
	if err := rf.k8sClient.List(ctx, releases, client.InNamespace(namespace)); err != nil {
		return fmt.Errorf("list the HelmReleases: %w", err)
	}
	for i := range releases.Items {
		release := &releases.Items[i]
		if _, ok := release.Annotations[apprelease.AppReleaseDeploymentAnnotation]; !ok {
			continue
		}
		select {
		case rf.events <- event.TypedGenericEvent[*helmv2.HelmRelease]{Object: release}:
		case <-ctx.Done():
			return fmt.Errorf("queue the apps: %w", ctx.Err())
		}
	}
	return nil
}

// listing gives the refresher's latest listing, or errNoListing.
func (r *Reconciler) listing() (*appsecrets.Listing, error) {
	state := r.refresher.latest.Load()
	switch {
	case state == nil:
		return nil, fmt.Errorf("%w: the vault has not been listed yet", errNoListing)
	case state.err != nil:
		return nil, fmt.Errorf("%w: %w", errNoListing, state.err)
	default:
		return state.listing, nil
	}
}

func hash(content []byte) string {
	sum := sha256.Sum256(content)
	return hex.EncodeToString(sum[:])
}
