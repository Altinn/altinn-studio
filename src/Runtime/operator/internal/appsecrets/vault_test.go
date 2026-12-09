package appsecrets_test

import (
	"errors"
	"fmt"
	"net/http"
	"strings"
	"testing"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"

	"altinn.studio/common/domain/app"

	"altinn.studio/operator/internal/appsecrets"
	"altinn.studio/operator/internal/fakes"
)

const (
	tenantID     = "00000000-0000-0000-0000-000000000001"
	clientID     = "00000000-0000-0000-0000-000000000002"
	clientSecret = "client-secret-sentinel"
	// sentinel is a value in the vault, which must never be printed.
	sentinel = "sentinel-value-that-must-not-leak"
)

// newAzure gives a fake Key Vault and Entra ID that the Azure SDK's own clients reach.
func newAzure(t *testing.T) *fakes.Azure {
	t.Helper()
	return fakes.NewAzure(t, tenantID, clientID, clientSecret)
}

// vaultOf reads azure's vault, signing in with secret.
func vaultOf(t *testing.T, azure *fakes.Azure, secret string) *appsecrets.Vault {
	t.Helper()
	credential, err := appsecrets.ReadCredential(fmt.Appendf(nil,
		`{"kvSetting":{"SecretUri":"https://ttd.%s/","ClientId":"%s","ClientSecret":"%s","TenantId":"%s"}}`,
		fakes.KeyVaultDomain, clientID, secret, tenantID,
	))
	if err != nil {
		t.Fatal(err)
	}
	client, err := appsecrets.NewClient(credential, azure.Transport)
	if err != nil {
		t.Fatal(err)
	}
	return appsecrets.NewVault(client)
}

func list(t *testing.T, reader *appsecrets.Vault) *appsecrets.Listing {
	t.Helper()
	listing, err := reader.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	return listing
}

func assertFile(t *testing.T, listing *appsecrets.Listing, want string) {
	t.Helper()
	file, err := listing.File(app.MustParseName("myapp"), nil)
	if err != nil {
		t.Fatal(err)
	}
	if string(file.Content()) != want {
		t.Errorf("file = %s, want %s", file.Content(), want)
	}
}

// The Azure SDK's clients sign in once, take Key Vault's challenge, list every page and read the enabled secrets.
func TestList_ReadsTheVault(t *testing.T) {
	azure := newAzure(t)
	for i := range 30 {
		azure.Vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), fmt.Sprintf("value-%02d", i))
	}
	azure.Vault.SetSecret("Shared", "shared")
	azure.Vault.SetSecret("Other", "other")
	azure.Vault.PutSecret(fakes.FakeSecret{Name: "Disabled", Value: "disabled", Disabled: true})

	listing := list(t, vaultOf(t, azure, clientSecret))

	if len(listing.Names()) != 32 {
		t.Errorf("listed %d secrets, want 32 enabled ones over two pages", len(listing.Names()))
	}
	file, err := listing.File(app.MustParseName("myapp"), &app.Secrets{Names: []string{"Shared"}})
	if err != nil {
		t.Fatal(err)
	}
	content := string(file.Content())
	for _, want := range []string{`"Key00":"value-00"`, `"Key29":"value-29"`, `"Shared":"shared"`} {
		if !strings.Contains(content, want) {
			t.Errorf("the file has no %s: %d bytes", want, len(content))
		}
	}
	if strings.Contains(content, "other") {
		t.Error("the file has a value the app does not read")
	}
	if azure.Vault.Gets("Disabled") != 0 {
		t.Error("the operator read the value of a disabled secret")
	}
	if azure.Server.TokenRequests() != 1 {
		t.Errorf("asked for %d tokens, want 1", azure.Server.TokenRequests())
	}
}

// A value is read again only when Key Vault says the secret was updated.
func TestList_ReadsAValueAgainOnlyWhenItIsUpdated(t *testing.T) {
	azure := newAzure(t)
	azure.Vault.SetSecret("myapp--ApiKey", "first")
	azure.Vault.SetSecret("myapp--Other", "other")
	reader := vaultOf(t, azure, clientSecret)
	assertFile(t, list(t, reader), `{"ApiKey":"first","Other":"other"}`)

	azure.Vault.SetSecret("myapp--ApiKey", "second")
	assertFile(t, list(t, reader), `{"ApiKey":"second","Other":"other"}`)

	if azure.Vault.Gets("myapp--Other") != 1 || azure.Vault.Gets("myapp--ApiKey") != 2 {
		t.Errorf("read Other %d and ApiKey %d times, want 1 and 2",
			azure.Vault.Gets("myapp--Other"), azure.Vault.Gets("myapp--ApiKey"))
	}
}

