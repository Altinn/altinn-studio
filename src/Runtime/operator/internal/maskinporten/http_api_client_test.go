package maskinporten

import (
	"bytes"
	"context"
	"fmt"
	"io"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"testing"
	"time"

	"github.com/google/uuid"
	. "github.com/onsi/gomega"
	sdktrace "go.opentelemetry.io/otel/sdk/trace"
	"go.opentelemetry.io/otel/sdk/trace/tracetest"

	"altinn.studio/operator/internal/caching"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/operatorcontext"
	"altinn.studio/operator/internal/testutils"
)

//nolint:govet // fieldalignment is not worth churning test fixture literals.
type testApi struct {
	path         string
	statusCode   int
	responseBody string
}

func getMaskinportenApiFixture(
	g *WithT,
	generateApis func(cfg *config.Config) (apis []testApi),
) (*httptest.Server, *config.ConfigMonitor, *operatorcontext.Context) {
	ctx := context.Background()
	environment := operatorcontext.EnvironmentLocal
	configMonitor := config.GetConfigOrDie(ctx, environment, "")
	configValue := configMonitor.Get()
	opCtx := operatorcontext.DiscoverOrDie(ctx, environment, nil)

	// Create modified config that will be updated with the server URL
	modifiedConfigValue := *configValue

	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		// Use the modified config which has the test server URL
		apis := generateApis(&modifiedConfigValue)
		for _, api := range apis {
			if api.path != r.URL.Path {
				continue
			}

			w.WriteHeader(api.statusCode)
			if api.responseBody != "" {
				w.Header().Add("Content-Type", "application/json")
				_, err := w.Write([]byte(api.responseBody))
				g.Expect(err).NotTo(HaveOccurred())
			}
			return
		}

		w.WriteHeader(http.StatusNotFound)
	}))

	// Update the modified config with the test server URL
	modifiedConfigValue.MaskinportenApi.AuthorityUrl = server.URL
	testConfigMonitor := config.NewConfigMonitorForTesting(&modifiedConfigValue)

	return server, testConfigMonitor, opCtx
}

func okWellKnownHandler(g *WithT, cfg *config.Config) testApi {
	tokenEndpoint, err := url.JoinPath(cfg.MaskinportenApi.AuthorityUrl, "/token")
	g.Expect(err).NotTo(HaveOccurred())
	jwksEndpoint, err := url.JoinPath(cfg.MaskinportenApi.AuthorityUrl, "/jwk")
	g.Expect(err).NotTo(HaveOccurred())
	body := fmt.Sprintf(
		`{"issuer":"%s","token_endpoint":"%s","jwks_uri":"%s","token_endpoint_auth_methods_supported":["private_key_jwt"],"grant_types_supported":["urn:ietf:params:oauth:grant-type:jwt-bearer"],"token_endpoint_auth_signing_alg_values_supported":["RS256","RS384","RS512"],"authorization_details_types_supported":["urn:altinn:systemuser"]}`,
		cfg.MaskinportenApi.AuthorityUrl,
		tokenEndpoint,
		jwksEndpoint,
	)

	return testApi{"/.well-known/oauth-authorization-server", http.StatusOK, body}
}

func getMaskinportenApiWellKnownFixture(
	g *WithT,
	statusCode int,
) (*httptest.Server, *config.ConfigMonitor, *operatorcontext.Context) {
	return getMaskinportenApiFixture(
		g,
		func(cfg *config.Config) (apis []testApi) {
			if statusCode == http.StatusOK {
				return []testApi{okWellKnownHandler(g, cfg)}
			}
			return []testApi{{"/.well-known/oauth-authorization-server", statusCode, ""}}
		},
	)
}

