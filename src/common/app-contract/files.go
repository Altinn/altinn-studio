// Package appcontract holds the contract files, so that a Go host can pass them to the domain model in
// altinn.studio/common/domain/app.
package appcontract

import (
	"embed"
	"io/fs"
	"path"
)

var (
	// Contract is app-contract.json.
	//
	//go:embed app-contract.json
	Contract []byte

	//go:embed runtime-versions/*.json
	runtimeVersions embed.FS
)

// RuntimeVersions returns the files of runtime-versions by name, such as 9.json.
func RuntimeVersions() map[string][]byte {
	entries, err := fs.ReadDir(runtimeVersions, "runtime-versions")
	if err != nil {
		panic(err)
	}
	files := make(map[string][]byte, len(entries))
	for _, entry := range entries {
		content, err := runtimeVersions.ReadFile(path.Join("runtime-versions", entry.Name()))
		if err != nil {
			panic(err)
		}
		files[entry.Name()] = content
	}
	return files
}
