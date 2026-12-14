package appsecretsync

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"net/http"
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
// owner's vault.
const (
	credentialSecretName = "altinn-appsettings-secret"      //nolint:gosec // The name of a Secret.
	credentialSecretKey  = "altinn-appsettings-secret.json" //nolint:gosec // The name of a key in it.
)

var (
	errNoCredential         = errors.New("the cluster has no vault credential")
	errCredentialUnreadable = errors.New("the operator cannot read the vault credential")
	// errNoListing is a run without a listing of the cluster's credential: before the first, or after the credential
	// changed and the vault has not been listed with it.
	errNoListing = errors.New("the operator has no listing of the vault")
)

// refresher lists the vault every poll interval, and when a new app is deployed, with the credential the cluster has
// then, publishes the listing, and runs every v9 app again. A cluster without v9 apps has no listing. The refresher is
// the only one that calls the vault, so runs never wait for it.
type refresher struct {
	k8sClient client.Client
	runtime   rt.Runtime
	transport http.RoundTripper
	events    chan event.TypedGenericEvent[*helmv2.HelmRelease]
	// nudges asks for a refresh now. It holds one request, which the next refresh answers.
	nudges chan struct{}
	// latest is the latest refresh's outcome, which the runs read.
	latest atomic.Pointer[vaultState]
	// vault reads the vault of the credential whose hash is credentialHash.
	vault          *appsecrets.Vault
	credentialHash string
}

// vaultState is a refresh's outcome, which does not change once published.
type vaultState struct {
	// listing is the latest listing of the vault of the credential whose hash is credentialHash. A failed refresh
	// keeps the one before it while the cluster has the same credential.
	listing *appsecrets.Listing
	// err is why the latest refresh failed.
	err            error
	credentialHash string
}

func newRefresher(runtime rt.Runtime, k8sClient client.Client, transport http.RoundTripper) *refresher {
	return &refresher{
		k8sClient: k8sClient,
		runtime:   runtime,
		transport: transport,
		events:    make(chan event.TypedGenericEvent[*helmv2.HelmRelease], 1024),
		nudges:    make(chan struct{}, 1),
	}
}

// nudge asks the refresher to refresh now, unless a refresh is asked for already.
func (rf *refresher) nudge() {
	select {
	case rf.nudges <- struct{}{}:
	default:
	}
}

func (rf *refresher) NeedLeaderElection() bool { return true }

// Start refreshes at once, and then every poll interval and when nudged, until ctx ends.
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
		case <-rf.nudges:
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

func (rf *refresher) refresh(ctx context.Context) {
	ctx, span := telemetry.StartRun(ctx, vaultControllerName, "appsecretsync.RefreshVault")
	defer span.End()

	releases, err := rf.v9Releases(ctx)
	if err != nil {
		commontelemetry.SetError(span, "list_helmreleases", err)
		return
	}
	if len(releases) == 0 {
		// Without v9 apps, the operator neither calls the vault nor keeps its values.
		rf.latest.Store(nil)
		rf.vault, rf.credentialHash = nil, ""
		return
	}

	previous := rf.latest.Load()
	next := &vaultState{}
	next.credentialHash, next.listing, next.err = rf.list(ctx)
	if ctx.Err() != nil {
		// A refresh the operator's shutdown stopped says nothing about the vault.
		return
	}
	if next.err != nil {
		commontelemetry.SetError(span, errorType(next.err), next.err)
		// Until the vault answers again, the runs write from its last listing, unless the credential changed.
		if previous != nil && previous.credentialHash == next.credentialHash {
			next.listing = previous.listing
		}
		rf.latest.Store(next)
		return
	}
	span.SetAttributes(attribute.Int("altinn.operator.appsecretsync.vault_secrets", len(next.listing.Names())))
	rf.latest.Store(next)
	for _, release := range releases {
		select {
		case rf.events <- event.TypedGenericEvent[*helmv2.HelmRelease]{Object: release}:
		case <-ctx.Done():
			return
		}
	}
}

// list reads the cluster's credential, makes a client of it when it changed, and lists the vault. It gives the hash of
// the credential it read, or none when it read none.
func (rf *refresher) list(ctx context.Context) (string, *appsecrets.Listing, error) {
	credential, err := rf.credential(ctx)
	if err != nil {
		return "", nil, err
	}
	credentialHash := hash(credential)
	if rf.vault == nil || credentialHash != rf.credentialHash {
		read, readErr := appsecrets.ReadCredential(credential)
		if readErr != nil {
			return credentialHash, nil, fmt.Errorf("read %s: %w", credentialSecretName, readErr)
		}
		vaultClient, clientErr := appsecrets.NewClient(read, rf.transport)
		if clientErr != nil {
			return credentialHash, nil, fmt.Errorf("make a client of %s: %w", credentialSecretName, clientErr)
		}
		rf.vault, rf.credentialHash = appsecrets.NewVault(vaultClient), credentialHash
	}
	listing, err := rf.vault.List(ctx)
	if err != nil {
		return credentialHash, nil, fmt.Errorf("list the vault: %w", err)
	}
	return credentialHash, listing, nil
}

// credential reads the cluster's vault credential from the manager's cache, so a rotated one reaches the next refresh.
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

// v9Releases gives the cluster's v9 apps' HelmReleases.
func (rf *refresher) v9Releases(ctx context.Context) ([]*helmv2.HelmRelease, error) {
	list := &helmv2.HelmReleaseList{}
	if err := rf.k8sClient.List(ctx, list, client.InNamespace(namespace)); err != nil {
		return nil, fmt.Errorf("list the HelmReleases: %w", err)
	}
	var releases []*helmv2.HelmRelease
	for i := range list.Items {
		if _, v9 := list.Items[i].Annotations[apprelease.AppReleaseDeploymentAnnotation]; v9 {
			releases = append(releases, &list.Items[i])
		}
	}
	return releases, nil
}

func (r *Reconciler) listing() (*appsecrets.Listing, error) {
	state := r.refresher.latest.Load()
	switch {
	case state == nil:
		return nil, fmt.Errorf("%w: the vault has not been listed yet", errNoListing)
	case state.listing == nil:
		return nil, fmt.Errorf("%w: %w", errNoListing, state.err)
	default:
		return state.listing, nil
	}
}

func hash(content []byte) string {
	sum := sha256.Sum256(content)
	return hex.EncodeToString(sum[:])
}
