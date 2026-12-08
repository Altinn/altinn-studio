package fakes

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"net/http"
	"net/url"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"
)

// The hosts a KeyVaultServer answers as. A client reaches it with these names resolved to the server.
const (
	EntraHost       = "login.microsoftonline.com"
	KeyVaultDomain  = "vault.azure.net"
	keyVaultVersion = "2025-07-01"
)

// KeyVaultServer answers as Microsoft Entra ID's token endpoint and Azure Key Vault's secrets API do, for the secrets
// of a FakeKeyVaultClient, so that tests run the Azure SDK's own clients against it. It signs in one service
// principal by its client secret, and the vault asks for a token from that principal's tenant.
type KeyVaultServer struct {
	vault         *FakeKeyVaultClient
	tokens        map[string]struct{}
	tenantID      string
	clientID      string
	clientSecret  string
	tokenRequests int
	mu            sync.Mutex
}

// NewKeyVaultServer serves the secrets of vault to the service principal clientID in tenantID, which signs in with
// clientSecret.
func NewKeyVaultServer(vault *FakeKeyVaultClient, tenantID, clientID, clientSecret string) *KeyVaultServer {
	return &KeyVaultServer{
		vault:        vault,
		tenantID:     tenantID,
		clientID:     clientID,
		clientSecret: clientSecret,
		tokens:       map[string]struct{}{},
	}
}

// TokenRequests returns how many tokens clients asked for.
func (s *KeyVaultServer) TokenRequests() int {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.tokenRequests
}

// Handler serves Entra ID's endpoints for EntraHost, and the vault's for any other host.
func (s *KeyVaultServer) Handler() http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if hostName(r.Host) == EntraHost {
			s.serveEntra(w, r)
			return
		}
		s.serveVault(w, r)
	})
}

// serveEntra answers the instance discovery, the tenant's OpenID configuration and the client credentials grant, which
// is what a confidential client asks for.
func (s *KeyVaultServer) serveEntra(w http.ResponseWriter, r *http.Request) {
	authority := "https://" + r.Host + "/" + s.tenantID
	switch {
	case r.Method == http.MethodGet && r.URL.Path == "/common/discovery/instance":
		writeJSON(w, http.StatusOK, map[string]any{
			"api-version":               "1.1",
			"tenant_discovery_endpoint": authority + "/v2.0/.well-known/openid-configuration",
			"metadata": []map[string]any{{
				"preferred_network": EntraHost,
				"preferred_cache":   "login.windows.net",
				"aliases":           []string{EntraHost, "login.windows.net", "login.microsoft.com", "sts.windows.net"},
			}},
		})
	case r.Method == http.MethodGet && r.URL.Path == "/"+s.tenantID+"/v2.0/.well-known/openid-configuration":
		writeJSON(w, http.StatusOK, map[string]any{
			"issuer":                 authority + "/v2.0",
			"authorization_endpoint": authority + "/oauth2/v2.0/authorize",
			"token_endpoint":         authority + "/oauth2/v2.0/token",
		})
	case r.Method == http.MethodPost && r.URL.Path == "/"+s.tenantID+"/oauth2/v2.0/token":
		s.serveToken(w, r)
	default:
		writeJSON(w, http.StatusBadRequest, map[string]any{
			"error":             "invalid_request",
			"error_description": "AADSTS900144: the fake does not answer " + r.Method + " " + r.URL.Path,
		})
	}
}

func (s *KeyVaultServer) serveToken(w http.ResponseWriter, r *http.Request) {
	s.mu.Lock()
	s.tokenRequests++
	s.mu.Unlock()
	if err := r.ParseForm(); err != nil || r.PostForm.Get("grant_type") != "client_credentials" {
		writeJSON(w, http.StatusBadRequest, map[string]any{
			"error": "unsupported_grant_type", "error_description": "AADSTS70003: only client_credentials",
		})
		return
	}
	if r.PostForm.Get("client_id") != s.clientID || r.PostForm.Get("client_secret") != s.clientSecret {
		writeJSON(w, http.StatusUnauthorized, map[string]any{
			"error":             "invalid_client",
			"error_description": "AADSTS7000215: Invalid client secret provided.",
			"error_codes":       []int{7000215},
		})
		return
	}
	token := randomHex()
	s.mu.Lock()
	s.tokens[token] = struct{}{}
	s.mu.Unlock()
	writeJSON(w, http.StatusOK, map[string]any{
		"token_type":     "Bearer",
		"expires_in":     3599,
		"ext_expires_in": 3599,
		"access_token":   token,
	})
}

// serveVault answers listing the secrets and getting one, after the bearer challenge every Key Vault request starts
// with.
func (s *KeyVaultServer) serveVault(w http.ResponseWriter, r *http.Request) {
	if !s.authorized(r) {
		resource := "https://" + KeyVaultDomain
		if _, parent, ok := strings.Cut(hostName(r.Host), "."); ok {
			resource = "https://" + parent
		}
		w.Header().Set("WWW-Authenticate", fmt.Sprintf(
			`Bearer authorization="https://%s/%s", resource="%s"`, EntraHost, s.tenantID, resource,
		))
		writeVaultError(w, http.StatusUnauthorized, "Unauthorized",
			"AKV10000: Request is missing a Bearer or PoP token.", "")
		return
	}
	parts := strings.Split(strings.Trim(r.URL.Path, "/"), "/")
	switch {
	case r.Method == http.MethodGet && len(parts) == 1 && parts[0] == "secrets":
		s.serveList(w, r)
	case r.Method == http.MethodGet && (len(parts) == 2 || len(parts) == 3) && parts[0] == "secrets":
		s.serveGet(w, r, parts[1])
	default:
		writeVaultError(w, http.StatusBadRequest, "BadParameter", "The fake does not answer "+r.URL.Path, "")
	}
}

