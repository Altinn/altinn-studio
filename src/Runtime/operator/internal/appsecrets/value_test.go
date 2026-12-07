package appsecrets_test

import (
	"bytes"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/url"
	"strings"
	"testing"

	"github.com/go-logr/zapr"
	"go.uber.org/zap"
	"go.uber.org/zap/zapcore"

	"altinn.studio/common/domain/app"
	"altinn.studio/operator/internal/appsecrets"
	"altinn.studio/operator/internal/fakes"
)

// TestValues_NeverPrint checks every way a value or a file could reach a log record, a span or an error: fmt's verbs,
// a struct that holds one in an unexported field, JSON, slog and the operator's logger.
func TestValues_NeverPrint(t *testing.T) {
	vault := fakes.NewFakeKeyVaultClient()
	vault.SetSecret("myapp--ApiKey", sentinel)
	reader := appsecrets.NewVault(vault.Client())
	listing, err := reader.List(t.Context())
	if err != nil {
		t.Fatal(err)
	}
	file, err := listing.File(t.Context(), app.MustParseName("myapp"), nil)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(file.Content()), sentinel) {
		t.Fatal("the file should hold the value")
	}

	type holder struct {
		reader *appsecrets.Vault
		file   appsecrets.File
	}
	printed := []any{file, &file, holder{reader: reader, file: file}, reader, listing}
	var out bytes.Buffer
	for _, value := range printed {
		for _, verb := range []string{"%v", "%+v", "%#v", "%s", "%q", "%x"} {
			fmt.Fprintf(&out, verb+"\n", value)
		}
		encoded, err := json.Marshal(value)
		if err != nil {
			t.Fatal(err)
		}
		out.Write(encoded)
	}

	slog.New(slog.NewJSONHandler(&out, nil)).Info("file", "file", file, "reader", reader)

	zapLogger := zap.New(zapcore.NewCore(
		zapcore.NewJSONEncoder(zap.NewProductionEncoderConfig()), zapcore.AddSync(&out), zapcore.DebugLevel,
	))
	zapr.NewLogger(zapLogger).Info("file", "file", file, "reader", reader, "listing", listing)

	if strings.Contains(out.String(), sentinel) {
		t.Errorf("a value was printed:\n%s", out.String())
	}
}

func mustURL(t *testing.T) *url.URL {
	t.Helper()
	parsed, err := url.Parse("https://fake.vault.azure.net/secrets/myapp--ApiKey")
	if err != nil {
		t.Fatal(err)
	}
	return parsed
}
