package accesstoken

import (
	"crypto"
	"crypto/rand"
	"crypto/rsa"
	"crypto/sha1"
	"crypto/sha256"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/asn1"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"encoding/pem"
	"errors"
	"math/big"
	"slices"
	"strings"
	"testing"
	"time"

	"golang.org/x/crypto/cryptobyte"
	cryptobyte_asn1 "golang.org/x/crypto/cryptobyte/asn1"
	"software.sslmate.com/src/go-pkcs12"

	"altinn.studio/common/domain/app"
	"altinn.studio/common/domain/serviceowner"
)

func TestParsePKCS12(t *testing.T) {
	key, certificate := newCertificate(t)
	sum := sha1.Sum(certificate.Raw)
	wantKeyID := strings.ToUpper(hex.EncodeToString(sum[:]))

	// Key Vault and .NET export with modern encryption, older tools with RC2 or 3DES.
	encoders := map[string]*pkcs12.Encoder{
		"modern":      pkcs12.Modern2023,
		"legacy RC2":  pkcs12.LegacyRC2,
		"legacy DES":  pkcs12.LegacyDES,
		"no password": pkcs12.Passwordless,
	}
	for name, encoder := range encoders {
		t.Run(name, func(t *testing.T) {
			pfx, err := encoder.Encode(key, certificate, nil, "")
			if err != nil {
				t.Fatalf("encode: %v", err)
			}
			credentials, err := ParsePKCS12(pfx)
			if err != nil {
				t.Fatalf("ParsePKCS12: %v", err)
			}
			if credentials.KeyID() != wantKeyID {
				t.Errorf("KeyID() = %q, want %q", credentials.KeyID(), wantKeyID)
			}
			if !credentials.NotAfter().Equal(certificate.NotAfter) {
				t.Errorf("NotAfter() = %v, want %v", credentials.NotAfter(), certificate.NotAfter)
			}
		})
	}
}

// The runtime clusters' certificates mark the subject key identifier critical, which Go's certificate parser
// refuses and .NET accepts.
func TestParsePKCS12WithACriticalSubjectKeyIdentifier(t *testing.T) {
	key, der := newCertificateWithCriticalSubjectKeyID(t)
	if _, err := x509.ParseCertificate(der); err == nil {
		t.Fatal("crypto/x509 parsed the certificate, so this test proves nothing")
	}
	_, other := newCertificate(t)
	sum := sha1.Sum(der)
	wantKeyID := strings.ToUpper(hex.EncodeToString(sum[:]))

	encoders := map[string]*pkcs12.Encoder{
		"modern":     pkcs12.Modern2023,
		"legacy RC2": pkcs12.LegacyRC2,
		"legacy DES": pkcs12.LegacyDES,
	}
	for name, encoder := range encoders {
		t.Run(name, func(t *testing.T) {
			// Encode only needs the certificate's DER.
			pfx, err := encoder.Encode(key, &x509.Certificate{Raw: der}, nil, "")
			if err != nil {
				t.Fatalf("encode: %v", err)
			}
			credentials, err := ParsePKCS12(pfx)
			if err != nil {
				t.Fatalf("ParsePKCS12: %v", err)
			}
			if credentials.KeyID() != wantKeyID {
				t.Errorf("KeyID() = %q, want %q", credentials.KeyID(), wantKeyID)
			}
			if !credentials.validAt(time.Now()) {
				t.Errorf("validity %v to %v doesn't include now", credentials.NotBefore(), credentials.NotAfter())
			}
		})
	}

	// ToPEM reads every certificate in the file. TestCredentialsFromBlocks picks the right one in any order.
	t.Run("with a chain", func(t *testing.T) {
		pfx, err := pkcs12.Modern2023.Encode(key, &x509.Certificate{Raw: der}, []*x509.Certificate{other}, "")
		if err != nil {
			t.Fatalf("encode: %v", err)
		}
		if credentials, err := ParsePKCS12(pfx); err != nil || credentials.KeyID() != wantKeyID {
			t.Errorf("ParsePKCS12 = %v, want the key's certificate", err)
		}
	})
}

