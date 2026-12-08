package proxy

import (
	"strings"

	"altinn.studio/platform-proxy/internal/accesstoken"
)

const (
	// SubscriptionKeyHeader is APIM's subscription key header, General.SubscriptionKeyHeaderName in the app
	// libraries.
	SubscriptionKeyHeader = "Ocp-Apim-Subscription-Key"
	// IntegrationPointTokenHeader is where the eFormidling gateway reads the app's platform access token,
	// General.EFormidlingAccessTokenHeaderName in the app libraries.
	IntegrationPointTokenHeader = "AltinnIntegrationPointToken"
)

// api is one of the platform's APIs, by the first segment of its path. Every request to it gets the proxy's
// platform access token, in place of any the app sent, so that any platform API can start requiring it without
// a change here (ADR #18309, A6.2). Requests get the app's subscription key, except to the APIs and paths that
// take none.
type api struct {
	// tokenHeader is the header the platform access token goes in.
	tokenHeader string
	// keyless are paths under the API whose requests get no subscription key, and lose any the app sent, since
	// the app libraries send none to them and APIM may reject a key for an API outside the key's product.
	keyless []string
	// subscriptionKey is whether requests to the API get the app's subscription key.
	subscriptionKey bool
}

// apis are the platform's APIs the app libraries call, by the first segment of their path: the paths of the
// PlatformSettings and EFormidlingClientSettings endpoints in runtime configuration. The proxy forwards
// nothing else.
var apis = map[string]api{
	"storage":        {tokenHeader: accesstoken.Header, subscriptionKey: true},
	"register":       {tokenHeader: accesstoken.Header, subscriptionKey: true},
	"profile":        {tokenHeader: accesstoken.Header, subscriptionKey: true},
	"authentication": {tokenHeader: accesstoken.Header, subscriptionKey: true},
	// Altinn.Common.PEP's decision requests.
	"authorization": {tokenHeader: accesstoken.Header, subscriptionKey: true},
	// Authorized parties get a key, and the app's delegations none.
	"accessmanagement": {
		tokenHeader:     accesstoken.Header,
		subscriptionKey: true,
		keyless:         []string{"/accessmanagement/api/v1/app/"},
	},
	"events":         {tokenHeader: accesstoken.Header, subscriptionKey: true},
	"notifications":  {tokenHeader: accesstoken.Header, subscriptionKey: false},
	"correspondence": {tokenHeader: accesstoken.Header, subscriptionKey: true},
	// The eFormidling gateway introspects the token in its own header, and needs the app's Bearer token too,
	// which the proxy passes on.
	"eformidling": {tokenHeader: IntegrationPointTokenHeader, subscriptionKey: true},
}

// otherRoute is the route of a request to a path outside the platform's APIs, which the proxy refuses.
const otherRoute = "/*"

// Route returns the route a request to path has on spans and metrics: which of the platform's APIs it is
// for, such as /storage/*. It never holds more of the path, which can hold a national identity number and
// has too many values for a metric.
func Route(path string) string {
	segment, _ := apiSegment(path)
	if segment == "" {
		return otherRoute
	}
	return "/" + segment + "/*"
}

// lookup returns the API a request to path is for, if it is one the proxy forwards to.
func lookup(path string) (api, bool) {
	segment, ok := apiSegment(path)
	if !ok {
		return api{}, false
	}
	return apis[segment], true
}

// apiSegment returns the first segment of path, if it names one of the platform's APIs, something follows it,
// and the path stays under it. An empty segment, as in /storage//x, stays under it.
func apiSegment(path string) (string, bool) {
	if !isPlain(path) {
		return "", false
	}
	segment, rest, found := strings.Cut(strings.TrimPrefix(path, "/"), "/")
	if _, known := apis[segment]; !known || !found || rest == "" {
		return "", false
	}
	return segment, true
}

// isPlain reports whether path, decoded, has nothing a server could resolve to another API's path, such as
// /storage/../profile/: no segment of dots only, no backslash, which some servers take for a slash, no %, which
// would be left from a path encoded twice, no ; for path parameters, and no control characters. The proxy checks
// the decoded path, so %2e%2e and %2f count too.
func isPlain(path string) bool {
	if !strings.HasPrefix(path, "/") || strings.ContainsAny(path, "\\%;") {
		return false
	}
	for _, c := range path {
		if c < 0x20 || c == 0x7f {
			return false
		}
	}
	for segment := range strings.SplitSeq(path, "/") {
		if segment != "" && strings.Trim(segment, ".") == "" {
			return false
		}
	}
	return true
}

// subscriptionKeyFor reports whether a request to path, for a, gets the app's subscription key.
func (a api) subscriptionKeyFor(path string) bool {
	if !a.subscriptionKey {
		return false
	}
	// The platform's routes ignore case.
	path = strings.ToLower(path)
	for _, prefix := range a.keyless {
		if strings.HasPrefix(path, prefix) {
			return false
		}
	}
	return true
}
