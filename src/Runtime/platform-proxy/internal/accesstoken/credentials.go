// Package accesstoken issues platform access tokens, the JWTs that the Altinn Platform's APIs read from the
// PlatformAccessToken header to tell which service owner's runtime cluster a request comes from.
//
// Apps issue the same tokens with Altinn.Common.AccessTokenClient, signed with the certificate the runtime
// cluster keeps in the accesstoken Secret. The platform validates them with Altinn.Common.AccessToken, using
// the public certificate it keeps for each issuer, so a token issued here must look like one an app issues.
package accesstoken

import (
	"crypto/rsa"
	"crypto/sha1" //nolint:gosec // The x5t header and .NET's key ID are SHA-1 thumbprints by definition.
	"crypto/x509"
	"encoding/base64"
	"encoding/hex"
	"encoding/pem"
	"errors"
	"fmt"
	"strings"
	"time"

	"golang.org/x/crypto/cryptobyte"
	cryptobyte_asn1 "golang.org/x/crypto/cryptobyte/asn1"
	"software.sslmate.com/src/go-pkcs12"
)

var (
	errNotRSA               = errors.New("the certificate's private key is not an RSA key")
	errNoKey                = errors.New("the file holds no private key")
	errMoreThanOneKey       = errors.New("the file holds more than one private key")
	errKeyMismatch          = errors.New("the file holds no certificate that belongs to the private key")
	errNotTheKeys           = errors.New("the certificate does not belong to the private key")
	errMalformedCertificate = errors.New("malformed certificate")
)

// Credentials are the private key and certificate that sign tokens.
type Credentials struct {
	notBefore time.Time
	notAfter  time.Time
	key       *rsa.PrivateKey
	// keyID is the certificate's SHA-1 thumbprint in uppercase hex, the kid .NET gives a token signed with
	// an X509SigningCredentials.
	keyID string
	// thumbprint is the same thumbprint, base64url encoded, for the x5t header.
	thumbprint string
}

// ParsePKCS12 reads credentials from a PKCS #12 file without a password, the accesstokencredentials.pfx
// that apps load.
//
// Go's certificate parser refuses a certificate that breaks RFC 5280's rules for extensions, such as a subject key
// identifier marked critical. The runtime clusters' certificates do, .NET accepts them, and they can't be reissued.
// So when DecodeChain fails, ParsePKCS12 reads the file again without parsing the certificate. The proxy needs only
// the certificate's bytes, validity and public key, and reads those itself.
func ParsePKCS12(pfx []byte) (*Credentials, error) {
	key, certificate, _, err := pkcs12.DecodeChain(pfx, "")
	if err == nil {
		rsaKey, ok := key.(*rsa.PrivateKey)
		if !ok {
			return nil, errNotRSA
		}
		return newCredentials(rsaKey, certificate.Raw)
	}
	credentials, lenientErr := parsePKCS12Leniently(pfx)
	if lenientErr != nil {
		return nil, fmt.Errorf("decode PKCS #12: %w", errors.Join(err, lenientErr))
	}
	return credentials, nil
}

// parsePKCS12Leniently reads the key and the certificates' DER with ToPEM, which doesn't parse the certificates. It
// reads only files whose key is encrypted, as .NET and OpenSSL write them, and labels the key's PEM block wrongly,
// which doesn't matter here, since nothing is written as PEM.
func parsePKCS12Leniently(pfx []byte) (*Credentials, error) {
	blocks, err := pkcs12.ToPEM(pfx, "") //nolint:staticcheck // DecodeChain parses the certificate, see above.
	if err != nil {
		return nil, fmt.Errorf("read the file without parsing its certificate: %w", err)
	}
	return credentialsFromBlocks(blocks)
}

// credentialsFromBlocks returns the credentials in ToPEM's blocks: the one private key, and the certificate that
// belongs to it. The file can hold a chain, but only one key, as DecodeChain requires, so that a file with an old
// and a new key can't make the proxy sign with whichever comes last.
func credentialsFromBlocks(blocks []*pem.Block) (*Credentials, error) {
	var key *rsa.PrivateKey
	var certificates [][]byte
	for _, block := range blocks {
		switch block.Type {
		case "PRIVATE KEY":
			if key != nil {
				return nil, errMoreThanOneKey
			}
			// ToPEM writes an RSA key as PKCS #1, and any other key in another form.
			var err error
			if key, err = x509.ParsePKCS1PrivateKey(block.Bytes); err != nil {
				return nil, errNotRSA
			}
		case "CERTIFICATE":
			certificates = append(certificates, block.Bytes)
		}
	}
	if key == nil {
		return nil, errNoKey
	}
	var problems []error
	for i, certificate := range certificates {
		credentials, err := newCredentials(key, certificate)
		if err == nil {
			return credentials, nil
		}
		problems = append(problems, fmt.Errorf("certificate %d: %w", i+1, err))
	}
	return nil, fmt.Errorf("%w: %w", errKeyMismatch, errors.Join(problems...))
}

