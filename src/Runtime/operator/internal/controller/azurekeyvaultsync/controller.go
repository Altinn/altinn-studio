//nolint:funlen,govet,nestif,nilnil // Production controller behavior is kept close to the pre-refactor implementation; suppress controller-local lint findings rather than riskier rewrites.
package azurekeyvaultsync

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"time"

	commontelemetry "altinn.studio/common/telemetry"
	"altinn.studio/operator/internal/telemetry"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
	"github.com/go-logr/logr"
	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"
	corev1 "k8s.io/api/core/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"sigs.k8s.io/controller-runtime/pkg/client"
	"sigs.k8s.io/controller-runtime/pkg/log"

	"altinn.studio/operator/internal/assert"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/operatorcontext"
	rt "altinn.studio/operator/internal/runtime"
)

// KeyVaultSecretMapping defines which Azure Key Vault secrets map to a K8s secret.
type KeyVaultSecretMapping struct {
	BuildOutput func(secrets map[string]string) any
	Name        string
	Namespace   string
	FileName    string
	Secrets     []string
	Raw         bool
}

func DefaultMappings(runtime rt.Runtime) []KeyVaultSecretMapping {
	env := runtime.GetOperatorContext().Environment
	var envInKey string
	switch env {
	case operatorcontext.EnvironmentProd:
		envInKey = "Prod"
	default:
		envInKey = "Test"
	}
	clientIdKey := fmt.Sprintf("Gateway--MaskinportenClientForDesigner--%s--ClientId", envInKey)
	jwkKey := fmt.Sprintf("Gateway--MaskinportenClientForDesigner--%s--Jwk", envInKey)
	return []KeyVaultSecretMapping{
		{
			Name:      "maskinporten-client-for-designer",
			Namespace: "runtime-gateway",
			FileName:  "secrets.json",
			Secrets: []string{
				clientIdKey,
				jwkKey,
			},
			BuildOutput: func(secrets map[string]string) any {
				return map[string]any{
					"MaskinportenClientForDesigner": map[string]any{
						"ClientId": secrets[clientIdKey],
						"Jwk":      secrets[jwkKey],
					},
				}
			},
		},
		{
			Name:      "control-plane-azure-monitor-secret",
			Namespace: "runtime-obs",
			FileName:  "connection-string",
			Secrets:   []string{"AzureMonitor--ControlPlane--ConnectionString"},
			Raw:       true,
			BuildOutput: func(secrets map[string]string) any {
				return secrets["AzureMonitor--ControlPlane--ConnectionString"]
			},
		},
		{
			Name:      "observability-ingest-token",
			Namespace: "runtime-obs",
			FileName:  "token",
			Secrets:   []string{"Observability--Ingest--Token"},
			Raw:       true,
			BuildOutput: func(secrets map[string]string) any {
				return secrets["Observability--Ingest--Token"]
			},
		},
		{
			Name:      "pdf3-upstream-api-key",
			Namespace: "runtime-pdf3",
			FileName:  "key",
			Secrets:   []string{"Pdf3--Upstream--ApiKey"},
			Raw:       true,
			BuildOutput: func(secrets map[string]string) any {
				return secrets["Pdf3--Upstream--ApiKey"]
			},
		},
	}
}

// retiredSecrets are Secrets this controller made from mappings since removed. Each run
// deletes the ones still there that the operator made.
var retiredSecrets = []client.ObjectKey{
	// The same connection string as control-plane-azure-monitor-secret, and nothing read it.
	{Namespace: "runtime-obs", Name: "data-plane-azure-monitor-secret"},
}

// +kubebuilder:rbac:groups="",resources=secrets,verbs=get;create;update;delete

// AzureKeyVaultReconciler polls Azure Key Vault and syncs secrets to Kubernetes.
// Implements manager.Runnable.
type AzureKeyVaultReconciler struct {
	logger    logr.Logger
	k8sClient client.Client
	kvClient  KeyVaultSecretsClient
	runtime   rt.Runtime
	mappings  []KeyVaultSecretMapping
}

var ErrDisabledInLocalEnv = errors.New("key vault sync is disabled in local environment")
var errRawMappingOutputMustBeString = errors.New("raw mapping requires BuildOutput to return string")
var errKeyVaultSecretNotFound = errors.New("secret not found in Key Vault")