// The fallback picks the one key and the certificate that belongs to it, wherever it is in the file.
func TestCredentialsFromBlocks(t *testing.T) {
	key, der := newCertificateWithCriticalSubjectKeyID(t)
	otherKey, other := newCertificate(t)
	keyBlock := &pem.Block{Type: "PRIVATE KEY", Bytes: x509.MarshalPKCS1PrivateKey(key)}
	otherKeyBlock := &pem.Block{Type: "PRIVATE KEY", Bytes: x509.MarshalPKCS1PrivateKey(otherKey)}
	certificate := &pem.Block{Type: "CERTIFICATE", Bytes: der}
	otherCertificate := &pem.Block{Type: "CERTIFICATE", Bytes: other.Raw}
	cutOff := &pem.Block{Type: "CERTIFICATE", Bytes: withoutSignature(t, der)}
	sum := sha1.Sum(der)
	wantKeyID := strings.ToUpper(hex.EncodeToString(sum[:]))

	credentials, err := credentialsFromBlocks([]*pem.Block{otherCertificate, keyBlock, certificate})
	if err != nil || credentials.KeyID() != wantKeyID {
		t.Errorf("with another certificate first = %v, want the key's certificate", err)
	}

	failures := map[string]struct {
		want   error
		blocks []*pem.Block
	}{
		"two keys": {
			want:   errMoreThanOneKey,
			blocks: []*pem.Block{keyBlock, certificate, otherKeyBlock, otherCertificate},
		},
		"no key":                {want: errNoKey, blocks: []*pem.Block{certificate}},
		"no certificate of key": {want: errNotTheKeys, blocks: []*pem.Block{keyBlock, otherCertificate}},
		// The problem with the key's own certificate is reported, not only that none matched.
		"cut-off certificate": {
			want:   errMalformedCertificate,
			blocks: []*pem.Block{keyBlock, otherCertificate, cutOff},
		},
	}
	for name, tt := range failures {
		t.Run(name, func(t *testing.T) {
			if _, err := credentialsFromBlocks(tt.blocks); !errors.Is(err, tt.want) {
				t.Errorf("credentialsFromBlocks = %v, want %v", err, tt.want)
			}
		})
	}
}

// A certificate without the signature that follows its TBSCertificate isn't read, since its thumbprint would not be
// the one the platform knows.
func TestParseCertificateRequiresTheSignature(t *testing.T) {
	_, der := newCertificateWithCriticalSubjectKeyID(t)
	if _, err := parseCertificate(der); err != nil {
		t.Fatalf("parseCertificate: %v", err)
	}
	if _, err := parseCertificate(withoutSignature(t, der)); !errors.Is(err, errMalformedCertificate) {
		t.Errorf("parseCertificate without the signature = %v, want errMalformedCertificate", err)
	}
	if _, err := parseCertificate(append(slices.Clip(der), 0)); !errors.Is(err, errMalformedCertificate) {
		t.Errorf("parseCertificate with a trailing byte = %v, want errMalformedCertificate", err)
	}
}

func TestParsePKCS12RejectsGarbage(t *testing.T) {
	if _, err := ParsePKCS12([]byte("not a PKCS #12 file")); err == nil {
		t.Fatal("ParsePKCS12 accepted garbage")
	}
}

func TestNewCredentialsRejectsMismatchedKey(t *testing.T) {
	_, certificate := newCertificate(t)
	otherKey, _ := newCertificate(t)
	if _, err := newCredentials(otherKey, certificate.Raw); err == nil {
		t.Fatal("newCredentials accepted a key that does not match the certificate")
	}
}

