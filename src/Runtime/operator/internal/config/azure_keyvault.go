package config

import (
	"context"
	"errors"
	"fmt"
	"net/http"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azcore/policy"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
	"go.opentelemetry.io/otel/trace"

	"altinn.studio/operator/internal/assert"
	"altinn.studio/operator/internal/telemetry"
)

// keyVaultTryTimeout limits each attempt of a Key Vault request, including getting its token.
// By default azcore sets no such limit, so a request on a dead connection waits for TCP to give up,
// about 15 minutes on Linux, before the SDK retries it. Key Vault normally answers within a few hundred
// milliseconds.
const keyVaultTryTimeout = 10 * time.Second

// NewKeyVaultClient creates a client for the Key Vault at vaultURL. It retries an attempt that takes longer
// than keyVaultTryTimeout, like other failed attempts. A nil transport is the SDK's default.
func NewKeyVaultClient(
	vaultURL string,
	cred azcore.TokenCredential,
	transport policy.Transporter,
) (*azsecrets.Client, error) {
	options := keyVaultClientOptions(keyVaultTryTimeout)
	options.Transport = transport
	client, err := azsecrets.NewClient(vaultURL, cred, options)
	if err != nil {
		return nil, fmt.Errorf("azsecrets: %w", err)
	}
	return client, nil
}

func keyVaultClientOptions(tryTimeout time.Duration) *azsecrets.ClientOptions {
	return &azsecrets.ClientOptions{
		ClientOptions: azcore.ClientOptions{
			Retry: policy.RetryOptions{TryTimeout: tryTimeout},
		},
	}
}

type azureKeyVaultClient struct {
	tracer trace.Tracer
	client *azsecrets.Client
}

var errAzureSecretValueNil = errors.New("secret value is nil")

func (a *azureKeyVaultClient) loadSecrets(ctx context.Context, cfg *Config) error {
	ctx, span := a.tracer.Start(ctx, "AzureKeyVaultClient.loadSecrets")
	defer span.End()

	clientId, err := a.tryGetSecret(ctx, "MaskinportenApi--ClientId")
	if err != nil {
		return err
	}
	if clientId != "" {
		cfg.MaskinportenApi.ClientId = clientId
	}

	jwk, err := a.tryGetSecret(ctx, "MaskinportenApi--Jwk")
	if err != nil {
		return err
	}
	if jwk != "" {
		cfg.MaskinportenApi.Jwk = jwk
	}

	return nil
}

func copyOldSecrets(dest *Config, src *Config) {
	assert.That(dest != nil, "Destination must be non-nil")
	if src == nil {
		return
	}
	dest.MaskinportenApi.ClientId = src.MaskinportenApi.ClientId
	dest.MaskinportenApi.Jwk = src.MaskinportenApi.Jwk
}

func (a *azureKeyVaultClient) tryGetSecret(ctx context.Context, name string) (string, error) {
	ctx, span := a.tracer.Start(ctx, "AzureKeyVaultClient.tryGetSecret")
	defer span.End()

	secretResp, err := a.client.GetSecret(ctx, name, "", nil)
	if err != nil {
		respErr := &azcore.ResponseError{}
		if errors.As(err, &respErr) {
			if respErr.StatusCode == http.StatusNotFound {
				return "", nil
			}
		}
		return "", fmt.Errorf("error getting secret %s: %w", name, err)
	}

	if secretResp.Value == nil {
		return "", fmt.Errorf("%w for key %s", errAzureSecretValueNil, name)
	}

	return *secretResp.Value, nil
}

func newAzureKeyVaultClient(ctx context.Context, environment string) (*azureKeyVaultClient, error) {
	tracer := telemetry.Tracer()
	_, span := tracer.Start(ctx, "NewAzureKeyVaultClient")
	defer span.End()

	cred, err := azidentity.NewDefaultAzureCredential(nil)

	if err != nil {
		return nil, fmt.Errorf("error getting credentials for Azure Key Vault: %w", err)
	}

	client, err := NewKeyVaultClient(KeyVaultURL(environment), cred, nil)
	if err != nil {
		return nil, fmt.Errorf("error building client for Azure Key Vault: %w", err)
	}

	return &azureKeyVaultClient{
		tracer: tracer,
		client: client,
	}, nil
}
