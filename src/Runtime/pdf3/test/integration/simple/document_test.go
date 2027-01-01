package simple

import (
	"encoding/json"
	"fmt"
	"strings"
	"testing"

	"altinn.studio/pdf3/internal/types"
	"altinn.studio/pdf3/test/harness"
)

func documentRequest(block string) *types.PdfRequest {
	document := json.RawMessage(fmt.Sprintf(`{"language":"nb","name":"Test","heading":"Test","blocks":[%s]}`, block))
	return &types.PdfRequest{AppURL: harness.TestServerURL + "/app/", Document: &document}
}

func Test_Document(t *testing.T) {
	resp, err := harness.RequestNewPDF(t, documentRequest(`{"type":"text","content":"Hei"}`))
	if err != nil {
		t.Fatalf("Failed to generate PDF: %v", err)
	}
	if !strings.Contains(string(resp.Data), "<pdfuaid:part>1") {
		t.Error("the PDF does not say that it is PDF/UA-1")
	}
}

func Test_DocumentThatIsNotPrinted(t *testing.T) {
	for name, tt := range map[string]struct {
		block  string
		status int
	}{
		"unknown block":   {`{"type":"unknown"}`, 422},
		"damaged picture": {`{"type":"image","data":"iVBORw0KGgo=","alt":"Test"}`, 424},
	} {
		t.Run(name, func(t *testing.T) {
			_, err := harness.RequestNewPDF(t, documentRequest(tt.block))
			if want := fmt.Sprintf(
				"unexpected status code %d",
				tt.status,
			); err == nil ||
				!strings.Contains(err.Error(), want) {
				t.Errorf("error = %v, want %q", err, want)
			}
		})
	}
}
