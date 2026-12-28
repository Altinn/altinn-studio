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

func TestAppUpgradeMessagePreservesLocationsInJSON(t *testing.T) {
	t.Parallel()

	const withSites = `{"text":"Found at:","status":"TODO","evidence":[{"path":"App/Program.cs","symbol":"Configure","line":12},{"path":"App/App.csproj"}]}`
	const withoutSites = `{"text":"No changes","status":"SKIP"}`
	for _, input := range []string{withSites, withoutSites} {
		var message AppUpgradeMessage
		if err := json.Unmarshal([]byte(input), &message); err != nil {
			t.Fatal(err)
		}
		got, err := json.Marshal(message)
		if err != nil {
			t.Fatal(err)
		}
		if string(got) != input {
			t.Errorf("round trip = %s, want %s", got, input)
		}
	}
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
					if got := req.Header.Get("Accept"); got != "" {
						t.Errorf("buffered request unexpectedly set Accept = %q", got)
					}
					body = `{"message":"upgrade completed","error":"","exitCode":0}`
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
	if result.Message != "upgrade completed" {
		t.Fatalf("Message = %q, want upgrade completed", result.Message)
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

func TestAcceptLocalRunSendsTheRuntimeVersionTheDeveloperNames(t *testing.T) {
	t.Parallel()

	tests := []struct {
		name string
		want string
		run  LocalRun
	}{
		{
			name: "named",
			run:  LocalRun{AppRoot: "/app", RuntimeVersion: 9},
			want: `{"appRoot":"/app","runtimeVersion":9}`,
		},
		{
			name: "none",
			run:  LocalRun{AppRoot: "/app", RuntimeVersion: 0},
			want: `{"appRoot":"/app"}`,
		},
	}
	for _, tc := range tests {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			var sent string
			client := &Client{
				cfg: testConfig(t),
				http: &http.Client{
					Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
						body, err := io.ReadAll(req.Body)
						if err != nil {
							t.Fatalf("read request body: %v", err)
						}
						sent = string(body)
						return &http.Response{
							StatusCode: http.StatusOK,
							Status:     "200 OK",
							Body: io.NopCloser(strings.NewReader(
								`{"setup":"onRuntimeVersion","runtimeVersion":9,"release":null}`,
							)),
							Header:  make(http.Header),
							Request: req,
						}, nil
					}),
				},
			}

			acceptance, err := client.AcceptLocalRun(t.Context(), tc.run)
			if err != nil {
				t.Fatalf("AcceptLocalRun() error = %v", err)
			}
			if sent != tc.want {
				t.Errorf("request = %s, want %s", sent, tc.want)
			}
			if acceptance.Setup != LocalRunOnRuntimeVersion || acceptance.RuntimeVersion != 9 {
				t.Errorf("acceptance = %+v, want runtime version 9", acceptance)
			}
		})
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

// Checks that the preceding progress event was delivered before the client reads the final result.
type progressCheck func()

func (check progressCheck) Read([]byte) (int, error) {
	check()
	return 0, io.EOF
}

func TestUpgradeAppStreamsProgressBeforeReadingTheResult(t *testing.T) {
	t.Parallel()

	const progress = `{"progress":{"id":"project","name":"Project file","state":"Completed",` +
		`"step":{"name":"Project file","messages":[{"status":"OK","text":"Updated project"}]}}}`
	const result = `{"result":{"message":"Check the project","exitCode":3,"steps":[{"name":"Project file"}]}}`
	var delivered bool
	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				if got := req.Header.Get("Accept"); got != "application/x-ndjson" {
					t.Errorf("Accept = %q", got)
				}
				return &http.Response{
					StatusCode: http.StatusOK,
					Header:     http.Header{"Content-Type": {"application/x-ndjson; charset=utf-8"}},
					Body: io.NopCloser(io.MultiReader(
						strings.NewReader(progress+"\n"),
						progressCheck(func() {
							if !delivered {
								t.Fatal("client read the result before delivering progress")
							}
						}),
						strings.NewReader(result),
					)),
				}, nil
			}),
		},
	}
	got, err := client.UpgradeApp(t.Context(), AppUpgrade{
		ProjectFolder: "/tmp/app",
		OnProgress: func(event AppUpgradeProgress) {
			delivered = true
			if event.ID != "project" || event.State != "Completed" || event.Step == nil ||
				len(event.Step.Messages) != 1 || event.Step.Messages[0].Text != "Updated project" {
				t.Errorf("unexpected progress: %+v", event)
			}
		},
	})
	if err != nil || !delivered || got.ExitCode != AppUpgradeExitManualRequired || len(got.Steps) != 1 {
		t.Errorf("UpgradeApp() = %+v, %v, delivered = %v", got, err, delivered)
	}
}

func TestUpgradeStreamRequiresFinalResult(t *testing.T) {
	t.Parallel()

	for _, test := range []struct{ body, want string }{
		{`{"progress":{"state":"Started"}}`, "EOF"},
		{`{"result":`, "EOF"},
		{`{"error":"The repository has local changes"}`, "local changes"},
	} {
		_, err := readUpgradeStream(strings.NewReader(test.body), nil)
		if err == nil || !strings.Contains(err.Error(), test.want) {
			t.Errorf("readUpgradeStream(%q) error = %v, want %q", test.body, err, test.want)
		}
	}
}

func TestUpgradePreviewNeverFallsBackToApply(t *testing.T) {
	t.Parallel()
	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{
			Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
				if req.URL.Path != upgradePath+"/preview" {
					t.Fatalf("unsafe preview URL %q", req.URL.Path)
				}
				return &http.Response{
					StatusCode: http.StatusNotFound, Status: "404 Not Found",
					Body: http.NoBody, Header: make(http.Header), Request: req,
				}, nil
			}),
		},
	}
	_, err := client.UpgradeApp(t.Context(), AppUpgrade{DryRun: true, IncludeReport: true})
	if !errors.Is(err, errUnexpectedUpgradeStatus) {
		t.Errorf("preview against older server returned %v", err)
	}
}