func TestTokenWithoutCredentials(t *testing.T) {
	issuer := NewIssuer(ttd)
	if issuer.Ready() || issuer.Valid() {
		t.Error("Ready() or Valid() is true without credentials")
	}
	if _, err := issuer.Token(app.Name{}); !errors.Is(err, ErrNoCredentials) {
		t.Errorf("Token() error = %v, want ErrNoCredentials", err)
	}
}

func TestToken(t *testing.T) {
	key, certificate := newCertificate(t)
	credentials := mustCredentials(t, key, certificate)
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	issuer.SetCredentials(credentials)

	token, err := issuer.Token(app.Name{})
	if err != nil {
		t.Fatalf("Token(): %v", err)
	}
	gotHeader, gotClaims := verify(t, token, &key.PublicKey)

	sum := sha1.Sum(certificate.Raw)
	wantHeader := header{
		Algorithm:  "RS256",
		KeyID:      credentials.KeyID(),
		Type:       "JWT",
		Thumbprint: base64.RawURLEncoding.EncodeToString(sum[:]),
	}
	if gotHeader != wantHeader {
		t.Errorf("header = %+v, want %+v", gotHeader, wantHeader)
	}
	wantClaims := claims{
		Issuer:    "ttd",
		Audience:  "platform.altinn.no",
		NotBefore: now.Unix() - 5,
		Expires:   now.Unix() + 300,
		IssuedAt:  now.Unix(),
	}
	if gotClaims != wantClaims {
		t.Errorf("claims = %+v, want %+v", gotClaims, wantClaims)
	}
}

func TestTokenNamesTheApp(t *testing.T) {
	key, certificate := newCertificate(t)
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	issuer.SetCredentials(mustCredentials(t, key, certificate))

	token, err := issuer.Token(app.MustParseName("my-app"))
	if err != nil {
		t.Fatalf("Token(): %v", err)
	}
	_, gotClaims := verify(t, token, &key.PublicKey)
	wantClaims := claims{
		App:       "my-app",
		Issuer:    "ttd",
		Audience:  "platform.altinn.no",
		NotBefore: now.Unix() - 5,
		Expires:   now.Unix() + 300,
		IssuedAt:  now.Unix(),
	}
	if gotClaims != wantClaims {
		t.Errorf("claims = %+v, want %+v", gotClaims, wantClaims)
	}

	// Each app has a token of its own.
	other, err := issuer.Token(app.MustParseName("other-app"))
	if err != nil {
		t.Fatalf("Token(): %v", err)
	}
	if _, otherClaims := verify(t, other, &key.PublicKey); otherClaims.App != "other-app" {
		t.Errorf("the other app's token names %q", otherClaims.App)
	}
	if again, err := issuer.Token(app.MustParseName("my-app")); err != nil || again != token {
		t.Error("the app's token was not reused")
	}
}

func TestTokenIsReusedUntilRenewal(t *testing.T) {
	key, certificate := newCertificate(t)
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	issuer.SetCredentials(mustCredentials(t, key, certificate))

	first := mustToken(t, issuer)
	now = now.Add(renewAfter - time.Second)
	if mustToken(t, issuer) != first {
		t.Error("the token was renewed before renewAfter")
	}
	now = now.Add(time.Second)
	if mustToken(t, issuer) == first {
		t.Error("the token was not renewed after renewAfter")
	}
}

func TestSetCredentials(t *testing.T) {
	key, certificate := newCertificate(t)
	otherKey, otherCertificate := newCertificate(t)
	issuer := NewIssuer(ttd)
	issuer.SetCredentials(mustCredentials(t, key, certificate))
	first := mustToken(t, issuer)

	// The same certificate read again keeps the token.
	issuer.SetCredentials(mustCredentials(t, key, certificate))
	if mustToken(t, issuer) != first {
		t.Error("reloading the same certificate replaced the token")
	}

	// A new certificate signs from then on.
	issuer.SetCredentials(mustCredentials(t, otherKey, otherCertificate))
	verify(t, mustToken(t, issuer), &otherKey.PublicKey)
}

