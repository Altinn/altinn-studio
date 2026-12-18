//nolint:testpackage // Tests exercise installation behavior through package-private test helpers.
package skills

import (
	"os"
	"path/filepath"
	"testing"
)

func TestSyncUpdatesInstalledSkill(t *testing.T) {
	t.Parallel()

	service, source := newTestService(t)
	writeTestSkill(t, source, "first")
	targetRoot := filepath.Join(t.TempDir(), "skills")
	if _, err := service.Install(InstallOptions{Name: testSkillName, TargetDir: targetRoot}); err != nil {
		t.Fatalf("Install() error = %v", err)
	}
	writeTestSkill(t, source, "second")

	if err := service.Sync(); err != nil {
		t.Fatalf("Sync() error = %v", err)
	}
	assertFileContent(t, filepath.Join(targetRoot, testSkillName, "reference.txt"), "second")
}

func TestSyncRemovesSkillNoLongerDistributed(t *testing.T) {
	t.Parallel()

	service, source := newTestService(t)
	writeTestSkill(t, source, "first")
	writeFile(
		t,
		filepath.Join(source, "studio-layouts", "SKILL.md"),
		"---\nname: studio-layouts\ndescription: Pages\n---\n",
	)
	targetRoot := filepath.Join(t.TempDir(), "skills")
	if _, err := service.Install(InstallOptions{TargetDir: targetRoot}); err != nil {
		t.Fatalf("Install() error = %v", err)
	}
	if err := os.RemoveAll(filepath.Join(source, "studio-layouts")); err != nil {
		t.Fatal(err)
	}

	if err := service.Sync(); err != nil {
		t.Fatalf("Sync() error = %v", err)
	}
	if _, err := os.Stat(filepath.Join(targetRoot, "studio-layouts")); !os.IsNotExist(err) {
		t.Fatalf("skill no longer distributed still installed: %v", err)
	}
	assertFileContent(t, filepath.Join(targetRoot, testSkillName, "reference.txt"), "first")
}

func TestSyncLeavesRemovedCopyForInstallToRestore(t *testing.T) {
	t.Parallel()

	service, source := newTestService(t)
	writeTestSkill(t, source, "first")
	targetRoot := filepath.Join(t.TempDir(), "skills")
	options := InstallOptions{TargetDir: targetRoot}
	if _, err := service.Install(options); err != nil {
		t.Fatalf("Install() error = %v", err)
	}
	if err := os.RemoveAll(filepath.Join(targetRoot, testSkillName)); err != nil {
		t.Fatal(err)
	}

	if err := service.Sync(); err != nil {
		t.Fatalf("Sync() error = %v", err)
	}
	if _, err := os.Stat(filepath.Join(targetRoot, testSkillName)); !os.IsNotExist(err) {
		t.Fatalf("Sync() restored the removed copy: %v", err)
	}

	if _, err := service.Install(options); err != nil {
		t.Fatalf("second Install() error = %v", err)
	}
	assertFileContent(t, filepath.Join(targetRoot, testSkillName, "reference.txt"), "first")
}

func TestSyncReplacesCopyTheUserChanged(t *testing.T) {
	t.Parallel()

	service, source := newTestService(t)
	writeTestSkill(t, source, "first")
	targetRoot := filepath.Join(t.TempDir(), "skills")
	if _, err := service.Install(InstallOptions{Name: testSkillName, TargetDir: targetRoot}); err != nil {
		t.Fatalf("Install() error = %v", err)
	}
	changed := filepath.Join(targetRoot, testSkillName, "reference.txt")
	writeFile(t, changed, "mine")
	writeTestSkill(t, source, "second")

	if err := service.Sync(); err != nil {
		t.Fatalf("Sync() error = %v", err)
	}
	assertFileContent(t, changed, "second")
}

func TestSyncKeepsUpdatingAfterAnUpdate(t *testing.T) {
	t.Parallel()

	service, source := newTestService(t)
	writeTestSkill(t, source, "first")
	targetRoot := filepath.Join(t.TempDir(), "skills")
	if _, err := service.Install(InstallOptions{Name: testSkillName, TargetDir: targetRoot}); err != nil {
		t.Fatalf("Install() error = %v", err)
	}
	for _, version := range []string{"second", "third"} {
		writeTestSkill(t, source, version)
		if err := service.Sync(); err != nil {
			t.Fatalf("Sync() to %s error = %v", version, err)
		}
		assertFileContent(t, filepath.Join(targetRoot, testSkillName, "reference.txt"), version)
	}
}
