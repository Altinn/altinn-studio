package fakes

import (
	"net/http"
	"net/http/httptest"
	"testing"
)

// The fake answers a page token as Key Vault does: a page it gave, or BadParameter, never a panic.
func TestKeyVaultServer_RefusesAPageTokenItDidNotGive(t *testing.T) {
	server := NewKeyVaultServer(NewFakeKeyVaultClient(), "tenant", "client", "secret")
	server.tokens["token"] = struct{}{}
	for token, want := range map[string]int{"0": http.StatusOK, "-1": http.StatusBadRequest, "x": http.StatusBadRequest} {
		request := httptest.NewRequestWithContext(t.Context(), http.MethodGet,
			"https://ttd."+KeyVaultDomain+"/secrets?$skiptoken="+token, nil)
		request.Header.Set("Authorization", "Bearer token")
		response := httptest.NewRecorder()

		server.Handler().ServeHTTP(response, request)

		if response.Code != want {
			t.Errorf("$skiptoken=%s: status %d, want %d", token, response.Code, want)
		}
	}
}
