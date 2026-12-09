package app

import (
	"fmt"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// dataModelStatusWidth keeps the status column as wide as its widest word, "unchanged", in every model's
// group, so the columns line up across models.
const dataModelStatusWidth = len(studioctlserver.DataModelFileUnchanged)

const dataModelErrorLabel = "error"

// PrintDataModelResult prints, per model, the files generation touched and their status, the model's data type
// and the other data types that got its class reference, or why the model could not be generated. For example:
//
//	Dry run: nothing was written.
//	model
//	 created    App/models/model.xsd
//	 unchanged  App/models/model.schema.json
//	 updated    data type model (Altinn.App.Models.New.New)
//	 updated    data type copy (Altinn.App.Models.New.New)
//	other
//	 error      DM_01 Csharp compilation failed.
//	            (12,5): error CS1002: ; expected
func PrintDataModelResult(out *ui.Output, result studioctlserver.DataModelGenerateResult) {
	if result.DryRun {
		out.Println("Dry run: nothing was written.")
	}
	if len(result.Models) == 0 {
		out.Println("No data model schemas in App/models.")
		return
	}

	table := ui.NewTable(
		ui.NewColumn("").WithWidth(dataModelStatusWidth),
		ui.NewColumn(""),
	).Indent(1)

	for _, model := range result.Models {
		table.Section(model.Name)
		for _, file := range model.Files {
			label, labelStyle, textStyle := dataModelFileStyle(file.Status)
			table.Row(ui.Cell{Text: label, Style: labelStyle}, ui.Cell{Text: file.Path, Style: textStyle})
		}
		if model.DataType != nil {
			dataModelDataTypeRow(table, *model.DataType)
		}
		for _, dataType := range model.OtherDataTypes {
			dataModelDataTypeRow(table, dataType)
		}
		if model.Error != nil {
			table.Row(ui.ErrorText(dataModelErrorLabel), ui.Text(model.Error.Code+" "+model.Error.Message))
			for _, detail := range model.Error.Details {
				for _, line := range splitByNewLines(detail) {
					table.Row(ui.Empty(), ui.Dim(line))
				}
			}
		}
	}

	out.RenderTable(table)
}

func dataModelFileStyle(status studioctlserver.DataModelFileStatus) (string, ui.CellStyle, ui.CellStyle) {
	switch status {
	case studioctlserver.DataModelFileCreated, studioctlserver.DataModelFileUpdated:
		return string(status), ui.CellStyleSuccess, ui.CellStyleDefault
	case studioctlserver.DataModelFileDeleted:
		return string(status), ui.CellStyleWarning, ui.CellStyleDefault
	case studioctlserver.DataModelFileUnchanged:
		return string(status), ui.CellStyleDim, ui.CellStyleDim
	default:
		return string(status), ui.CellStyleInfo, ui.CellStyleDefault
	}
}

func dataModelDataTypeRow(table *ui.Table, dataType studioctlserver.DataModelDataType) {
	label, labelStyle, textStyle := dataModelDataTypeStyle(dataType.Status)
	table.Row(
		ui.Cell{Text: label, Style: labelStyle},
		ui.Cell{Text: fmt.Sprintf("data type %s (%s)", dataType.ID, dataType.ClassRef), Style: textStyle},
	)
}

func dataModelDataTypeStyle(status studioctlserver.DataModelDataTypeStatus) (string, ui.CellStyle, ui.CellStyle) {
	switch status {
	case studioctlserver.DataModelDataTypeAdded, studioctlserver.DataModelDataTypeUpdated:
		return string(status), ui.CellStyleSuccess, ui.CellStyleDefault
	case studioctlserver.DataModelDataTypeUnchanged:
		return string(status), ui.CellStyleDim, ui.CellStyleDim
	default:
		return string(status), ui.CellStyleInfo, ui.CellStyleDefault
	}
}
