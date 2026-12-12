package app

import (
	"bytes"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

func TestLayoutDecisionsHaveClientGuidance(t *testing.T) {
	t.Parallel()
	const ambiguous = "task.defaultDataType.ambiguous"
	for _, tc := range []struct{ code, action, want string }{
		{"task.defaultDataType.missing", "connectDataModel", `layout set "main"`},
		{"task.defaultDataType.unavailable", "connectDataModel", "applicationmetadata.json"},
		{"task.defaultDataType.notFound", "connectDataModel", `"MainModel"`},
		{"task.defaultDataType.process", "connectDataModel", "process.bpmn"},
		{"task.defaultDataType.unknownTaskType", "checkTaskType", "custom task"},
		{"task.defaultDataType.conflict", "connectDataModel", "Settings.json"},
		{"task.defaultDataType.duplicateId", "resolveDuplicateDataType", "unique ID"},
		{ambiguous, "checkLayoutFolderName", "folder name"},
		{ambiguous, "resolveSettingsPath", "Settings.json"},
		{ambiguous, "deduplicateLayoutSet", "unique ID"},
		{ambiguous, "resolveLayoutMapping", "same folder"},
		{ambiguous, "avoidSourceOverwrite", "source of another"},
		{ambiguous, "resolveDestination", "occupies the destination"},
		{ambiguous, "restoreLayoutFolder", `layout set "main"`},
		{ambiguous, "reconcileFolders", `"Task_1"`},
		{"layout.mapping.invalid", "resolveLayoutMapping", "layout-sets.json"},
		{"layout.settings.conflict", "reconcileGlobalSettings", "uiSettings"},
	} {
		f := studioctlserver.UpgradeFinding{
			Topic: "Task settings", Code: tc.code, ActionID: tc.action, Subject: "Task_1",
			Evidence: []studioctlserver.UpgradeEvidence{{
				Layout: &studioctlserver.LayoutSetLocation{LayoutSetID: "main", DataType: "MainModel"},
			}},
		}
		title, guidance := findingText(f)
		if title == "" || title == f.Code || !strings.Contains(guidance, tc.want) {
			t.Errorf("%s/%s: got %q and %q, want guidance containing %q", tc.code, tc.action, title, guidance, tc.want)
		}
	}
}

func TestSubformReviewUsesOriginalMappingOnlyInDetails(t *testing.T) {
	t.Parallel()
	for _, layoutType := range []string{"subform", ""} {
		report := &studioctlserver.UpgradeReport{
			Kind: "v9", Mode: "preview", Outcome: "manual",
			Findings: []studioctlserver.UpgradeFinding{{
				Topic: "Task settings", Code: "layout.subform.task", ActionID: "reviewSubform",
				Subject: "Task_2", Severity: "manual", Disposition: "manual",
				Evidence: []studioctlserver.UpgradeEvidence{{
					Path:   "App/ui/layout-sets.json",
					Layout: &studioctlserver.LayoutSetLocation{LayoutSetID: "children", Type: layoutType},
				}},
			}},
		}
		var stdout, stderr bytes.Buffer
		out := ui.NewOutput(&stdout, &stderr, false)
		printUpgradeSummary(out, report, compact)
		if got := stdout.String(); !strings.Contains(got, "Check the task UI (Task_2)") ||
			strings.Contains(got, "children") {
			t.Errorf("unexpected summary %q", got)
		}
		stdout.Reset()
		printUpgradeSummary(out, report, offline)
		got := stdout.String()
		if !strings.Contains(got, `copy "App/ui/children" to "App/ui/Task_2"`) ||
			strings.Contains(got, `Remove "type"`) != (layoutType != "") {
			t.Errorf("unexpected details for type %q: %s", layoutType, got)
		}
	}
}

func TestLayoutUnknownCodesAndActionsRemainReadable(t *testing.T) {
	t.Parallel()
	for _, code := range []string{"layout.future", "task.defaultDataType.ambiguous"} {
		f := studioctlserver.UpgradeFinding{
			Topic:    "Task settings",
			Code:     code,
			ActionID: "future",
			Guidance: "from report",
		}
		if title, guidance := layoutText(f); title != code || guidance != f.Guidance {
			t.Errorf("lost unknown layout finding: %q %q", title, guidance)
		}
	}
}

func TestLayoutMappingCollisionShowsEachDeclaration(t *testing.T) {
	t.Parallel()
	report := &studioctlserver.UpgradeReport{
		Kind: "v9", Mode: "preview", Outcome: "manual",
		Findings: []studioctlserver.UpgradeFinding{{
			Topic: "Task settings", Code: "task.defaultDataType.ambiguous", ActionID: "resolveLayoutMapping",
			Subject: "Task_1", Severity: "manual", Disposition: "manual",
			Evidence: []studioctlserver.UpgradeEvidence{
				{
					Path:   "App/ui/layout-sets.json",
					Layout: &studioctlserver.LayoutSetLocation{LayoutSetID: "first", DataType: "one"},
				},
				{
					Path:   "App/ui/layout-sets.json",
					Layout: &studioctlserver.LayoutSetLocation{LayoutSetID: "second", DataType: "two"},
				},
			},
		}},
	}
	var stdout, stderr bytes.Buffer
	printUpgradeSummary(ui.NewOutput(&stdout, &stderr, false), report, offline)
	for _, want := range []string{`"first"  dataType="one"`, `"second"  dataType="two"`} {
		if !strings.Contains(stdout.String(), want) {
			t.Errorf("missing %q in %q", want, stdout.String())
		}
	}
}
