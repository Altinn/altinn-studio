package cmd

import (
	"bytes"
	"encoding/json"
	"errors"
	"slices"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
)

func TestParseAppDatamodelGenerateFlagsAcceptsNamesAroundFlags(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name string
		args []string
	}{
		{name: "names first", args: []string{"model", "other", "--dry-run", "-p", "/app"}},
		{name: "flags first", args: []string{"--dry-run", "-p", "/app", "model", "other"}},
		{name: "interleaved", args: []string{"model", "--dry-run", "other", "--path", "/app"}},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			flags, help, err := parseAppDatamodelGenerateFlags(tt.args)
			if err != nil {
				t.Fatalf("parseAppDatamodelGenerateFlags() error = %v", err)
			}
			if help {
				t.Fatal("help = true, want false")
			}
			if !slices.Equal(flags.models, []string{"model", "other"}) {
				t.Fatalf("models = %q, want [model other]", flags.models)
			}
			if !flags.dryRun || flags.appPath != "/app" || flags.all {
				t.Fatalf("flags = %+v, want dry run for /app without --all", flags)
			}
		})
	}
}

func TestParseAppDatamodelGenerateFlagsAcceptsAll(t *testing.T) {
	t.Parallel()

	flags, _, err := parseAppDatamodelGenerateFlags([]string{"--all", "--json"})
	if err != nil {
		t.Fatalf("parseAppDatamodelGenerateFlags() error = %v", err)
	}
	if !flags.all || !flags.jsonOutput || len(flags.models) != 0 {
		t.Fatalf("flags = %+v, want --all and --json without names", flags)
	}
}

func TestParseAppDatamodelGenerateFlagsRejectsInvalidInput(t *testing.T) {
	t.Parallel()

	tests := []struct {
		want error
		name string
		args []string
	}{
		{name: "neither names nor all", args: []string{"--dry-run"}, want: ErrMissingArgument},
		{name: "names and all", args: []string{"model", "--all"}, want: ErrInvalidFlagValue},
		{name: "empty name", args: []string{""}, want: ErrInvalidFlagValue},
		{name: "path", args: []string{"App/models/model"}, want: ErrInvalidFlagValue},
		{name: "windows path", args: []string{`models\model`}, want: ErrInvalidFlagValue},
		{name: "parent", args: []string{".."}, want: ErrInvalidFlagValue},
		{name: "schema file", args: []string{"model.schema.json"}, want: ErrInvalidFlagValue},
		{name: "xsd file", args: []string{"model.xsd"}, want: ErrInvalidFlagValue},
		{name: "class file", args: []string{"model.CS"}, want: ErrInvalidFlagValue},
	}
	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			t.Parallel()

			_, _, err := parseAppDatamodelGenerateFlags(tt.args)
			if !errors.Is(err, tt.want) {
				t.Fatalf("parseAppDatamodelGenerateFlags(%q) error = %v, want %v", tt.args, err, tt.want)
			}
		})
	}
}

func TestParseAppDatamodelGenerateFlagsRejectsUnknownFlag(t *testing.T) {
	t.Parallel()

	if _, _, err := parseAppDatamodelGenerateFlags([]string{"model", "--force"}); err == nil {
		t.Fatal("parseAppDatamodelGenerateFlags() error = nil, want unknown flag error")
	}
}

func TestParseAppDatamodelGenerateFlagsReportsHelp(t *testing.T) {
	t.Parallel()

	for _, args := range [][]string{{"--help"}, {"model", "-h"}} {
		_, help, err := parseAppDatamodelGenerateFlags(args)
		if err != nil || !help {
			t.Fatalf("parseAppDatamodelGenerateFlags(%q) = help %v, error %v, want help", args, help, err)
		}
	}
}

func TestRunDatamodelGeneratePrintsHelp(t *testing.T) {
	t.Parallel()

	command, out, _ := newDatamodelCommand(t, studioctlserver.DataModelGenerateResult{})
	if err := command.Run(t.Context(), []string{"datamodel", "generate", "--help"}); err != nil {
		t.Fatalf("Run() error = %v", err)
	}
	if !strings.Contains(out.String(), "app datamodel generate <name>... | --all") {
		t.Fatalf("output = %q, want generate usage", out.String())
	}
}

func TestRunDatamodelGenerateSendsRequestFromFlags(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	command, _, server := newDatamodelCommand(t, studioctlserver.DataModelGenerateResult{})

	err := command.Run(t.Context(), []string{"datamodel", "generate", "model", "-p", appRoot, "--dry-run", "other"})
	if err != nil {
		t.Fatalf("Run() error = %v", err)
	}

	got := server.dataModelRequest
	if got == nil {
		t.Fatal("GenerateDataModels() was not called")
	}
	if got.ProjectFolder != appRoot || !got.DryRun || got.All || !slices.Equal(got.Models, []string{"model", "other"}) {
		t.Fatalf("request = %+v, want models model and other in %s as a dry run", got, appRoot)
	}
}

