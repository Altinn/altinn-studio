package studioctlserver

import (
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"mime"
	"net/http"
)

const (
	upgradeStreamType = "application/x-ndjson"
	// UpgradeReportVersion identifies the common CLI and server report contract.
	UpgradeReportVersion = 1
)

var (
	errPreviewUnsupported = errors.New("studioctl-server does not support upgrade preview")
	errIncompleteUpgrade  = errors.New("invalid or incomplete upgrade response, completion unknown")
)

// UpgradeReport is the durable, structured subset. Never persist free-form server output or steps.
type UpgradeReport struct {
	EvidenceHashes  map[string]string `json:"evidenceHashes"`
	RunID           string            `json:"runId"`
	EngineVersion   string            `json:"engineVersion,omitempty"`
	Mode            string            `json:"mode"`
	Kind            string            `json:"kind"`
	SourceDigest    string            `json:"sourceDigest"`
	CandidateDigest string            `json:"candidateDigest"`
	Target          string            `json:"target"`
	Outcome         string            `json:"outcome"`
	Changes         []UpgradeChange   `json:"changes"`
	Findings        []UpgradeFinding  `json:"findings"`
	Checks          []UpgradeCheck    `json:"checks"`
	SchemaVersion   int               `json:"schemaVersion"`
}

// Preview indicates whether the run proposed changes without applying them.
func (r *UpgradeReport) Preview() bool {
	return r.Mode == "preview"
}

// UpgradeChange distinguishes proposed edits from actual effects.
type UpgradeChange struct {
	Path       string   `json:"path"`
	Operation  string   `json:"operation"`
	BeforeHash *string  `json:"beforeHash"`
	AfterHash  *string  `json:"afterHash"`
	Owners     []string `json:"owners"`
	Applied    bool     `json:"applied"`
	Staged     bool     `json:"staged"`
}

// UpgradeFinding represents one decision with zero or more supporting locations.
type UpgradeFinding struct {
	Disposition string            `json:"disposition,omitempty"`
	RuleID      string            `json:"ruleId,omitempty"`
	Code        string            `json:"code"`
	Topic       string            `json:"topic"`
	ActionID    string            `json:"actionId"`
	Subject     string            `json:"subject"`
	Severity    string            `json:"severity"`
	Title       string            `json:"title,omitempty"`
	Guidance    string            `json:"guidance,omitempty"`
	Evidence    []UpgradeEvidence `json:"evidence"`
}

// UpgradeEvidence locates a finding relative to the app root.
type UpgradeEvidence struct {
	Layout        *LayoutSetLocation     `json:"layout,omitempty"`
	PackageTarget *PackageTargetLocation `json:"packageTarget,omitempty"`
	Binding       *TaskBindingLocation   `json:"binding,omitempty"`
	Path          string                 `json:"path"`
	Symbol        string                 `json:"symbol"`
	Line          int                    `json:"line"`
}

// LayoutSetLocation preserves the declaration that maps a layout to a task or UI folder.
type LayoutSetLocation struct {
	LayoutSetID string `json:"layoutSetId"`
	DataType    string `json:"dataType,omitempty"`
	Type        string `json:"type,omitempty"`
}

// PackageTargetLocation identifies the dependency query without exposing feed URLs or tool output.
type PackageTargetLocation struct {
	ExitCode       *int   `json:"exitCode,omitempty"`
	MinimumVersion string `json:"minimumVersion"`
	PackageID      string `json:"packageId,omitempty"`
	SourceVersion  string `json:"sourceVersion,omitempty"`
	MajorVersion   int    `json:"majorVersion"`
}

// TaskBindingLocation describes a declaration at [Start, End) in the decoded source,
// using UTF-16 offsets without the encoding preamble, as in the app analyzer.
type TaskBindingLocation struct {
	DataTypeID    string   `json:"dataTypeId,omitempty"`
	TaskID        string   `json:"taskId,omitempty"`
	DiagnosticID  string   `json:"diagnosticId,omitempty"`
	TaskIDs       []string `json:"taskIds,omitzero"`
	DataTypeIndex int      `json:"dataTypeIndex"`
	Start         int      `json:"start"`
	End           int      `json:"end"`
}

// UpgradeCheck records the coverage of one verification step.
type UpgradeCheck struct {
	Code         string   `json:"code,omitempty"`
	BlockedBy    string   `json:"blockedBy,omitempty"`
	Name         string   `json:"name"`
	Status       string   `json:"status"`
	Reason       string   `json:"reason"`
	BlockedRules []string `json:"blockedRules,omitempty"`
}

// UpgradeProgress describes the current activity of an in-flight upgrade.
type UpgradeProgress struct {
	RunID    string `json:"runId"`
	RuleID   string `json:"ruleId,omitempty"`
	Phase    string `json:"phase"`
	Activity string `json:"activity"`
	Sequence int    `json:"sequence"`
}

