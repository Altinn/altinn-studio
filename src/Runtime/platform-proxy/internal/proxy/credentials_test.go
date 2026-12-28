package proxy

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"go.opentelemetry.io/otel/attribute"

	"altinn.studio/common/domain/app"
	"altinn.studio/platform-proxy/internal/accesstoken"
	"altinn.studio/platform-proxy/internal/identity"
	"altinn.studio/platform-proxy/internal/subscriptionkey"
	"altinn.studio/platform-proxy/internal/telemetry/attr"
)

func TestAddsTheAppsKeyAndATokenThatNamesIt(t *testing.T) {
	up := newUpstream(t)
	issuer := &fakeIssuer{token: signedToken}
	p := newProxy(t, up.URL, issuer)

	w := httptest.NewRecorder()
	p.ServeHTTP(w, newRequest(t, http.MethodGet, "/storage/api/v1/applications/ttd/app-a", nil))

	if w.Code != http.StatusCreated {
		t.Fatalf("status = %d, want %d", w.Code, http.StatusCreated)
	}
	if got := up.request.Header.Values(SubscriptionKeyHeader); strings.Join(got, "|") != keyA {
		t.Errorf("upstream got %s %q, want the app's key", SubscriptionKeyHeader, got)
	}
	if got := up.request.Header.Get(accesstoken.Header); got != signedToken {
		t.Errorf("upstream got %s %q, want the issued token", accesstoken.Header, got)
	}
	if strings.Join(issuer.apps, "|") != "app-a" {
		t.Errorf("tokens were issued for %q, want app-a", issuer.apps)
	}
	assertSpanAttribute(t, attr.App, "app-a")
	assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyAdded)
	assertSpanAttribute(t, attr.CallerOutcome, string(identity.Identified))
}

// A key the app sent, such as another app's, is replaced with the key of the app the proxy identified.
func TestReplacesAKeyTheAppSent(t *testing.T) {
	up := newUpstream(t)
	p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

	r := newRequest(t, http.MethodGet, "/register/api/v1/parties/1", nil)
	r.Header.Add(SubscriptionKeyHeader, "key-of-app-b")
	r.Header.Add(SubscriptionKeyHeader, "")
	r.Header["ocp-apim-subscription-key"] = []string{"key-of-app-b"}
	p.ServeHTTP(httptest.NewRecorder(), r)

	var got []string
	for name, values := range up.request.Header {
		if strings.EqualFold(name, SubscriptionKeyHeader) {
			got = append(got, values...)
		}
	}
	if strings.Join(got, "|") != keyA {
		t.Errorf("upstream got %s %q, want the app's key only", SubscriptionKeyHeader, got)
	}
	assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyReplaced)
}

func TestWithoutAKeySecret(t *testing.T) {
	t.Run("passes on the app's own key", func(t *testing.T) {
		up := newUpstream(t)
		p := newProxyWith(t, up.URL, &fakeIssuer{token: signedToken}, defaultCallers, fakeKeys{})

		r := newRequest(t, http.MethodGet, "/profile/api/v1/users/1", nil)
		r.Header.Set(SubscriptionKeyHeader, "v8-apps-own-key")
		p.ServeHTTP(httptest.NewRecorder(), r)

		if got := up.request.Header.Get(SubscriptionKeyHeader); got != "v8-apps-own-key" {
			t.Errorf("upstream got %s %q, want the app's own", SubscriptionKeyHeader, got)
		}
		assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyFromApp)
	})

	t.Run("refuses a request without a key", func(t *testing.T) {
		up := newUpstream(t)
		issuer := &fakeIssuer{token: signedToken}
		p := newProxyWith(t, up.URL, issuer, defaultCallers, fakeKeys{"ttd-other-app": "other-key"})

		w := httptest.NewRecorder()
		p.ServeHTTP(w, newRequest(t, http.MethodPost, "/storage/api/v1/instances", nil))

		assertProblem(t, w, http.StatusServiceUnavailable)
		if up.request != nil {
			t.Error("the request was forwarded without a key")
		}
		if issuer.calls != 0 {
			t.Error("a token was issued for a request the proxy refused")
		}
		assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyMissing)
	})

	t.Run("refuses a request from an app whose Secret holds no valid key", func(t *testing.T) {
		up := newUpstream(t)
		p := newProxyWith(t, up.URL, &fakeIssuer{token: signedToken}, defaultCallers, fakeKeys{"ttd-app-a": ""})

		r := newRequest(t, http.MethodGet, "/profile/api/v1/users/1", nil)
		r.Header.Set(SubscriptionKeyHeader, "another-subscriptions-key")
		w := httptest.NewRecorder()
		p.ServeHTTP(w, r)

		assertProblem(t, w, http.StatusServiceUnavailable)
		if up.request != nil {
			t.Error("the request was forwarded with the key the app sent")
		}
		assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyInvalid)
	})
}

