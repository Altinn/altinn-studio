package components

import (
	"context"
	"net"
	"net/http"
	"net/http/httptest"
	"os/exec"
	"runtime"
	"strings"
	"testing"
	"time"
)

// The probe runs in the engine's container, which studioctl takes from the build deployed to tt02.
// Builds from before the probes moved to /health answer /health/ready with a redirect.
func TestWorkflowEngineHealthProbePassesOnlyWhenTheEngineIsReady(t *testing.T) {
	if runtime.GOOS == "windows" {
		t.Skip("the probe is a bash script run in a Linux container")
	}
	if _, err := exec.LookPath("bash"); err != nil {
		t.Skip("bash is not installed")
	}

	ok := func(w http.ResponseWriter, _ *http.Request) { w.WriteHeader(http.StatusOK) }
	redirect := func(w http.ResponseWriter, r *http.Request) {
		http.Redirect(w, r, "/api/v1/health", http.StatusMovedPermanently)
	}
	unavailable := func(w http.ResponseWriter, _ *http.Request) { w.WriteHeader(http.StatusServiceUnavailable) }

	tests := []struct {
		routes map[string]http.HandlerFunc
		name   string
		passes bool
	}{
		{routes: map[string]http.HandlerFunc{"/health/ready": ok}, name: "ready on /health/ready", passes: true},
		{
			routes: map[string]http.HandlerFunc{"/health/ready": redirect, "/api/v1/health/ready": ok},
			name:   "an earlier build, ready",
			passes: true,
		},
		{
			routes: map[string]http.HandlerFunc{"/health/ready": redirect, "/api/v1/health/ready": unavailable},
			name:   "an earlier build, not ready",
			passes: false,
		},
		{
			routes: map[string]http.HandlerFunc{"/health/ready": unavailable, "/api/v1/health/ready": unavailable},
			name:   "not ready",
			passes: false,
		},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			mux := http.NewServeMux()
			for path, handler := range tt.routes {
				mux.HandleFunc(path, handler)
			}
			server := httptest.NewServer(mux)
			t.Cleanup(server.Close)
			_, port, err := net.SplitHostPort(server.Listener.Addr().String())
			if err != nil {
				t.Fatalf("SplitHostPort() error = %v", err)
			}

			script := strings.TrimSuffix(strings.TrimPrefix(workflowEngineHealthProbe, `bash -c "`), `"`)
			script = strings.ReplaceAll(script, "/127.0.0.1/"+workflowEngineHTTPPort, "/127.0.0.1/"+port)
			ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
			defer cancel()
			err = exec.CommandContext(ctx, "bash", "-c", script).Run()

			if passes := err == nil; passes != tt.passes {
				t.Fatalf("probe passed = %v, want %v (error: %v)", passes, tt.passes, err)
			}
		})
	}
}
