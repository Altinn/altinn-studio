//nolint:testpackage // Tests package-private signing errors and file lists.
package install

import (
	"errors"
	"os"
	"path/filepath"
	"testing"
)

func TestCopyFilesForSigningExcludesDependencies(t *testing.T) {
	t.Parallel()

	root, dst := t.TempDir(), t.TempDir()
	files := []string{"server/studioctl-server.dll"}
	writeTestFile(t, filepath.Join(root, files[0]), "original")
	writeTestFile(t, filepath.Join(root, "server", "Acornima.dll"), "original")
	writeTestFile(t, filepath.Join(root, "server", "System.Runtime.dll"), "signed")
	if err := CopyFilesForSigning(root, dst, files); err != nil {
		t.Fatal(err)
	}
	got, err := relativeRegularFiles(dst)
	if err != nil || len(got) != 1 || got[0] != files[0] {
		t.Fatalf("files to sign = %v, error = %v, want %v", got, err, files)
	}
	if err := CopyFilesForSigning(root, root, files); !errors.Is(err, errSigningDirNotEmpty) {
		t.Fatalf("copy onto source: %v", err)
	}
}

func TestReplaceWithSignedFilesReplacesContentAndKeepsMode(t *testing.T) {
	t.Parallel()

	root := t.TempDir()
	signedDir := t.TempDir()
	target := filepath.Join(root, "resources", "studioctl-server.exe")
	writeTestFile(t, target, "original")
	if err := os.Chmod(target, 0o755); err != nil {
		t.Fatalf("chmod: %v", err)
	}
	writeTestFile(t, filepath.Join(root, "install.ps1"), "Write-Host hi\n")

	before, err := os.Stat(target)
	if err != nil {
		t.Fatal(err)
	}
	files := []string{"resources/studioctl-server.exe", "install.ps1"}
	if copyErr := CopyFilesForSigning(root, signedDir, files); copyErr != nil {
		t.Fatalf("CopyFilesForSigning() error = %v", copyErr)
	}
	writeTestFile(t, filepath.Join(signedDir, "resources", "studioctl-server.exe"), "signed")
	signedScript := "signed script"
	writeTestFile(t, filepath.Join(signedDir, "install.ps1"), signedScript)

	if replaceErr := ReplaceWithSignedFiles(root, signedDir, files); replaceErr != nil {
		t.Fatalf("ReplaceWithSignedFiles() error = %v", replaceErr)
	}

	assertFileContent(t, target, "signed")
	assertFileContent(t, filepath.Join(root, "install.ps1"), signedScript)
	info, err := os.Stat(target)
	if err != nil {
		t.Fatalf("stat: %v", err)
	}
	if info.Mode().Perm() != before.Mode().Perm() {
		t.Fatalf("mode = %v, want %v", info.Mode().Perm(), before.Mode().Perm())
	}
}

func TestReplaceWithSignedFilesRejectsMismatch(t *testing.T) {
	t.Parallel()

	for name, files := range map[string][]string{
		"missing file":    {"a.exe"},
		"unexpected file": {"a.exe", "b.dll", "c.dll"},
		"wrong file":      {"a.exe", "c.dll"},
	} {
		t.Run(name, func(t *testing.T) {
			t.Parallel()

			root, signedDir := t.TempDir(), t.TempDir()
			writeTestFile(t, filepath.Join(root, "a.exe"), "original")
			writeTestFile(t, filepath.Join(root, "b.dll"), "original")
			for _, file := range files {
				writeTestFile(t, filepath.Join(signedDir, file), "signed")
			}

			err := ReplaceWithSignedFiles(root, signedDir, []string{"a.exe", "b.dll"})
			if !errors.Is(err, errSignedFilesMismatch) {
				t.Fatalf("ReplaceWithSignedFiles() error = %v, want %v", err, errSignedFilesMismatch)
			}
			assertFileContent(t, filepath.Join(root, "a.exe"), "original")
		})
	}
}
