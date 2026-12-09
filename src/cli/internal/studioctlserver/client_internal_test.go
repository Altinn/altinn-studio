package studioctlserver

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"strings"
	"testing"
	"time"

	"altinn.studio/studioctl/internal/config"
	"altinn.studio/studioctl/internal/osutil"
)

type roundTripFunc func(*http.Request) (*http.Response, error)

func (f roundTripFunc) RoundTrip(req *http.Request) (*http.Response, error) {
	return f(req)
}

func TestUpgradeAppUsesUpgradeTimeoutOnly(t *testing.T) {
	t.Parallel()

	deadlines := make(map[string]time.Duration)
	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				if got := req.Header.Get("User-Agent"); got != "studioctl/test-version" {
					t.Fatalf("%s User-Agent = %q, want studioctl/test-version", req.URL.Path, got)
				}
				deadline, ok := req.Context().Deadline()
				if !ok {
					t.Fatalf("%s request has no deadline", req.URL.Path)
				}
				deadlines[req.URL.Path] = time.Until(deadline)

				body := `{}`
				if req.URL.Path == upgradePath {
					body = `{"message":"upgrade completed","output":"ok","error":"","exitCode":0}`
				}
				return &http.Response{
					StatusCode: http.StatusOK,
					Status:     "200 OK",
					Body:       io.NopCloser(strings.NewReader(body)),
					Header:     make(http.Header),
					Request:    req,
				}, nil
			}),
		},
	}

	result, err := client.UpgradeApp(
		t.Context(),
		AppUpgrade{
			ProjectFolder:            "/tmp/app",
			StudioRoot:               "",
			Kind:                     "v9",
			ConvertPackageReferences: false,
		},
	)
	if err != nil {
		t.Fatalf("UpgradeApp() error = %v", err)
	}
	if result.Output != "ok" {
		t.Fatalf("Output = %q, want ok", result.Output)
	}

	if _, err := client.Status(t.Context()); err != nil {
		t.Fatalf("Status() error = %v", err)
	}

	if deadlines[upgradePath] < 9*time.Minute {
		t.Fatalf("upgrade deadline = %s, want near %s", deadlines[upgradePath], studioctlServerUpgradeTimeout)
	}
	if deadlines[statusPath] > 3*time.Second {
		t.Fatalf("status deadline = %s, want short studioctl-server request timeout", deadlines[statusPath])
	}
}

func TestUpgradeAppIncludesResponseMessageOnFailure(t *testing.T) {
	t.Parallel()

	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				return &http.Response{
					StatusCode: http.StatusBadRequest,
					Status:     "400 Bad Request",
					Body:       io.NopCloser(strings.NewReader(`{"message":"unsupported upgrade kind"}`)),
					Header:     make(http.Header),
					Request:    req,
				}, nil
			}),
		},
	}

	_, err := client.UpgradeApp(
		t.Context(),
		AppUpgrade{
			ProjectFolder:            "/tmp/app",
			StudioRoot:               "",
			Kind:                     "unknown",
			ConvertPackageReferences: false,
		},
	)
	if !errors.Is(err, errUnexpectedUpgradeStatus) {
		t.Fatalf("UpgradeApp() error = %v, want %v", err, errUnexpectedUpgradeStatus)
	}
	if !strings.Contains(err.Error(), "unsupported upgrade kind") {
		t.Fatalf("UpgradeApp() error = %v, want response message", err)
	}
}

