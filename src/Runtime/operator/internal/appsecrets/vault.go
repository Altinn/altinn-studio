// Package appsecrets reads a service owner's vault and gives each v9 app the file of the secrets it may read, one JSON
// document in the shape of appsettings.json. The rules are specified by the fixtures in
// src/common/app-contract/testdata/app-secrets.
package appsecrets

import (
	"context"
	"errors"
	"fmt"
	"maps"
	"net/http"
	"slices"
	"strings"
	"sync"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azcore/runtime"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
)

// SecretsClient is the part of azsecrets.Client that reads a vault.
type SecretsClient interface {
	NewListSecretPropertiesPager(
		options *azsecrets.ListSecretPropertiesOptions,
	) *runtime.Pager[azsecrets.ListSecretPropertiesResponse]
	GetSecret(
		ctx context.Context,
		name string,
		version string,
		options *azsecrets.GetSecretOptions,
	) (azsecrets.GetSecretResponse, error)
}

var _ SecretsClient = (*azsecrets.Client)(nil)

// The ways reading a vault fails. An error names the secret and the vault's status and error code, but never carries
// the vault's response, so that no value can reach it.
var (
	// ErrVaultUnreachable is a vault that did not answer, or answered with an error of its own.
	ErrVaultUnreachable = errors.New("the vault did not answer")
	// ErrVaultRefused is a vault that refused the operator's credential, or its access to the secrets.
	ErrVaultRefused = errors.New("the vault refused the operator")
	// ErrVaultThrottled is a vault that throttled the operator, after the client's own retries.
	ErrVaultThrottled = errors.New("the vault throttled the operator")
	// ErrSecretUnreadable is a secret the vault listed but did not give. It wraps one of the errors above too.
	ErrSecretUnreadable = errors.New("the vault did not give a secret")

	errNoValue = errors.New("the vault gave the secret without a value")
)

// secretNotFound is the error code of Key Vault's answer for a secret it does not have.
const secretNotFound = "SecretNotFound"

// readParallelism is how many secrets the operator reads from a vault at once. The Key Vault configuration provider
// reads 32. A vault takes 4,000 requests in 10 seconds.
const readParallelism = 8

// Vault reads one vault. It keeps the values it has read, and reads a secret again only when its updated time
// changes, as the Key Vault configuration provider does. A Vault is for one goroutine at a time.
type Vault struct {
	client SecretsClient
	values map[string]cachedValue
}

type cachedValue struct {
	updated time.Time
	value   Value
}

// NewVault reads the vault through client.
func NewVault(client SecretsClient) *Vault {
	return &Vault{client: client, values: map[string]cachedValue{}}
}

// Listing is the enabled secrets of a vault at one point, with their values. It does not change once List gives it,
// so any goroutine can read it. A secret whose value List could not read fails every app that reads it.
type Listing struct {
	values map[string]Value
	failed map[string]error
	// names are the secrets with a value or a failure, in ordinal order.
	names []string
}

type listedSecret struct {
	updated time.Time
	name    string
}

// List lists the vault's secrets and reads their values. It leaves out disabled secrets, and those whose enabled
// attribute is not set, as the Key Vault configuration provider does. It ignores a secret's expiry and not-before
// times, as the provider does too. A listing is complete or an error, never a part of the vault. A secret deleted
// between the listing and the read of its value is left out.
func (v *Vault) List(ctx context.Context) (*Listing, error) {
	var secrets []listedSecret
	pager := v.client.NewListSecretPropertiesPager(nil)
	for pager.More() {
		page, err := pager.NextPage(ctx)
		if err != nil {
			return nil, fmt.Errorf("list the vault's secrets: %w", vaultError(err))
		}
		enabledSecrets, err := pageSecrets(page.Value)
		if err != nil {
			return nil, err
		}
		secrets = append(secrets, enabledSecrets...)
	}
	slices.SortFunc(secrets, func(a, b listedSecret) int { return strings.Compare(a.name, b.name) })

	listing := v.read(ctx, secrets)
	if err := ctx.Err(); err != nil {
		return nil, fmt.Errorf("read the vault's secrets: %w", err)
	}

	// A value whose secret is gone, or disabled, is not kept.
	for name := range v.values {
		if _, listed := listing.values[name]; !listed {
			delete(v.values, name)
		}
	}
	return listing, nil
}

