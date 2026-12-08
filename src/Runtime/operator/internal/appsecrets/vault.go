// Package appsecrets reads a service owner's vault and gives each v9 app the file of the secrets it may read, one JSON
// document in the shape of appsettings.json. The rules are specified by the fixtures in
// src/common/app-contract/testdata/app-secrets.
package appsecrets

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
	"golang.org/x/sync/errgroup"
)

// The ways reading a vault fails. An error has the vault's status and error code, never its response, so that no value
// can reach it.
var (
	ErrVaultUnreachable = errors.New("the vault did not answer")
	ErrVaultRefused     = errors.New("the vault refused the operator")
	ErrVaultThrottled   = errors.New("the vault throttled the operator")
	// ErrSecretUnreadable is a secret the vault listed but did not give. It wraps one of the errors above too.
	ErrSecretUnreadable = errors.New("the vault did not give a secret")

	errNoValue = errors.New("the vault gave the secret without a value")
)

// secretNotFound is Key Vault's error code for a secret it does not have.
const secretNotFound = "SecretNotFound"

// readParallelism is how many values the operator reads at once. A vault takes 4,000 requests in 10 seconds.
const readParallelism = 8

// Vault reads one vault. Like the Key Vault configuration provider, it reads a value again only when the secret's
// updated time changes. A Vault is for one goroutine at a time.
type Vault struct {
	client *azsecrets.Client
	values map[string]cachedValue
}

type cachedValue struct {
	updated time.Time
	value   Value
}

func NewVault(client *azsecrets.Client) *Vault {
	return &Vault{client: client, values: map[string]cachedValue{}}
}

// Listing is the enabled secrets of a vault, with their values. It does not change once List gives it, so any goroutine
// can read it.
type Listing struct {
	values map[string]Value
	// names are in ordinal order.
	names []string
}

type listedSecret struct {
	updated time.Time
	name    string
}

// List lists the vault's enabled secrets and reads their values, as the Key Vault configuration provider does: it
// ignores expiry and not-before times. A listing is all of the vault or an error, never a part of it, so a value it
// cannot read fails the listing. A secret deleted between the listing and the read of its value is left out.
func (v *Vault) List(ctx context.Context) (*Listing, error) {
	var secrets []listedSecret
	pager := v.client.NewListSecretPropertiesPager(nil)
	for pager.More() {
		page, err := pager.NextPage(ctx)
		if err != nil {
			return nil, fmt.Errorf("list the vault's secrets: %w", vaultError(ctx, err))
		}
		enabledSecrets, err := pageSecrets(page.Value)
		if err != nil {
			return nil, err
		}
		secrets = append(secrets, enabledSecrets...)
	}
	slices.SortFunc(secrets, func(a, b listedSecret) int { return strings.Compare(a.name, b.name) })

	values, err := v.read(ctx, secrets)
	if err != nil {
		return nil, err
	}
	listing := &Listing{values: values}
	for _, secret := range secrets {
		if _, read := values[secret.name]; read {
			listing.names = append(listing.names, secret.name)
		}
	}
	return listing, nil
}

// read gives the secrets' values, and keeps them for the next listing. It reads those it has no value of in parallel,
// and stops at the first it cannot read.
func (v *Vault) read(ctx context.Context, secrets []listedSecret) (map[string]Value, error) {
	values := make(map[string]Value, len(secrets))
	var toRead []listedSecret
	for _, secret := range secrets {
		if cached, ok := v.values[secret.name]; ok && cached.updated.Equal(secret.updated) {
			values[secret.name] = cached.value
			continue
		}
		toRead = append(toRead, secret)
	}

	type result struct {
		value Value
		found bool
	}
	results := make([]result, len(toRead))
	group, groupCtx := errgroup.WithContext(ctx)
	group.SetLimit(readParallelism)
	for i, secret := range toRead {
		group.Go(func() error {
			value, found, err := v.get(groupCtx, secret.name)
			results[i] = result{value: value, found: found}
			return err
		})
	}
	if err := group.Wait(); err != nil {
		return nil, err //nolint:wrapcheck // get's error names the secret already.
	}
	for i, secret := range toRead {
		if results[i].found {
			values[secret.name] = results[i].value
		}
	}
	// A secret that is gone, or disabled, keeps no value.
	v.values = make(map[string]cachedValue, len(secrets))
	for _, secret := range secrets {
		if value, ok := values[secret.name]; ok {
			v.values[secret.name] = cachedValue{updated: secret.updated, value: value}
		}
	}
	return values, nil
}

// pageSecrets gives the enabled secrets of a page. Key Vault gives every page a list, empty for an empty vault. A page
// without one, such as an empty answer from something between the operator and the vault, would empty every app's
// file if it were taken for an empty vault.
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

// Names returns the listed secrets' names, in ordinal order.
func (l *Listing) Names() []string {
	return slices.Clone(l.names)
}

// get reads a secret's latest value. Only Key Vault's SecretNotFound says the secret is gone; any other 404 fails.
func (v *Vault) get(ctx context.Context, name string) (Value, bool, error) {
	response, err := v.client.GetSecret(ctx, name, "", nil)
	if err != nil {
		var responseError *azcore.ResponseError
		if errors.As(err, &responseError) && responseError.StatusCode == http.StatusNotFound &&
			responseError.ErrorCode == secretNotFound {
			return Value{}, false, nil
		}
		return Value{}, false, fmt.Errorf("%w: %s: %w", ErrSecretUnreadable, name, vaultError(ctx, err))
	}
	if response.Value == nil {
		return Value{}, false, fmt.Errorf("%w: %s: %w", ErrSecretUnreadable, name, errNoValue)
	}
	return newValue(*response.Value), true, nil
}

// vaultError says why a request to the vault failed by its status and error code only. A failed sign-in says only its
// status, since its error holds the token endpoint's answer. A request the client's own timeout stopped is a vault that
// did not answer; only one that ctx stopped is canceled.
func vaultError(ctx context.Context, err error) error {
	if ctx.Err() != nil && (errors.Is(err, context.Canceled) || errors.Is(err, context.DeadlineExceeded)) {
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
		// A request that got no answer fails with its URL, whose query never goes in telemetry.
		if urlErr, ok := errors.AsType[*url.Error](err); ok {
			return fmt.Errorf("%w: %s: %w", ErrVaultUnreachable, urlErr.Op, urlErr.Err)
		}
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
