package upgradeparity_test

import (
	"bytes"
	"context"
	"crypto/sha256"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"maps"
	"os"
	"os/exec"
	pathpkg "path"
	"path/filepath"
	"slices"
	"strconv"
	"strings"
	"testing"
	"time"

	"altinn.studio/studioctl/internal/studioctlserver"
)

func snapshotSources(t *testing.T) []string {
	t.Helper()
	manifest := os.Getenv("STUDIOCTL_PARITY_MANIFEST")
	if manifest == "" {
		t.Skip("Set STUDIOCTL_PARITY_MANIFEST to a private list of snapshot directories.")
	}
	data, err := os.ReadFile(manifest)
	if err != nil || len(bytes.TrimSpace(data)) == 0 {
		t.Fatal("empty or unreadable snapshot manifest")
	}
	return strings.Split(strings.TrimSuffix(string(data), "\n"), "\n")
}

func TestPairedUpgrades(t *testing.T) {
	sources := snapshotSources(t)
	baseline := os.Getenv("STUDIOCTL_PARITY_BASELINE")
	candidate := os.Getenv("STUDIOCTL_PARITY_CANDIDATE")
	if !filepath.IsAbs(baseline) || !filepath.IsAbs(candidate) || baseline == candidate {
		t.Fatal("set STUDIOCTL_PARITY_BASELINE and STUDIOCTL_PARITY_CANDIDATE to distinct absolute installation paths")
	}
	buildApps := os.Getenv("STUDIOCTL_PARITY_SKIP_BUILD") != "1"
	var cases, matched, built, bothBuilt, failedOriginal int
	for i, line := range sources {
		t.Run(strconv.Itoa(i+1), func(t *testing.T) {
			cases++
			source := strings.TrimSuffix(line, "\r")
			validateSnapshot(t, source)
			// The CLI includes absolute paths in its output. Recreate the same path for both sides.
			work := t.TempDir()
			var original snapshot
			if buildApps {
				input := prepare(t, work, source)
				original = input.snapshot(t, snapshot{})
				if input.compile(t).code != 0 {
					failedOriginal++
				}
				clearWork(t, work)
			}
			before := measure(t, work, source, baseline, buildApps)
			if buildApps && !original.equal(before.input) {
				t.Fatal("original build used a different input")
			}
			clearWork(t, work)
			after := measure(t, work, source, candidate, buildApps)
			if before.build != nil && after.build != nil {
				built++
				if before.build.code == 0 && after.build.code == 0 {
					bothBuilt++
				}
			}
			if reasons := differences(before, after); len(reasons) != 0 {
				t.Error(strings.Join(reasons, ", "))
				return
			}
			matched++
		})
	}
	t.Logf("matched %d/%d, builds enabled %t, failed original builds %d, both upgraded copies built %d/%d",
		matched, cases, buildApps, failedOriginal, bothBuilt, built)
}

func validateSnapshot(t *testing.T, source string) {
	t.Helper()
	if !filepath.IsAbs(source) {
		t.Fatal("expected an absolute snapshot path")
	}
	err := filepath.WalkDir(source, func(_ string, entry fs.DirEntry, err error) error {
		if err != nil || entry.Name() == ".git" || entry.Type()&fs.ModeSymlink != 0 {
			return fs.ErrInvalid
		}
		return nil
	})
	if err != nil {
		t.Fatal("expected a readable snapshot without Git metadata or symlinks")
	}
}

type checkout struct {
	root string
	env  []string
}

func clearWork(t *testing.T, work string) {
	t.Helper()
	if os.RemoveAll(work) != nil {
		t.Fatal("could not clear the working directory")
	}
}

func prepare(t *testing.T, work, source string) checkout {
	t.Helper()
	root := filepath.Join(work, "repo")
	if os.CopyFS(root, os.DirFS(source)) != nil {
		t.Fatal("cannot copy the snapshot")
	}

	home := filepath.Join(work, "home")
	if os.Mkdir(home, 0o700) != nil {
		t.Fatal("cannot create a temporary home")
	}
	env := []string{
		"HOME=" + home, "TMPDIR=" + home, "PATH=" + os.Getenv("PATH"), "LANG=C.UTF-8", "TZ=UTC",
		"MSBUILDDISABLENODEREUSE=1", "UseSharedCompilation=false", "NuGetAudit=false",
		"DOTNET_CLI_TELEMETRY_OPTOUT=1", "DOTNET_NOLOGO=1", "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1",
		"STUDIOCTL_HOME=" + home, "STUDIOCTL_SOCKET_DIR=" + home, "STUDIOCTL_NO_UPDATE_CHECK=1",
		"GIT_TERMINAL_PROMPT=0", "GIT_AUTHOR_DATE=2026-01-01T00:00:00Z", "GIT_COMMITTER_DATE=2026-01-01T00:00:00Z",
	}
	if dotnet, ok := os.LookupEnv("DOTNET_ROOT"); ok {
		env = append(env, "DOTNET_ROOT="+dotnet)
	}
	c := checkout{root: root, env: env}
	c.git(t, "init", "-q", "--initial-branch=main")
	c.git(t, "config", "user.name", "Test")
	c.git(t, "config", "user.email", "test@localhost")
	c.git(t, "add", "-f", "--", ".")
	c.commit(t)
	return c
}