// Every API's requests get a token, in the header it reads, and the app's key unless the API or path takes
// none.
func TestCredentialsPerAPI(t *testing.T) {
	tests := []struct {
		path        string
		tokenHeader string
		wantKey     bool
	}{
		{"/storage/api/v1/instances", accesstoken.Header, true},
		{"/register/api/v1/parties/lookup", accesstoken.Header, true},
		{"/profile/api/v1/users/1", accesstoken.Header, true},
		{"/authentication/api/v1/exchange/maskinporten", accesstoken.Header, true},
		{"/authorization/api/v1/decision", accesstoken.Header, true},
		{"/accessmanagement/api/v1/enduser/authorizedparties", accesstoken.Header, true},
		{"/accessmanagement/api/v1/app/delegations/resource/x/instance/y", accesstoken.Header, false},
		{"/accessmanagement/api/v1/App/delegationrevoke/resource/x", accesstoken.Header, false},
		{"/events/api/v1/app", accesstoken.Header, true},
		{"/notifications/api/v1/orders/email", accesstoken.Header, false},
		{"/correspondence/api/v1/correspondence", accesstoken.Header, true},
		{"/eformidling/api/messages/out", IntegrationPointTokenHeader, true},
	}
	for _, tt := range tests {
		t.Run(tt.path, func(t *testing.T) {
			up := newUpstream(t)
			p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

			r := newRequest(t, http.MethodPost, tt.path, nil)
			r.Header.Set("Authorization", "Bearer service-owner-token")
			p.ServeHTTP(httptest.NewRecorder(), r)

			if up.request == nil {
				t.Fatal("the request was not forwarded")
			}
			if got := up.request.Header.Get(SubscriptionKeyHeader); (got == keyA) != tt.wantKey ||
				(!tt.wantKey && got != "") {
				t.Errorf("upstream got %s %q, want a key: %v", SubscriptionKeyHeader, got, tt.wantKey)
			}
			for _, header := range []string{accesstoken.Header, IntegrationPointTokenHeader} {
				want := ""
				if header == tt.tokenHeader {
					want = signedToken
				}
				if got := up.request.Header.Get(header); got != want {
					t.Errorf("upstream got %s %q, want %q", header, got, want)
				}
			}
			if got := up.request.Header.Get("Authorization"); got != "Bearer service-owner-token" {
				t.Errorf("upstream got Authorization %q, want the app's", got)
			}
		})
	}
}

func TestRemovesAKeyForAnAPIThatTakesNone(t *testing.T) {
	up := newUpstream(t)
	p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

	r := newRequest(t, http.MethodPost, "/notifications/api/v1/orders/sms", nil)
	r.Header.Set(SubscriptionKeyHeader, "apps-key")
	r.Header["ocp-apim-subscription-key"] = []string{"apps-key"}
	p.ServeHTTP(httptest.NewRecorder(), r)

	for name := range up.request.Header {
		if strings.EqualFold(name, SubscriptionKeyHeader) {
			t.Errorf("upstream got %s %q, want none", name, up.request.Header.Values(name))
		}
	}
	assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyNotUsed)
}

