package fakes

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"slices"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azcore/runtime"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
)

var errTransientNetwork = errors.New("transient network error")

// fakeVaultURL is the vault the fake's secret IDs point at.
const fakeVaultURL = "https://fake.vault.azure.net"

// listPageSize is how many secrets Key Vault gives in each page of a listing.
const listPageSize = 25

// FakeKeyVaultClient is a vault for tests. GetSecret serves the operator's own Key Vault sync, and Client gives the
// same vault as an azsecrets.Client. Like Key Vault, it compares names without regard to case, lists 25 secrets in a
// page, and refuses to give the value of a disabled secret.
type FakeKeyVaultClient struct {
	secrets    map[string]*fakeSecret
	errors     map[string]error
	listErrors map[int]error
	emptyPages map[int]bool
	gets       map[string]int
	onList     func()
	updated    time.Time
	mu         sync.RWMutex
}

type fakeSecret struct {
	updated time.Time
	secret  FakeSecret
}

// FakeSecret is a secret in the fake vault. Its updated time is set when it is put.
type FakeSecret struct {
	Expires   *time.Time
	NotBefore *time.Time
	Name      string
	Value     string
	Disabled  bool
	// Managed is a secret that Key Vault keeps for a certificate.
	Managed bool
}

func NewFakeKeyVaultClient() *FakeKeyVaultClient {
	return &FakeKeyVaultClient{
		secrets:    make(map[string]*fakeSecret),
		errors:     make(map[string]error),
		listErrors: make(map[int]error),
		emptyPages: make(map[int]bool),
		gets:       make(map[string]int),
		updated:    time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC),
	}
}

// SetSecret puts an enabled secret.
func (f *FakeKeyVaultClient) SetSecret(name, value string) {
	f.PutSecret(FakeSecret{Name: name, Value: value})
}

// PutSecret puts a secret, or replaces the one with its name, and gives it a later updated time than any before.
func (f *FakeKeyVaultClient) PutSecret(secret FakeSecret) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.updated = f.updated.Add(time.Second)
	f.secrets[strings.ToLower(secret.Name)] = &fakeSecret{secret: secret, updated: f.updated}
}

// DeleteSecret removes a secret.
func (f *FakeKeyVaultClient) DeleteSecret(name string) {
	f.mu.Lock()
	defer f.mu.Unlock()
	delete(f.secrets, strings.ToLower(name))
}

// SetError makes reading the secret fail with err.
func (f *FakeKeyVaultClient) SetError(name string, err error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.errors[strings.ToLower(name)] = err
}

func (f *FakeKeyVaultClient) ClearError(name string) {
	f.mu.Lock()
	defer f.mu.Unlock()
	delete(f.errors, strings.ToLower(name))
}

// SetListError makes the page of a listing fail with err, counting from 0. A nil err clears it.
func (f *FakeKeyVaultClient) SetListError(page int, err error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if err == nil {
		delete(f.listErrors, page)
		return
	}
	f.listErrors[page] = err
}

// SetEmptyPage makes the fake Key Vault answer the page of a listing, counting from 0, with an empty body.
func (f *FakeKeyVaultClient) SetEmptyPage(page int) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.emptyPages[page] = true
}

// OnList runs hook once, in the next listing, after the listing took the vault's secrets and before it gives its first
// page. It lets a test change the vault or run something else while a listing is under way.
func (f *FakeKeyVaultClient) OnList(hook func()) {
	f.mu.Lock()
	defer f.mu.Unlock()
	f.onList = hook
}

// Gets returns how many times a secret's value was read.
func (f *FakeKeyVaultClient) Gets(name string) int {
	f.mu.RLock()
	defer f.mu.RUnlock()
	return f.gets[strings.ToLower(name)]
}

func (f *FakeKeyVaultClient) GetSecret(ctx context.Context, name, version string) (string, error) {
	f.mu.Lock()
	defer f.mu.Unlock()
	secret, err := f.get(name)
	if err != nil {
		return "", err
	}
	return secret.secret.Value, nil
}

func (f *FakeKeyVaultClient) get(name string) (*fakeSecret, error) {
	f.gets[strings.ToLower(name)]++
	if err, ok := f.errors[strings.ToLower(name)]; ok {
		return nil, err
	}
	secret, ok := f.secrets[strings.ToLower(name)]
	if !ok {
		return nil, NotFoundError(name)
	}
	if secret.secret.Disabled {
		return nil, errSecretDisabled
	}
	return secret, nil
}

// errSecretDisabled is Key Vault's refusal to give the value of a disabled secret.
var errSecretDisabled = &azcore.ResponseError{StatusCode: http.StatusForbidden, ErrorCode: "Forbidden"}