// A secret listed but gone when its value is read, by Key Vault's SecretNotFound, is left out. Any other refusal of a
// value fails the listing, so that no app gets a file without it.
func TestList_SecretsWhoseValueTheVaultDoesNotGive(t *testing.T) {
	azure := newAzure(t)
	azure.Vault.SetSecret("myapp--Kept", "kept")
	azure.Vault.SetSecret("myapp--Deleted", "deleted")
	azure.Vault.SetError("myapp--Deleted", fakes.NotFoundError("myapp--Deleted"))
	reader := vaultOf(t, azure, clientSecret)
	assertFile(t, list(t, reader), `{"Kept":"kept"}`)

	for name, err := range map[string]error{
		"refused":                  fakes.ForbiddenError(),
		"a 404 not SecretNotFound": &azcore.ResponseError{StatusCode: http.StatusNotFound, ErrorCode: "NotFound"},
	} {
		azure.Vault.SetSecret("otherapp--Unreadable", name)
		azure.Vault.SetError("otherapp--Unreadable", err)

		if _, listErr := reader.List(t.Context()); !errors.Is(listErr, appsecrets.ErrSecretUnreadable) {
			t.Errorf("%s: error = %v, want %v", name, listErr, appsecrets.ErrSecretUnreadable)
		}
	}
}

// A listing stops reading values at the first it cannot read, rather than asking for every value of a vault that
// refuses them.
func TestList_StopsAtTheFirstValueItCannotRead(t *testing.T) {
	azure := newAzure(t)
	const secrets = 40
	for i := range secrets {
		name := fmt.Sprintf("myapp--Key%02d", i)
		azure.Vault.SetSecret(name, "value")
		azure.Vault.SetError(name, fakes.ForbiddenError())
	}

	_, err := vaultOf(t, azure, clientSecret).List(t.Context())

	reads := 0
	for i := range secrets {
		reads += azure.Vault.Gets(fmt.Sprintf("myapp--Key%02d", i))
	}
	if !errors.Is(err, appsecrets.ErrSecretUnreadable) || reads >= secrets {
		t.Errorf(
			"error = %v after %d reads, want %v before all %d",
			err,
			reads,
			appsecrets.ErrSecretUnreadable,
			secrets,
		)
	}
}

// An answer without the listing's secrets, such as an empty body from something between the operator and the vault,
// is a vault that did not answer. Taken as an empty vault, it would empty every app's file.
func TestList_RefusesAPageWithoutItsSecrets(t *testing.T) {
	for _, page := range []int{0, 1} {
		t.Run(fmt.Sprintf("page %d", page), func(t *testing.T) {
			azure := newAzure(t)
			for i := range 30 {
				azure.Vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), "value")
			}
			azure.Vault.SetEmptyPage(page)

			_, err := vaultOf(t, azure, clientSecret).List(t.Context())

			if !errors.Is(err, appsecrets.ErrVaultUnreachable) {
				t.Errorf("error = %v, want %v", err, appsecrets.ErrVaultUnreachable)
			}
		})
	}
}

func TestList_ListsAnEmptyVault(t *testing.T) {
	azure := newAzure(t)
	assertFile(t, list(t, vaultOf(t, azure, clientSecret)), `{}`)
}

// Each way the sign-in or the listing fails gives its own error, which carries neither the answer nor the secret.
func TestList_Failures(t *testing.T) {
	for _, tt := range []struct {
		want   error
		fail   func(*fakes.FakeKeyVaultClient)
		name   string
		secret string
	}{
		{name: "wrong client secret", secret: "wrong-" + clientSecret, want: appsecrets.ErrCredentialInvalid},
		{
			name:   "listing refused",
			secret: clientSecret,
			fail:   func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.ForbiddenError()) },
			want:   appsecrets.ErrVaultRefused,
		},
		{
			name:   "second page throttled",
			secret: clientSecret,
			fail:   func(v *fakes.FakeKeyVaultClient) { v.SetListError(1, fakes.ThrottledError()) },
			want:   appsecrets.ErrVaultThrottled,
		},
	} {
		t.Run(tt.name, func(t *testing.T) {
			azure := newAzure(t)
			for i := range 30 {
				azure.Vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), "value")
			}
			if tt.fail != nil {
				tt.fail(azure.Vault)
			}

			_, err := vaultOf(t, azure, tt.secret).List(t.Context())

			if !errors.Is(err, tt.want) {
				t.Errorf("error = %v, want %v", err, tt.want)
			}
			if err != nil && (strings.Contains(err.Error(), clientSecret) || strings.Contains(err.Error(), "AADSTS")) {
				t.Errorf("error %q carries the sign-in's answer or the client secret", err)
			}
		})
	}
}
