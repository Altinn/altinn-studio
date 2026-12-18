package fakes

import (
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/pem"
	"fmt"
	"math/big"
	"time"
)

// TestCertificate is a certificate for hosts the fakes answer as, and the PEM of the certificate authority that issued
// it, which only the clients of a test trust.
type TestCertificate struct {
	Certificate  tls.Certificate
	AuthorityPEM []byte
}

// NewTestCertificate issues a certificate for hosts, which may hold wildcards such as *.vault.azure.net, from a new
// certificate authority.
func NewTestCertificate(hosts ...string) (TestCertificate, error) {
	authorityKey, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return TestCertificate{}, fmt.Errorf("generate the authority's key: %w", err)
	}
	now := time.Now()
	authorityTemplate := &x509.Certificate{
		SerialNumber:          big.NewInt(1),
		Subject:               pkix.Name{CommonName: "altinn-operator-fakes"},
		NotBefore:             now.Add(-time.Hour),
		NotAfter:              now.AddDate(1, 0, 0),
		KeyUsage:              x509.KeyUsageCertSign,
		BasicConstraintsValid: true,
		IsCA:                  true,
	}
	authorityDER, err := x509.CreateCertificate(
		rand.Reader, authorityTemplate, authorityTemplate, &authorityKey.PublicKey, authorityKey,
	)
	if err != nil {
		return TestCertificate{}, fmt.Errorf("issue the authority's certificate: %w", err)
	}
	authority, err := x509.ParseCertificate(authorityDER)
	if err != nil {
		return TestCertificate{}, fmt.Errorf("read the authority's certificate: %w", err)
	}

	key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return TestCertificate{}, fmt.Errorf("generate the key: %w", err)
	}
	template := &x509.Certificate{
		SerialNumber: big.NewInt(2),
		Subject:      pkix.Name{CommonName: hosts[0]},
		DNSNames:     hosts,
		NotBefore:    now.Add(-time.Hour),
		NotAfter:     now.AddDate(1, 0, 0),
		KeyUsage:     x509.KeyUsageDigitalSignature,
		ExtKeyUsage:  []x509.ExtKeyUsage{x509.ExtKeyUsageServerAuth},
	}
	der, err := x509.CreateCertificate(rand.Reader, template, authority, &key.PublicKey, authorityKey)
	if err != nil {
		return TestCertificate{}, fmt.Errorf("issue the certificate: %w", err)
	}
	return TestCertificate{
		Certificate:  tls.Certificate{Certificate: [][]byte{der}, PrivateKey: key},
		AuthorityPEM: pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: authorityDER}),
	}, nil
}

// CertificatePEM gives the certificate as PEM, for a server that reads it from a file.
func (c TestCertificate) CertificatePEM() []byte {
	return pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: c.Certificate.Certificate[0]})
}

// KeyPEM gives the certificate's private key as PEM.
func (c TestCertificate) KeyPEM() ([]byte, error) {
	der, err := x509.MarshalPKCS8PrivateKey(c.Certificate.PrivateKey)
	if err != nil {
		return nil, fmt.Errorf("write the key: %w", err)
	}
	return pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: der}), nil
}

// Pool gives the certificate authority as the only one a client trusts.
func (c TestCertificate) Pool() *x509.CertPool {
	pool := x509.NewCertPool()
	pool.AppendCertsFromPEM(c.AuthorityPEM)
	return pool
}
