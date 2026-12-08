package appsecrets

import (
	"context"
	"crypto/tls"
	"errors"
	"fmt"
	"net"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"altinn.studio/common/domain/app"

	"altinn.studio/operator/internal/fakes"
)

const (
	clientTenant = "00000000-0000-0000-0000-000000000001"
	clientID     = "00000000-0000-0000-0000-000000000002"
	clientSecret = "client-secret-sentinel"
)

// fakeAzure is Key Vault and Entra ID as the Azure SDK's clients reach them: by their hosts, over TLS, here answered by
// a fake.
type fakeAzure struct {
	vault  *fakes.FakeKeyVaultClient
	server *fakes.KeyVaultServer
	base   http.RoundTripper
}

func newFakeAzure(t *testing.T) *fakeAzure {
	t.Helper()
	vault := fakes.NewFakeKeyVaultClient()
	server := fakes.NewKeyVaultServer(vault, clientTenant, clientID, clientSecret)
	certificate, err := fakes.NewTestCertificate(fakes.EntraHost, "*."+fakes.KeyVaultDomain)
	if err != nil {
		t.Fatal(err)
	}
	listener := httptest.NewUnstartedServer(server.Handler())
	listener.TLS = &tls.Config{Certificates: []tls.Certificate{certificate.Certificate}, MinVersion: tls.VersionTLS12}
	listener.StartTLS()
	t.Cleanup(listener.Close)
	address := listener.Listener.Addr().String()
	return &fakeAzure{
		vault:  vault,
		server: server,
		base: &http.Transport{
			TLSClientConfig: &tls.Config{RootCAs: certificate.Pool(), MinVersion: tls.VersionTLS12},
			// Every host resolves to the fake.
			DialContext: func(ctx context.Context, network, _ string) (net.Conn, error) {
				return (&net.Dialer{}).DialContext(ctx, network, address)
			},
		},
	}
}

// vault reads the fake through NewClient's own client, signing in with secret.
func (a *fakeAzure) client(t *testing.T, secret string) *Vault {
	t.Helper()
	credential, err := ReadCredential(fmt.Appendf(nil,
		`{"kvSetting":{"SecretUri":"https://ttd.%s/","ClientId":"%s","ClientSecret":"%s","TenantId":"%s"}}`,
		fakes.KeyVaultDomain, clientID, secret, clientTenant,
	))
	if err != nil {
		t.Fatal(err)
	}
	client, err := newClient(credential, a.base)
	if err != nil {
		t.Fatal(err)
	}
	return NewVault(client)
}

// The Azure SDK's clients sign in, take Key Vault's challenge, list every page and read the values the app gets, and
// only those.
func TestClient_ReadsTheVault(t *testing.T) {
	azure := newFakeAzure(t)
	for i := range 30 {
		azure.vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), fmt.Sprintf("value-%02d", i))
	}
	azure.vault.SetSecret("Shared", "shared")
	azure.vault.SetSecret("Other", "other")
	azure.vault.PutSecret(fakes.FakeSecret{Name: "Disabled", Value: "disabled", Disabled: true})
	vault := azure.client(t, clientSecret)

	listing, err := vault.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	file, err := listing.File(t.Context(), app.MustParseName("myapp"), &app.Secrets{Names: []string{"Shared"}})
	if err != nil {
		t.Fatal(err)
	}

	if len(listing.Names()) != 32 {
		t.Errorf("listed %d secrets, want 32 enabled ones over two pages", len(listing.Names()))
	}
	content := string(file.Content())
	for _, want := range []string{`"Key00":"value-00"`, `"Key29":"value-29"`, `"Shared":"shared"`} {
		if !strings.Contains(content, want) {
			t.Errorf("the file has no %s: %d bytes", want, len(content))
		}
	}
	if strings.Contains(content, "other") || azure.vault.Gets("Other") != 0 || azure.vault.Gets("Disabled") != 0 {
		t.Error("the vault gave a value the app does not read")
	}
	if azure.server.TokenRequests() != 1 {
		t.Errorf("asked for %d tokens, want 1", azure.server.TokenRequests())
	}
}

// A value is read again only when Key Vault says the secret was updated, by its updated time in seconds.
func TestClient_ReadsAValueAgainWhenItIsUpdated(t *testing.T) {
	azure := newFakeAzure(t)
	azure.vault.SetSecret("myapp--ApiKey", "first")
	azure.vault.SetSecret("myapp--Other", "other")
	vault := azure.client(t, clientSecret)
	assertClientFile(t, vault, `{"ApiKey":"first","Other":"other"}`)

	azure.vault.SetSecret("myapp--ApiKey", "second")
	assertClientFile(t, vault, `{"ApiKey":"second","Other":"other"}`)

	if azure.vault.Gets("myapp--Other") != 1 || azure.vault.Gets("myapp--ApiKey") != 2 {
		t.Errorf("read Other %d and ApiKey %d times, want 1 and 2",
			azure.vault.Gets("myapp--Other"), azure.vault.Gets("myapp--ApiKey"))
	}
}

