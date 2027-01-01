package printer

import (
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"log/slog"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"

	"altinn.studio/pdf3/internal/types"
)

// standInEnv makes the test binary a printer that does what each document says.
const standInEnv = "PDF3_TEST_PRINTER"

func TestMain(m *testing.M) {
	if os.Getenv(standInEnv) != "" {
		standIn(os.Args[1], os.Args[2])
		return
	}
	check(os.Setenv(standInEnv, "1"))
	os.Exit(m.Run())
}

// standIn answers with its process ID and its memory limit, unless the document says something else.
func standIn(fontsDir, megabytes string) {
	if _, err := os.Stat(fontsDir); err != nil {
		os.Exit(1)
	}
	for {
		var length uint32
		if binary.Read(os.Stdin, binary.LittleEndian, &length) != nil {
			return
		}
		document, err := io.ReadAll(io.LimitReader(os.Stdin, int64(length)))
		check(err)
		says := strings.TrimSpace(string(document))
		switch {
		case says == "crash", says == "crash if ordinary" && megabytes == "256":
			_, err = os.Stderr.WriteString("Stopped at blocks.rs:1")
			check(err)
			os.Exit(101)
		case says == "killed":
			check(syscall.Kill(os.Getpid(), syscall.SIGKILL))
		case says == "hang":
			time.Sleep(time.Minute)
		case says == "nonsense":
			_, err = os.Stdout.WriteString("thread 'main' panicked")
			check(err)
		case says == "refused":
			respond(answerRefused, "not in the model")
		case says == "damaged":
			respond(answerPictureFailed, "a picture is damaged")
		case strings.HasPrefix(says, "wait for "):
			// Two documents that wait for each other must be printed at the same time
			name := strings.TrimPrefix(says, "wait for ")
			check(os.WriteFile(name, nil, 0o600))
			for files := 0; files < 2; time.Sleep(time.Millisecond) {
				entries, err := os.ReadDir(filepath.Dir(name))
				check(err)
				files = len(entries)
			}
			respond(answerPDF, "")
		case says == "answer and end":
			respond(answerPDF, strconv.Itoa(os.Getpid()))
			// Long enough to be given the next document first
			time.Sleep(10 * time.Millisecond)
			return
		default:
			respond(answerPDF, fmt.Sprintf("%d %s", os.Getpid(), megabytes))
		}
	}
}

// respond ends the stand-in when it may leave nothing in memory, as the printer does.
func respond(kind byte, content string) {
	head := binary.LittleEndian.AppendUint32([]byte{kind}, uint32(len(content)))
	_, err := os.Stdout.Write(append(head, content...))
	check(err)
	if megabytesLeft := os.Args[4]; megabytesLeft == "0" {
		os.Exit(0)
	}
}

func check(err error) {
	if err != nil {
		panic(err)
	}
}

func newTestPrinters(t *testing.T) *Printers {
	t.Helper()
	p, err := New(t.Context(), slog.New(slog.DiscardHandler), os.Args[0], t.TempDir())
	if err != nil {
		t.Fatalf("New() error = %v", err)
	}
	return p
}

func mustPrint(t *testing.T, p *Printers, document string) string {
	t.Helper()
	pdf, err := p.Print(t.Context(), []byte(document))
	if err != nil {
		t.Fatalf("Print(%.20q) error = %v", document, err)
	}
	return string(pdf)
}

func TestNew_FailsWithoutFonts(t *testing.T) {
	if _, err := New(t.Context(), slog.New(slog.DiscardHandler), os.Args[0], "missing"); err == nil {
		t.Error("New() error = nil, want one")
	}
}

func TestPrint_SaysWhyADocumentIsNotPrintedAndPrintsTheNext(t *testing.T) {
	tests := []struct {
		want     error
		document string
		reason   string
	}{
		{document: "refused", want: types.ErrDocumentRefused, reason: "not in the model"},
		{document: "damaged", want: types.ErrPictureFailed, reason: "a picture is damaged"},
		{document: "crash", want: types.ErrDocumentRefused, reason: "exit status 101: Stopped at blocks.rs:1"},
		{document: "killed", want: types.ErrGenerationFail},
		{document: "nonsense", want: types.ErrGenerationFail},
	}
	p := newTestPrinters(t)
	for _, tt := range tests {
		t.Run(tt.document, func(t *testing.T) {
			// More than there are printers
			for range 6 {
				_, err := p.Print(t.Context(), []byte(tt.document))
				if err == nil || !err.Is(tt.want) || !strings.Contains(err.Error(), tt.reason) {
					t.Fatalf("Print() error = %v, want %v with %q", err, tt.want, tt.reason)
				}
			}
			mustPrint(t, p, "a")
		})
	}
}

