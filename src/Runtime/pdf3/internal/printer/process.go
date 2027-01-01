package printer

import (
	"bytes"
	"context"
	"encoding/binary"
	"fmt"
	"io"
	"os"
	"os/exec"
	"strings"
	"syscall"
)

// What a printer answers with, before the length and the PDF or the reason. See the printer's README.
const (
	answerPDF byte = iota
	answerRefused
	answerPictureFailed
)

type answer struct {
	content []byte
	kind    byte
}

// process is a printer that runs and prints one document at a time.
type process struct {
	command   *exec.Cmd
	documents io.WriteCloser
	// answers is closed when the printer has ended or answered with nonsense.
	answers chan answer
	// complaint is where the program was when it failed. It never has anything of a document in it.
	complaint bytes.Buffer
}

func startProcess(command *exec.Cmd) (*process, error) {
	documents, err := command.StdinPipe()
	if err != nil {
		return nil, fmt.Errorf("open the printer's input: %w", err)
	}
	output, err := command.StdoutPipe()
	if err != nil {
		return nil, fmt.Errorf("open the printer's output: %w", err)
	}
	p := &process{command: command, documents: documents, answers: make(chan answer)}
	command.Stderr = &p.complaint
	if err := command.Start(); err != nil {
		return nil, fmt.Errorf("start the printer: %w", err)
	}

	go p.readAnswers(output)
	return p, nil
}

func (p *process) readAnswers(output io.Reader) {
	defer close(p.answers)
	for {
		var head [5]byte
		if _, err := io.ReadFull(output, head[:]); err != nil || head[0] > answerPictureFailed {
			return
		}
		var content bytes.Buffer
		if _, err := io.CopyN(&content, output, int64(binary.LittleEndian.Uint32(head[1:]))); err != nil {
			return
		}
		p.answers <- answer{kind: head[0], content: content.Bytes()}
	}
}

// print returns false when the printer cannot be used anymore: it has ended, or it was stopped because ctx is done.
func (p *process) print(ctx context.Context, document []byte) (answer, bool) {
	cancelStop := context.AfterFunc(ctx, p.kill)
	p.write(document)
	printed, ok := <-p.answers
	return printed, cancelStop() && ok
}

// write does not say when it fails, since the printer has ended then, and answers is closed.
func (p *process) write(document []byte) {
	length := binary.LittleEndian.AppendUint32(nil, uint32(len(document))) //nolint:gosec // At most MaxRequestSize.
	if _, err := p.documents.Write(length); err == nil {
		_, _ = p.documents.Write(document) //nolint:errcheck // As above.
	}
}

func (p *process) kill() {
	_ = p.command.Process.Kill() //nolint:errcheck // The only error is that it has ended already.
}

// ended is how a printer ended.
type ended struct {
	state     *os.ProcessState
	complaint string
}

func (e *ended) String() string {
	return strings.TrimSuffix(e.state.String()+": "+strings.TrimSpace(e.complaint), ": ")
}

// isKilled is whether the system stopped the printer, since it had no more memory, or the worker did, since it did not
// understand the answer or nobody waited for it.
func (e *ended) isKilled() bool {
	status, ok := e.state.Sys().(syscall.WaitStatus)
	return ok && status.Signal() == syscall.SIGKILL
}

// stop ends the printer if it has not ended, and returns how it did.
func (p *process) stop() *ended {
	p.kill()
	for range p.answers { //nolint:revive // The output must be read to its end before Wait closes it.
	}
	_ = p.command.Wait() //nolint:errcheck // The error only repeats the state.
	return &ended{state: p.command.ProcessState, complaint: p.complaint.String()}
}
