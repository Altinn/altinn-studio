package main

import (
	"bytes"
	"log"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"altinn.studio/operator/internal/fakes"
)

// The fakes log a request to set up the fake Key Vault without its body, which holds a secret's value.
//
//nolint:paralleltest // The test replaces the standard logger's output.
func TestLogging_LeavesOutKeyVaultBodies(t *testing.T) {
	var logs bytes.Buffer
	previous := log.Writer()
	log.SetOutput(&logs)
	t.Cleanup(func() { log.SetOutput(previous) })
	mux := http.NewServeMux()
	registerKeyVaultTestHandlers(mux, fakes.NewFakeKeyVaultClient())
	request := httptest.NewRequestWithContext(t.Context(), http.MethodPut, keyVaultTestPath+"secrets/myapp--ApiKey",
		strings.NewReader(`{"value":"value-that-must-not-be-logged"}`))
	response := httptest.NewRecorder()

	loggingMiddleware("Self Service API", mux).ServeHTTP(response, request)

	if response.Code != http.StatusNoContent || !strings.Contains(logs.String(), keyVaultTestPath) {
		t.Fatalf("status %d, logs %q", response.Code, logs.String())
	}
	if strings.Contains(logs.String(), "value-that-must-not-be-logged") {
		t.Errorf("the log has the secret's value: %s", logs.String())
	}
}