func TestPrint_StopsAPrinterThatNobodyWaitsFor(t *testing.T) {
	p := newTestPrinters(t)
	for name, tt := range map[string]struct {
		want  error
		limit time.Duration
	}{
		"the app is gone": {want: types.ErrClientDropped, limit: time.Minute},
		"the time is up":  {want: types.ErrTimeout, limit: 20 * time.Millisecond},
	} {
		t.Run(name, func(t *testing.T) {
			for range 6 {
				ctx, cancel := context.WithTimeout(t.Context(), tt.limit)
				time.AfterFunc(100*time.Millisecond, cancel)
				if _, err := p.Print(ctx, []byte("hang")); err == nil || !err.Is(tt.want) {
					t.Fatalf("Print() error = %v, want %v", err, tt.want)
				}
			}
			mustPrint(t, p, "a")
		})
	}
}

func TestPrint_ChoosesThePrinter(t *testing.T) {
	p := newTestPrinters(t)
	for name, tt := range map[string]struct{ document, megabytes string }{
		"ordinary":                 {"a", "256"},
		"large":                    {strings.Repeat("a", largeDocument), "1536"},
		"ordinary that needs more": {"crash if ordinary", "1536"},
	} {
		t.Run(name, func(t *testing.T) {
			if got := mustPrint(t, p, tt.document); !strings.HasSuffix(got, " "+tt.megabytes) {
				t.Errorf("printed by %q, want one with %s MB", got, tt.megabytes)
			}
		})
	}
}

func TestPrint_KeepsUsingThePrinters(t *testing.T) {
	p := newTestPrinters(t)
	processes := map[string]bool{}
	for range 40 {
		processes[mustPrint(t, p, "a")] = true
	}
	if len(processes) > 4 {
		t.Errorf("%d processes printed 40 documents, want at most 4", len(processes))
	}
}

func TestPrint_GivesEachLargeDocumentANewPrinter(t *testing.T) {
	p := newTestPrinters(t)
	large := strings.Repeat("a", largeDocument)
	if first, second := mustPrint(t, p, large), mustPrint(t, p, large); first == second {
		t.Errorf("both documents were printed by %q", first)
	}
}

func TestPrint_PrintsADocumentThatWasGivenToAPrinterThatEnds(t *testing.T) {
	p := newTestPrinters(t)
	processes := map[string]bool{}
	for range 40 {
		processes[mustPrint(t, p, "answer and end")] = true
	}
	if len(processes) != 40 {
		t.Errorf("%d processes printed 40 documents, want one each", len(processes))
	}
}

func TestRunPrinter_NoticesAnEndBeforeTheNextDocument(t *testing.T) {
	q := newQueue(slog.New(slog.DiscardHandler), "ordinary", os.Args[0], t.TempDir(), 256, 3, 192)
	ended := make(chan error, 1)
	go func() { ended <- q.runPrinter(t.Context()) }()
	j := job{ctx: t.Context(), document: []byte("answer and end"), outcome: make(chan outcome, 1)}
	q.jobs <- j
	<-j.outcome
	select {
	case err := <-ended:
		if err != nil {
			t.Errorf("runPrinter() error = %v", err)
		}
	case <-time.After(10 * time.Second):
		t.Error("runPrinter() still waits for a document")
	}
}

func TestPrint_PrintsAtTheSameTime(t *testing.T) {
	p := newTestPrinters(t)
	dir := t.TempDir()
	var printing sync.WaitGroup
	for _, name := range []string{"a", "b"} {
		printing.Go(func() { mustPrint(t, p, "wait for "+filepath.Join(dir, name)) })
	}
	printing.Wait()
}

// startHanging prints documents of size bytes that never finish, and returns when they are kept. stop makes the app go
// away.
func startHanging(t *testing.T, p *Printers, documents, size int) (stop func()) {
	t.Helper()
	ctx, cancel := context.WithCancel(t.Context())
	document := []byte("hang" + strings.Repeat(" ", size-len("hang")))
	var printing sync.WaitGroup
	for range documents {
		printing.Go(func() {
			if _, err := p.Print(ctx, document); err == nil || !err.Is(types.ErrClientDropped) {
				t.Errorf("Print() error = %v, want %v", err, types.ErrClientDropped)
			}
		})
	}
	for p.kept.Load() < int64(documents*size) {
		time.Sleep(time.Millisecond)
	}
	return func() {
		cancel()
		printing.Wait()
	}
}

func TestPrint_DoesNotLetOrdinaryDocumentsWaitForLargeOnes(t *testing.T) {
	p := newTestPrinters(t)
	defer startHanging(t, p, 6, largeDocument)()
	mustPrint(t, p, "a")
}

func TestPrint_RefusesADocumentOnlyWhileThereIsNoRoom(t *testing.T) {
	p := newTestPrinters(t)
	stop := startHanging(t, p, maxKept/types.MaxRequestSize, types.MaxRequestSize)
	if _, err := p.Print(t.Context(), []byte("a")); err == nil || !err.Is(types.ErrQueueFull) {
		t.Errorf("Print() error = %v, want %v", err, types.ErrQueueFull)
	}
	stop()
	mustPrint(t, p, "a")
}
