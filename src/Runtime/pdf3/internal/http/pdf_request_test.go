package http

import (
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"

	"altinn.studio/pdf3/internal/types"
)

func TestReadPdfRequest(t *testing.T) {
	const page = `{"url":"`
	const document = `{"appUrl":"https://ttd.apps.altinn.no/","document":"`
	const pageWithoutDocument = `{"document":null,"url":"`
	ofSize := func(start string, size int) string {
		return start + strings.Repeat("x", size-len(start)-len(`"}`)) + `"}`
	}
	tests := []struct {
		name       string
		body       string
		wantStatus int
	}{
		{"largest page", ofSize(page, types.MaxPageRequestSize), 0},
		{"too large page", ofSize(page, types.MaxPageRequestSize+1), http.StatusRequestEntityTooLarge},
		{"no document", ofSize(pageWithoutDocument, types.MaxPageRequestSize+1), http.StatusRequestEntityTooLarge},
		{"largest document", ofSize(document, types.MaxRequestSize), 0},
		{"too large document", ofSize(document, types.MaxRequestSize+1), http.StatusRequestEntityTooLarge},
		{"not JSON", "{", http.StatusBadRequest},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			r := httptest.NewRequestWithContext(t.Context(), http.MethodPost, "/pdf", strings.NewReader(tt.body))
			_, body, problem := ReadPdfRequest(httptest.NewRecorder(), r)
			if tt.wantStatus != 0 {
				if problem == nil || problem.Status != tt.wantStatus {
					t.Fatalf("problem = %+v, want status %d", problem, tt.wantStatus)
				}
				return
			}
			if problem != nil || string(body) != tt.body {
				t.Fatalf("ReadPdfRequest() = %d bytes, %+v; want the body", len(body), problem)
			}
		})
	}
}
