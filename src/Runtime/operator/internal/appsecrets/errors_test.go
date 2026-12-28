package appsecrets

import (
	"context"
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

	err := vaultError(t.Context(), answer)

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

		err := vaultError(t.Context(), fmt.Errorf("get a token: %w", signIn))

		if !errors.Is(err, want) || strings.Contains(fmt.Sprintf("%v %+v", err, err), sentinel) {
			t.Errorf("status %d: error = %q, want %v without the token endpoint's answer", status, err, want)
		}
	}
}

// A request the client's own timeout stopped is a vault that did not answer. Only one the operator stopped, as when it
// shuts down, is canceled.
func TestVaultError_TellsATimeoutFromACancellation(t *testing.T) {
	timedOut := fmt.Errorf("get a page: %w", context.DeadlineExceeded)
	if err := vaultError(t.Context(), timedOut); !errors.Is(err, ErrVaultUnreachable) {
		t.Errorf("a timeout = %v, want %v", err, ErrVaultUnreachable)
	}

	ctx, cancel := context.WithCancel(t.Context())
	cancel()
	if err := vaultError(ctx, fmt.Errorf("get a page: %w", context.Canceled)); errors.Is(err, ErrVaultUnreachable) {
		t.Errorf("a cancellation = %v, want it as it is", err)
	}
}

var errRefused = errors.New("dial tcp: connection refused")

// A request that got no answer fails with its URL, query included. The operator's error keeps only why it failed.
func TestVaultError_LeavesOutTheURLOfARequestWithoutAnAnswer(t *testing.T) {
	noAnswer := fmt.Errorf("list a page: %w", &url.Error{
		Op:  "Get",
		URL: "https://ttd.vault.azure.net/secrets?api-version=2025-07-01&$skiptoken=page-2",
		Err: errRefused,
	})

	err := vaultError(t.Context(), noAnswer)

	printed := fmt.Sprintf("%v %+v", err, err)
	if !errors.Is(err, ErrVaultUnreachable) || strings.Contains(printed, "vault.azure.net") ||
		strings.Contains(printed, "skiptoken") || !strings.Contains(printed, "connection refused") {
		t.Errorf("error = %q, want %v with why it failed and without the URL", err, ErrVaultUnreachable)
	}
}
