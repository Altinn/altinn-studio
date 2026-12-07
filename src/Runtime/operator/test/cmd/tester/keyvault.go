package main

import (
	"crypto/sha256"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"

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

// keyVaultFake issues the certificate the fakes answer as Entra ID and Key Vault with, and gives the CA bundle the
// operator trusts with its authority added, the Secret that gives the fakes the certificate, and the cluster's vault
// credential, for the fakes' service principal.
func keyVaultFake(
	bundle *cabundle.Bundle,
	cluster resource.ResourceRef,
	deps []resource.ResourceRef,
) (*cabundle.Bundle, *resource.KubernetesObjectSet, error) {
	certificate, err := fakes.NewTestCertificate(fakes.EntraHost, "*."+fakes.KeyVaultDomain)
	if err != nil {
		return nil, nil, fmt.Errorf("issue the fake Key Vault's certificate: %w", err)
	}
	key, err := certificate.KeyPEM()
	if err != nil {
		return nil, nil, fmt.Errorf("write the fake Key Vault's key: %w", err)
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