func TestFixtureIsNotRemote(t *testing.T) {
	g := NewWithT(t)

	ctx := context.Background()
	environment := operatorcontext.EnvironmentLocal
	configBefore := config.GetConfigOrDie(ctx, environment, "")

	server, configAfter, _ := getMaskinportenApiWellKnownFixture(g, http.StatusOK)
	defer server.Close()

	g.Expect(configAfter.Get().MaskinportenApi.AuthorityUrl).
		NotTo(Equal(configBefore.Get().MaskinportenApi.AuthorityUrl))
	g.Expect(configAfter.Get().MaskinportenApi.AuthorityUrl).To(ContainSubstring("http://127.0.0.1"))
}

func TestWellKnownConfigOk(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	server, configMonitor, opCtx := getMaskinportenApiWellKnownFixture(g, http.StatusOK)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	cfg, err := apiClient.GetWellKnownConfiguration(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(cfg).NotTo(BeNil())
	tokenEndpoint, err := url.JoinPath(configMonitor.Get().MaskinportenApi.AuthorityUrl, "/token")
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(cfg.TokenEndpoint).To(Equal(tokenEndpoint))
}

func TestWellKnownConfigNotFound(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	server, configMonitor, opCtx := getMaskinportenApiWellKnownFixture(g, http.StatusNotFound)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	cfg, err := apiClient.GetWellKnownConfiguration(ctx)
	g.Expect(err).To(HaveOccurred())
	g.Expect(cfg).To(BeNil())
}

func TestWellKnownConfigCaches(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	server, configMonitor, opCtx := getMaskinportenApiWellKnownFixture(g, http.StatusOK)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	config1, err := apiClient.GetWellKnownConfiguration(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(config1).NotTo(BeNil())

	config2, err := apiClient.GetWellKnownConfiguration(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(config2).NotTo(BeNil())
	config3 := *config1
	g.Expect(config1).To(BeIdenticalTo(config2))     // Due to cache
	g.Expect(config1).ToNot(BeIdenticalTo(&config3)) // Copied above

	clock.Advance((5 + 1) * time.Minute) // Advance the clock past cache expiration

	config4, err := apiClient.GetWellKnownConfiguration(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(config4).NotTo(BeNil())
	g.Expect(config1).ToNot(BeIdenticalTo(config4)) // Due to cache expiration
}

func TestCreateGrant(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	server, configMonitor, opCtx := getMaskinportenApiWellKnownFixture(g, http.StatusOK)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	grant, err := apiClient.createGrant(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(grant).NotTo(BeNil())
}

func getMaskinportenApiAccessTokenFixture(
	g *WithT,
	statusCode int,
) (*httptest.Server, *config.ConfigMonitor, *operatorcontext.Context, string) {
	accessToken := uuid.NewString()

	server, configMonitor, opCtx := getMaskinportenApiFixture(
		g,
		func(cfg *config.Config) (apis []testApi) {
			var body string
			if statusCode == http.StatusOK {
				body = fmt.Sprintf(
					`{"access_token":"%s","token_type":"Bearer","expires_in":3600}`,
					accessToken,
				)
			}
			return []testApi{
				okWellKnownHandler(g, cfg),
				{"/token", statusCode, body},
			}
		},
	)

	return server, configMonitor, opCtx, accessToken
}

func TestFetchAccessToken(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	server, configMonitor, opCtx, accessToken := getMaskinportenApiAccessTokenFixture(g, http.StatusOK)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	token, err := apiClient.accessTokenFetcher(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(token.AccessToken).To(Equal(accessToken))
}

func TestFetchAccessTokenSendsTheAssertionInTheBody(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()

	var cfg *config.Config
	var query, contentType, grantType, assertion string
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/.well-known/oauth-authorization-server":
			_, err := w.Write([]byte(okWellKnownHandler(g, cfg).responseBody))
			g.Expect(err).NotTo(HaveOccurred())
		case "/token":
			query = r.URL.RawQuery
			contentType = r.Header.Get("Content-Type")
			grantType = r.PostFormValue("grant_type")
			assertion = r.PostFormValue("assertion")
			_, err := w.Write([]byte(`{"access_token":"token","token_type":"Bearer","expires_in":3600}`))
			g.Expect(err).NotTo(HaveOccurred())
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer server.Close()
	unused, configMonitor, opCtx := getMaskinportenApiFixture(g, func(*config.Config) []testApi { return nil })
	unused.Close()
	configValue := *configMonitor.Get()
	configValue.MaskinportenApi.AuthorityUrl = server.URL
	cfg = &configValue

	apiClient, err := NewHttpApiClient(config.NewConfigMonitorForTesting(cfg), opCtx, opclock.NewFakeClock())
	g.Expect(err).NotTo(HaveOccurred())
	_, err = apiClient.accessTokenFetcher(ctx)

	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(query).To(BeEmpty())
	g.Expect(contentType).To(Equal("application/x-www-form-urlencoded"))
	g.Expect(grantType).To(Equal("urn:ietf:params:oauth:grant-type:jwt-bearer"))
	_, err = crypto.ParseJWT(assertion)
	g.Expect(err).NotTo(HaveOccurred())
}

func TestFetchAccessTokenReal(t *testing.T) {
	t.Skip("Only used for adhoc integration testing")

	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	environment := operatorcontext.EnvironmentLocal
	configMonitor := config.GetConfigOrDie(ctx, environment, "")
	opCtx := operatorcontext.DiscoverOrDie(ctx, environment, nil)
	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	tokenResponse, err := apiClient.accessTokenFetcher(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(tokenResponse).NotTo(BeNil())
}

// func TestFetchClientsReal(t *testing.T) {
// 	t.Skip("Only used for adhoc integration testing")

// 	g := NewWithT(t)
// 	ctx := context.Background()
// 	clock := opclock.NewFakeClock()

// 	operatorContext := operatorcontext.DiscoverOrDie(ctx)
// 	operatorContext.OverrideEnvironment(operatorcontext.EnvironmentDev)
// 	cfg := config.GetConfigOrDie(
// 		operatorContext,
// 		config.ConfigSourceDefault,
// 		"",
// 	)
// 	client, err := newApiClient(&cfg.MaskinportenApi, operatorContext, clock)
// 	g.Expect(err).NotTo(HaveOccurred())

// 	clients, err := client.getAllClients(ctx)
// 	g.Expect(err).NotTo(HaveOccurred())
// 	g.Expect(clients).NotTo(BeNil())
// }

// func TestCreateClientReal(t *testing.T) {
// 	t.Skip("Only used for adhoc integration testing")

// 	g := NewWithT(t)
// 	ctx := context.Background()
// 	clock := opclock.NewFakeClock()

// 	operatorContext := operatorcontext.DiscoverOrDie(ctx)
// 	operatorContext.OverrideEnvironment(operatorcontext.EnvironmentDev)
// 	cfg := config.GetConfigOrDie(
// 		operatorContext,
// 		config.ConfigSourceDefault,
// 		"",
// 	)
// 	client, err := newApiClient(&cfg.MaskinportenApi, operatorContext, clock)
// 	g.Expect(err).NotTo(HaveOccurred())

// 	mpClient := &ClientInfo{
// 		Id:     "",
// 		AppId:  "app1",
// 		Scopes: []string{"altinn:serviceowner/instances.read"},
// 	}
// 	err = client.createClient(ctx, mpClient)
// 	g.Expect(err).NotTo(HaveOccurred())
// 	g.Expect(mpClient.Id).NotTo(BeEmpty())
// }

// func TestDeleteClientReal(t *testing.T) {
// 	t.Skip("Only used for adhoc integration testing")

// 	g := NewWithT(t)
// 	ctx := context.Background()
// 	clock := opclock.NewFakeClock()

// 	operatorContext := operatorcontext.DiscoverOrDie(ctx)
// 	operatorContext.OverrideEnvironment(operatorcontext.EnvironmentDev)
// 	cfg := config.GetConfigOrDie(
// 		operatorContext,
// 		config.ConfigSourceDefault,
// 		"",
// 	)
// 	client, err := NewHttpApiClient(&cfg.MaskinportenApi, operatorContext, clock)
// 	g.Expect(err).NotTo(HaveOccurred())

// 	clients, err := client.GetAllClients(ctx)
// 	g.Expect(err).NotTo(HaveOccurred())
// 	g.Expect(clients).NotTo(BeNil())

// 	for i := range clients {
// 		err = client.DeleteClient(ctx, clients[i].ClientId)
// 		g.Expect(err).NotTo(HaveOccurred())
// 	}
// }

func TestCreateReq(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	accessToken := uuid.NewString()
	apiClient := &HttpApiClient{
		// Setup mock for accessToken with a custom retriever function.
		// This Cached[tokenResponse] instance will return the mock token when Get is called.
		accessToken: caching.NewCachedAtom(time.Minute*5, clock, func(ctx context.Context) (*TokenResponse, error) {
			// Return a mock tokenResponse
			return &TokenResponse{AccessToken: accessToken}, nil
		}),
	}

	testUrl := "http://example.com/api/endpoint"

	req, err := apiClient.createReq(ctx, testUrl, "POST", nil)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(req).NotTo(BeNil())
	g.Expect(req.Method).To(Equal("POST"))
	g.Expect(req.URL.String()).To(Equal(testUrl))
	expectedHeader := "Bearer " + accessToken
	g.Expect(req.Header.Get("Authorization")).To(Equal(expectedHeader))
}

func getMaskinportenApiClientsFixture(
	g *WithT,
	serviceOwnerId string,
	environment string,
	clientsResponse string,
) (*httptest.Server, *config.ConfigMonitor, *operatorcontext.Context) {
	accessToken := uuid.NewString()

	server, configMonitor, _ := getMaskinportenApiFixture(
		g,
		func(cfg *config.Config) (apis []testApi) {
			return []testApi{
				okWellKnownHandler(g, cfg),
				{
					"/token",
					http.StatusOK,
					fmt.Sprintf(`{"access_token":"%s","token_type":"Bearer","expires_in":3600}`, accessToken),
				},
				{"/api/v1/altinn/admin/clients", http.StatusOK, clientsResponse},
			}
		},
	)

	// Create operator context with specified service owner
	opCtx := &operatorcontext.Context{
		ServiceOwner: operatorcontext.ServiceOwner{
			Id:    serviceOwnerId,
			OrgNo: "123456789",
		},
		Environment: environment,
		RunId:       uuid.NewString(),
	}

	// Update config with server URL for self-service
	modifiedConfig := *configMonitor.Get()
	modifiedConfig.MaskinportenApi.SelfServiceUrl = server.URL
	testConfigMonitor := config.NewConfigMonitorForTesting(&modifiedConfig)

	return server, testConfigMonitor, opCtx
}

func TestGetAllClients_IncludesMatchingClients(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[
		{"client_id": "client1", "client_name": "altinnstudiooperator-ttd-at22-app1"},
		{"client_id": "client2", "client_name": "altinnstudiooperator-ttd-at22-app2"}
	]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(clients).To(HaveLen(2))
	g.Expect(clients[0].ClientId).To(Equal("client1"))
	g.Expect(clients[1].ClientId).To(Equal("client2"))
}

func TestGetAllClients_SkipsSameServiceOwnerDifferentEnvironment(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[
		{"client_id": "client1", "client_name": "altinnstudiooperator-ttd-at22-app1"},
		{"client_id": "client2", "client_name": "altinnstudiooperator-ttd-at23-app2"},
		{"client_id": "client3", "client_name": "altinnstudiooperator-ttd-at24-app3"}
	]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(clients).To(HaveLen(1))
	g.Expect(clients[0].ClientId).To(Equal("client1"))
}

func TestGetAllClients_SkipsDifferentServiceOwner(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[
		{"client_id": "client1", "client_name": "altinnstudiooperator-ttd-at22-app1"},
		{"client_id": "client2", "client_name": "altinnstudiooperator-digdir-at22-app2"},
		{"client_id": "client3", "client_name": "altinnstudiooperator-someother-at22-app3"}
	]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(clients).To(HaveLen(1))
	g.Expect(clients[0].ClientId).To(Equal("client1"))
}

func TestGetAllClients_ErrorsOnEmptyClientId(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[{"client_id": "", "client_name": "altinnstudiooperator-ttd-at22-app1"}]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("empty ID"))
	g.Expect(clients).To(BeNil())
}

func TestGetAllClients_ErrorsOnNullClientName(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[{"client_id": "client1"}]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).To(HaveOccurred())
	g.Expect(err.Error()).To(ContainSubstring("has no name"))
	g.Expect(clients).To(BeNil())
}

func TestGetAllClients_DigdirSkipsSupplierClient(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	supplierClientId := "supplier-client-123"
	clientsResponse := fmt.Sprintf(`[
		{"client_id": "%s", "client_name": "altinnstudiooperator-digdir-prod-supplier"},
		{"client_id": "client1", "client_name": "altinnstudiooperator-digdir-prod-app1"}
	]`, supplierClientId)

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "digdir", "prod", clientsResponse)
	defer server.Close()

	// Set the supplier client ID in config
	modifiedConfig := *configMonitor.Get()
	modifiedConfig.MaskinportenApi.ClientId = supplierClientId
	testConfigMonitor := config.NewConfigMonitorForTesting(&modifiedConfig)

	apiClient, err := NewHttpApiClient(testConfigMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(clients).To(HaveLen(1))
	g.Expect(clients[0].ClientId).To(Equal("client1"))
}

func TestGetAllClients_MixedScenario(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()
	clock := opclock.NewFakeClock()

	clientsResponse := `[
		{"client_id": "match1", "client_name": "altinnstudiooperator-ttd-at22-app1"},
		{"client_id": "match2", "client_name": "altinnstudiooperator-ttd-at22-app2"},
		{"client_id": "sameowner-diffenv", "client_name": "altinnstudiooperator-ttd-at23-app3"},
		{"client_id": "diffowner1", "client_name": "altinnstudiooperator-digdir-at22-app4"},
		{"client_id": "diffowner2", "client_name": "altinnstudiooperator-nav-at22-app5"}
	]`

	server, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", clientsResponse)
	defer server.Close()

	apiClient, err := NewHttpApiClient(configMonitor, opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	clients, err := apiClient.GetAllClients(ctx)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(clients).To(HaveLen(2))
	g.Expect(clients[0].ClientId).To(Equal("match1"))
	g.Expect(clients[1].ClientId).To(Equal("match2"))
}

func TestRetryableHTTPDoKeepsRetryingAfterCancellation(t *testing.T) {
	g := NewWithT(t)
	ctx, cancel := context.WithCancel(t.Context())
	cancel()
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, "http://localhost:1", nil)
	g.Expect(err).NotTo(HaveOccurred())
	attempts := 0
	req.GetBody = func() (io.ReadCloser, error) {
		attempts++
		if attempts > 1 {
			return nil, io.ErrUnexpectedEOF // Stop after proving the cancelled request was retried.
		}
		return http.NoBody, nil
	}

	apiClient := &HttpApiClient{}
	resp, err := apiClient.retryableHTTPDo(req)
	if resp != nil {
		g.Expect(resp.Body.Close()).To(Succeed())
	}
	g.Expect(resp).To(BeNil())
	g.Expect(err).To(MatchError("retry Maskinporten request: unexpected EOF"))
	g.Expect(attempts).To(Equal(2))
	g.Expect(req.Context().Err()).To(MatchError(context.Canceled))
}

func TestRetryableHTTPDoPreservesBodyOnRetry(t *testing.T) {
	g := NewWithT(t)
	clock := opclock.NewFakeClock()

	expectedBody := `{"test":"data"}`
	attemptCount := 0
	var bodiesReceived []string

	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		attemptCount++
		body, err := io.ReadAll(r.Body)
		g.Expect(err).NotTo(HaveOccurred())
		bodiesReceived = append(bodiesReceived, string(body))

		if attemptCount == 1 {
			// First attempt: return 500 to trigger retry
			w.WriteHeader(http.StatusInternalServerError)
			return
		}
		// Second attempt: return success
		w.WriteHeader(http.StatusOK)
	}))
	defer server.Close()

	accessToken := uuid.NewString()
	apiClient := &HttpApiClient{
		client: http.Client{},
		accessToken: caching.NewCachedAtom(time.Minute*5, clock, func(ctx context.Context) (*TokenResponse, error) {
			return &TokenResponse{AccessToken: accessToken}, nil
		}),
	}

	ctx := context.Background()
	req, err := apiClient.createReq(ctx, server.URL, "POST", bytes.NewReader([]byte(expectedBody)))
	g.Expect(err).NotTo(HaveOccurred())
	req.Header.Set("Content-Type", "application/json")

	// Go's http.NewRequestWithContext automatically sets GetBody for bytes.Reader
	g.Expect(req.GetBody).NotTo(BeNil(), "bytes.NewReader should cause GetBody to be set by http.NewRequestWithContext")

	resp, err := apiClient.retryableHTTPDo(req)
	g.Expect(err).NotTo(HaveOccurred())
	g.Expect(resp.StatusCode).To(Equal(http.StatusOK))
	defer func() {
		err = resp.Body.Close()
		g.Expect(err).NotTo(HaveOccurred())
	}()

	// Should have 2 attempts
	g.Expect(attemptCount).To(Equal(2))
	// Both attempts should receive the full body
	g.Expect(bodiesReceived).To(HaveLen(2))
	g.Expect(bodiesReceived[0]).To(Equal(expectedBody), "First attempt should have body")
	g.Expect(bodiesReceived[1]).To(Equal(expectedBody), "Retry attempt should have body")
}

func TestCreateClientDoesNotRetry(t *testing.T) {
	g := NewWithT(t)
	ctx := context.Background()

	authority, configMonitor, opCtx := getMaskinportenApiClientsFixture(g, "ttd", "at22", "[]")
	defer authority.Close()

	attempts := 0
	selfService := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		attempts++
		w.WriteHeader(http.StatusInternalServerError)
	}))
	defer selfService.Close()

	cfg := *configMonitor.Get()
	cfg.MaskinportenApi.SelfServiceUrl = selfService.URL
	clock := opclock.NewFakeClock()
	apiClient, err := NewHttpApiClient(config.NewConfigMonitorForTesting(&cfg), opCtx, clock)
	g.Expect(err).NotTo(HaveOccurred())

	cryptoService := crypto.NewDefaultService(clock, testutils.NewDeterministicRand())
	jwks, err := cryptoService.CreateJwks(testCertSubj, clock.Now().Add(time.Hour))
	g.Expect(err).NotTo(HaveOccurred())
	publicJwks, err := jwks.ToPublic()
	g.Expect(err).NotTo(HaveOccurred())

	name := GetFullClientName(opCtx, "app1")
	_, err = apiClient.CreateClient(ctx, &AddClientRequest{ClientName: &name}, publicJwks)
	g.Expect(err).To(HaveOccurred())
	g.Expect(attempts).To(Equal(1), "a lost response must not lead to a second create")
}