func TestGenerateDataModelsPostsRequestAndDecodesResult(t *testing.T) {
	t.Parallel()

	var gotBody map[string]any
	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				if req.Method != http.MethodPost || req.URL.Path != dataModelGeneratePath {
					t.Fatalf("request = %s %s, want POST %s", req.Method, req.URL.Path, dataModelGeneratePath)
				}
				if got := req.Header.Get("Content-Type"); got != "application/json" {
					t.Fatalf("Content-Type = %q, want application/json", got)
				}
				deadline, ok := req.Context().Deadline()
				if !ok {
					t.Fatal("request has no deadline")
				}
				if remaining := time.Until(deadline); remaining < time.Minute ||
					remaining > studioctlServerDataModelGenerateTimeout {
					t.Fatalf("deadline in %s, want near %s", remaining, studioctlServerDataModelGenerateTimeout)
				}
				if err := json.NewDecoder(req.Body).Decode(&gotBody); err != nil {
					t.Fatalf("decode request body: %v", err)
				}
				body := `{"dryRun":true,"models":[{"name":"model",` +
					`"files":[{"path":"App/models/model.cs","status":"updated"}],` +
					`"dataType":{"id":"model","classRef":"Altinn.App.Models.model.model","status":"updated"},` +
					`"otherDataTypes":[{"id":"copy","classRef":"Altinn.App.Models.model.model","status":"updated"}]},` +
					`{"name":"broken","files":[],"error":{"code":"DM_01","message":"failed","details":["x"]}}]}`
				return &http.Response{
					StatusCode: http.StatusOK,
					Status:     "200 OK",
					Body:       io.NopCloser(strings.NewReader(body)),
					Header:     make(http.Header),
					Request:    req,
				}, nil
			}),
		},
	}

	result, err := client.GenerateDataModels(t.Context(), DataModelGenerate{
		ProjectFolder: "/tmp/app",
		Models:        []string{"model", "broken"},
		All:           false,
		DryRun:        true,
	})
	if err != nil {
		t.Fatalf("GenerateDataModels() error = %v", err)
	}

	assertDataModelRequestBody(t, gotBody)
	assertDataModelResult(t, result)
}

func assertDataModelRequestBody(t *testing.T, body map[string]any) {
	t.Helper()

	if body["projectFolder"] != "/tmp/app" || body["all"] != false || body["dryRun"] != true {
		t.Fatalf("request body = %v, want project folder, all false and dry run", body)
	}
	if models, ok := body["models"].([]any); !ok || len(models) != 2 || models[0] != "model" {
		t.Fatalf("request models = %v, want [model broken]", body["models"])
	}
}

func assertDataModelResult(t *testing.T, result DataModelGenerateResult) {
	t.Helper()

	if !result.DryRun || len(result.Models) != 2 {
		t.Fatalf("result = %+v, want two models in a dry run", result)
	}
	if dataType := result.Models[0].DataType; dataType == nil || dataType.Status != DataModelDataTypeUpdated {
		t.Fatalf("data type = %+v, want updated", dataType)
	}
	if others := result.Models[0].OtherDataTypes; len(others) != 1 || others[0].ID != "copy" ||
		others[0].ClassRef != "Altinn.App.Models.model.model" || others[0].Status != DataModelDataTypeUpdated {
		t.Fatalf("other data types = %+v, want copy updated", others)
	}
	if others := result.Models[1].OtherDataTypes; others != nil {
		t.Fatalf("other data types of the failed model = %+v, want none", others)
	}
	if result.Models[0].Files[0].Status != DataModelFileUpdated {
		t.Fatalf("file status = %q, want updated", result.Models[0].Files[0].Status)
	}
	if failed := result.FailedModels(); len(failed) != 1 || failed[0] != "broken" {
		t.Fatalf("FailedModels() = %q, want [broken]", failed)
	}
}

func TestGenerateDataModelsOmitsModelsForAll(t *testing.T) {
	t.Parallel()

	body, err := json.Marshal(DataModelGenerate{ProjectFolder: "/tmp/app", Models: nil, All: true, DryRun: false})
	if err != nil {
		t.Fatalf("json.Marshal() error = %v", err)
	}
	if got := string(body); got != `{"projectFolder":"/tmp/app","all":true,"dryRun":false}` {
		t.Fatalf("body = %s, want no models", got)
	}
}

func TestGenerateDataModelsIncludesResponseMessageOnFailure(t *testing.T) {
	t.Parallel()

	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				return &http.Response{
					StatusCode: http.StatusBadRequest,
					Status:     "400 Bad Request",
					Body:       io.NopCloser(strings.NewReader(`{"message":"project folder not found"}`)),
					Header:     make(http.Header),
					Request:    req,
				}, nil
			}),
		},
	}

	_, err := client.GenerateDataModels(t.Context(), DataModelGenerate{
		ProjectFolder: "/tmp/missing",
		Models:        nil,
		All:           true,
		DryRun:        false,
	})
	if !errors.Is(err, errUnexpectedDataModelStatus) {
		t.Fatalf("GenerateDataModels() error = %v, want %v", err, errUnexpectedDataModelStatus)
	}
	if !strings.Contains(err.Error(), "project folder not found") {
		t.Fatalf("GenerateDataModels() error = %v, want response message", err)
	}
}