// page gives the secrets of a page of a listing of the vault as it is now, in the order Key Vault lists them, or the
// page's error.
func (f *FakeKeyVaultClient) page(page int) ([]*fakeSecret, error) {
	f.mu.RLock()
	defer f.mu.RUnlock()
	if err := f.listErrors[page]; err != nil {
		return nil, err
	}
	secrets := make([]*fakeSecret, 0, len(f.secrets))
	for _, secret := range f.secrets {
		secrets = append(secrets, secret)
	}
	slices.SortFunc(secrets, func(a, b *fakeSecret) int { return strings.Compare(a.secret.Name, b.secret.Name) })
	return secrets, nil
}

// Client returns the vault as an azsecrets.Client.
func (f *FakeKeyVaultClient) Client() *FakeSecretsClient {
	return &FakeSecretsClient{vault: f}
}

// FakeSecretsClient has the methods of azsecrets.Client that read a vault.
type FakeSecretsClient struct {
	vault *FakeKeyVaultClient
}

func (c *FakeSecretsClient) GetSecret(
	ctx context.Context,
	name string,
	version string,
	options *azsecrets.GetSecretOptions,
) (azsecrets.GetSecretResponse, error) {
	f := c.vault
	f.mu.Lock()
	defer f.mu.Unlock()
	secret, err := f.get(name)
	if err != nil {
		return azsecrets.GetSecretResponse{}, err
	}
	properties := secret.properties()
	return azsecrets.GetSecretResponse{Secret: azsecrets.Secret{
		Attributes:  properties.Attributes,
		ContentType: properties.ContentType,
		ID:          properties.ID,
		Value:       new(secret.secret.Value),
	}}, nil
}

// NewListSecretPropertiesPager lists the vault as it is when the listing starts.
func (c *FakeSecretsClient) NewListSecretPropertiesPager(
	options *azsecrets.ListSecretPropertiesOptions,
) *runtime.Pager[azsecrets.ListSecretPropertiesResponse] {
	f := c.vault
	f.mu.Lock()
	secrets := make([]*azsecrets.SecretProperties, 0, len(f.secrets))
	for _, secret := range f.secrets {
		secrets = append(secrets, secret.properties())
	}
	onList := f.onList
	f.onList = nil
	f.mu.Unlock()
	slices.SortFunc(secrets, func(a, b *azsecrets.SecretProperties) int {
		return strings.Compare(a.ID.Name(), b.ID.Name())
	})

	return runtime.NewPager(runtime.PagingHandler[azsecrets.ListSecretPropertiesResponse]{
		More: func(page azsecrets.ListSecretPropertiesResponse) bool { return page.NextLink != nil },
		Fetcher: func(
			ctx context.Context,
			previous *azsecrets.ListSecretPropertiesResponse,
		) (azsecrets.ListSecretPropertiesResponse, error) {
			if previous == nil && onList != nil {
				onList()
			}
			index := 0
			if previous != nil {
				var err error
				if index, err = strconv.Atoi(*previous.NextLink); err != nil {
					return azsecrets.ListSecretPropertiesResponse{}, fmt.Errorf("read the next link: %w", err)
				}
			}
			f.mu.RLock()
			err := f.listErrors[index]
			f.mu.RUnlock()
			if err != nil {
				return azsecrets.ListSecretPropertiesResponse{}, err
			}
			start := min(index*listPageSize, len(secrets))
			end := min(start+listPageSize, len(secrets))
			page := azsecrets.ListSecretPropertiesResponse{}
			page.Value = secrets[start:end]
			if end < len(secrets) {
				page.NextLink = new(strconv.Itoa(index + 1))
			}
			return page, nil
		},
	})
}

func (s *fakeSecret) properties() *azsecrets.SecretProperties {
	id := azsecrets.ID(fakeVaultURL + "/secrets/" + s.secret.Name)
	properties := &azsecrets.SecretProperties{
		ID: &id,
		Attributes: &azsecrets.SecretAttributes{
			Enabled:   new(!s.secret.Disabled),
			Expires:   s.secret.Expires,
			NotBefore: s.secret.NotBefore,
			Updated:   new(s.updated),
		},
	}
	if s.secret.Managed {
		properties.Managed = new(true)
		properties.ContentType = new("application/x-pkcs12")
	}
	return properties
}

// NotFoundError returns an error that mimics Azure Key Vault 404 response.
func NotFoundError(secretName string) error {
	return &azcore.ResponseError{
		StatusCode: http.StatusNotFound,
		ErrorCode:  "SecretNotFound",
	}
}

// ForbiddenError returns the error Key Vault answers with when the caller may not read a secret, or the secret is
// disabled.
func ForbiddenError() error {
	return &azcore.ResponseError{StatusCode: http.StatusForbidden, ErrorCode: "Forbidden"}
}

// ThrottledError returns the error Key Vault answers with when it throttles the caller.
func ThrottledError() error {
	return &azcore.ResponseError{StatusCode: http.StatusTooManyRequests, ErrorCode: "Throttled"}
}

// ServerError returns the error Key Vault answers with when it fails.
func ServerError() error {
	return &azcore.ResponseError{StatusCode: http.StatusInternalServerError, ErrorCode: "InternalServerError"}
}

// TransientError returns an error that mimics a transient Azure failure.
func TransientError() error {
	return errTransientNetwork
}
