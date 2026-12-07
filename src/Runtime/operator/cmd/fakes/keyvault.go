package main

import (
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"sync"
	"time"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore"

	"altinn.studio/operator/internal/fakes"
)

// keyVaultTLSDirectoryEnv names the folder with the certificate the fake Key Vault answers with, tls.crt and tls.key,
// for the hosts of Entra ID and the vault. Without it, the fake Key Vault does not run.
const keyVaultTLSDirectoryEnv = "KEYVAULT_TLS_DIR"

// runKeyVault answers as Entra ID and Key Vault for the local service principal, over TLS on :8053.
func runKeyVault(ctx context.Context, wg *sync.WaitGroup, vault *fakes.FakeKeyVaultClient) {
	defer wg.Done()
	if err := serveKeyVault(ctx, vault); err != nil {
		log.Printf("[Key Vault] %v", err)
	}
}

func serveKeyVault(ctx context.Context, vault *fakes.FakeKeyVaultClient) error {
	directory := os.Getenv(keyVaultTLSDirectoryEnv)
	if directory == "" {
		return fmt.Errorf("%w: %s is not set", errKeyVaultNotStarted, keyVaultTLSDirectoryEnv)
	}
	certificateFile := filepath.Join(directory, "tls.crt")
	//nolint:gosec // The folder is the fakes' own, from their environment.
	if _, err := os.Stat(certificateFile); err != nil {
		return fmt.Errorf("%w: no certificate in the folder of %s", errKeyVaultNotStarted, keyVaultTLSDirectoryEnv)
	}
	certificate, err := tls.LoadX509KeyPair(certificateFile, filepath.Join(directory, "tls.key"))
	if err != nil {
		return fmt.Errorf("read the certificate: %w", err)
	}
	server := fakes.NewKeyVaultServer(
		vault, fakes.LocalKeyVaultTenantID, fakes.LocalKeyVaultClientID, fakes.LocalKeyVaultClientSecret,
	)
	httpServer := &http.Server{
		Addr:              ":8053",
		Handler:           logWithoutBodies("Key Vault", server.Handler()),
		ReadHeaderTimeout: 5 * time.Second,
		TLSConfig:         &tls.Config{Certificates: []tls.Certificate{certificate}, MinVersion: tls.VersionTLS12},
		BaseContext:       func(net.Listener) context.Context { return ctx },
	}
	go func() {
		<-ctx.Done()
		_ = httpServer.Close() //nolint:errcheck // The process is stopping.
	}()
	log.Printf("[Key Vault] HTTPS server starting: addr=%s", httpServer.Addr)
	if err := httpServer.ListenAndServeTLS("", ""); err != nil && !errors.Is(err, http.ErrServerClosed) {
		return fmt.Errorf("serve: %w", err)
	}
	return nil
}

var errKeyVaultNotStarted = errors.New("not started")

// keyVaultTestPath is where tests set up the fake Key Vault, on the self-service API.
const keyVaultTestPath = "/test/keyvault/"

// logWithoutBodies logs requests without their bodies or query strings, for the fake Key Vault, whose bodies hold
// secret values and tokens, as Key Vault's and Entra ID's do.
func logWithoutBodies(name string, next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		rec := &responseRecorder{ResponseWriter: w, status: http.StatusOK}
		next.ServeHTTP(rec, r)
		//nolint:gosec // The method and path are sanitized, and the fakes run only in local clusters.
		log.Printf("[%s] %s %s status=%d duration=%s", name, sanitizeForLog(r.Method), sanitizeForLog(r.URL.Path),
			rec.status, time.Since(start))
	})
}

// registerKeyVaultTestHandlers lets tests put the vault's secrets, and make its listing fail, as a service owner and
// Key Vault would.
func registerKeyVaultTestHandlers(mux *http.ServeMux, vault *fakes.FakeKeyVaultClient) {
	mux.HandleFunc("PUT "+keyVaultTestPath+"secrets/{name}", func(w http.ResponseWriter, r *http.Request) {
		var body struct {
			Value    string `json:"value"`
			Disabled bool   `json:"disabled"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil {
			http.Error(w, "the body is not a secret", http.StatusBadRequest)
			return
		}
		vault.PutSecret(fakes.FakeSecret{Name: r.PathValue("name"), Value: body.Value, Disabled: body.Disabled})
		w.WriteHeader(http.StatusNoContent)
	})
	mux.HandleFunc("DELETE "+keyVaultTestPath+"secrets/{name}", func(w http.ResponseWriter, r *http.Request) {
		vault.DeleteSecret(r.PathValue("name"))
		w.WriteHeader(http.StatusNoContent)
	})
	// The listing fails with the status, such as 503 for a vault that does not answer, until it is deleted.
	mux.HandleFunc("PUT "+keyVaultTestPath+"list-error", func(w http.ResponseWriter, r *http.Request) {
		var body struct {
			Status int `json:"status"`
		}
		if err := json.NewDecoder(r.Body).Decode(&body); err != nil || body.Status < http.StatusBadRequest {
			http.Error(w, "the body has no error status", http.StatusBadRequest)
			return
		}
		vault.SetListError(0, &azcore.ResponseError{StatusCode: body.Status, ErrorCode: http.StatusText(body.Status)})
		w.WriteHeader(http.StatusNoContent)
	})
	mux.HandleFunc("DELETE "+keyVaultTestPath+"list-error", func(w http.ResponseWriter, r *http.Request) {
		vault.SetListError(0, nil)
		w.WriteHeader(http.StatusNoContent)
	})
}