func TestSetCredentialsWaitsForAReplacementToBeValid(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	currentKey, current := newCertificateValid(t, now.Add(-time.Hour), now.Add(time.Hour))
	nextKey, next := newCertificateValid(t, now.Add(10*time.Minute), now.Add(24*time.Hour))
	if !issuer.SetCredentials(mustCredentials(t, currentKey, current)) {
		t.Fatal("the first credentials were not used")
	}

	if issuer.SetCredentials(mustCredentials(t, nextKey, next)) {
		t.Error("credentials that are not valid yet replaced valid ones")
	}
	verify(t, mustToken(t, issuer), &currentKey.PublicKey)

	now = now.Add(10 * time.Minute)
	if !issuer.SetCredentials(mustCredentials(t, nextKey, next)) {
		t.Error("credentials that have become valid were not used")
	}
	verify(t, mustToken(t, issuer), &nextKey.PublicKey)
}

// A replacement that has already expired, such as an old Secret restored by mistake, doesn't replace a valid
// certificate.
func TestSetCredentialsKeepsValidOverExpired(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	currentKey, current := newCertificateValid(t, now.Add(-time.Hour), now.Add(time.Hour))
	oldKey, old := newCertificateValid(t, now.Add(-48*time.Hour), now.Add(-24*time.Hour))
	issuer.SetCredentials(mustCredentials(t, currentKey, current))

	if issuer.SetCredentials(mustCredentials(t, oldKey, old)) {
		t.Error("expired credentials replaced valid ones")
	}
	if !issuer.Valid() {
		t.Error("the issuer is no longer Valid")
	}
	verify(t, mustToken(t, issuer), &currentKey.PublicKey)
}

func TestSetCredentialsReplacesExpired(t *testing.T) {
	now := time.Unix(1_800_000_000, 0)
	issuer := NewIssuer(ttd)
	issuer.now = func() time.Time { return now }
	expiredKey, expired := newCertificateValid(t, now.Add(-2*time.Hour), now.Add(-time.Hour))
	nextKey, next := newCertificateValid(t, now.Add(10*time.Minute), now.Add(24*time.Hour))
	issuer.SetCredentials(mustCredentials(t, expiredKey, expired))

	// Expired credentials still sign, but aren't valid.
	if !issuer.Ready() || issuer.Valid() {
		t.Errorf("with expired credentials, Ready() = %v and Valid() = %v", issuer.Ready(), issuer.Valid())
	}
	if notAfter, ok := issuer.NotAfter(); !ok || !notAfter.Equal(expired.NotAfter) {
		t.Errorf("NotAfter() = %v, %v, want %v", notAfter, ok, expired.NotAfter)
	}

	if !issuer.SetCredentials(mustCredentials(t, nextKey, next)) {
		t.Error("credentials that are not valid yet did not replace expired ones")
	}
	if issuer.Valid() {
		t.Error("credentials that are not valid yet are Valid")
	}
	now = now.Add(10 * time.Minute)
	if !issuer.Valid() {
		t.Error("credentials that have become valid are not Valid")
	}
}

func newCertificate(t *testing.T) (*rsa.PrivateKey, *x509.Certificate) {
	t.Helper()
	return newCertificateValid(t, time.Now().Add(-time.Hour), time.Now().Add(time.Hour))
}

func newCertificateValid(t *testing.T, notBefore, notAfter time.Time) (*rsa.PrivateKey, *x509.Certificate) {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatalf("generate key: %v", err)
	}
	template := &x509.Certificate{
		SerialNumber: big.NewInt(1),
		Subject:      pkix.Name{CommonName: "ttd"},
		NotBefore:    notBefore.Truncate(time.Second),
		NotAfter:     notAfter.Truncate(time.Second),
	}
	der, err := x509.CreateCertificate(rand.Reader, template, template, &key.PublicKey, key)
	if err != nil {
		t.Fatalf("create certificate: %v", err)
	}
	certificate, err := x509.ParseCertificate(der)
	if err != nil {
		t.Fatalf("parse certificate: %v", err)
	}
	return key, certificate
}