func TestLatestStudioctlServerLogPath_ReturnsNewestMatchingFile(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	oldPath := writeTestLog(t, dir, "2026-04-18-1.log", "old\n")
	newPath := writeTestLog(t, dir, "2026-04-19-2.log", "new\n")
	_ = writeTestLog(t, dir, "legacy.log", "legacy\n")
	setModTime(t, oldPath, time.Date(2026, 4, 18, 1, 0, 0, 0, time.UTC))
	setModTime(t, newPath, time.Date(2026, 4, 19, 1, 0, 0, 0, time.UTC))

	got, ok := latestStudioctlServerLogPath(dir)
	if !ok {
		t.Fatal("latestStudioctlServerLogPath() ok = false, want true")
	}
	if got != newPath {
		t.Fatalf("latestStudioctlServerLogPath() = %q, want %q", got, newPath)
	}
}

func TestReadLatestStudioctlServerLogTail_ReadsOnlyNewestMatchingFile(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	oldPath := writeTestLog(t, dir, "2026-04-18-1.log", "old\n")
	newPath := writeTestLog(t, dir, "2026-04-19-2.log", "new\n")
	setModTime(t, oldPath, time.Date(2026, 4, 18, 1, 0, 0, 0, time.UTC))
	setModTime(t, newPath, time.Date(2026, 4, 19, 1, 0, 0, 0, time.UTC))

	assertLatestLogPath(t, dir, newPath)
	got := readLatestStudioctlServerLogTail(dir)
	if !strings.Contains(got, "new") {
		t.Fatalf("readLatestStudioctlServerLogTail() = %q, want newest log line", got)
	}
	if strings.Contains(got, "old") {
		t.Fatalf("readLatestStudioctlServerLogTail() = %q, want no old log line", got)
	}
}

func TestReadLatestStudioctlServerLogTail_LimitsOutput(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	var content strings.Builder
	for range studioctlServerLogTailLines + 1 {
		content.WriteString("line\n")
	}
	content.WriteString("last\n")
	path := writeTestLog(t, dir, "2026-04-19-2.log", content.String())

	assertLatestLogPath(t, dir, path)
	got := readLatestStudioctlServerLogTail(dir)
	if strings.Count(got, "line") != studioctlServerLogTailLines-1 {
		t.Fatalf("line count = %d, want %d", strings.Count(got, "line"), studioctlServerLogTailLines-1)
	}
	if !strings.Contains(got, "last") {
		t.Fatalf("readLatestStudioctlServerLogTail() = %q, want last line", got)
	}
}

func TestReadLatestStudioctlServerLogTailSince_IgnoresOlderLogs(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	oldPath := writeTestLog(t, dir, "2026-04-19-1.log", "old\n")
	newPath := writeTestLog(t, dir, "2026-04-19-2.log", "new\n")
	setModTime(t, oldPath, time.Date(2026, 4, 19, 1, 0, 0, 0, time.UTC))
	setModTime(t, newPath, time.Date(2026, 4, 19, 3, 0, 0, 0, time.UTC))

	got := readLatestStudioctlServerLogTailSince(dir, time.Date(2026, 4, 19, 2, 0, 0, 0, time.UTC))
	if !strings.Contains(got, "new") {
		t.Fatalf("readLatestStudioctlServerLogTailSince() = %q, want new log", got)
	}
	if strings.Contains(got, "old") {
		t.Fatalf("readLatestStudioctlServerLogTailSince() = %q, want no old log", got)
	}
}

