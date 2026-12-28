package config

import (
	"context"
	"net/http"
	"net/http/httptest"
	"sync/atomic"
	"testing"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
	"github.com/Azure/azure-sdk-for-go/sdk/azcore/policy"
	"github.com/Azure/azure-sdk-for-go/sdk/security/keyvault/azsecrets"
	. "github.com/onsi/gomega"
)

type staticTokenCredential struct{}

func (staticTokenCredential) GetToken(context.Context, policy.TokenRequestOptions) (azcore.AccessToken, error) {
	return azcore.AccessToken{Token: "token", ExpiresOn: time.Now().Add(time.Hour)}, nil
}

func TestKeyVaultClientRetriesHungAttempt(t *testing.T) {
	RegisterTestingT(t)

	var attempts atomic.Int32
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("Authorization") == "" {
			w.Header().Set("WWW-Authenticate",
				`Bearer authorization="https://login.microsoftonline.com/tenant", resource="https://vault.azure.net"`)
			w.WriteHeader(http.StatusUnauthorized)
			return
		}
		if attempts.Add(1) == 1 {
			// Never answer, like a request on a dead connection. Returns when the client gives up.
			<-r.Context().Done()
			return
		}
		w.Header().Set("Content-Type", "application/json")
		_, err := w.Write([]byte(`{"value":"secret-value","id":"https://` + r.Host + `/secrets/name/1"}`))
		Expect(err).NotTo(HaveOccurred())
	}))
	defer server.Close()

	options := keyVaultClientOptions(200 * time.Millisecond)
	options.Transport = server.Client()
	options.Retry.RetryDelay = time.Millisecond
	options.DisableChallengeResourceVerification = true
	client, err := azsecrets.NewClient(server.URL, staticTokenCredential{}, options)
	Expect(err).NotTo(HaveOccurred())

	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	resp, err := client.GetSecret(ctx, "name", "", nil)

	Expect(err).NotTo(HaveOccurred())
	Expect(*resp.Value).To(Equal("secret-value"))
	Expect(attempts.Load()).To(Equal(int32(2)))
}
