package appsecrets_test

import (
	"bytes"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"testing"

	"github.com/Azure/azure-sdk-for-go/sdk/azcore/runtime"

	"altinn.studio/common/domain/app"

	"altinn.studio/operator/internal/appsecrets"
	"altinn.studio/operator/internal/fakes"
)

const sentinel = "sentinel-value-that-must-not-leak"

func TestList_ReadsEveryPage(t *testing.T) {
	vault := fakes.NewFakeKeyVaultClient()
	for i := range 60 {
		vault.SetSecret(fmt.Sprintf("myapp--Key%02d", i), "value")
	}

	listing, err := appsecrets.NewVault(vault.Client()).List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	if got := len(listing.Names()); got != 60 {
		t.Errorf("listed %d secrets, want 60", got)
	}
}

func TestList_FailsWhenAPageFails(t *testing.T) {
	for _, tt := range []struct {
		pageError error
		want      error
		name      string
	}{
		{name: "refused", pageError: fakes.ForbiddenError(), want: appsecrets.ErrVaultRefused},
		{name: "throttled", pageError: fakes.ThrottledError(), want: appsecrets.ErrVaultThrottled},
		{name: "server error", pageError: fakes.ServerError(), want: appsecrets.ErrVaultUnreachable},
		{name: "no answer", pageError: fakes.TransientError(), want: appsecrets.ErrVaultUnreachable},
	} {
		t.Run(tt.name, func(t *testing.T) {
			vault := fakes.NewFakeKeyVaultClient()
			for i := range 30 {
				vault.SetSecret(fmt.Sprintf("Shared%02d", i), "value")
			}
			vault.SetListError(1, tt.pageError)

			listing, err := appsecrets.NewVault(vault.Client()).List(t.Context())
			if !errors.Is(err, tt.want) || listing != nil {
				t.Errorf("List() = %v, %v, want no listing and %v", listing, err, tt.want)
			}
		})
	}
}

func TestFile_ReadsAValueAgainOnlyWhenItChanges(t *testing.T) {
	vault := fakes.NewFakeKeyVaultClient()
	vault.SetSecret("myapp--ApiKey", "first")
	reader := appsecrets.NewVault(vault.Client())

	for range 2 {
		assertFile(t, reader, app.MustParseName("myapp"), nil, `{"ApiKey":"first"}`)
	}
	if got := vault.Gets("myapp--ApiKey"); got != 1 {
		t.Errorf("read the secret %d times, want 1", got)
	}

	vault.SetSecret("myapp--ApiKey", "second")
	assertFile(t, reader, app.MustParseName("myapp"), nil, `{"ApiKey":"second"}`)
	if got := vault.Gets("myapp--ApiKey"); got != 2 {
		t.Errorf("read the secret %d times, want 2", got)
	}
}

func TestFile_LeavesOutASecretDeletedAfterTheListing(t *testing.T) {
	vault := fakes.NewFakeKeyVaultClient()
	vault.SetSecret("myapp--ApiKey", "own")
	vault.SetSecret("Shared-ApiKey", "shared")
	listing, err := appsecrets.NewVault(vault.Client()).List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	vault.DeleteSecret("myapp--ApiKey")
	vault.DeleteSecret("Shared-ApiKey")

	file, err := listing.File(t.Context(), app.MustParseName("myapp"), &app.Secrets{Names: []string{"Shared-ApiKey"}})
	if err != nil {
		t.Fatal(err)
	}
	if string(file.Content()) != "{}" || len(file.Missing) != 1 {
		t.Errorf("file = %s, missing %v, want {} and Shared-ApiKey missing", file.Content(), file.Missing)
	}
}

func TestFile_FailsOnlyTheAppsThatReadAnUnreadableSecret(t *testing.T) {
	for _, tt := range []struct {
		getError error
		want     error
		name     string
	}{
		{name: "refused", getError: fakes.ForbiddenError(), want: appsecrets.ErrVaultRefused},
		{name: "throttled", getError: fakes.ThrottledError(), want: appsecrets.ErrVaultThrottled},
		{name: "server error", getError: fakes.ServerError(), want: appsecrets.ErrVaultUnreachable},
		{name: "no answer", getError: fakes.TransientError(), want: appsecrets.ErrVaultUnreachable},
	} {
		t.Run(tt.name, func(t *testing.T) {
			vault := fakes.NewFakeKeyVaultClient()
			vault.SetSecret("Shared-ApiKey", "shared")
			vault.SetSecret("myapp--ApiKey", "own")
			vault.SetSecret("otherapp--ApiKey", "other")
			vault.SetError("Shared-ApiKey", tt.getError)
			reader := appsecrets.NewVault(vault.Client())
			listing, err := reader.List(t.Context())
			if err != nil {
				t.Fatal(err)
			}

			for range 2 {
				_, err = listing.File(
					t.Context(),
					app.MustParseName("myapp"),
					&app.Secrets{Names: []string{"Shared-ApiKey"}},
				)
				if !errors.Is(err, appsecrets.ErrSecretUnreadable) || !errors.Is(err, tt.want) {
					t.Errorf("File() = %v, want %v and %v", err, appsecrets.ErrSecretUnreadable, tt.want)
				}
			}
			if got := vault.Gets("Shared-ApiKey"); got != 1 {
				t.Errorf("read the failing secret %d times from one listing, want 1", got)
			}
			if _, err := listing.File(t.Context(), app.MustParseName("otherapp"), nil); err != nil {
				t.Errorf("an app that does not read the secret: %v", err)
			}

			vault.ClearError("Shared-ApiKey")
			assertFile(t, reader, app.MustParseName("myapp"), &app.Secrets{Names: []string{"Shared-ApiKey"}},
				`{"ApiKey":"own","Shared-ApiKey":"shared"}`)
		})
	}
}

func TestErrors_NeverCarryTheVaultsResponse(t *testing.T) {
	answer := &http.Response{
		StatusCode: http.StatusInternalServerError,
		Header:     http.Header{"Content-Type": {"application/json"}},
		Body:       io.NopCloser(strings.NewReader(`{"error":{"code":"Boom","message":"` + sentinel + `"}}`)),
		Request:    &http.Request{Method: http.MethodGet, URL: mustURL(t)},
	}
	responseError := runtime.NewResponseError(answer)
	if !strings.Contains(responseError.Error(), sentinel) {
		t.Fatal("the test's error should carry the vault's response")
	}

	vault := fakes.NewFakeKeyVaultClient()
	vault.SetSecret("myapp--ApiKey", sentinel)
	vault.SetError("myapp--ApiKey", responseError)
	listing, err := appsecrets.NewVault(vault.Client()).List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	_, err = listing.File(t.Context(), app.MustParseName("myapp"), nil)

	vault.SetListError(0, responseError)
	_, listErr := appsecrets.NewVault(vault.Client()).List(t.Context())

	for _, err := range []error{err, listErr} {
		if err == nil || strings.Contains(err.Error(), sentinel) ||
			strings.Contains(fmt.Sprintf("%+v", err), sentinel) {
			t.Errorf("error %q carries the vault's response", err)
		}
	}
}

func assertFile(t *testing.T, reader *appsecrets.Vault, appName app.Name, secrets *app.Secrets, want string) {
	t.Helper()
	listing, err := reader.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	file, err := listing.File(t.Context(), appName, secrets)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(file.Content(), []byte(want)) {
		t.Errorf("file = %s, want %s", file.Content(), want)
	}
}