// Whatever token headers the app sent, exactly one leaves the proxy: the API's, with the proxy's token for the
// app it identified.
func TestSendsOnlyItsOwnTokenInTheAPIsHeader(t *testing.T) {
	tests := map[string]string{
		"/eformidling/api/messages/out": IntegrationPointTokenHeader,
		"/storage/api/v1/instances":     accesstoken.Header,
	}
	for path, want := range tests {
		t.Run(path, func(t *testing.T) {
			up := newUpstream(t)
			p := newProxy(t, up.URL, appIssuer{})

			r := newRequest(t, http.MethodPost, path, nil)
			r.Header[IntegrationPointTokenHeader] = []string{"token-for-app-b"}
			r.Header.Set(accesstoken.Header, "token-for-app-b")
			p.ServeHTTP(httptest.NewRecorder(), r)

			for _, header := range []string{accesstoken.Header, IntegrationPointTokenHeader} {
				var got []string
				for name, values := range up.request.Header {
					if strings.EqualFold(name, header) {
						got = append(got, values...)
					}
				}
				wantValues := ""
				if header == want {
					wantValues = "token-for-app-a"
				}
				if strings.Join(got, "|") != wantValues {
					t.Errorf("upstream got %s %q, want %q", header, got, wantValues)
				}
			}
		})
	}
}

// A request the proxy cannot attribute to one app gets nobody's key and no token.
func TestRefusesCallersItCannotIdentify(t *testing.T) {
	outcomes := []identity.Outcome{
		identity.NoIdentity,
		identity.OtherNamespace,
		identity.UnknownServiceAccount,
		identity.NotAnApp,
	}
	for _, outcome := range outcomes {
		t.Run(string(outcome), func(t *testing.T) {
			up := newUpstream(t)
			issuer := &fakeIssuer{token: signedToken}
			callers := fakeCallers{appA: {Outcome: outcome, ServiceAccount: "ttd-app-a-deployment"}}
			p := newProxyWith(t, up.URL, issuer, callers, defaultKeys)

			r := newRequest(t, http.MethodGet, "/storage/api/v1/applications", nil)
			r.Header.Set(SubscriptionKeyHeader, "a-key")
			w := httptest.NewRecorder()
			p.ServeHTTP(w, r)

			assertProblem(t, w, http.StatusForbidden)
			if up.request != nil {
				t.Error("the request was forwarded")
			}
			if issuer.calls != 0 {
				t.Error("a token was issued")
			}
			assertSpanAttribute(t, attr.CallerOutcome, string(outcome))
		})
	}
}

func TestRefusesPathsOutsideThePlatformsAPIs(t *testing.T) {
	paths := []string{
		"/",
		"/health/ready",
		"/storage",
		"/storage/../profile/api/v1/users/1",
		"/storage/%2e%2e/profile/api/v1/users/1",
		"/storage%2F..%2Fprofile/api/v1/users/1",
		"/storage/api\\..\\..\\profile",
		"/dialogporten/api/v1/dialogs",
		"/storage/%252e%252e/profile/api/v1/users/1",
		"/storage/api/v1/x;jsessionid=1/../../profile",
		"/storage/.../profile",
		"/storage/api/v1/%00",
	}
	for _, path := range paths {
		t.Run(path, func(t *testing.T) {
			up := newUpstream(t)
			p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

			w := httptest.NewRecorder()
			p.ServeHTTP(w, newRequest(t, http.MethodGet, path, nil))

			assertProblem(t, w, http.StatusNotFound)
			if up.request != nil {
				t.Errorf("the request was forwarded to %s", up.request.URL.Path)
			}
		})
	}
}

func TestForwardsAPathWithAnEmptySegmentAsItIs(t *testing.T) {
	up := newUpstream(t)
	p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

	p.ServeHTTP(httptest.NewRecorder(), newRequest(t, http.MethodGet, "/storage//api/v1/x", nil))

	if up.request == nil || up.request.URL.Path != "/storage//api/v1/x" {
		t.Errorf("upstream got %v, want the path unchanged", up.request)
	}
}

