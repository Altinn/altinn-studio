package install

import (
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
	"slices"
)

var (
	errSigningDirNotEmpty  = errors.New("signing destination must be empty")
	errSignedFilesMismatch = errors.New("signed files do not match the files to sign")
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

// ReplaceWithSignedFiles checks the exact file set before replacing any staged files.
// The Windows signing job verifies the signatures before uploading these files.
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