func (s *KeyVaultServer) authorized(r *http.Request) bool {
	token, ok := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
	if !ok {
		return false
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	_, ok = s.tokens[token]
	return ok
}

func (s *KeyVaultServer) serveList(w http.ResponseWriter, r *http.Request) {
	page := 0
	if token := r.URL.Query().Get("$skiptoken"); token != "" {
		var err error
		if page, err = strconv.Atoi(token); err != nil || page < 0 {
			writeVaultError(w, http.StatusBadRequest, "BadParameter", "Invalid skip token.", "")
			return
		}
	}
	secrets, err := s.vault.page(page)
	if err != nil {
		writeFromError(w, err)
		return
	}
	s.vault.mu.RLock()
	empty := s.vault.emptyPages[page]
	s.vault.mu.RUnlock()
	if empty {
		w.WriteHeader(http.StatusOK)
		return
	}
	all := make([]map[string]any, 0, len(secrets))
	for _, secret := range secrets {
		all = append(all, secretItem(r.Host, secret))
	}
	start := min(page*listPageSize, len(all))
	end := min(start+listPageSize, len(all))
	body := map[string]any{"value": all[start:end], "nextLink": nil}
	if end < len(all) {
		next := url.Values{"api-version": {keyVaultVersion}, "$skiptoken": {strconv.Itoa(page + 1)}}
		body["nextLink"] = "https://" + r.Host + "/secrets?" + next.Encode()
	}
	writeJSON(w, http.StatusOK, body)
}

func (s *KeyVaultServer) serveGet(w http.ResponseWriter, r *http.Request, name string) {
	f := s.vault
	f.mu.Lock()
	secret, err := f.get(name)
	f.mu.Unlock()
	if err != nil {
		writeFromError(w, err)
		return
	}
	item := secretItem(r.Host, secret)
	version := strconv.FormatInt(secret.updated.Unix(), 16)
	item["id"] = "https://" + r.Host + "/secrets/" + secret.secret.Name + "/" + version
	item["value"] = secret.secret.Value
	writeJSON(w, http.StatusOK, item)
}

// secretItem is a secret as Key Vault lists it, with its times in Unix seconds.
func secretItem(host string, secret *fakeSecret) map[string]any {
	attributes := map[string]any{
		"enabled":         !secret.secret.Disabled,
		"created":         secret.updated.Unix(),
		"updated":         secret.updated.Unix(),
		"recoverableDays": 90,
		"recoveryLevel":   "Recoverable+Purgeable",
	}
	if secret.secret.Expires != nil {
		attributes["exp"] = secret.secret.Expires.Unix()
	}
	if secret.secret.NotBefore != nil {
		attributes["nbf"] = secret.secret.NotBefore.Unix()
	}
	item := map[string]any{
		"id":         "https://" + host + "/secrets/" + secret.secret.Name,
		"attributes": attributes,
		"tags":       map[string]any{},
	}
	if secret.secret.Managed {
		item["managed"] = true
		item["contentType"] = "application/x-pkcs12"
	}
	return item
}

// writeFromError answers with the status and code of a Key Vault error the fake vault gives, and with a refusal for a
// disabled secret or no answer from the vault, as Key Vault does.
func writeFromError(w http.ResponseWriter, err error) {
	responseError, ok := errors.AsType[*azcore.ResponseError](err)
	switch {
	case !ok:
		writeVaultError(w, http.StatusServiceUnavailable, "ServiceUnavailable", "The service is unavailable.", "")
	case responseError.StatusCode == http.StatusNotFound && responseError.ErrorCode == "SecretNotFound":
		writeVaultError(w, http.StatusNotFound, "SecretNotFound",
			"A secret with (name/id) was not found in this key vault.", "")
	case responseError == errSecretDisabled:
		writeVaultError(w, http.StatusForbidden, "Forbidden", "Operation get is not allowed on a disabled secret.",
			"SecretDisabled")
	case responseError.StatusCode == http.StatusTooManyRequests:
		// Key Vault sends Retry-After in seconds. The SDK also reads milliseconds, which keeps tests short.
		w.Header().Set("Retry-After-Ms", "10")
		writeVaultError(w, responseError.StatusCode, responseError.ErrorCode, "Rate limit exceeded.", "")
	default:
		writeVaultError(w, responseError.StatusCode, responseError.ErrorCode, "The fake vault refused the request.", "")
	}
}

func writeVaultError(w http.ResponseWriter, status int, code, message, inner string) {
	body := map[string]any{"code": code, "message": message}
	if inner != "" {
		body["innererror"] = map[string]any{"code": inner}
	}
	writeJSON(w, status, map[string]any{"error": body})
}

func writeJSON(w http.ResponseWriter, status int, body any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	if err := json.NewEncoder(w).Encode(body); err != nil {
		return
	}
}

func hostName(host string) string {
	if name, _, ok := strings.Cut(host, ":"); ok {
		return name
	}
	return host
}

func randomHex() string {
	data := make([]byte, 16)
	_, _ = rand.Read(data)
	return hex.EncodeToString(data) + strconv.FormatInt(time.Now().UnixNano(), 16)
}

// The service principal and vault of a local cluster, which the fakes' Key Vault answers for.
const (
	LocalKeyVaultTenantID     = "00000000-0000-0000-0000-00000000a001"
	LocalKeyVaultClientID     = "00000000-0000-0000-0000-00000000a002"
	LocalKeyVaultClientSecret = "local-client-secret"
	LocalKeyVaultURL          = "https://ttd." + KeyVaultDomain + "/"
)
