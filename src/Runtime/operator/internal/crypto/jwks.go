package crypto

import (
	"crypto/rsa"
	"crypto/x509"
	"encoding/json"
	"errors"
	"fmt"
	"time"

	"github.com/go-jose/go-jose/v4"

	opclock "altinn.studio/operator/internal/clock"
)

type Jwks struct {
	Keys []*Jwk `json:"keys"`
}

type Jwk struct {
	exp   *int64
	inner jose.JSONWebKey
}

func NewJwks(keys ...*Jwk) *Jwks {
	return &Jwks{Keys: keys}
}

func NewJwk(certificates []*x509.Certificate, key *rsa.PrivateKey, keyId string, use string, algorithm string) *Jwk {
	jwk := &Jwk{
		inner: jose.JSONWebKey{
			Certificates: certificates,
			Key:          key,
			KeyID:        keyId,
			Use:          use,
			Algorithm:    algorithm,
		},
	}

	if len(certificates) > 0 {
		expUnix := certificates[0].NotAfter.Unix()
		jwk.exp = &expUnix
	}

	return jwk
}

func (j *Jwk) MarshalJSON() ([]byte, error) {
	data, err := j.inner.MarshalJSON()
	if err != nil {
		return nil, fmt.Errorf("marshal inner JWK: %w", err)
	}

	if j.exp == nil {
		return data, nil
	}

	var m map[string]any
	if err := json.Unmarshal(data, &m); err != nil {
		return nil, fmt.Errorf("unmarshal JWK JSON: %w", err)
	}

	m["exp"] = *j.exp
	result, marshalErr := json.Marshal(m)
	if marshalErr != nil {
		return nil, fmt.Errorf("marshal JWK wrapper: %w", marshalErr)
	}
	return result, nil
}

// jwkExp reads Maskinporten's 'exp' field. It's decoded on its own: jose.JSONWebKey's UnmarshalJSON
// reads the whole object, so a struct embedding it never sees its sibling fields.
type jwkExp struct {
	Exp *int64 `json:"exp,omitempty"`
}

func (j *Jwk) UnmarshalJSON(b []byte) error {
	var inner jose.JSONWebKey
	if err := json.Unmarshal(b, &inner); err != nil {
		return fmt.Errorf("unmarshal JWK: %w", err)
	}
	var exp jwkExp
	if err := json.Unmarshal(b, &exp); err != nil {
		return fmt.Errorf("unmarshal JWK exp: %w", err)
	}

	j.inner = inner

	// `exp` was initially not added to JWK's, so this makes it backward compatible
	// with any clients that were created before we started adding it
	if exp.Exp == nil && len(inner.Certificates) > 0 {
		expUnix := inner.Certificates[0].NotAfter.Unix()
		j.exp = &expUnix
	} else {
		j.exp = exp.Exp
	}

	return nil
}

var _ json.Marshaler = (*Jwk)(nil)
var _ json.Unmarshaler = (*Jwk)(nil)

func (j *Jwk) KeyID() string {
	return j.inner.KeyID
}

func (j *Jwk) Algorithm() string {
	return j.inner.Algorithm
}

func (j *Jwk) IsPublic() bool {
	return j.inner.IsPublic()
}

func (j *Jwk) Public() *Jwk {
	if j.IsPublic() {
		return j
	}

	publicJwk := j.inner.Public()
	// We set certificates to nil here because Maskinporten doesn't want the 'x5c' field
	// which is marshaled from the Certificates field on the struct.
	publicJwk.Certificates = nil

	return &Jwk{
		inner: publicJwk,
		exp:   j.exp,
	}
}

// Expiry returns when the key expires, from its exp field. A key without one returns false.
func (j *Jwk) Expiry() (time.Time, bool) {
	if j.exp == nil {
		return time.Time{}, false
	}
	return time.Unix(*j.exp, 0), true
}

// ExpiredAt reports whether the key has expired at now.
func (j *Jwk) ExpiredAt(now time.Time) bool {
	exp, ok := j.Expiry()
	return ok && !exp.After(now)
}

func (j *Jwk) Certificates() []*x509.Certificate {
	if j == nil {
		return nil
	}

	return j.inner.Certificates
}

func (j *Jwk) NewJWT(
	audience []string,
	issuer string,
	scope string,
	expiry time.Time,
	clock opclock.Clock,
) (string, error) {
	return NewJWT(j, audience, issuer, scope, expiry, clock)
}

var (
	errJwksNotInitialized = errors.New("can't create public keyset from JWKS when it is not initialized")
	errPublicKeysExpected = errors.New("keys in client info must be based on private/public key pairs")
)

// Unexpired returns the keys that haven't expired at now.
func (j *Jwks) Unexpired(now time.Time) *Jwks {
	if j == nil {
		return nil
	}
	result := &Jwks{Keys: make([]*Jwk, 0, len(j.Keys))}
	for _, jwk := range j.Keys {
		if !jwk.ExpiredAt(now) {
			result.Keys = append(result.Keys, jwk)
		}
	}
	return result
}

func (j *Jwks) ToPublic() (*Jwks, error) {
	if j == nil {
		return nil, errJwksNotInitialized
	}

	result := &Jwks{}
	result.Keys = make([]*Jwk, 0, len(j.Keys))
	for _, jwk := range j.Keys {
		if jwk.IsPublic() {
			return nil, errPublicKeysExpected
		}
		publicJwk := jwk.Public()
		result.Keys = append(result.Keys, publicJwk)
	}

	return result, nil
}
