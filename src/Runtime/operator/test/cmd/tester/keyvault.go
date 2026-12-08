package main

import (
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"time"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"

	"altinn.studio/devenv/pkg/cabundle"
	"altinn.studio/devenv/pkg/kubernetes"
	"altinn.studio/devenv/pkg/resource"
	"altinn.studio/operator/internal/fakes"
)

const (
	operatorNamespace = "runtime-operator"
	// keyVaultTLSSecret holds the certificate the fakes answer as Entra ID and Key Vault with (config/local-minimal).
	keyVaultTLSSecret = "keyvault-fake-tls" //nolint:gosec // The name of a Secret.
	// systemBundle is the host's CA bundle on Linux, which the operator's pod keeps trusting.
	systemBundle = "/etc/ssl/certs/ca-certificates.crt"
)

// keyVaultFake gives the CA bundle the operator trusts with the authority of the certificate the fakes answer as
// Entra ID and Key Vault with, the Secret that gives the fakes the certificate, and the cluster's vault credential, for
// the fakes' service principal. The certificate is kept in cacheDir.
func keyVaultFake(
	cacheDir string,
	bundle *cabundle.Bundle,
	cluster resource.ResourceRef,
	deps []resource.ResourceRef,
) (*cabundle.Bundle, *resource.KubernetesObjectSet, error) {
	certificate, key, err := keyVaultCertificate(filepath.Join(cacheDir, "keyvault-fake"))
	if err != nil {
		return nil, nil, err
	}

	credential, err := json.Marshal(map[string]any{"kvSetting": map[string]string{
		"SecretUri":    fakes.LocalKeyVaultURL,
		"TenantId":     fakes.LocalKeyVaultTenantID,
		"ClientId":     fakes.LocalKeyVaultClientID,
		"ClientSecret": fakes.LocalKeyVaultClientSecret,
	}})
	if err != nil {
		return nil, nil, fmt.Errorf("write the vault credential: %w", err)
	}

	var trusted []byte
	if bundle != nil {
		trusted = append(trusted, bundle.Data...)
	} else if system, readErr := os.ReadFile(filepath.Clean(systemBundle)); readErr == nil {
		trusted = append(trusted, system...)
	}
	trusted = append(trusted, certificate.AuthorityPEM...)
	digest := sha256.Sum256(trusted)
	withAuthority := &cabundle.Bundle{
		Data:          trusted,
		ContainerPath: cabundle.ContainerPath,
		Digest:        hex.EncodeToString(digest[:]),
	}
	if bundle != nil {
		withAuthority.HostPath = bundle.HostPath
	}

	manifest, err := kubernetes.ObjectsManifest([]k8sruntime.Object{
		&corev1.Namespace{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "Namespace"},
			ObjectMeta: metav1.ObjectMeta{Name: operatorNamespace},
		},
		&corev1.Secret{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "Secret"},
			ObjectMeta: metav1.ObjectMeta{Name: keyVaultTLSSecret, Namespace: operatorNamespace},
			Type:       corev1.SecretTypeTLS,
			Data:       map[string][]byte{"tls.crt": certificate.CertificatePEM(), "tls.key": key},
		},
		&corev1.Secret{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "Secret"},
			ObjectMeta: metav1.ObjectMeta{Name: "altinn-appsettings-secret", Namespace: "default"},
			Data:       map[string][]byte{"altinn-appsettings-secret.json": credential},
		},
	})
	if err != nil {
		return nil, nil, fmt.Errorf("render the fake Key Vault's Secret: %w", err)
	}
	return withAuthority, &resource.KubernetesObjectSet{
		Name:      "keyvault-fake-tls",
		Cluster:   cluster,
		Manifest:  manifest,
		DependsOn: deps,
	}, nil
}

// keyVaultCertificate gives the certificate kept in dir, or issues and keeps a new one when dir has none that lasts
// another month and that its kept authority signed. The fakes load their certificate when they start, so a cluster
// started again keeps trusting it.
func keyVaultCertificate(dir string) (fakes.TestCertificate, []byte, error) {
	files := map[string]string{
		"authority": filepath.Join(dir, "ca.crt"),
		"cert":      filepath.Join(dir, "tls.crt"),
		"key":       filepath.Join(dir, "tls.key"),
	}
	if certificate, key, ok := readKeyVaultCertificate(files); ok {
		return certificate, key, nil
	}
	certificate, err := fakes.NewTestCertificate(fakes.EntraHost, "*."+fakes.KeyVaultDomain)
	if err != nil {
		return fakes.TestCertificate{}, nil, fmt.Errorf("issue the fake Key Vault's certificate: %w", err)
	}
	key, err := certificate.KeyPEM()
	if err != nil {
		return fakes.TestCertificate{}, nil, fmt.Errorf("write the fake Key Vault's key: %w", err)
	}
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return fakes.TestCertificate{}, nil, fmt.Errorf("keep the fake Key Vault's certificate: %w", err)
	}
	for name, data := range map[string][]byte{
		files["authority"]: certificate.AuthorityPEM, files["cert"]: certificate.CertificatePEM(), files["key"]: key,
	} {
		if err := os.WriteFile(name, data, 0o600); err != nil {
			return fakes.TestCertificate{}, nil, fmt.Errorf("keep the fake Key Vault's certificate: %w", err)
		}
	}
	return certificate, key, nil
}

func readKeyVaultCertificate(files map[string]string) (fakes.TestCertificate, []byte, bool) {
	data := map[string][]byte{}
	for name, file := range files {
		content, err := os.ReadFile(filepath.Clean(file))
		if err != nil {
			return fakes.TestCertificate{}, nil, false
		}
		data[name] = content
	}
	pair, err := tls.X509KeyPair(data["cert"], data["key"])
	if err != nil || pair.Leaf == nil || time.Until(pair.Leaf.NotAfter) < 30*24*time.Hour {
		return fakes.TestCertificate{}, nil, false
	}
	// A renewal that stopped after the certificate leaves the previous authority, which the operator would trust.
	roots := x509.NewCertPool()
	if !roots.AppendCertsFromPEM(data["authority"]) {
		return fakes.TestCertificate{}, nil, false
	}
	if _, err := pair.Leaf.Verify(x509.VerifyOptions{Roots: roots, DNSName: fakes.EntraHost}); err != nil {
		return fakes.TestCertificate{}, nil, false
	}
	return fakes.TestCertificate{Certificate: pair, AuthorityPEM: data["authority"]}, data["key"], true
}
