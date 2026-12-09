package doctor

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
)

const (
	globalJSONFileName          = "global.json"
	globalJSONSDKMember         = "sdk"
	globalJSONPathsMember       = "paths"
	globalJSONVersionMember     = "version"
	globalJSONRollForwardMember = "rollForward"
	hostSDKPath                 = "$host$"
	utf8ByteOrderMark           = "\xef\xbb\xbf"
	// defaultRollForward is the policy dotnet applies to a global.json that names a version and no policy: that
	// version when it is installed, else its newest patch.
	defaultRollForward = "patch"
)

var (
	errGlobalJSONNotAnObject     = errors.New("global.json is not a JSON object")
	errGlobalJSONUnclosedComment = errors.New("comment is not closed")
	errGlobalJSONUnexpectedToken = errors.New("unexpected JSON token")
)

// globalJSON is what a global.json asks of the SDK. A global.json without a version leaves the choice to dotnet,
// which then takes the newest SDK, and has no version here.
type globalJSON struct {
	path        string
	version     string
	rollForward string
	// sdkPaths lists the directories it selects SDKs from other than the dotnet installation itself.
	sdkPaths []string
}

// checkGlobalJSON reads the global.json dotnet uses in dir and returns an error when doctor must not run dotnet
// there: when the global.json selects SDKs from sdk.paths, or when doctor cannot read it. It checks the global.json
// above dir both as given and with symbolic links resolved, as dotnet searches from the one or the other depending
// on the operating system.
func checkGlobalJSON(dir string) (globalJSON, error) {
	var used globalJSON
	dirs, err := dotnetSearchDirs(dir)
	if err != nil {
		return used, fmt.Errorf("%w: %w", ErrDotnetGlobalJSONUnreadable, err)
	}
	for i, searchDir := range dirs {
		file, err := readGlobalJSON(searchDir)
		switch {
		case err != nil:
			return file, fmt.Errorf("%w: %w", ErrDotnetGlobalJSONUnreadable, err)
		case len(file.sdkPaths) > 0:
			return file, fmt.Errorf("%w: %s lists %s", ErrDotnetSDKPaths, file.path, strings.Join(file.sdkPaths, ", "))
		case i == 0:
			used = file
		}
	}
	return used, nil
}

// dotnetSearchDirs returns the directories dotnet may search for global.json when it runs in dir, the one it uses
// first. dotnet searches from the current directory as the operating system reports it: with symbolic links resolved
// on Linux and macOS, as given on Windows.
func dotnetSearchDirs(dir string) ([]string, error) {
	dir = filepath.Clean(dir)
	resolved, err := filepath.EvalSymlinks(dir)
	switch {
	case err != nil && runtime.GOOS == "windows":
		return []string{dir}, nil
	case err != nil:
		return nil, fmt.Errorf("resolve %s: %w", dir, err)
	case resolved == dir:
		return []string{dir}, nil
	case runtime.GOOS == "windows":
		return []string{dir, resolved}, nil
	}
	return []string{resolved, dir}, nil
}

// readGlobalJSON reads the first global.json from dir upwards. It returns an empty path when there is none.
func readGlobalJSON(dir string) (globalJSON, error) {
	var file globalJSON
	path, err := findUpwards(dir, globalJSONFileName)
	if err != nil || path == "" {
		return file, err
	}
	file.path = path

	data, err := os.ReadFile(path) //nolint:gosec // The path is a fixed file name in a parent of the app project.
	if err != nil {
		return file, fmt.Errorf("read %s: %w", path, err)
	}
	if err := parseGlobalJSON(data, &file); err != nil {
		return file, fmt.Errorf("parse %s: %w", path, err)
	}
	return file, nil
}

// findUpwards returns the first file with the given name in dir or a parent of it, or an empty path.
func findUpwards(dir, name string) (string, error) {
	for current := dir; ; {
		path := filepath.Join(current, name)
		_, err := os.Stat(path)
		switch {
		case err == nil:
			return path, nil
		case !errors.Is(err, os.ErrNotExist):
			return "", fmt.Errorf("stat %s: %w", path, err)
		}

		parent := filepath.Dir(current)
		if parent == current {
			return "", nil
		}
		current = parent
	}
}

// parseGlobalJSON reads a global.json the way dotnet's host does: it skips a byte order mark and comments, and stops
// at the end of the root object. The host reads the first "sdk" member and its first "paths" member, matching case.
// To be sure no path the host uses goes unseen, the paths are collected from every member named sdk and paths, in
// any letter case.
func parseGlobalJSON(data []byte, file *globalJSON) error {
	data, err := stripJSONComments(bytes.TrimPrefix(data, []byte(utf8ByteOrderMark)))
	if err != nil {
		return err
	}

	decoder := json.NewDecoder(bytes.NewReader(data))
	if err := expectDelim(decoder, '{'); err != nil {
		return errGlobalJSONNotAnObject
	}

	reader := globalJSONReader{file: file, readFirstSDK: false}
	for decoder.More() {
		key, err := readKey(decoder)
		if err != nil {
			return err
		}
		if !strings.EqualFold(key, globalJSONSDKMember) {
			if err := skipValue(decoder); err != nil {
				return err
			}
			continue
		}
		first := key == globalJSONSDKMember && !reader.readFirstSDK
		if err := reader.readSDK(decoder, first); err != nil {
			return err
		}
		reader.readFirstSDK = reader.readFirstSDK || first
	}
	if err := expectDelim(decoder, '}'); err != nil {
		return err
	}

	if file.version != "" && file.rollForward == "" {
		file.rollForward = defaultRollForward
	}
	return nil
}