// A missing or null exit code must never be mistaken for success.
type wireUpgradeResult struct {
	*AppUpgradeResult

	Code *int `json:"exitCode"`
}

type upgradeFrame struct {
	RuleID        string             `json:"ruleId,omitempty"`
	Result        *wireUpgradeResult `json:"result"`
	Phase         string             `json:"phase"`
	Activity      string             `json:"activity"`
	Type          string             `json:"type"`
	RunID         string             `json:"runId"`
	SchemaVersion int                `json:"schemaVersion"`
	Sequence      int                `json:"sequence"`
}

func (r *wireUpgradeResult) checked() (AppUpgradeResult, error) {
	if r == nil || r.AppUpgradeResult == nil || r.Code == nil || *r.Code < 0 || *r.Code > AppUpgradeExitManualRequired {
		return AppUpgradeResult{}, errIncompleteUpgrade
	}
	r.ExitCode = *r.Code
	return *r.AppUpgradeResult, nil
}

func decodeUpgradeResponse(resp *http.Response, upgrade AppUpgrade) (AppUpgradeResult, error) {
	decoder := json.NewDecoder(resp.Body)
	// The request selects the contract. A plain object after a v9 POST gives
	// us no authoritative report. Never retry the request to negotiate a format.
	if upgrade.Kind == "v9" || upgrade.Preview {
		mediaType, _, err := mime.ParseMediaType(resp.Header.Get("Content-Type"))
		if err != nil || mediaType != upgradeStreamType {
			return AppUpgradeResult{}, errIncompleteUpgrade
		}
		return decodeUpgradeStream(decoder, upgrade)
	}
	var result wireUpgradeResult
	if err := decoder.Decode(&result); err != nil {
		return AppUpgradeResult{}, fmt.Errorf("%w: %w", errIncompleteUpgrade, err)
	}
	if err := decoder.Decode(new(json.RawMessage)); !errors.Is(err, io.EOF) {
		return AppUpgradeResult{}, errIncompleteUpgrade
	}
	return result.checked()
}

func decodeUpgradeStream(decoder *json.Decoder, upgrade AppUpgrade) (AppUpgradeResult, error) {
	var runID string
	var sequence int
	for {
		var frame upgradeFrame
		if err := decoder.Decode(&frame); err != nil {
			return AppUpgradeResult{}, fmt.Errorf("%w: %w", errIncompleteUpgrade, err)
		}
		if frame.SchemaVersion != UpgradeReportVersion || frame.RunID == "" || runID != "" && frame.RunID != runID {
			return AppUpgradeResult{}, errIncompleteUpgrade
		}
		runID = frame.RunID
		switch frame.Type {
		case "progress":
			if frame.Sequence <= sequence || frame.Result != nil || frame.Phase == "" || frame.Activity == "" {
				return AppUpgradeResult{}, errIncompleteUpgrade
			}
			sequence = frame.Sequence
			if upgrade.OnProgress != nil {
				upgrade.OnProgress(UpgradeProgress{
					RunID:    frame.RunID,
					Sequence: frame.Sequence,
					Phase:    frame.Phase,
					Activity: frame.Activity,
					RuleID:   frame.RuleID,
				})
			}
		case "result":
			if err := decoder.Decode(new(json.RawMessage)); !errors.Is(err, io.EOF) {
				return AppUpgradeResult{}, errIncompleteUpgrade
			}
			return frame.finalResult(upgrade)
		default:
			return AppUpgradeResult{}, errIncompleteUpgrade
		}
	}
}

func (f *upgradeFrame) finalResult(upgrade AppUpgrade) (AppUpgradeResult, error) {
	result, err := f.Result.checked()
	if err != nil {
		return AppUpgradeResult{}, err
	}
	report := result.Report
	if !report.Valid() || report.RunID != f.RunID || report.Kind != upgrade.Kind ||
		report.Preview() != upgrade.Preview || report.exitCode() != result.ExitCode {
		return AppUpgradeResult{}, errIncompleteUpgrade
	}
	return result, nil
}

// Valid checks the same report invariants on the wire and in saved history.
func (r *UpgradeReport) Valid() bool {
	if r == nil || r.SchemaVersion != UpgradeReportVersion || r.RunID == "" || r.Kind == "" ||
		(r.Mode != "apply" && !r.Preview()) || r.exitCode() < 0 {
		return false
	}
	for _, change := range r.Changes {
		// A preview cannot publish files. Staging implies the file was applied.
		if change.Path == "" || change.Applied && r.Preview() || change.Staged && !change.Applied {
			return false
		}
	}
	return true
}

func (r *UpgradeReport) exitCode() int {
	switch r.Outcome {
	case "completed":
		return AppUpgradeExitSuccess
	case "unsupported":
		return AppUpgradeExitUnsupportedVersion
	case "failed":
		return AppUpgradeExitError
	case "manual":
		return AppUpgradeExitManualRequired
	default:
		return -1
	}
}
