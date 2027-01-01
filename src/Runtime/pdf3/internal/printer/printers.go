// Package printer prints documents with the program in src/Runtime/pdf3/printer, whose README describes how it is
// spoken to.
package printer

import (
	"context"
	"errors"
	"fmt"
	"log/slog"
	"os/exec"
	"strconv"
	"sync/atomic"
	"time"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/trace"

	commontelemetry "altinn.studio/common/telemetry"
	"altinn.studio/pdf3/internal/telemetry"
	"altinn.studio/pdf3/internal/telemetry/attr"
	"altinn.studio/pdf3/internal/types"
)

const (
	// largeDocument is the size, in bytes of JSON, from which a document waits for the large printer. It takes about 110
	// times its size in memory, and an ordinary printer needs 0.3 seconds for one of this size.
	largeDocument = 1024 * 1024
	// maxKept is how many bytes of documents wait or are printed before others are refused.
	maxKept = 128 * 1024 * 1024
	// startRetryDelay is the time between attempts to start a printer that cannot be started.
	startRetryDelay = time.Second
)

var (
	errEnded     = errors.New("the printer ended")
	errEndedIdle = errors.New("the printer ended before it got a document")
)

// Printers are printers that are kept running, so that no document waits for one to start. When a document ends its
// printer, only that printer is replaced.
type Printers struct {
	tracer   trace.Tracer
	ordinary *queue
	large    *queue
	kept     atomic.Int64
}

// queue is where documents wait for one of the printers that have the same limits.
type queue struct {
	logger *slog.Logger
	// command starts a printer.
	command func() *exec.Cmd
	jobs    chan job
	// size is "ordinary" or "large", for telemetry.
	size string
}

type job struct {
	//nolint:containedctx // The printer is stopped when the request is.
	ctx      context.Context
	outcome  chan outcome
	document []byte
}

// outcome has the printer's answer, or how the printer ended without one.
type outcome struct {
	ended  *ended
	answer answer
}

// New starts printers that run until ctx is done, or fails when the program or its fonts are not as they should be.
func New(ctx context.Context, logger *slog.Logger, program, fontsDir string) (*Printers, error) {
	p := &Printers{
		tracer: telemetry.Tracer(),
		// Hundreds of ordinary documents leave less than 192 MB in all, and the next one has to fit in with that
		ordinary: newQueue(logger, "ordinary", program, fontsDir, 256, 3, 192),
		// What a large one leaves could take room that the next one needs
		large: newQueue(logger, "large", program, fontsDir, 1536, 30, 0),
	}
	// Without a document, a printer only reads its fonts
	if output, err := p.ordinary.command().CombinedOutput(); err != nil {
		return nil, fmt.Errorf("start the printer: %w: %s", err, output)
	}

	for range 4 {
		go p.ordinary.keepPrinter(ctx)
	}
	// One, since a few large documents at once could need more memory than there is
	go p.large.keepPrinter(ctx)
	return p, nil
}

func newQueue(logger *slog.Logger, size, program, fontsDir string, megabytes, seconds, megabytesLeft int) *queue {
	arguments := []string{fontsDir, strconv.Itoa(megabytes), strconv.Itoa(seconds), strconv.Itoa(megabytesLeft)}
	return &queue{
		logger: logger.With(attr.PrinterSize, size),
		size:   size,
		command: func() *exec.Cmd {
			//nolint:gosec,noctx // The worker's own program, which runs for longer than any request.
			return exec.Command(program, arguments...)
		},
		jobs: make(chan job),
	}
}