func TestLogFiles_ReturnsMatchingFilesByModTime(t *testing.T) {
	t.Parallel()

	dir := t.TempDir()
	first := writeTestLog(t, dir, "2026-04-19-2.log", "first\n")
	second := writeTestLog(t, dir, "2026-04-18-1.log", "second\n")
	_ = writeTestLog(t, dir, "legacy.log", "legacy\n")
	setModTime(t, first, time.Date(2026, 4, 19, 1, 0, 0, 0, time.UTC))
	setModTime(t, second, time.Date(2026, 4, 19, 2, 0, 0, 0, time.UTC))

	files, err := LogFiles(dir)
	if err != nil {
		t.Fatalf("LogFiles() error = %v", err)
	}
	got := make([]string, 0, len(files))
	for _, file := range files {
		got = append(got, file.Path)
	}
	want := []string{first, second}
	if strings.Join(got, "\n") != strings.Join(want, "\n") {
		t.Fatalf("LogFiles() = %v, want %v", got, want)
	}
}

func TestLogLookup_HandlesDirectoryWithGlobMetacharacters(t *testing.T) {
	t.Parallel()

	dir := filepath.Join(t.TempDir(), "logs[abc]")
	if err := os.Mkdir(dir, 0o700); err != nil {
		t.Fatalf("create log dir: %v", err)
	}
	oldPath := writeTestLog(t, dir, "2026-04-18-1.log", "first\n")
	newPath := writeTestLog(t, dir, "2026-04-19-1.log", "second\n")
	otherPath := writeTestLog(t, dir, "2026-04-19-2.log", "other\n")
	setModTime(t, oldPath, time.Date(2026, 4, 18, 1, 0, 0, 0, time.UTC))
	setModTime(t, newPath, time.Date(2026, 4, 19, 1, 0, 0, 0, time.UTC))
	setModTime(t, otherPath, time.Date(2026, 4, 18, 2, 0, 0, 0, time.UTC))

	latest, ok := LatestLogPath(dir)
	if !ok {
		t.Fatal("LatestLogPath() ok = false, want true")
	}
	if latest != newPath {
		t.Fatalf("LatestLogPath() = %q, want %q", latest, newPath)
	}

	files, err := LogFiles(dir)
	if err != nil {
		t.Fatalf("LogFiles() error = %v", err)
	}
	want := []string{oldPath, otherPath, newPath}
	got := make([]string, 0, len(files))
	for _, file := range files {
		got = append(got, file.Path)
	}
	if strings.Join(got, "\n") != strings.Join(want, "\n") {
		t.Fatalf("LogFiles() = %v, want %v", got, want)
	}
}

func TestPrepareStudioctlServerSocketForStart_RemovesUnreachableSocket(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	if err := os.WriteFile(cfg.StudioctlServerSocketPath(), []byte("stale"), 0o600); err != nil {
		t.Fatalf("write stale socket: %v", err)
	}

	if err := prepareStudioctlServerSocketForStart(context.Background(), cfg); err != nil {
		t.Fatalf("prepareStudioctlServerSocketForStart() error = %v", err)
	}
	if _, err := os.Lstat(cfg.StudioctlServerSocketPath()); !os.IsNotExist(err) {
		t.Fatalf("socket still exists or stat failed: %v", err)
	}
}

func TestPrepareStudioctlServerSocketForStart_RejectsDirectory(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	if err := os.Mkdir(cfg.StudioctlServerSocketPath(), 0o700); err != nil {
		t.Fatalf("create socket directory: %v", err)
	}

	err := prepareStudioctlServerSocketForStart(context.Background(), cfg)
	if err == nil || !strings.Contains(err.Error(), "socket path is a directory") {
		t.Fatalf("prepareStudioctlServerSocketForStart() error = %v, want directory error", err)
	}
}

func TestStudioctlServerCommand_OpensStandardStreams(t *testing.T) {
	t.Parallel()
	if runtime.GOOS == osutil.OSWindows {
		t.Skip("probes POSIX file descriptors")
	}

	cmd := studioctlServerCommand(context.Background(), testConfig(t), startConfig{})
	cmd.Path = "/bin/sh"
	cmd.Args = []string{"/bin/sh", "-c", `for fd in 0 1 2; do [ -e /dev/fd/$fd ] || exit $((10 + fd)); done`}

	err := cmd.Run()
	if exitErr, ok := errors.AsType[*exec.ExitError](err); ok {
		t.Fatalf("studioctl-server starts with fd %d closed", exitErr.ExitCode()-10)
	}
	if err != nil {
		t.Fatalf("run fd probe: %v", err)
	}
}