// newCredentials returns the credentials of key and its certificate, from the certificate's DER.
func newCredentials(key *rsa.PrivateKey, certificate []byte) (*Credentials, error) {
	fields, err := parseCertificate(certificate)
	if err != nil {
		return nil, err
	}
	publicKey, ok := fields.publicKey.(*rsa.PublicKey)
	if !ok || !publicKey.Equal(&key.PublicKey) {
		return nil, errNotTheKeys
	}
	sum := sha1.Sum(certificate) //nolint:gosec // A thumbprint, see the import.
	return &Credentials{
		key:        key,
		keyID:      strings.ToUpper(hex.EncodeToString(sum[:])),
		thumbprint: base64.RawURLEncoding.EncodeToString(sum[:]),
		notBefore:  fields.notBefore,
		notAfter:   fields.notAfter,
	}, nil
}

// certificateFields are the parts of a certificate the proxy uses.
type certificateFields struct {
	notBefore time.Time
	notAfter  time.Time
	publicKey any
}

// parseCertificate reads the validity and public key of an X.509 certificate's DER, RFC 5280 section 4.1. It skips
// what comes after them in the TBSCertificate, such as the extensions, and requires the signature algorithm and the
// signature that follow it, without reading them, so that a cut-off certificate doesn't get a thumbprint the
// platform doesn't know.
func parseCertificate(der []byte) (certificateFields, error) {
	input := cryptobyte.String(der)
	var certificate, tbs cryptobyte.String
	ok := input.ReadASN1(&certificate, cryptobyte_asn1.SEQUENCE) && input.Empty() &&
		certificate.ReadASN1(&tbs, cryptobyte_asn1.SEQUENCE) &&
		certificate.SkipASN1(cryptobyte_asn1.SEQUENCE) && // signatureAlgorithm
		certificate.SkipASN1(cryptobyte_asn1.BIT_STRING) && // signatureValue
		certificate.Empty()
	if !ok {
		return certificateFields{}, errMalformedCertificate
	}
	return parseTBSCertificate(tbs)
}

// parseTBSCertificate reads the validity and public key of a TBSCertificate's content.
func parseTBSCertificate(tbs cryptobyte.String) (certificateFields, error) {
	var validity, publicKey cryptobyte.String
	var fields certificateFields
	ok := tbs.SkipOptionalASN1(cryptobyte_asn1.Tag(0).Constructed().ContextSpecific()) && // version
		tbs.SkipASN1(cryptobyte_asn1.INTEGER) && // serialNumber
		tbs.SkipASN1(cryptobyte_asn1.SEQUENCE) && // signature
		tbs.SkipASN1(cryptobyte_asn1.SEQUENCE) && // issuer
		tbs.ReadASN1(&validity, cryptobyte_asn1.SEQUENCE) &&
		readTime(&validity, &fields.notBefore) && readTime(&validity, &fields.notAfter) && validity.Empty() &&
		tbs.SkipASN1(cryptobyte_asn1.SEQUENCE) && // subject
		tbs.ReadASN1Element(&publicKey, cryptobyte_asn1.SEQUENCE)
	if !ok {
		return certificateFields{}, errMalformedCertificate
	}
	key, err := x509.ParsePKIXPublicKey(publicKey)
	if err != nil {
		return certificateFields{}, fmt.Errorf("%w: %w", errMalformedCertificate, err)
	}
	fields.publicKey = key
	return fields, nil
}

// readTime reads a UTCTime or a GeneralizedTime, the two forms of a certificate's validity.
func readTime(input *cryptobyte.String, out *time.Time) bool {
	switch {
	case input.PeekASN1Tag(cryptobyte_asn1.UTCTime):
		return input.ReadASN1UTCTime(out)
	case input.PeekASN1Tag(cryptobyte_asn1.GeneralizedTime):
		return input.ReadASN1GeneralizedTime(out)
	default:
		return false
	}
}

// KeyID identifies the certificate, as the kid of the tokens it signs. It is public, and safe to log.
func (c *Credentials) KeyID() string {
	return c.keyID
}

// NotBefore is when the certificate becomes valid.
func (c *Credentials) NotBefore() time.Time {
	return c.notBefore
}

// NotAfter is when the certificate expires.
func (c *Credentials) NotAfter() time.Time {
	return c.notAfter
}

// validAt reports whether the certificate is valid at now.
func (c *Credentials) validAt(now time.Time) bool {
	return !now.Before(c.notBefore) && !now.After(c.notAfter)
}
