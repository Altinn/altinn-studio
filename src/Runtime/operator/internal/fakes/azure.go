package fakes

import (
	"context"
	"crypto/tls"
	"net"
	"net/http"
	"net/http/httptest"
	"testing"
)

// Azure is Entra ID and Key Vault for a test, answered by a KeyVaultServer over TLS. Transport reaches it for every
// host and trusts its certificate, so the Azure SDK's own clients run against it.
type Azure struct {
	Vault     *FakeKeyVaultClient
	Server    *KeyVaultServer
	Transport http.RoundTripper
}

// NewAzure serves a new fake vault to the service principal clientID in tenantID, which signs in with clientSecret.
func NewAzure(tb testing.TB, tenantID, clientID, clientSecret string) *Azure {
	tb.Helper()
	vault := NewFakeKeyVaultClient()
	server := NewKeyVaultServer(vault, tenantID, clientID, clientSecret)
	certificate, err := NewTestCertificate(EntraHost, "*."+KeyVaultDomain)
	if err != nil {
		tb.Fatal(err)
	}
	listener := httptest.NewUnstartedServer(server.Handler())
	listener.TLS = &tls.Config{Certificates: []tls.Certificate{certificate.Certificate}, MinVersion: tls.VersionTLS12}
	listener.StartTLS()
	tb.Cleanup(listener.Close)
	address := listener.Listener.Addr().String()
	return &Azure{
		Vault:  vault,
		Server: server,
		Transport: &http.Transport{
			TLSClientConfig: &tls.Config{RootCAs: certificate.Pool(), MinVersion: tls.VersionTLS12},
			DialContext: func(ctx context.Context, network, _ string) (net.Conn, error) {
				return (&net.Dialer{}).DialContext(ctx, network, address)
			},
		},
	}
}
