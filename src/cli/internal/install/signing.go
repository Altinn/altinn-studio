package install

import (
	"bytes"
	"debug/pe"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
	"strings"
)

// powerShellSignatureBegin starts the signature block that Authenticode appends to a PowerShell script.
const powerShellSignatureBegin = "# SIG # Begin signature block"

var (
	errSigningDirNotEmpty  = errors.New("signing destination must be empty")
	errSignedFilesMismatch = errors.New("signed files do not match the files to sign")
	errSignedFileUnsigned  = errors.New("signed file has no signature")
	errNoDataDirectories   = errors.New("portable executable has no optional header")
)

// CopyFilesForSigning copies files, relative to root, to the same relative paths below dst.
func CopyFilesForSigning(root, dst string, files []string) error {
	// A stale file here would also be sent to the signing service.
	entries, err := os.ReadDir(dst)
	if err != nil && !errors.Is(err, fs.ErrNotExist) {
		return fmt.Errorf("check signing destination: %w", err)
	}
	if len(entries) != 0 {
		return errSigningDirNotEmpty
	}
	for _, file := range files {
		source := filepath.Join(root, filepath.FromSlash(file))
		if err := copyFile(source, filepath.Join(dst, filepath.FromSlash(file))); err != nil {
			return fmt.Errorf("copy %s for signing: %w", file, err)
		}
	}
	return nil
}

// ReplaceWithSignedFiles replaces files, relative to root, with their signed copies at the same relative paths below
// signedDir. It fails unless signedDir holds exactly those files, each with a signature, so that a release cannot
// ship a file that missed signing.
func ReplaceWithSignedFiles(root, signedDir string, files []string) error {
	signedFiles, err := relativeRegularFiles(signedDir)
	if err != nil {
		return err
	}
	expected := slices.Sorted(slices.Values(files))
	if !slices.Equal(signedFiles, expected) {
		return fmt.Errorf(
			"%w: missing %v, unexpected %v",
			errSignedFilesMismatch,
			missingFrom(signedFiles, expected),
			missingFrom(expected, signedFiles),
		)
	}

	for _, file := range expected {
		signedPath := filepath.Join(signedDir, filepath.FromSlash(file))
		if signed, stateErr := hasWindowsSignature(signedPath); stateErr != nil {
			return stateErr
		} else if !signed {
			return fmt.Errorf("%w: %s", errSignedFileUnsigned, file)
		}

		target := filepath.Join(root, filepath.FromSlash(file))
		info, statErr := os.Stat(target)
		if statErr != nil {
			return fmt.Errorf("stat %s: %w", file, statErr)
		}
		if copyErr := copyFileContent(signedPath, target, info.Mode().Perm()); copyErr != nil {
			return fmt.Errorf("replace %s with signed file: %w", file, copyErr)
		}
	}
	return nil
}

func hasWindowsSignature(path string) (bool, error) {
	switch strings.ToLower(filepath.Ext(path)) {
	case ".exe", ".dll":
		return hasAuthenticodeSignature(path)
	case ".ps1":
		return hasPowerShellSignature(path)
	default:
		return false, nil
	}
}

func hasAuthenticodeSignature(path string) (signed bool, err error) {
	file, err := pe.Open(path)
	if err != nil {
		return false, fmt.Errorf("read portable executable %s: %w", path, err)
	}
	defer func() { err = closeWithError(file, "close portable executable", err) }()

	var directories []pe.DataDirectory
	switch header := file.OptionalHeader.(type) {
	case *pe.OptionalHeader32:
		directories = header.DataDirectory[:min(header.NumberOfRvaAndSizes, uint32(len(header.DataDirectory)))]
	case *pe.OptionalHeader64:
		directories = header.DataDirectory[:min(header.NumberOfRvaAndSizes, uint32(len(header.DataDirectory)))]
	default:
		return false, fmt.Errorf("%w: %s", errNoDataDirectories, path)
	}
	if len(directories) <= pe.IMAGE_DIRECTORY_ENTRY_SECURITY {
		return false, nil
	}
	return directories[pe.IMAGE_DIRECTORY_ENTRY_SECURITY].Size > 0, nil
}

func hasPowerShellSignature(path string) (bool, error) {
	//nolint:gosec // G304: path comes from a walk of the release output directory.
	content, err := os.ReadFile(path)
	if err != nil {
		return false, fmt.Errorf("read PowerShell script %s: %w", path, err)
	}
	return bytes.Contains(content, []byte(powerShellSignatureBegin)), nil
}

func relativeRegularFiles(dir string) ([]string, error) {
	var files []string
	walkErr := filepath.WalkDir(dir, func(path string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if !entry.Type().IsRegular() {
			return nil
		}
		rel, relErr := filepath.Rel(dir, path)
		if relErr != nil {
			return fmt.Errorf("compute relative path: %w", relErr)
		}
		files = append(files, filepath.ToSlash(rel))
		return nil
	})
	if walkErr != nil {
		return nil, fmt.Errorf("list signed files: %w", walkErr)
	}
	slices.Sort(files)
	return files, nil
}

// missingFrom returns the items of want that are not in have. Both are sorted.
func missingFrom(have, want []string) []string {
	var missing []string
	for _, item := range want {
		if _, found := slices.BinarySearch(have, item); !found {
			missing = append(missing, item)
		}
	}
	return missing
}
