package app

import (
	"bytes"
	"io"
	"slices"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/osutil"
	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func renderedDataModelLines(t *testing.T, result studioctlserver.DataModelGenerateResult) []string {
	t.Helper()
	t.Setenv("NO_COLOR", "1")

	var stdout bytes.Buffer
	PrintDataModelResult(ui.NewOutput(&stdout, io.Discard, false), result)
	rendered := strings.TrimSuffix(stdout.String(), osutil.LineBreak)
	return strings.Split(rendered, osutil.LineBreak)
}

func generatedModel() studioctlserver.DataModelResult {
	return studioctlserver.DataModelResult{
		Name: "model",
		Files: []studioctlserver.DataModelFile{
			{Path: "App/models/model.schema.json", Status: studioctlserver.DataModelFileUnchanged},
			{Path: "App/models/model.cs", Status: studioctlserver.DataModelFileUpdated},
			{Path: "App/models/model.xsd", Status: studioctlserver.DataModelFileCreated},
			{Path: "App/models/model.metadata.json", Status: studioctlserver.DataModelFileDeleted},
			{Path: "App/config/applicationmetadata.json", Status: studioctlserver.DataModelFileUpdated},
		},
		DataType: &studioctlserver.DataModelDataType{
			ID:       "model",
			ClassRef: "Altinn.App.Models.model.model",
			Status:   studioctlserver.DataModelDataTypeAdded,
		},
		OtherDataTypes: nil,
		Error:          nil,
	}
}

func TestPrintDataModelResultRendersFilesAndDataType(t *testing.T) {
	got := renderedDataModelLines(t, studioctlserver.DataModelGenerateResult{
		DryRun: false,
		Models: []studioctlserver.DataModelResult{generatedModel()},
	})

	want := []string{
		"model",
		" unchanged  App/models/model.schema.json",
		" updated    App/models/model.cs",
		" created    App/models/model.xsd",
		" deleted    App/models/model.metadata.json",
		" updated    App/config/applicationmetadata.json",
		" added      data type model (Altinn.App.Models.model.model)",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestPrintDataModelResultRendersOtherDataTypesAfterTheModelsOwn(t *testing.T) {
	model := generatedModel()
	model.Files = nil
	model.DataType = &studioctlserver.DataModelDataType{
		ID:       "model",
		ClassRef: "Altinn.App.Models.New.New",
		Status:   studioctlserver.DataModelDataTypeUpdated,
	}
	model.OtherDataTypes = []studioctlserver.DataModelDataType{
		{ID: "copy", ClassRef: "Altinn.App.Models.New.New", Status: studioctlserver.DataModelDataTypeUpdated},
	}
	got := renderedDataModelLines(t, studioctlserver.DataModelGenerateResult{
		DryRun: false,
		Models: []studioctlserver.DataModelResult{model},
	})

	want := []string{
		"model",
		" updated    data type model (Altinn.App.Models.New.New)",
		" updated    data type copy (Altinn.App.Models.New.New)",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestPrintDataModelResultSaysDryRunOnce(t *testing.T) {
	got := renderedDataModelLines(t, studioctlserver.DataModelGenerateResult{
		DryRun: true,
		Models: []studioctlserver.DataModelResult{generatedModel(), generatedModel()},
	})

	if got[0] != "Dry run: nothing was written." {
		t.Errorf("first line = %q, want the dry run line", got[0])
	}
	count := 0
	for _, line := range got {
		if strings.Contains(line, "Dry run") {
			count++
		}
	}
	if count != 1 {
		t.Errorf("dry run lines = %d, want 1 in %q", count, got)
	}
}

func TestPrintDataModelResultRendersFailedModel(t *testing.T) {
	got := renderedDataModelLines(t, studioctlserver.DataModelGenerateResult{
		DryRun: false,
		Models: []studioctlserver.DataModelResult{
			{
				Name:     "broken",
				Files:    nil,
				DataType: nil,
				Error: &studioctlserver.DataModelError{
					Code:    "DM_01",
					Message: "Csharp compilation failed.",
					Details: []string{"(12,5): error CS1002: ; expected", "first\nsecond"},
				},
			},
		},
	})

	want := []string{
		"broken",
		" error      DM_01 Csharp compilation failed.",
		"            (12,5): error CS1002: ; expected",
		"            first",
		"            second",
	}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}

func TestPrintDataModelResultSaysWhenThereAreNoModels(t *testing.T) {
	got := renderedDataModelLines(t, studioctlserver.DataModelGenerateResult{DryRun: false, Models: nil})

	want := []string{"No data model schemas in App/models."}
	if !slices.Equal(got, want) {
		t.Errorf("lines = %q, want %q", got, want)
	}
}