// newCertificateWithCriticalSubjectKeyID returns a key and the DER of a certificate for it whose subject key
// identifier extension is marked critical.
func newCertificateWithCriticalSubjectKeyID(t *testing.T) (*rsa.PrivateKey, []byte) {
	t.Helper()
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		t.Fatalf("generate key: %v", err)
	}
	keyID, err := asn1.Marshal([]byte{1, 2, 3, 4})
	if err != nil {
		t.Fatalf("marshal: %v", err)
	}
	template := &x509.Certificate{
		SerialNumber: big.NewInt(1),
		Subject:      pkix.Name{CommonName: "ttd"},
		NotBefore:    time.Now().Add(-time.Hour),
		NotAfter:     time.Now().Add(time.Hour),
		ExtraExtensions: []pkix.Extension{
			{Id: asn1.ObjectIdentifier{2, 5, 29, 14}, Critical: true, Value: keyID},
		},
	}
	der, err := x509.CreateCertificate(rand.Reader, template, template, &key.PublicKey, key)
	if err != nil {
		t.Fatalf("create certificate: %v", err)
	}
	return key, der
}

// withoutSignature returns der with only the TBSCertificate in its outer sequence.
func withoutSignature(t *testing.T, der []byte) []byte {
	t.Helper()
	input := cryptobyte.String(der)
	var certificate, tbs cryptobyte.String
	if !input.ReadASN1(&certificate, cryptobyte_asn1.SEQUENCE) ||
		!certificate.ReadASN1Element(&tbs, cryptobyte_asn1.SEQUENCE) {
		t.Fatal("not a certificate")
	}
	var b cryptobyte.Builder
	b.AddASN1(cryptobyte_asn1.SEQUENCE, func(child *cryptobyte.Builder) { child.AddBytes(tbs) })
	return b.BytesOrPanic()
}

func mustCredentials(t *testing.T, key *rsa.PrivateKey, certificate *x509.Certificate) *Credentials {
	t.Helper()
	credentials, err := newCredentials(key, certificate.Raw)
	if err != nil {
		t.Fatalf("newCredentials: %v", err)
	}
	return credentials
}

func mustToken(t *testing.T, issuer *Issuer) string {
	t.Helper()
	token, err := issuer.Token(app.Name{})
	if err != nil {
		t.Fatalf("Token(): %v", err)
	}
	return token
}

// verify checks token's signature with publicKey and returns its header and claims.
func verify(t *testing.T, token string, publicKey *rsa.PublicKey) (header, claims) {
	t.Helper()
	segments := strings.Split(token, ".")
	if len(segments) != 3 {
		t.Fatalf("token has %d segments, want 3", len(segments))
	}
	signature, err := base64.RawURLEncoding.DecodeString(segments[2])
	if err != nil {
		t.Fatalf("decode signature: %v", err)
	}
	digest := sha256.Sum256([]byte(segments[0] + "." + segments[1]))
	if err := rsa.VerifyPKCS1v15(publicKey, crypto.SHA256, digest[:], signature); err != nil {
		t.Fatalf("verify signature: %v", err)
	}
	var gotHeader header
	decodeSegment(t, segments[0], &gotHeader)
	var gotClaims claims
	decodeSegment(t, segments[1], &gotClaims)
	return gotHeader, gotClaims
}

func decodeSegment(t *testing.T, segment string, value any) {
	t.Helper()
	data, err := base64.RawURLEncoding.DecodeString(segment)
	if err != nil {
		t.Fatalf("decode segment: %v", err)
	}
	decoder := json.NewDecoder(strings.NewReader(string(data)))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(value); err != nil {
		t.Fatalf("unmarshal segment %s: %v", data, err)
	}
}

// ttd is the service owner the tests' tokens are for.
var ttd = serviceowner.MustParse("ttd")
