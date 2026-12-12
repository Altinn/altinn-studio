package app

import (
	"encoding/json"
	"errors"
	"fmt"

	"altinn.studio/studioctl/internal/studioctlserver"
	"altinn.studio/studioctl/internal/ui"
)

// UpgradeStream is the process boundary for a sandbox caller. Only validated
// progress and the durable report leave the process, never transient tool output.
type UpgradeStream struct {
	Out *ui.Output
	err error
}

var errMissingUpgradeReport = errors.New("upgrade ended without a valid report")

// Progress writes one frame immediately. After an output failure, keep consuming
// the server response so the actual result can still be saved locally.
func (s *UpgradeStream) Progress(progress studioctlserver.UpgradeProgress) {
	s.write(struct {
		*studioctlserver.UpgradeProgress

		Type          string `json:"type"`
		SchemaVersion int    `json:"schemaVersion"`
	}{&progress, "progress", studioctlserver.UpgradeReportVersion})
}

// Finish emits the authoritative result even for a failed upgrade. An interrupted
// stream has no result frame and must never be interpreted as a successful run.
func (s *UpgradeStream) Finish(report *studioctlserver.UpgradeReport) error {
	if !report.Valid() {
		return errMissingUpgradeReport
	}
	s.write(struct {
		Report        *studioctlserver.UpgradeReport `json:"report"`
		Type          string                         `json:"type"`
		RunID         string                         `json:"runId"`
		SchemaVersion int                            `json:"schemaVersion"`
	}{report, "result", report.RunID, report.SchemaVersion})
	return s.err
}

func (s *UpgradeStream) write(frame any) {
	if s.err != nil {
		return
	}
	payload, err := json.Marshal(frame)
	if err == nil {
		err = s.Out.WriteResult(string(payload) + "\n")
	}
	if err != nil {
		s.err = fmt.Errorf("write upgrade stream: %w", err)
	}
}
