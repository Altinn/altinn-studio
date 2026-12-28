package main

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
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
