// Package upgradeparity compares the public behavior of two installed CLIs on independent app copies.
package upgradeparity_test

import (
	"crypto/sha256"
	"encoding/json"
	"io/fs"
	"maps"
	"regexp"
	"slices"
	"strings"
	"testing"

	"altinn.studio/studioctl/internal/studioctlserver"
)

type file struct {
	digest [sha256.Size]byte
	mode   fs.FileMode
}

type snapshot struct {
	files map[string]file
	index string
}

func (s snapshot) equal(other snapshot) bool {
	return s.index == other.index && maps.Equal(s.files, other.files)
}

type process struct {
	stdout string
	stderr string
	code   int
}

type action struct {
	step   string
	status studioctlserver.AppUpgradeStatus
	text   string
}

type pass struct {
	actions map[action]int
	state   snapshot
	cli     process
	outcome int
}

type run struct {
	build  *build
	second *pass
	input  snapshot
	first  pass
}

type build struct {
	packages    map[string]string
	diagnostics []string
	code        int
}

// Only the semantic analysis step has a timer in the public JSON. Keep durations in app data intact.
var analysisTimer = regexp.MustCompile(
	`("text":\s*"(?:Compiled the app against its current packages in|Semantic analysis unavailable after) )[0-9]+\.[0-9]+s - `,
)

const noResult = -1

func observe(t *testing.T, cli process, state snapshot) pass {
	t.Helper()
	if cli.code != 0 && strings.TrimSpace(cli.stdout) == "" {
		return pass{cli: cli, state: state, outcome: noResult}
	}
	cli.stdout = analysisTimer.ReplaceAllString(cli.stdout, "${1}<elapsed> - ")
	var result struct {
		ExitCode *int                             `json:"exitCode"`
		Steps    []studioctlserver.AppUpgradeStep `json:"steps"`
	}
	if json.Unmarshal([]byte(cli.stdout), &result) != nil || result.ExitCode == nil {
		t.Fatal("no valid upgrade result")
	}
	actions := make(map[action]int)
	for _, step := range result.Steps {
		for _, msg := range step.Messages {
			switch msg.Status {
			case studioctlserver.AppUpgradeStatusWarn,
				studioctlserver.AppUpgradeStatusTodo,
				studioctlserver.AppUpgradeStatusFail:
				actions[action{step.Name, msg.Status, msg.Text}]++
			case studioctlserver.AppUpgradeStatusOK,
				studioctlserver.AppUpgradeStatusInfo,
				studioctlserver.AppUpgradeStatusSkip:
			default:
				t.Fatal("unknown upgrade message status")
			}
		}
	}

	return pass{cli: cli, state: state, actions: actions, outcome: *result.ExitCode}
}

// Keep the output safe for CI. Case numbers refer to lines in the private manifest.
func differences(before, after run) []string {
	if !before.input.equal(after.input) {
		return []string{"different inputs"}
	}

	var reasons []string
	check := func(match bool, reason string) {
		if !match {
			reasons = append(reasons, reason)
		}
	}
	compare := func(label string, a, b pass) {
		check(a.outcome != noResult && b.outcome != noResult, label+" missing result")
		check(a.cli.code == b.cli.code, label+" process exit")
		check(a.outcome == b.outcome, label+" upgrade outcome")
		check(maps.Equal(a.actions, b.actions), label+" actions")
		check(a.cli.stdout == b.cli.stdout && a.cli.stderr == b.cli.stderr, label+" output")
		check(maps.Equal(a.state.files, b.state.files), label+" files")
		check(a.state.index == b.state.index, label+" staged changes")
	}
	compare("first", before.first, after.first)
	if a, b := before.build, after.build; a != nil && b != nil {
		check(a.code == b.code && slices.Equal(a.diagnostics, b.diagnostics), "build")
		check((a.packages == nil) == (b.packages == nil) && maps.Equal(a.packages, b.packages), "packages")
	} else {
		check(a == b, "build coverage")
	}
	if a, b := before.second, after.second; a != nil && b != nil {
		compare("second", *a, *b)
	} else {
		check(a == b, "rerun coverage")
	}
	return reasons
}

func TestDifferences(t *testing.T) {
	newRun := func() run {
		fixture := process{stdout: `{"exitCode":3,"steps":[{"name":"bindings","messages":[
			{"status":"TODO","text":"Review A"},{"status":"TODO","text":"Review B"}]}]}`}
		first := observe(t, fixture, snapshot{files: map[string]file{"App/a": {mode: 0o644}}, index: "tree"})
		return run{first: first, second: &pass{}, build: &build{diagnostics: []string{"CS0001"}}}
	}
	cases := map[string]func(*run){
		"different inputs":   func(r *run) { r.input.index = "different" },
		"first process exit": func(r *run) { r.first.cli.code = 1 },
		"first actions": func(r *run) {
			// Both runs contain two TODOs, but the second declaration lost its warning.
			r.first.cli.stdout = strings.Replace(r.first.cli.stdout, "Review B", "Review A", 1)
			r.first = observe(t, r.first.cli, r.first.state)
		},
		"first files":            func(r *run) { r.first.state.files["App/a"] = file{mode: 0o644, digest: sha256.Sum256([]byte("x"))} },
		"first staged changes":   func(r *run) { r.first.state.index = "tree-with-sibling" },
		"build":                  func(r *run) { r.build.diagnostics = []string{"CS0002"} },
		"second upgrade outcome": func(r *run) { r.second.outcome = 1 },
		"rerun coverage":         func(r *run) { r.second = nil },
		"packages":               func(r *run) { r.build.packages = map[string]string{"Altinn.App.Core/9.0.0": "content"} },
	}
	for reason, change := range cases {
		want, got := newRun(), newRun()
		change(&got)
		if !slices.Contains(differences(want, got), reason) {
			t.Errorf("missed %s", reason)
		}
	}
}

func TestOppositeOutcomesAreTwoDifferences(t *testing.T) {
	completed := run{first: pass{outcome: studioctlserver.AppUpgradeExitSuccess}}
	manual := run{first: pass{outcome: studioctlserver.AppUpgradeExitManualRequired}}
	for _, reasons := range [][]string{differences(completed, manual), differences(manual, completed)} {
		if !slices.Contains(reasons, "first upgrade outcome") {
			t.Error("a matching total hid a changed outcome")
		}
	}
}

func TestIgnoreOnlyAnalysisTime(t *testing.T) {
	read := func(seconds, text string) run {
		stdout := `{"exitCode":0,"steps":[{"name":"Semantic analysis","messages":[
			{"status":"OK","text":"Compiled the app against its current packages in ` + seconds + `s - using symbols."},
			{"status":"INFO","text":"` + text + `"}]}]}`
		return run{first: observe(t, process{stdout: stdout}, snapshot{})}
	}
	want := read("1.0", "7.1s")
	if diff := differences(want, read("2.5", "7.1s")); len(diff) != 0 {
		t.Errorf("unexpected difference %v", diff)
	}
	if diff := differences(want, read("1.0", "7.2s")); !slices.Contains(diff, "first output") {
		t.Error("ignored a change outside the analysis timer")
	}
}

func TestPreflightFailureCannotCountAsAMatch(t *testing.T) {
	stopped := observe(t, process{code: 1, stderr: "missing SDK"}, snapshot{})
	r := run{first: stopped}
	if !slices.Contains(differences(r, r), "first missing result") {
		t.Error("counted two missing reports as an upgrade")
	}
}