// Print returns the PDF of a document. One that ends an ordinary printer, most likely at its limits, is printed again as
// a large one.
func (p *Printers) Print(ctx context.Context, document []byte) ([]byte, *types.PDFError) {
	size := int64(len(document))
	defer p.kept.Add(-size)
	if p.kept.Add(size) > maxKept {
		return nil, types.NewPDFError(types.ErrQueueFull, "", nil)
	}
	ctx, cancel := context.WithTimeout(ctx, types.DocumentTimeout)
	defer cancel()

	if len(document) < largeDocument {
		printed, err := p.printIn(ctx, p.ordinary, document)
		if err != nil {
			return nil, err
		}
		if printed.ended == nil {
			return printed.result()
		}
	}
	printed, err := p.printIn(ctx, p.large, document)
	if err != nil {
		return nil, err
	}
	return printed.result()
}

func (p *Printers) printIn(ctx context.Context, q *queue, document []byte) (outcome, *types.PDFError) {
	data := telemetry.RequestAttributesFromContext(ctx)
	j := job{ctx: ctx, document: document, outcome: make(chan outcome, 1)}
	for {
		start := time.Now()
		_, waiting := p.tracer.Start(ctx, "pdf.queue.wait")
		waiting.SetAttributes(attribute.String(attr.PrinterSize, q.size))
		select {
		case q.jobs <- j:
			waiting.End()
		case <-ctx.Done():
			waiting.End()
			return outcome{}, stopped(ctx)
		}

		waited := time.Since(start)
		_, span := p.tracer.Start(ctx, "pdf.print")
		span.SetAttributes(attribute.String(attr.PrinterSize, q.size))
		printed := <-j.outcome
		data.SetPrinter(q.size, waited, time.Since(start)-waited)
		if printed.ended != nil && !printed.ended.state.Success() {
			commontelemetry.SetError(span, "printer_ended", fmt.Errorf("%w: %v", errEnded, printed.ended))
		}
		span.End()
		switch {
		case ctx.Err() != nil:
			return outcome{}, stopped(ctx)
		case printed.ended != nil && printed.ended.state.Success():
			// It ended by itself, to give back its memory, before it got the document
			continue
		default:
			return printed, nil
		}
	}
}

// stopped says why ctx is done.
func stopped(ctx context.Context) *types.PDFError {
	if errors.Is(ctx.Err(), context.DeadlineExceeded) {
		return types.NewPDFError(types.ErrTimeout, "", nil)
	}
	return types.NewPDFError(types.ErrClientDropped, "", ctx.Err())
}

func (o outcome) result() ([]byte, *types.PDFError) {
	if o.ended != nil {
		errType := types.ErrDocumentRefused
		if o.ended.isKilled() {
			errType = types.ErrGenerationFail
		}
		return nil, types.NewPDFError(errType, o.ended.String(), errEnded)
	}
	switch o.answer.kind {
	case answerRefused:
		return nil, types.NewPDFError(types.ErrDocumentRefused, string(o.answer.content), nil)
	case answerPictureFailed:
		return nil, types.NewPDFError(types.ErrPictureFailed, string(o.answer.content), nil)
	default:
		return o.answer.content, nil
	}
}

// keepPrinter keeps one printer running, and gives it documents.
func (q *queue) keepPrinter(ctx context.Context) {
	for ctx.Err() == nil {
		if err := q.runPrinter(ctx); err != nil {
			q.logger.Error("Failed to keep a printer running, will retry", attr.Error, err)
			select {
			case <-time.After(startRetryDelay):
			case <-ctx.Done():
			}
		}
	}
}

// runPrinter gives documents to a new printer until it ends or ctx is done. It fails when the printer gets none.
func (q *queue) runPrinter(ctx context.Context) error {
	p, err := startProcess(q.command())
	if err != nil {
		return err
	}
	defer p.stop()

	for used := false; ; used = true {
		select {
		case <-ctx.Done():
			return nil
		case <-p.answers:
			if !used {
				return errEndedIdle
			}
			return nil
		case j := <-q.jobs:
			printed, ok := p.print(j.ctx, j.document)
			if !ok {
				j.outcome <- outcome{ended: p.stop()}
				return nil
			}
			j.outcome <- outcome{answer: printed}
		}
	}
}