func (c checkout) execute(t *testing.T, command string, args ...string) process {
	t.Helper()
	const timeout = 3 * time.Minute
	ctx, cancel := context.WithTimeout(t.Context(), timeout)
	defer cancel()
	cmd := exec.CommandContext(ctx, command, args...)
	cmd.Dir, cmd.Env = c.root, c.env
	// A timed-out command can leave a child holding an output pipe open.
	const pipeTimeout = 5 * time.Second
	cmd.WaitDelay = pipeTimeout
	var out, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &out, &stderr
	err := cmd.Run()
	_, exited := errors.AsType[*exec.ExitError](err)
	if ctx.Err() != nil || (err != nil && !exited) || cmd.ProcessState.ExitCode() < 0 {
		t.Fatalf("%s did not finish normally", filepath.Base(command))
	}
	return process{stdout: out.String(), stderr: stderr.String(), code: cmd.ProcessState.ExitCode()}
}

func (c checkout) git(t *testing.T, args ...string) string {
	t.Helper()
	result := c.execute(t, "git", args...)
	if result.code != 0 {
		t.Fatal("failed to prepare or inspect Git state")
	}
	return result.stdout
}

func (c checkout) commit(t *testing.T) {
	t.Helper()
	c.git(t, "commit", "-q", "--allow-empty", "-m", "snapshot")
}

func (c checkout) snapshot(t *testing.T, input snapshot) snapshot {
	t.Helper()
	state := snapshot{index: c.git(t, "write-tree"), files: make(map[string]file)}
	tracked := make(map[string]bool)
	for path := range strings.SplitSeq(c.git(t, "ls-files", "-z"), "\x00") {
		tracked[path] = true
	}
	// Git has no entry for an empty folder. Its presence still changes how a later
	// rule finds task UIs, so inspect the checkout independently of the index.
	root := os.DirFS(c.root)
	generated := input.buildOutputFilter()
	err := fs.WalkDir(root, ".", func(path string, entry fs.DirEntry, err error) error {
		if err != nil {
			return err
		}
		if path == ".git" {
			return fs.SkipDir
		}
		if path == "." || (!tracked[path] && generated(path)) {
			return nil
		}
		f, err := readFile(root, path, entry)
		if err != nil {
			return err
		}
		state.files[path] = f
		return nil
	})
	if err != nil {
		t.Fatal("cannot snapshot working tree")
	}
	return state
}

// An app can have a UI folder named bin or obj. Only ignore newly generated,
// untracked paths under the build directories of actual projects.
func (s snapshot) buildOutputFilter() func(string) bool {
	roots := make(map[string]bool)
	for name := range s.files {
		if strings.HasSuffix(name, ".csproj") {
			dir := pathpkg.Dir(name)
			roots[pathpkg.Join(dir, "bin")] = true
			roots[pathpkg.Join(dir, "obj")] = true
		}
	}
	return func(name string) bool {
		if _, existed := s.files[name]; existed {
			return false
		}
		for p := name; p != "."; p = pathpkg.Dir(p) {
			if roots[p] {
				return true
			}
		}
		return false
	}
}

func readFile(root fs.FS, path string, entry fs.DirEntry) (file, error) {
	info, err := entry.Info()
	if err != nil {
		return file{}, fmt.Errorf("stat app entry: %w", err)
	}
	if entry.IsDir() {
		return file{mode: info.Mode()}, nil
	}
	if !info.Mode().IsRegular() {
		return file{}, fs.ErrInvalid
	}
	reader, err := root.Open(path)
	if err != nil {
		return file{}, fmt.Errorf("open app file: %w", err)
	}
	hash := sha256.New()
	_, err = io.Copy(hash, reader)
	return file{mode: info.Mode(), digest: [sha256.Size]byte(hash.Sum(nil))}, errors.Join(err, reader.Close())
}