func TestHandleErrorResponse(t *testing.T) {
	const npdBody = `{"status":400,"timestamp":"2026-12-02T00:01:01.850046396Z",` +
		`"correlation_id":"b0a119ddd8b44d9fa371ca8e01483487","errors":[{"errorMessage":` +
		`"Utløpstid på nøkkel må være mellom nå og 1826 dager inn i fremtiden","isFieldError":true,` +
		`"objectName":"Client","fieldIdentifier":"jwk.exp"}],"error":", Utløpstid på nøkkel må være ` +
		`mellom nå og 1826 dager inn i fremtiden","error_description":", Utløpstid på nøkkel må være ` +
		`mellom nå og 1826 dager inn i fremtiden"}`
	longDescription := strings.Repeat("x", 40000)
	cases := []struct {
		name          string
		path          string
		body          string
		want          string
		correlationId string
		status        int
	}{
		{
			name:   "field errors",
			status: http.StatusBadRequest,
			body:   npdBody,
			want: "unexpected HTTP response from Maskinporten API: POST /api/v1/altinn/admin/clients/c1/jwks: " +
				"HTTP 400: jwk.exp: Utløpstid på nøkkel må være mellom nå og 1826 dager inn i fremtiden",
			correlationId: "b0a119ddd8b44d9fa371ca8e01483487",
		},
		{
			name:   "token error with a trace ID",
			path:   "/token",
			status: http.StatusBadRequest,
			body: `{"error":"invalid_grant","error_description":"Invalid assertion. Client authentication failed. ` +
				`Invalid JWT claim aud. (trace_id: 5d5d5d5d5d5d5d5d5d5d5d5d5d5d5d5d)"}`,
			want: "unexpected HTTP response from Maskinporten API: POST /token: HTTP 400: " +
				"Invalid assertion. Client authentication failed. Invalid JWT claim aud.",
			correlationId: "5d5d5d5d5d5d5d5d5d5d5d5d5d5d5d5d",
		},
		{
			name:   "timestamp in another format",
			status: http.StatusBadRequest,
			body:   `{"timestamp":"yesterday","correlation_id":"c2","error_description":"Bad request"}`,
			want: "unexpected HTTP response from Maskinporten API: POST /api/v1/altinn/admin/clients/c1/jwks: " +
				"HTTP 400: Bad request",
			correlationId: "c2",
		},
		{
			name:   "field error without a message",
			status: http.StatusBadRequest,
			body:   `{"errors":[{"fieldIdentifier":"scopes"}],"error":"invalid_request"}`,
			want: "unexpected HTTP response from Maskinporten API: POST /api/v1/altinn/admin/clients/c1/jwks: " +
				"HTTP 400: invalid_request",
		},
		{
			name:   "long description",
			status: http.StatusBadRequest,
			body:   `{"error_description":"` + longDescription + `"}`,
			want: "unexpected HTTP response from Maskinporten API: POST /api/v1/altinn/admin/clients/c1/jwks: " +
				"HTTP 400: " + longDescription[:maxErrorDetailRunes] + "…",
		},
		{
			name:   "body that isn't the API's JSON",
			status: http.StatusBadGateway,
			body:   "<html><body>502 Bad Gateway</body></html>",
			want: "unexpected HTTP response from Maskinporten API: POST /api/v1/altinn/admin/clients/c1/jwks: " +
				"HTTP 502",
		},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			g := NewWithT(t)
			recorder := tracetest.NewSpanRecorder()
			ctx, span := sdktrace.NewTracerProvider(sdktrace.WithSpanProcessor(recorder)).
				Tracer("test").Start(context.Background(), "request")
			path := tc.path
			if path == "" {
				path = "/api/v1/altinn/admin/clients/c1/jwks"
			}
			req := httptest.NewRequestWithContext(ctx, http.MethodPost, path, nil)
			resp := &http.Response{StatusCode: tc.status, Body: io.NopCloser(strings.NewReader(tc.body))}

			err := (&HttpApiClient{}).handleErrorResponse(req, resp)
			span.End()

			g.Expect(err).To(MatchError(errUnexpectedAPIStatus))
			g.Expect(err.Error()).To(Equal(tc.want))
			var correlationId string
			for _, attr := range recorder.Ended()[0].Attributes() {
				if attr.Key == "altinn.operator.maskinporten.correlation_id" {
					correlationId = attr.Value.AsString()
				}
			}
			g.Expect(correlationId).To(Equal(tc.correlationId))
		})
	}
}