type globalJSONReader struct {
	file         *globalJSON
	readFirstSDK bool
}

// readSDK reads an sdk member. Only the first one named exactly sdk gives the version and roll-forward policy, as it
// does for the host.
func (r *globalJSONReader) readSDK(decoder *json.Decoder, first bool) error {
	token, err := decoder.Token()
	if err != nil {
		return fmt.Errorf("read sdk: %w", err)
	}
	if delim, ok := token.(json.Delim); !ok || delim != '{' {
		return skipRest(decoder, token)
	}

	readVersion, readRollForward := false, false
	for decoder.More() {
		key, err := readKey(decoder)
		if err != nil {
			return err
		}
		switch {
		case strings.EqualFold(key, globalJSONPathsMember):
			err = r.readPaths(decoder)
		case first && key == globalJSONVersionMember && !readVersion:
			readVersion = true
			r.file.version, err = readString(decoder)
		case first && key == globalJSONRollForwardMember && !readRollForward:
			readRollForward = true
			r.file.rollForward, err = readString(decoder)
		default:
			err = skipValue(decoder)
		}
		if err != nil {
			return err
		}
	}
	return expectDelim(decoder, '}')
}

// readPaths collects the entries of an sdk.paths member other than $host$, which the host compares exactly. An empty
// entry is the directory of the global.json. The host skips entries that are not strings and rejects a member that
// is not a list, but doctor counts both, so a file it reads differently from the host is never taken as safe.
func (r *globalJSONReader) readPaths(decoder *json.Decoder) error {
	token, err := decoder.Token()
	if err != nil {
		return fmt.Errorf("read paths: %w", err)
	}
	if token == nil {
		return nil
	}
	if delim, ok := token.(json.Delim); !ok || delim != '[' {
		r.file.sdkPaths = append(r.file.sdkPaths, "a value that is not a list")
		return skipRest(decoder, token)
	}

	for decoder.More() {
		entry, err := decoder.Token()
		if err != nil {
			return fmt.Errorf("read paths: %w", err)
		}
		path, ok := entry.(string)
		switch {
		case !ok:
			r.file.sdkPaths = append(r.file.sdkPaths, "an entry that is not a string")
			if err := skipRest(decoder, entry); err != nil {
				return err
			}
		case path != hostSDKPath:
			r.file.sdkPaths = append(r.file.sdkPaths, strconv.Quote(path))
		}
	}
	return expectDelim(decoder, ']')
}

func readKey(decoder *json.Decoder) (string, error) {
	token, err := decoder.Token()
	if err != nil {
		return "", fmt.Errorf("read member name: %w", err)
	}
	key, ok := token.(string)
	if !ok {
		return "", errGlobalJSONUnexpectedToken
	}
	return key, nil
}

// readString reads a value that dotnet uses only when it is a string, and returns it, or nothing for another value.
func readString(decoder *json.Decoder) (string, error) {
	token, err := decoder.Token()
	if err != nil {
		return "", fmt.Errorf("read value: %w", err)
	}
	if value, ok := token.(string); ok {
		return strings.TrimSpace(value), nil
	}
	return "", skipRest(decoder, token)
}

func expectDelim(decoder *json.Decoder, want json.Delim) error {
	token, err := decoder.Token()
	if err != nil {
		return fmt.Errorf("read %s: %w", want, err)
	}
	if delim, ok := token.(json.Delim); !ok || delim != want {
		return errGlobalJSONUnexpectedToken
	}
	return nil
}

func skipValue(decoder *json.Decoder) error {
	token, err := decoder.Token()
	if err != nil {
		return fmt.Errorf("read value: %w", err)
	}
	return skipRest(decoder, token)
}

// skipRest skips what is left of a value whose first token has been read.
func skipRest(decoder *json.Decoder, token json.Token) error {
	delim, ok := token.(json.Delim)
	if !ok || (delim != '{' && delim != '[') {
		return nil
	}
	for depth := 1; depth > 0; {
		token, err := decoder.Token()
		if err != nil {
			return fmt.Errorf("read value: %w", err)
		}
		if delim, ok := token.(json.Delim); ok {
			if delim == '{' || delim == '[' {
				depth++
			} else {
				depth--
			}
		}
	}
	return nil
}

// stripJSONComments replaces // and /* */ comments outside strings with spaces, as dotnet's host accepts them in
// global.json.
func stripJSONComments(data []byte) ([]byte, error) {
	out := bytes.Clone(data)
	for i := 0; i < len(out); i++ {
		switch {
		case out[i] == '"':
			i = skipJSONString(out, i)
		case out[i] == '/' && i+1 < len(out) && out[i+1] == '/':
			for ; i < len(out) && out[i] != '\n'; i++ {
				out[i] = ' '
			}
		case out[i] == '/' && i+1 < len(out) && out[i+1] == '*':
			end := bytes.Index(out[i+2:], []byte("*/"))
			if end < 0 {
				return nil, errGlobalJSONUnclosedComment
			}
			blankComment(out[i : i+2+end+2])
			i += 2 + end + 1
		}
	}
	return out, nil
}

// skipJSONString returns the index of the quote that closes the string opening at start, or the end of data.
func skipJSONString(data []byte, start int) int {
	for i := start + 1; i < len(data); i++ {
		switch data[i] {
		case '\\':
			i++
		case '"':
			return i
		}
	}
	return len(data)
}

// blankComment replaces a comment with spaces, keeping its line breaks so that errors point at the right line.
func blankComment(comment []byte) {
	for i, b := range comment {
		if b != '\n' && b != '\r' {
			comment[i] = ' '
		}
	}
}
