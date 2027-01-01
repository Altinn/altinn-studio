package accesstoken

import (
	"crypto"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha256"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"sync"
	"time"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/serviceowner"
)

// Header is the request header the platform's APIs read the token from.
const Header = "PlatformAccessToken"

const (
	// audience is the audience Altinn.Common.AccessTokenClient sets. The platform does not check it.
	audience = "platform.altinn.no"
	// lifetime and notBeforeAdjustment are Altinn.Common.AccessTokenClient's defaults.
	lifetime            = 5 * time.Minute
	notBeforeAdjustment = -5 * time.Second
	// renewAfter is when a token is replaced, well before it expires, so that one that is sent just
	// before then still has minutes left when the platform validates it.
	renewAfter = lifetime / 2
)

// ErrNoCredentials means the issuer has no credentials to sign with yet.
var ErrNoCredentials = errors.New("no credentials to sign platform access tokens with")

// Issuer issues tokens for one service owner and reuses each until it is due for renewal.
type Issuer struct {
	now         func() time.Time
	credentials *Credentials
	// tokens holds the token for each app, by the app's name. The proxy only forwards requests from apps it
	// has identified, and a runtime cluster runs a bounded number of apps, so it never grows without limit.
	tokens map[string]issuedToken
	issuer string
	mu     sync.Mutex
}

type issuedToken struct {
	value string
	// renewAt is when the token is due for renewal, in Unix seconds: wall clock time, like the token's exp. A
	// time.Time from time.Now would carry a monotonic clock reading, which Before compares instead, and the
	// monotonic clock stops while the machine sleeps, so a token would be reused after its exp.
	renewAt int64
}

// NewIssuer returns an issuer of tokens for the service owner serviceOwner, such as ttd. It has no
// credentials until SetCredentials is called.
func NewIssuer(serviceOwner serviceowner.Code) *Issuer {
	return &Issuer{issuer: serviceOwner.String(), now: time.Now, tokens: map[string]issuedToken{}}
}

// SetCredentials makes the issuer sign with credentials from now on, and reports whether it does. The
// platform rejects a token whose certificate is outside its validity, so while credentials are not valid,
// because they are not valid yet or have expired, the issuer keeps the ones it has if those are.
func (i *Issuer) SetCredentials(credentials *Credentials) bool {
	i.mu.Lock()
	defer i.mu.Unlock()
	if i.credentials != nil && i.credentials.keyID == credentials.keyID {
		return true
	}
	now := i.now()
	if i.credentials != nil && i.credentials.validAt(now) && !credentials.validAt(now) {
		return false
	}
	i.credentials = credentials
	clear(i.tokens)
	return true
}

// NotAfter is when the certificate the issuer signs with expires, if it has one.
func (i *Issuer) NotAfter() (time.Time, bool) {
	i.mu.Lock()
	defer i.mu.Unlock()
	if i.credentials == nil {
		return time.Time{}, false
	}
	return i.credentials.notAfter, true
}

// Ready reports whether the issuer has credentials.
func (i *Issuer) Ready() bool {
	i.mu.Lock()
	defer i.mu.Unlock()
	return i.credentials != nil
}

// Valid reports whether the issuer has credentials whose certificate is valid now, so that the platform
// accepts the tokens it signs.
func (i *Issuer) Valid() bool {
	i.mu.Lock()
	defer i.mu.Unlock()
	if i.credentials == nil {
		return false
	}
	return i.credentials.validAt(i.now())
}

// Token returns a valid token that names the app name, such as my-app, in urn:altinn:app, as the app libraries'
// own tokens do. The zero Name leaves the claim out.
func (i *Issuer) Token(name app.Name) (string, error) {
	appName := name.String()
	i.mu.Lock()
	defer i.mu.Unlock()
	if i.credentials == nil {
		return "", ErrNoCredentials
	}
	now := i.now()
	if token, ok := i.tokens[appName]; ok && now.Unix() < token.renewAt {
		return token.value, nil
	}
	token, err := i.sign(now, appName)
	if err != nil {
		return "", err
	}
	i.tokens[appName] = issuedToken{value: token, renewAt: now.Add(renewAfter).Unix()}
	return token, nil
}

type header struct {
	Algorithm  string `json:"alg"`
	KeyID      string `json:"kid"`
	Type       string `json:"typ"`
	Thumbprint string `json:"x5t"`
}

// claims are those Altinn.Common.AccessTokenClient sets.
type claims struct {
	App       string `json:"urn:altinn:app,omitempty"`
	Issuer    string `json:"iss"`
	Audience  string `json:"aud"`
	NotBefore int64  `json:"nbf"`
	Expires   int64  `json:"exp"`
	IssuedAt  int64  `json:"iat"`
}

func (i *Issuer) sign(now time.Time, appName string) (string, error) {
	encodedHeader, err := encodeSegment(header{
		Algorithm:  "RS256",
		KeyID:      i.credentials.keyID,
		Type:       "JWT",
		Thumbprint: i.credentials.thumbprint,
	})
	if err != nil {
		return "", err
	}
	encodedClaims, err := encodeSegment(claims{
		App:       appName,
		Issuer:    i.issuer,
		Audience:  audience,
		NotBefore: now.Add(notBeforeAdjustment).Unix(),
		Expires:   now.Add(lifetime).Unix(),
		IssuedAt:  now.Unix(),
	})
	if err != nil {
		return "", err
	}
	signingInput := encodedHeader + "." + encodedClaims
	digest := sha256.Sum256([]byte(signingInput))
	signature, err := rsa.SignPKCS1v15(rand.Reader, i.credentials.key, crypto.SHA256, digest[:])
	if err != nil {
		return "", fmt.Errorf("sign platform access token: %w", err)
	}
	return signingInput + "." + base64.RawURLEncoding.EncodeToString(signature), nil
}

func encodeSegment(value any) (string, error) {
	segment, err := json.Marshal(value)
	if err != nil {
		return "", fmt.Errorf("encode platform access token: %w", err)
	}
	return base64.RawURLEncoding.EncodeToString(segment), nil
}
