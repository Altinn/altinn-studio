package studioctlserver

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

const (
	progressFrame = `{"type":"progress","runId":"abc","schemaVersion":1,"sequence":1,"phase":"Analyze","activity":"Compiling","ruleId":"csharp.analysis"}` + "\n"
	resultFrame   = `{"type":"result","runId":"abc","schemaVersion":1,"result":{"exitCode":3,"report":{"schemaVersion":1,"runId":"abc","mode":"preview","kind":"v9","outcome":"manual","findings":[{"code":"check.api","title":"Review processor"}]}}}` + "\n"
)

func TestPreviewProgressPrecedesResult(t *testing.T) {
	t.Parallel()
	ctx, cancel := context.WithTimeout(t.Context(), 5*time.Second)
	defer cancel()
	observed := make(chan struct{})
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != upgradePath+"/preview" {
			t.Errorf("unexpected request %s", r.URL.Path)
		}
		w.Header().Set("Content-Type", upgradeStreamType+"; charset=utf-8")
		if _, err := io.WriteString(w, progressFrame); err != nil {
			t.Error(err)
		}
		if err := http.NewResponseController(w).Flush(); err != nil {
			t.Error(err)
		}
		select {
		case <-observed:
			if _, err := io.WriteString(w, resultFrame); err != nil {
				t.Error(err)
			}
		case <-ctx.Done():
			t.Error("progress did not arrive before result")
		}
	}))
	defer server.Close()
	client := &Client{
		cfg: testConfig(t),
		http: &http.Client{Transport: roundTripFunc(func(r *http.Request) (*http.Response, error) {
			r.URL.Host = server.Listener.Addr().String()
			return http.DefaultTransport.RoundTrip(r)
		})},
	}
	got, err := client.UpgradeApp(ctx, AppUpgrade{Preview: true, Kind: "v9", OnProgress: func(p UpgradeProgress) {
		if p.Sequence != 1 || p.RunID != "abc" || p.Phase != "Analyze" || p.Activity != "Compiling" ||
			p.RuleID != "csharp.analysis" {
			t.Errorf("progress %v", p)
		}
		close(observed)
	}})
	if err != nil || got.ExitCode != 3 || got.Report.Findings[0].Title != "Review processor" {
		t.Fatalf("preview %v, %v", got, err)
	}
}

func TestIncompleteUpgradeStream(t *testing.T) {
	t.Parallel()
	for name, body := range map[string]string{
		"truncated":           progressFrame,
		"double result":       resultFrame + resultFrame,
		"wrong run":           progressFrame + strings.ReplaceAll(resultFrame, "abc", "def"),
		"repeated progress":   progressFrame + progressFrame + resultFrame,
		"wrong mode":          strings.ReplaceAll(resultFrame, "preview", "apply"),
		"missing phase":       strings.Replace(progressFrame, "Analyze", "", 1) + resultFrame,
		"preview with writes": strings.Replace(resultFrame, `"findings"`, `"changes":[{"path":"App/Foo.cs","applied":true}],"findings"`, 1),
		"staged only":         strings.Replace(resultFrame, `"findings"`, `"changes":[{"path":"App/Foo.cs","staged":true}],"findings"`, 1),
		"absent code":         strings.Replace(resultFrame, `"exitCode":3,`, "", 1),
		"invalid outcome":     strings.Replace(resultFrame, "manual", "completed", 1),
		"unknown schema":      strings.ReplaceAll(resultFrame, `"schemaVersion":1`, `"schemaVersion":2`),
	} {
		t.Run(name, func(t *testing.T) {
			t.Parallel()
			_, err := decodeUpgradeStream(
				json.NewDecoder(strings.NewReader(body)),
				AppUpgrade{Preview: true, Kind: "v9"},
			)
			if !errors.Is(err, errIncompleteUpgrade) {
				t.Fatalf("error %v", err)
			}
		})
	}
}

func TestPreviewNeverFallsBackOrFollowsRedirect(t *testing.T) {
	t.Parallel()
	for _, status := range []int{http.StatusNotFound, http.StatusOK, http.StatusTemporaryRedirect} {
		t.Run(http.StatusText(status), func(t *testing.T) {
			t.Parallel()
			calls := 0
			client := &Client{
				cfg: testConfig(t),
				http: &http.Client{Transport: roundTripFunc(func(req *http.Request) (*http.Response, error) {
					calls++
					if req.URL.Path != upgradePath+"/preview" {
						t.Fatalf("unexpected request %s", req.URL.Path)
					}
					return &http.Response{
						Header: http.Header{
							"Location": []string{upgradePath},
						},
						StatusCode: status,
						Body:       io.NopCloser(strings.NewReader(`{"exitCode":0}`)),
					}, nil
				})},
			}
			if _, err := client.UpgradeApp(
				t.Context(),
				AppUpgrade{Preview: true, Kind: "v9"},
			); err == nil ||
				calls != 1 {
				t.Fatalf("error %v, calls %d", err, calls)
			}
		})
	}
}

func TestUpgradeResponseContractFollowsRequest(t *testing.T) {
	t.Parallel()
	const buffered = `{"message":"upgrade completed","output":"ok","exitCode":0}`
	for _, test := range []struct {
		kind, mediaType, body string
		ok                    bool
	}{
		{"frontend-v4", "application/json", buffered, true},
		{"backend-v8", "application/json", buffered, true},
		{"backend-v8", "application/json", buffered + buffered, false},
		{"backend-v8", "application/json", `{"output":"missing exit code"}`, false},
		{"v9", "application/json", buffered, false},
		{"v9", upgradeStreamType, buffered, false},
		{"v9", upgradeStreamType, strings.Replace(resultFrame, "preview", "apply", 1), true},
	} {
		response := &http.Response{
			Header: http.Header{"Content-Type": []string{test.mediaType}},
			Body:   io.NopCloser(strings.NewReader(test.body)),
		}
		_, err := decodeUpgradeResponse(response, AppUpgrade{Kind: test.kind})
		if (err == nil) != test.ok {
			t.Errorf("%s / %s: %s returned %v", test.kind, test.mediaType, test.body, err)
		}
	}
}

func TestUpgradeChangeKeepsAbsentFileHashesNull(t *testing.T) {
	t.Parallel()
	for _, wire := range []string{
		`{"path":"new.cs","operation":"create","beforeHash":null,"afterHash":"new","owners":["rule"],"applied":true,"staged":true}`,
		`{"path":"old.cs","operation":"delete","beforeHash":"old","afterHash":null,"owners":[],"applied":false,"staged":false}`,
	} {
		var change UpgradeChange
		if err := json.Unmarshal([]byte(wire), &change); err != nil {
			t.Fatal(err)
		}
		got, err := json.Marshal(change)
		if err != nil || string(got) != wire {
			t.Fatalf("round trip changed report: %s, %v", got, err)
		}
	}
}