func TestBuildStartConfig_IncludesBoundTopologyConfigPathsWhenPresent(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	if err := os.MkdirAll(filepath.Dir(cfg.BoundTopologyBaseConfigPath()), 0o700); err != nil {
		t.Fatalf("create topology config dir: %v", err)
	}
	if err := os.WriteFile(cfg.BoundTopologyBaseConfigPath(), []byte("{}\n"), 0o600); err != nil {
		t.Fatalf("write base topology config: %v", err)
	}

	got, err := buildStartConfig(cfg, "8000", "/path/to/studioctl")
	if err != nil {
		t.Fatalf("buildStartConfig() error = %v", err)
	}
	if got.BoundTopologyBaseConfigPath != cfg.BoundTopologyBaseConfigPath() {
		t.Fatalf(
			"BoundTopologyBaseConfigPath = %q, want %q",
			got.BoundTopologyBaseConfigPath,
			cfg.BoundTopologyBaseConfigPath(),
		)
	}
	if got.BoundTopologyConfigPath != cfg.BoundTopologyConfigPath() {
		t.Fatalf(
			"BoundTopologyConfigPath = %q, want %q",
			got.BoundTopologyConfigPath,
			cfg.BoundTopologyConfigPath(),
		)
	}
}

func TestLiveConfig_UsesStatusBoundTopologyPaths(t *testing.T) {
	t.Parallel()

	cfg := testConfig(t)
	if err := os.MkdirAll(filepath.Dir(cfg.BoundTopologyBaseConfigPath()), 0o700); err != nil {
		t.Fatalf("create topology config dir: %v", err)
	}
	if err := os.WriteFile(cfg.BoundTopologyBaseConfigPath(), []byte("{}\n"), 0o600); err != nil {
		t.Fatalf("write base topology config: %v", err)
	}

	got := liveConfig(cfg, &Status{
		HostBridge:                  HostBridgeStatus{URL: HostBridgeURL("8000")},
		LocaltestURL:                LocaltestURL("8000"),
		StudioctlPath:               "/path/to/studioctl",
		BoundTopologyBaseConfigPath: "",
		BoundTopologyConfigPath:     "",
	})

	if got.BoundTopologyBaseConfigPath != "" {
		t.Fatalf("BoundTopologyBaseConfigPath = %q, want empty live status value", got.BoundTopologyBaseConfigPath)
	}
	if got.BoundTopologyConfigPath != "" {
		t.Fatalf("BoundTopologyConfigPath = %q, want empty live status value", got.BoundTopologyConfigPath)
	}
}

func writeTestLog(t *testing.T, dir, name, content string) string {
	t.Helper()

	path := filepath.Join(dir, name)
	if err := os.WriteFile(path, []byte(content), 0o600); err != nil {
		t.Fatalf("write log %q: %v", path, err)
	}
	return path
}

func testConfig(t *testing.T) *config.Config {
	t.Helper()

	dir := t.TempDir()
	return &config.Config{
		Home:      dir,
		SocketDir: dir,
		LogDir:    filepath.Join(dir, "logs"),
		DataDir:   filepath.Join(dir, "data"),
		BinDir:    filepath.Join(dir, "bin"),
		Version:   config.NewVersion("test-version"),
	}
}

func assertLatestLogPath(t *testing.T, dir, want string) {
	t.Helper()

	got, ok := latestStudioctlServerLogPath(dir)
	if !ok {
		t.Fatal("latestStudioctlServerLogPath() ok = false, want true")
	}
	if got != want {
		t.Fatalf("latestStudioctlServerLogPath() = %q, want %q", got, want)
	}
}

func setModTime(t *testing.T, path string, modTime time.Time) {
	t.Helper()

	if err := os.Chtimes(path, modTime, modTime); err != nil {
		t.Fatalf("set modtime %q: %v", path, err)
	}
}
