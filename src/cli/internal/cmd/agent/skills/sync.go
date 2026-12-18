package skills

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"

	"altinn.studio/studioctl/internal/osutil"
)

// installRecord is a skill copy that Install made.
type installRecord struct {
	Name string `json:"name"`
	Path string `json:"path"`
}

type installRecords struct {
	Skills []installRecord `json:"skills"`
}

// Sync updates the skill copies that Install made, and removes those that studioctl no longer distributes.
func (s *Service) Sync() error {
	records, err := s.readInstallRecords()
	if err != nil {
		return err
	}
	if len(records) == 0 {
		return nil
	}

	kept := make([]installRecord, 0, len(records))
	var errs []error
	for _, record := range records {
		keep, err := s.syncInstalledSkill(record)
		if err != nil {
			errs = append(errs, err)
		}
		if keep {
			kept = append(kept, record)
		}
	}
	if err := s.writeInstallRecords(kept); err != nil {
		errs = append(errs, err)
	}
	return errors.Join(errs...)
}

func (s *Service) syncInstalledSkill(record installRecord) (bool, error) {
	if !pathExists(record.Path) {
		return false, nil
	}

	skill, err := s.find(record.Name)
	if errors.Is(err, ErrSkillNotFound) {
		if removeErr := os.RemoveAll(record.Path); removeErr != nil {
			return true, fmt.Errorf("remove Agent Skill %q: %w", record.Path, removeErr)
		}
		return false, nil
	}
	if err != nil {
		return true, err
	}

	plans, err := planTargets(skill, []InstallResult{{Harness: "", Path: record.Path, Status: ""}})
	if err != nil {
		return true, err
	}
	for _, plan := range plans {
		if plan.target.Status != InstallStatusUnchanged {
			if err := installSkill(plan); err != nil {
				return true, err
			}
		}
	}
	return true, nil
}

func (s *Service) recordInstalls(plans []installPlan) error {
	records, err := s.readInstallRecords()
	if err != nil {
		return err
	}
	for _, plan := range plans {
		records = recordInstall(records, installRecord{Name: plan.name, Path: plan.target.Path})
	}
	return s.writeInstallRecords(records)
}

func recordInstall(records []installRecord, record installRecord) []installRecord {
	for i := range records {
		if records[i].Path == record.Path {
			records[i] = record
			return records
		}
	}
	return append(records, record)
}

func (s *Service) readInstallRecords() ([]installRecord, error) {
	content, err := os.ReadFile(s.cfg.InstalledAgentSkillsFile())
	if errors.Is(err, os.ErrNotExist) {
		return nil, nil
	}
	if err != nil {
		return nil, fmt.Errorf("read installed Agent Skills: %w", err)
	}
	var file installRecords
	if err := json.Unmarshal(content, &file); err != nil {
		return nil, fmt.Errorf("parse installed Agent Skills: %w", err)
	}
	return file.Skills, nil
}

func (s *Service) writeInstallRecords(records []installRecord) error {
	path := s.cfg.InstalledAgentSkillsFile()
	if err := os.MkdirAll(filepath.Dir(path), osutil.DirPermDefault); err != nil {
		return fmt.Errorf("create Agent Skills state directory: %w", err)
	}
	content, err := json.MarshalIndent(installRecords{Skills: records}, "", "  ")
	if err != nil {
		return fmt.Errorf("encode installed Agent Skills: %w", err)
	}
	if err := osutil.WriteFileAtomic(path, append(content, '\n'), osutil.AtomicWriteOptions{
		Perm:      osutil.FilePermDefault,
		OwnerOnly: false,
	}); err != nil {
		return fmt.Errorf("write installed Agent Skills: %w", err)
	}
	return nil
}
