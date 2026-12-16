//nolint:testpackage // Tests package-private signature detection.
package install

import (
	"bytes"
	"debug/pe"
	"encoding/binary"
	"errors"
	"os"
	"path/filepath"
	"testing"
)

const (
	testPEHeaderOffset   = 64
	testSignatureContent = "signature"
)

func TestCopyFilesForSigningExcludesDependencies(t *testing.T) {
	t.Parallel()

	root, dst := t.TempDir(), t.TempDir()
	files := []string{"server/studioctl-server.dll"}
	writeTestPE(t, filepath.Join(root, files[0]), false)
	writeTestPE(t, filepath.Join(root, "server", "Acornima.dll"), false)
	writeTestPE(t, filepath.Join(root, "server", "System.Runtime.dll"), true)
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
	writeTestPE(t, target, false)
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
	writeTestPE(t, filepath.Join(signedDir, "resources", "studioctl-server.exe"), true)
	signedScript := "Write-Host hi\n" + powerShellSignatureBegin + "\n"
	writeTestFile(t, filepath.Join(signedDir, "install.ps1"), signedScript)

	if replaceErr := ReplaceWithSignedFiles(root, signedDir, files); replaceErr != nil {
		t.Fatalf("ReplaceWithSignedFiles() error = %v", replaceErr)
	}

	if signed, signatureErr := hasAuthenticodeSignature(target); signatureErr != nil || !signed {
		t.Fatalf("replaced executable signed = %v, error = %v", signed, signatureErr)
	}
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

	tests := map[string]struct {
		signed  map[string]bool
		wantErr error
	}{
		"missing file": {
			signed:  map[string]bool{"a.exe": true},
			wantErr: errSignedFilesMismatch,
		},
		"unexpected file": {
			signed:  map[string]bool{"a.exe": true, "b.dll": true, "c.dll": true},
			wantErr: errSignedFilesMismatch,
		},
		"file still unsigned": {
			signed:  map[string]bool{"a.exe": true, "b.dll": false},
			wantErr: errSignedFileUnsigned,
		},
	}

	for name, tt := range tests {
		t.Run(name, func(t *testing.T) {
			t.Parallel()

			root := t.TempDir()
			signedDir := t.TempDir()
			writeTestPE(t, filepath.Join(root, "a.exe"), false)
			writeTestPE(t, filepath.Join(root, "b.dll"), false)
			for file, signed := range tt.signed {
				writeTestPE(t, filepath.Join(signedDir, file), signed)
			}

			err := ReplaceWithSignedFiles(root, signedDir, []string{"a.exe", "b.dll"})
			if !errors.Is(err, tt.wantErr) {
				t.Fatalf("ReplaceWithSignedFiles() error = %v, want %v", err, tt.wantErr)
			}
		})
	}
}

// writeTestPE writes a minimal PE32+ file with no sections. When signed, its security directory points to a
// certificate table appended after the headers, as signing tools do.
func writeTestPE(t *testing.T, path string, signed bool) {
	t.Helper()

	var optionalHeader pe.OptionalHeader64
	optionalHeader.Magic = 0x20b
	optionalHeader.NumberOfRvaAndSizes = uint32(len(optionalHeader.DataDirectory))
	headersSize := testPEHeaderOffset + 4 + binary.Size(pe.FileHeader{}) + binary.Size(optionalHeader)
	if signed {
		optionalHeader.DataDirectory[pe.IMAGE_DIRECTORY_ENTRY_SECURITY] = pe.DataDirectory{
			VirtualAddress: uint32(headersSize),
			Size:           uint32(len(testSignatureContent)),
		}
	}

	var buf bytes.Buffer
	dosHeader := make([]byte, testPEHeaderOffset)
	copy(dosHeader, "MZ")
	binary.LittleEndian.PutUint32(dosHeader[0x3c:], testPEHeaderOffset)
	buf.Write(dosHeader)
	buf.WriteString("PE\x00\x00")
	fileHeader := pe.FileHeader{
		Machine:              pe.IMAGE_FILE_MACHINE_AMD64,
		SizeOfOptionalHeader: uint16(binary.Size(optionalHeader)),
		Characteristics:      pe.IMAGE_FILE_EXECUTABLE_IMAGE,
	}
	if err := binary.Write(&buf, binary.LittleEndian, fileHeader); err != nil {
		t.Fatalf("write file header: %v", err)
	}
	if err := binary.Write(&buf, binary.LittleEndian, optionalHeader); err != nil {
		t.Fatalf("write optional header: %v", err)
	}
	if signed {
		buf.WriteString(testSignatureContent)
	}

	writeTestFile(t, path, buf.String())
}
