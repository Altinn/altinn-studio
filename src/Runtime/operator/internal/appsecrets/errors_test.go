package appsecrets

import (
	"errors"
	"fmt"
	"io"
	"net/http"
	"net/url"
	"strings"
	"testing"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore/runtime"
	"github.com/Azure/azure-sdk-for-go/sdk/azidentity"
)

const sentinel = "sentinel-value-that-must-not-leak"

var vaultURL = &url.URL{Scheme: "https", Host: "ttd.vault.azure.net", Path: "/secrets"}

// The SDK's error holds the vault's answer, which can hold a value. The operator's error says only the status.
func TestVaultError_NeverCarriesTheVaultsAnswer(t *testing.T) {
	answer := runtime.NewResponseError(&http.Response{
		StatusCode: http.StatusInternalServerError,
		Header:     http.Header{"Content-Type": {"application/json"}},
		Body:       io.NopCloser(strings.NewReader(`{"error":{"code":"Boom","message":"` + sentinel + `"}}`)),
		Request:    &http.Request{Method: http.MethodGet, URL: vaultURL},
	})
	if !strings.Contains(answer.Error(), sentinel) {
		t.Fatal("the test's error should carry the vault's answer")
	}

	err := vaultError(answer)

	if !errors.Is(err, ErrVaultUnreachable) || strings.Contains(fmt.Sprintf("%v %+v", err, err), sentinel) {
		t.Errorf("error = %q, want %v without the vault's answer", err, ErrVaultUnreachable)
	}
}

// A failed sign-in's error holds the token endpoint's answer. The operator's error says only its status: a refusal is
// the credential's fault, anything else the vault's.
func TestVaultError_SaysOnlyTheStatusOfAFailedSignIn(t *testing.T) {
	for status, want := range map[int]error{
		http.StatusUnauthorized:       ErrCredentialInvalid,
		http.StatusServiceUnavailable: ErrVaultUnreachable,
	} {
		signIn := &azidentity.AuthenticationFailedError{RawResponse: &http.Response{
			StatusCode: status,
			Body:       io.NopCloser(strings.NewReader(`{"error_description":"` + sentinel + `"}`)),
			Request:    &http.Request{Method: http.MethodPost, URL: vaultURL},
		}}

		err := vaultError(fmt.Errorf("get a token: %w", signIn))

		if !errors.Is(err, want) || strings.Contains(fmt.Sprintf("%v %+v", err, err), sentinel) {
			t.Errorf("status %d: error = %q, want %v without the token endpoint's answer", status, err, want)
		}
	}
}
