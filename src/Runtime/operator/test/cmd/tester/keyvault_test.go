package main

import (
	"bytes"
	"crypto/x509"
	"os"
	"path/filepath"
	"testing"

	"altinn.studio/operator/internal/fakes"
)

// The fakes load their certificate when they start, so a cluster started again keeps the certificate it has, and the
// operator keeps trusting it.
func TestKeyVaultCertificate_IsKeptAcrossStarts(t *testing.T) {
	dir := t.TempDir()
	first, firstKey, err := keyVaultCertificate(dir)
	if err != nil {
		t.Fatal(err)
	}

	again, againKey, err := keyVaultCertificate(dir)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(first.AuthorityPEM, again.AuthorityPEM) || !bytes.Equal(firstKey, againKey) {
		t.Error("a second start issued another certificate")
	}

	if removeErr := os.Remove(filepath.Join(dir, "tls.key")); removeErr != nil {
		t.Fatal(removeErr)
	}
	renewed, _, err := keyVaultCertificate(dir)
	if err != nil {
		t.Fatal(err)
	}
	if bytes.Equal(first.AuthorityPEM, renewed.AuthorityPEM) {
		t.Error("an incomplete certificate was kept")
	}
}

// A renewal that stopped after the certificate and before its authority leaves an authority that did not sign the
// certificate. The operator would trust that authority and not the fakes, so the certificate is issued again.
func TestKeyVaultCertificate_IssuesAgainWhenTheAuthorityDidNotSignIt(t *testing.T) {
	dir := t.TempDir()
	first, _, err := keyVaultCertificate(dir)
	if err != nil {
		t.Fatal(err)
	}
	other, err := fakes.NewTestCertificate(fakes.EntraHost, "*."+fakes.KeyVaultDomain)
	if err != nil {
		t.Fatal(err)
	}
	if writeErr := os.WriteFile(filepath.Join(dir, "ca.crt"), other.AuthorityPEM, 0o600); writeErr != nil {
		t.Fatal(writeErr)
	}

	renewed, _, err := keyVaultCertificate(dir)
	if err != nil {
		t.Fatal(err)
	}

	if bytes.Equal(first.CertificatePEM(), renewed.CertificatePEM()) {
		t.Error("the certificate was kept with an authority that did not sign it")
	}
	roots := x509.NewCertPool()
	if !roots.AppendCertsFromPEM(renewed.AuthorityPEM) {
		t.Fatal("the authority is no certificate")
	}
	leaf, err := x509.ParseCertificate(renewed.Certificate.Certificate[0])
	if err != nil {
		t.Fatal(err)
	}
	if _, verifyErr := leaf.Verify(x509.VerifyOptions{
		Roots: roots, DNSName: fakes.EntraHost,
	}); verifyErr != nil {
		t.Errorf("the authority did not sign the certificate: %v", verifyErr)
	}
}
