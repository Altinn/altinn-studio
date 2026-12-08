package appsecretsync

import (
	"context"
	"errors"
	"fmt"
	"sync/atomic"
	"time"

	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	"sigs.k8s.io/controller-runtime/pkg/client"

	"altinn.studio/operator/internal/appsecrets"
	"altinn.studio/operator/internal/clock"
)

// The Secret runtime clusters have for v8 apps that read Key Vault, with the service principal of the service owner's
// vault. v9 app pods do not mount it.
const (
	credentialSecretName = "altinn-appsettings-secret"      //nolint:gosec // The name of a Secret.
	credentialSecretKey  = "altinn-appsettings-secret.json" //nolint:gosec // The name of a key in it.
)

// ClientFactory makes a client of the vault a credential reads.
type ClientFactory func(appsecrets.Credential) (appsecrets.SecretsClient, error)

// errListingFailed is the failure of a listing another run made, and reported.
var errListingFailed = errors.New("the latest listing of the vault failed")

// listing gives the listing of the vault the cluster's credential reads. It lists the vault again for a new deploy,
// when fresh is set, when the credential changed, and once the latest listing is a poll interval old.
func (r *Reconciler) listing(ctx context.Context, fresh bool) (*appsecrets.Listing, error) {
	credential, err := r.credential(ctx)
	if err != nil {
		return nil, err
	}
	maxAge := r.pollInterval()
	if fresh {
		maxAge = 0
	}
	return r.vault.listing(ctx, credential, maxAge)
}

// credential reads the cluster's vault credential.
func (r *Reconciler) credential(ctx context.Context) ([]byte, error) {
	secret := &corev1.Secret{}
	key := client.ObjectKey{Namespace: namespace, Name: credentialSecretName}
	err := r.k8sClient.Get(ctx, key, secret)
	if apierrors.IsNotFound(err) {
		// The cache can lag behind the API server. Ask it before a new app gets a file without secrets.
		err = r.apiReader.Get(ctx, key, secret)
	}
	switch {
	case apierrors.IsNotFound(err):
		return nil, errNoCredential
	case err != nil:
		return nil, fmt.Errorf("get the vault credential: %w", err)
	}
	content, ok := secret.Data[credentialSecretKey]
	if !ok {
		return nil, fmt.Errorf("%w: %s has no %s", appsecrets.ErrCredentialInvalid, credentialSecretName,
			credentialSecretKey)
	}
	return content, nil
}

// vaultReader keeps the client of the cluster's credential and the latest listing of its vault, so that the runs
// between two listings share one.
type vaultReader struct {
	clock     clock.Clock
	newClient ClientFactory
	// vault reads the vault of the credential whose hash is credentialHash.
	vault *appsecrets.Vault
	// latest is vault's latest listing, or latestErr why it failed, and listedAt is when it started.
	latest         *appsecrets.Listing
	latestErr      error
	listedAt       time.Time
	credentialHash string
	// lastListed is when the latest successful listing started, in Unix nanoseconds, for VaultAgeMetric.
	lastListed atomic.Int64
}

func newVaultReader(clk clock.Clock, newClient ClientFactory) *vaultReader {
	return &vaultReader{clock: clk, newClient: newClient}
}

// listing gives the latest listing of the vault that credential reads, or lists the vault again when the latest
// listing is maxAge old, or is of another credential's vault. A failed listing is kept too, so that the runs until it
// is maxAge old do not each ask the vault again: they get errListingFailed.
func (v *vaultReader) listing(
	ctx context.Context,
	credential []byte,
	maxAge time.Duration,
) (*appsecrets.Listing, error) {
	if err := v.use(credential); err != nil {
		return nil, err
	}
	now := v.clock.Now()
	if !v.listedAt.IsZero() && now.Sub(v.listedAt) < maxAge {
		if v.latestErr != nil {
			return nil, fmt.Errorf("%w: %w", errListingFailed, v.latestErr)
		}
		return v.latest, nil
	}
	v.latest, v.latestErr = v.vault.List(ctx)
	v.listedAt = now
	if v.latestErr != nil {
		return nil, fmt.Errorf("list the vault: %w", v.latestErr)
	}
	v.lastListed.Store(now.UnixNano())
	return v.latest, nil
}

// use makes a client of the credential, unless the vault's client is of it already. A new client has no listing yet.
func (v *vaultReader) use(credential []byte) error {
	credentialHash := hash(credential)
	if v.vault != nil && v.credentialHash == credentialHash {
		return nil
	}
	read, err := appsecrets.ReadCredential(credential)
	if err != nil {
		return fmt.Errorf("read %s: %w", credentialSecretName, err)
	}
	vaultClient, err := v.newClient(read)
	if err != nil {
		return err
	}
	v.vault, v.credentialHash = appsecrets.NewVault(vaultClient), credentialHash
	v.latest, v.latestErr, v.listedAt = nil, nil, time.Time{}
	return nil
}