// What Key Vault answers when a secret changes between the listing and reading it: SecretNotFound leaves it out, and
// the refusal of a secret disabled since fails the apps that read it.
func TestClient_SecretsThatChangeAfterTheListing(t *testing.T) {
	azure := newFakeAzure(t)
	azure.vault.SetSecret("myapp--Kept", "kept")
	azure.vault.SetSecret("myapp--Deleted", "deleted")
	azure.vault.SetSecret("otherapp--Disabled", "disabled")
	vault := azure.client(t, clientSecret)
	listing, err := vault.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	azure.vault.DeleteSecret("myapp--Deleted")
	azure.vault.PutSecret(fakes.FakeSecret{Name: "otherapp--Disabled", Value: "disabled", Disabled: true})

	file, err := listing.File(t.Context(), app.MustParseName("myapp"), nil)
	if err != nil || string(file.Content()) != `{"Kept":"kept"}` {
		t.Errorf("file = %s, error %v, want only Kept", file.Content(), err)
	}
	_, err = listing.File(t.Context(), app.MustParseName("otherapp"), nil)
	if !errors.Is(err, ErrSecretUnreadable) || !errors.Is(err, ErrVaultRefused) {
		t.Errorf("error = %v, want %v and %v", err, ErrSecretUnreadable, ErrVaultRefused)
	}
}

// Each way the vault or the sign-in fails gives its own error, which never carries an answer or the client secret.
// An answer without the listing's secrets, such as an empty body from something between the operator and the vault,
// is a vault that did not answer, not an empty vault. Taken as an empty vault, it would empty every app's file.
func TestClient_RefusesAPageWithoutItsSecrets(t *testing.T) {
	for _, page := range []int{0, 1} {
		t.Run(fmt.Sprintf("page %d", page), func(t *testing.T) {
			azure := newFakeAzure(t)
			for i := range 30 {
				azure.vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), "value")
			}
			azure.vault.SetEmptyPage(page)

			_, err := azure.client(t, clientSecret).List(t.Context())

			if !errors.Is(err, ErrVaultUnreachable) {
				t.Errorf("error = %v, want %v", err, ErrVaultUnreachable)
			}
		})
	}
}

// An empty vault is a listing with no secrets, and an app gets an empty file.
func TestClient_ListsAnEmptyVault(t *testing.T) {
	assertClientFile(t, newFakeAzure(t).client(t, clientSecret), `{}`)
}

func TestClient_Failures(t *testing.T) {
	for _, tt := range []struct {
		want   error
		fail   func(*fakes.FakeKeyVaultClient)
		name   string
		secret string
	}{
		{name: "wrong client secret", secret: "wrong-" + clientSecret, want: ErrCredentialInvalid},
		{
			name:   "listing refused",
			secret: clientSecret,
			fail:   func(v *fakes.FakeKeyVaultClient) { v.SetListError(0, fakes.ForbiddenError()) },
			want:   ErrVaultRefused,
		},
		{
			name:   "second page throttled",
			secret: clientSecret,
			fail:   func(v *fakes.FakeKeyVaultClient) { v.SetListError(1, fakes.ThrottledError()) },
			want:   ErrVaultThrottled,
		},
	} {
		t.Run(tt.name, func(t *testing.T) {
			azure := newFakeAzure(t)
			for i := range 30 {
				azure.vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), "value")
			}
			if tt.fail != nil {
				tt.fail(azure.vault)
			}

			_, err := azure.client(t, tt.secret).List(t.Context())

			if !errors.Is(err, tt.want) {
				t.Errorf("error = %v, want %v", err, tt.want)
			}
			if err != nil && (strings.Contains(err.Error(), clientSecret) || strings.Contains(err.Error(), "AADSTS")) {
				t.Errorf("error %q carries the sign-in's answer or the client secret", err)
			}
		})
	}
}

func assertClientFile(t *testing.T, vault *Vault, want string) {
	t.Helper()
	listing, err := vault.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	file, err := listing.File(t.Context(), app.MustParseName("myapp"), nil)
	if err != nil {
		t.Fatal(err)
	}
	if string(file.Content()) != want {
		t.Errorf("file = %s, want %s", file.Content(), want)
	}
}