func (c checkout) compile(t *testing.T) *build {
	t.Helper()
	result := c.execute(t, "dotnet", "build", "App/App.csproj", "--disable-build-servers", "--nologo", "-v:q")
	var diagnostics []string
	for line := range strings.SplitSeq(result.stdout+"\n"+result.stderr, "\n") {
		if strings.Contains(line, ": error ") || strings.Contains(line, ": warning ") {
			diagnostics = append(diagnostics, line)
		}
	}
	if result.code != 0 && len(diagnostics) == 0 {
		t.Fatal("build failed without a diagnostic")
	}
	slices.Sort(diagnostics)
	return &build{code: result.code, diagnostics: diagnostics}
}

func measure(t *testing.T, work, source, installation string, buildApps bool) run {
	t.Helper()
	c := prepare(t, work, source)
	bin := filepath.Join(installation, "bin")
	if os.Symlink(bin, filepath.Join(work, "home", "bin")) != nil {
		t.Fatal("cannot link the installed binaries")
	}
	cli := filepath.Join(bin, "studioctl")
	defer func() {
		if c.execute(t, cli, "server", "down").code != 0 {
			t.Error("could not stop the isolated server")
		}
	}()

	r := run{input: c.snapshot(t, snapshot{})}
	upgrade := func() pass {
		output := c.execute(t, cli, "app", "upgrade", "v9", "--json")
		return observe(t, output, c.snapshot(t, r.input))
	}
	r.first = upgrade()
	if r.first.outcome != studioctlserver.AppUpgradeExitSuccess &&
		r.first.outcome != studioctlserver.AppUpgradeExitManualRequired {
		return r
	}
	c.commit(t)
	if buildApps {
		// Build exactly the staged content. No generated files from the build may affect the rerun.
		clone := filepath.Join(work, "build")
		c.git(t, "clone", "-q", "--no-local", ".", clone)
		builder := checkout{root: clone, env: c.env}
		r.build = builder.compile(t)
	}
	second := upgrade()
	r.second = &second
	return r
}

func TestStagingIsIndependentOfFileContent(t *testing.T) {
	source := t.TempDir()
	write := func(root, name, text string) {
		t.Helper()
		if err := os.WriteFile(filepath.Join(root, name), []byte(text), 0o600); err != nil {
			t.Fatal(err)
		}
	}
	write(source, "sibling.txt", "original")
	c := prepare(t, t.TempDir(), source)
	initial := c.snapshot(t, snapshot{})
	write(c.root, "sibling.txt", "concurrent edit")
	unstaged := c.snapshot(t, initial)
	c.git(t, "add", "sibling.txt")
	staged := c.snapshot(t, initial)
	if initial.index != unstaged.index || staged.index == unstaged.index {
		t.Error("index must change only on git add")
	}
	if maps.Equal(initial.files, unstaged.files) || !maps.Equal(unstaged.files, staged.files) {
		t.Error("working tree must change only on write")
	}
	data, err := os.ReadFile(filepath.Join(source, "sibling.txt"))
	if err != nil || string(data) != "original" {
		t.Error("edited the snapshot")
	}
}

func TestSnapshotDistinguishesEmptyTaskFoldersFromBuildProducts(t *testing.T) {
	source := t.TempDir()
	if err := os.WriteFile(filepath.Join(source, "App.csproj"), []byte("<Project/>"), 0o600); err != nil {
		t.Fatal(err)
	}
	c := prepare(t, t.TempDir(), source)
	initial := c.snapshot(t, snapshot{})
	if err := os.MkdirAll(filepath.Join(c.root, "obj", "Release"), 0o700); err != nil {
		t.Fatal(err)
	}
	const output = "obj/Release/app.dll"
	if err := os.WriteFile(filepath.Join(c.root, output), []byte("generated"), 0o600); err != nil {
		t.Fatal(err)
	}
	if !initial.equal(c.snapshot(t, initial)) {
		t.Fatal("unexpected build products in snapshot")
	}
	if err := os.MkdirAll(filepath.Join(c.root, "ui", "bin", "layouts"), 0o700); err != nil {
		t.Fatal(err)
	}
	after := c.snapshot(t, initial)
	if initial.index != after.index || !after.files["ui/bin/layouts"].mode.IsDir() {
		t.Fatal("missed an empty UI folder")
	}
	c.git(t, "add", "-f", output)
	if _, ok := c.snapshot(t, initial).files[output]; !ok {
		t.Fatal("missed a staged build product")
	}
}