// read gives the listing of the secrets with their values. It reads the values it does not have in parallel, each into
// its own result, and keeps them once the last one is read.
func (v *Vault) read(ctx context.Context, secrets []listedSecret) *Listing {
	listing := &Listing{values: map[string]Value{}, failed: map[string]error{}}
	var toRead []listedSecret
	for _, secret := range secrets {
		if cached, ok := v.values[secret.name]; ok && cached.updated.Equal(secret.updated) {
			listing.values[secret.name] = cached.value
			continue
		}
		toRead = append(toRead, secret)
	}

	type result struct {
		err   error
		value Value
		found bool
	}
	results := make([]result, len(toRead))
	limit := make(chan struct{}, readParallelism)
	var wait sync.WaitGroup
	for i, secret := range toRead {
		limit <- struct{}{}
		wait.Go(func() {
			defer func() { <-limit }()
			value, found, err := v.get(ctx, secret.name)
			results[i] = result{value: value, found: found, err: err}
		})
	}
	wait.Wait()

	for i, secret := range toRead {
		switch result := results[i]; {
		case result.err != nil:
			listing.failed[secret.name] = result.err
		case result.found:
			listing.values[secret.name] = result.value
			v.values[secret.name] = cachedValue{updated: secret.updated, value: result.value}
		}
	}
	for _, secret := range secrets {
		_, read := listing.values[secret.name]
		_, failed := listing.failed[secret.name]
		if read || failed {
			listing.names = append(listing.names, secret.name)
		}
	}
	return listing
}

// pageSecrets gives the enabled secrets of a page of the listing. Key Vault gives every page a list of secrets, empty
// for an empty vault. A page without one, such as an empty answer from something between the operator and the vault,
// is no listing: taken as one, it would empty every app's file.
func pageSecrets(page []*azsecrets.SecretProperties) ([]listedSecret, error) {
	if page == nil {
		return nil, fmt.Errorf("%w: a page of the listing has no secrets", ErrVaultUnreachable)
	}
	secrets := make([]listedSecret, 0, len(page))
	for _, properties := range page {
		if properties == nil || properties.ID == nil {
			return nil, fmt.Errorf("%w: the listing has a secret without its ID", ErrVaultUnreachable)
		}
		if !enabled(properties.Attributes) {
			continue
		}
		secret := listedSecret{name: properties.ID.Name()}
		if properties.Attributes.Updated != nil {
			secret.updated = *properties.Attributes.Updated
		}
		secrets = append(secrets, secret)
	}
	return secrets, nil
}

func enabled(attributes *azsecrets.SecretAttributes) bool {
	return attributes != nil && attributes.Enabled != nil && *attributes.Enabled
}

// Names returns the names of the listed secrets, in ordinal order.
func (l *Listing) Names() []string {
	return slices.Clone(l.names)
}

// Failed returns the names of the listed secrets whose value List could not read, in ordinal order.
func (l *Listing) Failed() []string {
	return slices.Sorted(maps.Keys(l.failed))
}

// Equal tells whether the two listings have the same secrets, values and failures, so that a file made from one is the
// same as from the other.
func (l *Listing) Equal(other *Listing) bool {
	return slices.Equal(l.names, other.names) && slices.Equal(l.Failed(), other.Failed()) &&
		maps.EqualFunc(l.values, other.values, func(a, b Value) bool { return a.reveal() == b.reveal() })
}

// get reads the latest version of a secret. A secret the vault no longer has is not found, and no error. Any other
// 404 is a failure, since it does not say the secret is gone.
func (v *Vault) get(ctx context.Context, name string) (Value, bool, error) {
	response, err := v.client.GetSecret(ctx, name, "", nil)
	if err != nil {
		var responseError *azcore.ResponseError
		if errors.As(err, &responseError) && responseError.StatusCode == http.StatusNotFound &&
			responseError.ErrorCode == secretNotFound {
			return Value{}, false, nil
		}
		return Value{}, false, fmt.Errorf("%w: %s: %w", ErrSecretUnreadable, name, vaultError(err))
	}
	if response.Value == nil {
		return Value{}, false, fmt.Errorf("%w: %s: %w", ErrSecretUnreadable, name, errNoValue)
	}
	return newValue(*response.Value), true, nil
}

// vaultError tells why a request to the vault failed, by its status and error code only. A failed sign-in says only its
// status, since its error holds the response of the token endpoint.
func vaultError(err error) error {
	if errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded) {
		return err
	}
	if signIn, ok := errors.AsType[*azidentity.AuthenticationFailedError](err); ok {
		if signIn.RawResponse == nil {
			return fmt.Errorf("%w: the sign-in got no answer", ErrVaultUnreachable)
		}
		status := signIn.RawResponse.StatusCode
		if status >= http.StatusBadRequest && status < http.StatusInternalServerError {
			return fmt.Errorf("%w: the sign-in failed with status %d", ErrCredentialInvalid, status)
		}
		return fmt.Errorf("%w: the sign-in failed with status %d", ErrVaultUnreachable, status)
	}
	var responseError *azcore.ResponseError
	if !errors.As(err, &responseError) {
		return fmt.Errorf("%w: %w", ErrVaultUnreachable, err)
	}
	status := fmt.Sprintf("status %d %s", responseError.StatusCode, responseError.ErrorCode)
	switch responseError.StatusCode {
	case http.StatusUnauthorized, http.StatusForbidden:
		return fmt.Errorf("%w: %s", ErrVaultRefused, status)
	case http.StatusTooManyRequests:
		return fmt.Errorf("%w: %s", ErrVaultThrottled, status)
	default:
		return fmt.Errorf("%w: %s", ErrVaultUnreachable, status)
	}
}
