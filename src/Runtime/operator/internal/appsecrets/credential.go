package appsecrets

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
	"go.opentelemetry.io/contrib/instrumentation/net/http/otelhttp"

	"altinn.studio/operator/internal/config"
)

// ErrCredentialInvalid is a credential the operator cannot read a vault with.
var ErrCredentialInvalid = errors.New("the vault credential is not valid")

// Credential is a service principal that reads a service owner's vault. The service owner's v8 apps read the vault
// with the same one, from the same Secret.
type Credential struct {
	clientSecret Value
	VaultURL     string
	TenantID     string
	ClientID     string
}

// ReadCredential reads a credential from the kvSetting section of a v8 app's settings file. An error says which field
// is wrong, never what it holds.
func ReadCredential(content []byte) (Credential, error) {
	var settings struct {
		KvSetting struct {
			SecretURI    string `json:"SecretUri"`
			ClientID     string `json:"ClientId"`
			ClientSecret string `json:"ClientSecret"`
			TenantID     string `json:"TenantId"`
		} `json:"kvSetting"`
	}
	if err := json.NewDecoder(bytes.NewReader(content)).Decode(&settings); err != nil {
		return Credential{}, fmt.Errorf("%w: the settings are not JSON", ErrCredentialInvalid)
	}
	setting := settings.KvSetting
	for name, value := range map[string]string{
		"SecretUri": setting.SecretURI, "ClientId": setting.ClientID,
		"ClientSecret": setting.ClientSecret, "TenantId": setting.TenantID,
	} {
		if value == "" {
			return Credential{}, fmt.Errorf("%w: kvSetting has no %s", ErrCredentialInvalid, name)
		}
	}
	if vaultURL, err := url.Parse(setting.SecretURI); err != nil || vaultURL.Scheme != "https" || vaultURL.Host == "" {
		return Credential{}, fmt.Errorf("%w: kvSetting.SecretUri is not an https URL", ErrCredentialInvalid)
	}
	return Credential{
		VaultURL:     setting.SecretURI,
		TenantID:     setting.TenantID,
		ClientID:     setting.ClientID,
		clientSecret: newValue(setting.ClientSecret),
	}, nil
}

// NewClient returns a client of the credential's vault, whose requests, sign-in included, are in the operator's
// telemetry.
func NewClient(credential Credential) (*azsecrets.Client, error) {
	return newClient(credential, http.DefaultTransport)
}

// newClient is NewClient over the transport base, which tests point at a fake vault.
func newClient(credential Credential, base http.RoundTripper) (*azsecrets.Client, error) {
	transport := &http.Client{Transport: otelhttp.NewTransport(base)}
	tokens, err := azidentity.NewClientSecretCredential(
		credential.TenantID, credential.ClientID, credential.clientSecret.reveal(),
		&azidentity.ClientSecretCredentialOptions{ClientOptions: azcore.ClientOptions{Transport: transport}},
	)
	if err != nil {
		return nil, fmt.Errorf("%w: %w", ErrCredentialInvalid, err)
	}
	client, err := config.NewKeyVaultClient(credential.VaultURL, tokens, transport)
	if err != nil {
		return nil, fmt.Errorf("%w: %w", ErrCredentialInvalid, err)
	}
	return client, nil
}
