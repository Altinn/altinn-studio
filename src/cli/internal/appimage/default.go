package appimage

import (
	_ "embed"
	"errors"
	"fmt"
	"io/fs"
	"os"
	"path/filepath"
)

// defaultDockerfile is the Dockerfile an app without one is built with. It is a copy of
// src/App/base-images/9-11.0/app.Dockerfile, which the deploy build uses, and a test keeps the two the same.
//
//go:embed default.Dockerfile
var defaultDockerfile []byte

// defaultDockerignore is the default Dockerfile's own <Dockerfile>.dockerignore.
//
//go:embed default.Dockerfile.dockerignore
var defaultDockerignore string

const defaultDockerfileName = "Studio's default Dockerfile"

// readAppDockerfile returns the app's Dockerfile and its name for messages, or the default one when the app has none.
func readAppDockerfile(appRoot string) ([]byte, string, error) {
	dockerfile := filepath.Join(appRoot, "Dockerfile")
	//nolint:gosec // G304: appRoot comes from repository detection and is constrained before use.
	data, err := os.ReadFile(dockerfile)
	if errors.Is(err, fs.ErrNotExist) {
		return defaultDockerfile, defaultDockerfileName, nil
	}
	if err != nil {
		return nil, "", fmt.Errorf("read app Dockerfile: %w", err)
	}
	return data, dockerfile, nil
}

func hasAppDockerfile(appRoot string) bool {
	return fileExists(filepath.Join(appRoot, "Dockerfile"))
}