// NewReconciler creates a new KeyVaultSync controller.
// Returns nil if running in local environment (no Key Vault access).
func NewReconciler(
	ctx context.Context,
	runtime rt.Runtime,
	k8sClient client.Client,
) (*AzureKeyVaultReconciler, error) {
	environment := runtime.GetOperatorContext().Environment
	if environment == operatorcontext.EnvironmentLocal {
		return nil, nil
	}

	tracer := runtime.Tracer()
	_, span := tracer.Start(ctx, "keyvaultsync.NewReconciler")
	defer span.End()

	cred, err := azidentity.NewDefaultAzureCredential(nil)
	if err != nil {
		commontelemetry.SetError(span, "azure_credentials", err)
		return nil, fmt.Errorf("failed to get Azure credentials: %w", err)
	}

	azClient, err := azsecrets.NewClient(config.KeyVaultURL(environment), cred, nil)
	if err != nil {
		commontelemetry.SetError(span, "create_key_vault_client", err)
		return nil, fmt.Errorf("failed to create Key Vault client: %w", err)
	}

	return &AzureKeyVaultReconciler{
		logger:    log.FromContext(ctx).WithName("keyvaultsync"),
		k8sClient: k8sClient,
		kvClient:  newAzureKeyVaultSecretsClient(azClient),
		runtime:   runtime,
		mappings:  DefaultMappings(runtime),
	}, nil
}

func NewReconcilerForTesting(
	runtime rt.Runtime,
	k8sClient client.Client,
	kvClient KeyVaultSecretsClient,
	mappings []KeyVaultSecretMapping,
) *AzureKeyVaultReconciler {
	return &AzureKeyVaultReconciler{
		logger:    log.FromContext(context.Background()).WithName("keyvaultsync"),
		k8sClient: k8sClient,
		kvClient:  kvClient,
		runtime:   runtime,
		mappings:  mappings,
	}
}

func (c *AzureKeyVaultReconciler) NeedLeaderElection() bool {
	return true
}

// Start implements manager.Runnable. It runs the sync loop until ctx is cancelled.
func (c *AzureKeyVaultReconciler) Start(ctx context.Context) error {
	clock := c.runtime.GetClock()

	defer func() {
		c.logger.Info("exiting KeyVaultSync controller")
		assert.That(ctx.Err() != nil, "context should be cancelled when shutting down")
	}()

	currentPollInterval := c.runtime.GetConfigMonitor().Get().KeyVaultSyncController.PollInterval
	c.logger.Info("starting KeyVaultSync controller",
		"pollInterval", currentPollInterval,
		"mappings", len(c.mappings),
	)

	// A failed run logs its own ERROR, linked to its trace.
	for range 10 {
		if err := c.SyncAll(ctx); err != nil {
			select {
			case <-ctx.Done():
				return nil
			case <-clock.After(10 * time.Second):
				break
			}
		} else {
			break
		}
	}

	ticker := clock.NewTicker(currentPollInterval)
	defer ticker.Stop()

	for {
		select {
		case <-ctx.Done():
			return nil
		case <-ticker.Chan():
			_ = c.SyncAll(ctx) //nolint:errcheck // A failed run logs its own ERROR, linked to its trace.
		}

		nextPollInterval := c.runtime.GetConfigMonitor().Get().KeyVaultSyncController.PollInterval
		if nextPollInterval != currentPollInterval {
			c.logger.Info("poll interval changed, updating ticker",
				"oldPollInterval", currentPollInterval,
				"newPollInterval", nextPollInterval,
			)
			currentPollInterval = nextPollInterval
			ticker.Reset(currentPollInterval)
		}
	}
}

const controllerName = "azurekeyvaultsync"

func (c *AzureKeyVaultReconciler) SyncAll(ctx context.Context) error {
	ctx, span := telemetry.StartRun(ctx, controllerName, "keyvaultsync.SyncAll",
		attribute.Int("altinn.operator.azurekeyvaultsync.mappings", len(c.mappings)),
	)
	defer span.End()

	var syncErr error
	for _, mapping := range c.mappings {
		if err := c.syncMapping(ctx, mapping); err != nil {
			syncErr = errors.Join(syncErr, err)
			if !errors.Is(err, context.Canceled) {
				c.logger.Error(err, "failed to sync mapping",
					"secretName", mapping.Name,
					"namespace", mapping.Namespace,
				)
			}
			// The run was stopped, so the remaining mappings would fail the same way.
			if ctx.Err() != nil {
				break
			}
		}
	}

	if ctx.Err() == nil {
		for _, key := range retiredSecrets {
			if err := c.deleteRetiredSecret(ctx, key); err != nil {
				syncErr = errors.Join(syncErr, err)
				c.logger.Error(err, "failed to delete retired secret",
					"secretName", key.Name,
					"namespace", key.Namespace,
				)
			}
		}
	}

	if syncErr != nil {
		commontelemetry.SetError(span, "sync_mappings", syncErr)
	}

	return syncErr
}