func TestDoesNotForwardLinkerdHeaders(t *testing.T) {
	up := newUpstream(t)
	p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})

	r := newRequest(t, http.MethodGet, "/storage/api/v1/applications", nil)
	r.Header.Set("L5d-Dst-Canonical", "platform-proxy.runtime-platform-proxy.svc.cluster.local:80")
	p.ServeHTTP(httptest.NewRecorder(), r)

	for name := range up.request.Header {
		if strings.HasPrefix(strings.ToLower(name), "l5d-") {
			t.Errorf("upstream got %s", name)
		}
	}
}

func TestRejectsKeyAsHopByHopHeader(t *testing.T) {
	up := newUpstream(t)
	p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})
	r := newRequest(t, http.MethodGet, "/storage/api/v1/applications", nil)
	r.Header.Set("Connection", "Ocp-Apim-Subscription-Key")
	w := httptest.NewRecorder()

	p.ServeHTTP(w, r)

	assertProblem(t, w, http.StatusBadRequest)
	if up.request != nil {
		t.Error("the request was forwarded")
	}
}

// assertSpanAttribute checks the last span the proxy ended.
func assertSpanAttribute(t *testing.T, key, want string) {
	t.Helper()
	ended := spans.Ended()
	if len(ended) == 0 {
		t.Fatal("no span ended")
	}
	for _, kv := range ended[len(ended)-1].Attributes() {
		if kv.Key == attribute.Key(key) {
			if kv.Value.AsString() != want {
				t.Errorf("span attribute %s = %q, want %q", key, kv.Value.AsString(), want)
			}
			return
		}
	}
	t.Errorf("the span has no %s", key)
}

func TestRefusesMoreThanOneClientID(t *testing.T) {
	up := newUpstream(t)
	issuer := &fakeIssuer{token: signedToken}
	p := newProxy(t, up.URL, issuer)

	r := newRequest(t, http.MethodGet, "/storage/api/v1/applications", nil)
	r.Header.Add(identity.ClientIDHeader, appA)
	w := httptest.NewRecorder()
	p.ServeHTTP(w, r)

	assertProblem(t, w, http.StatusForbidden)
	if up.request != nil || issuer.calls != 0 {
		t.Error("a request with two identities was forwarded")
	}
}

func TestRefusesUpgrades(t *testing.T) {
	for name, headers := range map[string]map[string]string{
		"Upgrade":            {"Upgrade": "websocket", "Connection": "Upgrade"},
		"Connection upgrade": {"Connection": "keep-alive, upgrade"},
	} {
		t.Run(name, func(t *testing.T) {
			up := newUpstream(t)
			p := newProxy(t, up.URL, &fakeIssuer{token: signedToken})
			r := newRequest(t, http.MethodGet, "/storage/api/v1/applications", nil)
			for header, value := range headers {
				r.Header.Set(header, value)
			}
			w := httptest.NewRecorder()
			p.ServeHTTP(w, r)

			assertProblem(t, w, http.StatusBadRequest)
			if up.request != nil {
				t.Error("the request was forwarded")
			}
		})
	}
}

// notLoadedKeys are keys the proxy hasn't listed yet.
type notLoadedKeys struct{}

func (notLoadedKeys) Key(app.ID) (string, error) { return "", subscriptionkey.ErrNotLoaded }

// Before the proxy has listed the key Secrets, it can't tell an app without a Secret from one whose Secret is
// broken, so it refuses rather than pass on a key the app sent.
func TestRefusesBeforeTheKeysAreLoaded(t *testing.T) {
	up := newUpstream(t)
	p := newProxyWith(t, up.URL, &fakeIssuer{token: signedToken}, defaultCallers, notLoadedKeys{})

	r := newRequest(t, http.MethodGet, "/profile/api/v1/users/1", nil)
	r.Header.Set(SubscriptionKeyHeader, "key-of-app-b")
	w := httptest.NewRecorder()
	p.ServeHTTP(w, r)

	assertProblem(t, w, http.StatusServiceUnavailable)
	if up.request != nil {
		t.Error("the request was forwarded")
	}
	assertSpanAttribute(t, attr.SubscriptionKey, attr.SubscriptionKeyNotLoaded)
}