func TestRunDatamodelGeneratePrintsJSON(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	result := studioctlserver.DataModelGenerateResult{
		DryRun: false,
		Models: []studioctlserver.DataModelResult{
			{
				Name: "model",
				Files: []studioctlserver.DataModelFile{
					{Path: "App/models/model.cs", Status: studioctlserver.DataModelFileUpdated},
				},
				DataType: &studioctlserver.DataModelDataType{
					ID:       "model",
					ClassRef: "Altinn.App.Models.model.model",
					Status:   studioctlserver.DataModelDataTypeUnchanged,
				},
				Error: nil,
			},
		},
	}
	command, out, server := newDatamodelCommand(t, result)

	if err := command.Run(
		t.Context(),
		[]string{"datamodel", "generate", "--all", "--json", "-p", appRoot},
	); err != nil {
		t.Fatalf("Run() error = %v", err)
	}
	if !server.dataModelRequest.All || len(server.dataModelRequest.Models) != 0 {
		t.Fatalf("request = %+v, want --all without names", server.dataModelRequest)
	}

	var got studioctlserver.DataModelGenerateResult
	if err := json.Unmarshal([]byte(strings.TrimSpace(out.String())), &got); err != nil {
		t.Fatalf("json.Unmarshal(%q) error = %v", out.String(), err)
	}
	if len(got.Models) != 1 || got.Models[0].DataType == nil ||
		got.Models[0].DataType.ClassRef != "Altinn.App.Models.model.model" {
		t.Fatalf("output = %+v, want the server's result", got)
	}
}

func TestRunDatamodelGenerateFailsWhenAModelFailed(t *testing.T) {
	t.Parallel()

	appRoot := writeEnvCommandApp(t)
	result := studioctlserver.DataModelGenerateResult{
		DryRun: false,
		Models: []studioctlserver.DataModelResult{
			{Name: "model", Files: nil, DataType: nil, Error: nil},
			{
				Name:     "broken",
				Files:    nil,
				DataType: nil,
				Error:    &studioctlserver.DataModelError{Code: "DM_01", Message: "Csharp compilation failed."},
			},
		},
	}
	command, out, _ := newDatamodelCommand(t, result)

	err := command.Run(t.Context(), []string{"datamodel", "generate", "--all", "--json", "-p", appRoot})
	if !errors.Is(err, errDataModelGenerateFailed) {
		t.Fatalf("Run() error = %v, want %v", err, errDataModelGenerateFailed)
	}
	if !strings.Contains(err.Error(), "broken") || strings.Contains(err.Error(), "model,") {
		t.Fatalf("Run() error = %v, want only the failed model named", err)
	}
	if !strings.Contains(out.String(), `"code":"DM_01"`) {
		t.Fatalf("output = %q, want the result printed before the error", out.String())
	}
}

func TestRunDatamodelGenerateRequiresApp(t *testing.T) {
	t.Parallel()

	command, _, server := newDatamodelCommand(t, studioctlserver.DataModelGenerateResult{})
	err := command.Run(t.Context(), []string{"datamodel", "generate", "model", "-p", t.TempDir()})
	if !errors.Is(err, ErrNoAppFound) {
		t.Fatalf("Run() error = %v, want %v", err, ErrNoAppFound)
	}
	if server.dataModelRequest != nil {
		t.Fatal("GenerateDataModels() was called without an app")
	}
}

func TestRunDatamodelRejectsUnknownSubcommand(t *testing.T) {
	t.Parallel()

	command, _, _ := newDatamodelCommand(t, studioctlserver.DataModelGenerateResult{})
	if err := command.Run(t.Context(), []string{"datamodel", "validate"}); !errors.Is(err, ErrUnknownSubcommand) {
		t.Fatalf("Run() error = %v, want %v", err, ErrUnknownSubcommand)
	}
}

func newDatamodelCommand(
	t *testing.T,
	result studioctlserver.DataModelGenerateResult,
) (*AppCommand, *bytes.Buffer, *fakeStudioctlServerClient) {
	t.Helper()

	command, out := newEnvCommand(t)
	server := &fakeStudioctlServerClient{dataModelResult: result}
	command.server = studioctlServerAccess{cfg: command.cfg, client: server, ensureStarted: nil}
	return command, out, server
}