func (c *AzureKeyVaultReconciler) deleteRetiredSecret(ctx context.Context, key client.ObjectKey) error {
	secret := &corev1.Secret{}
	if err := c.k8sClient.Get(ctx, key, secret); err != nil {
		if apierrors.IsNotFound(err) {
			return nil
		}
		return fmt.Errorf("failed to get retired secret: %w", err)
	}
	if secret.Labels["app.kubernetes.io/managed-by"] != "altinn-studio-operator" {
		return nil
	}

	ctx, span := c.runtime.Tracer().Start(ctx, "keyvaultsync.deleteRetiredSecret",
		trace.WithAttributes(
			telemetry.AttrObjectKind.String("Secret"),
			telemetry.AttrObjectNamespace.String(key.Namespace),
			telemetry.AttrObjectName.String(key.Name),
		),
	)
	defer span.End()

	err := c.k8sClient.Delete(ctx, secret)
	if err != nil && !apierrors.IsNotFound(err) {
		commontelemetry.SetError(span, "delete_secret", err)
		return fmt.Errorf("failed to delete retired secret: %w", err)
	}

	c.logger.Info("deleted retired secret",
		"secretName", key.Name,
		"namespace", key.Namespace,
	)
	return nil
}

func (c *AzureKeyVaultReconciler) syncMapping(ctx context.Context, mapping KeyVaultSecretMapping) error {
	tracer := c.runtime.Tracer()
	ctx, span := tracer.Start(ctx, "keyvaultsync.syncMapping",
		trace.WithAttributes(
			telemetry.AttrObjectKind.String("Secret"),
			telemetry.AttrObjectNamespace.String(mapping.Namespace),
			telemetry.AttrObjectName.String(mapping.Name),
			attribute.Int("altinn.operator.azurekeyvaultsync.key_vault_secrets", len(mapping.Secrets)),
		),
	)
	defer span.End()

	secretData := make(map[string]string, len(mapping.Secrets))
	for _, kvSecretName := range mapping.Secrets {
		value, err := c.getSecret(ctx, kvSecretName)
		if err != nil {
			commontelemetry.SetError(span, "get_key_vault_secret", err)
			return err
		}
		secretData[kvSecretName] = value
	}

	var outputBytes []byte
	if mapping.Raw {
		rawStr, ok := mapping.BuildOutput(secretData).(string)
		if !ok {
			return errRawMappingOutputMustBeString
		}
		outputBytes = []byte(rawStr)
	} else {
		var output any = secretData
		if mapping.BuildOutput != nil {
			output = mapping.BuildOutput(secretData)
		}
		var marshalErr error
		outputBytes, marshalErr = json.Marshal(output)
		if marshalErr != nil {
			commontelemetry.SetError(span, "marshal_secrets", marshalErr)
			return fmt.Errorf("failed to marshal secrets to JSON: %w", marshalErr)
		}
	}

	var err error

	secret := &corev1.Secret{}
	secretKey := client.ObjectKey{Name: mapping.Name, Namespace: mapping.Namespace}
	err = c.k8sClient.Get(ctx, secretKey, secret)

	if apierrors.IsNotFound(err) {
		secret = &corev1.Secret{
			ObjectMeta: metav1.ObjectMeta{
				Name:      mapping.Name,
				Namespace: mapping.Namespace,
				Labels: map[string]string{
					"app.kubernetes.io/managed-by": "altinn-studio-operator",
				},
			},
			Data: map[string][]byte{
				mapping.FileName: outputBytes,
			},
		}
		if err := c.k8sClient.Create(ctx, secret); err != nil {
			commontelemetry.SetError(span, "create_secret", err)
			return fmt.Errorf("failed to create secret: %w", err)
		}
		c.logger.Info("created secret",
			"secretName", mapping.Name,
			"namespace", mapping.Namespace,
		)
		return nil
	} else if err != nil {
		commontelemetry.SetError(span, "get_secret", err)
		return fmt.Errorf("failed to get secret: %w", err)
	}

	if secret.Data == nil {
		secret.Data = make(map[string][]byte)
	}
	secret.Data[mapping.FileName] = outputBytes

	if err := c.k8sClient.Update(ctx, secret); err != nil {
		commontelemetry.SetError(span, "update_secret", err)
		return fmt.Errorf("failed to update secret: %w", err)
	}

	c.logger.Info("synced secret",
		"secretName", mapping.Name,
		"namespace", mapping.Namespace,
		"keys", len(mapping.Secrets),
	)

	return nil
}

func (c *AzureKeyVaultReconciler) getSecret(ctx context.Context, name string) (string, error) {
	tracer := c.runtime.Tracer()
	ctx, span := tracer.Start(ctx, "keyvaultsync.getSecret",
		trace.WithAttributes(attribute.String("altinn.operator.azurekeyvaultsync.key_vault_secret", name)),
	)
	defer span.End()

	value, err := c.kvClient.GetSecret(ctx, name, "")
	if err != nil {
		respErr := &azcore.ResponseError{}
		if errors.As(err, &respErr) {
			if respErr.StatusCode == http.StatusNotFound {
				err = fmt.Errorf("%w: %q", errKeyVaultSecretNotFound, name)
				commontelemetry.SetError(span, "key_vault_secret_not_found", err)
				return "", err
			}
		}
		commontelemetry.SetError(span, "get_key_vault_secret", err)
		return "", fmt.Errorf("get Key Vault secret %q: %w", name, err)
	}

	return value, nil
}
