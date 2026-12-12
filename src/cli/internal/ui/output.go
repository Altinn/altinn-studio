// Package ui provides terminal UI components for studioctl.
package ui

import (
	"fmt"
	"io"
	"os"
	"sync"

	"altinn.studio/studioctl/internal/osutil"
)

// Colors checks if color output is enabled.
func Colors() bool {
	_, noColor := os.LookupEnv("NO_COLOR")
	return !noColor && terminalDecorations()
}

func terminalDecorations() bool {
	return os.Getenv(osutil.DisableTerminalDecorationsEnv) == "" && !osutil.IsPowerShellISEHost()
}

// Style functions return ANSI styles for terminal output.
// Using functions instead of package-level vars to satisfy gochecknoglobals.
func errorStyle() Style   { return ColorStyle(ColorRed) }
func warningStyle() Style { return ColorStyle(ColorYellow) }
func successStyle() Style { return ColorStyle(ColorGreen) }
func infoStyle() Style    { return ColorStyle(ColorBlue) }
func dimStyle() Style     { return ColorStyle(ColorGray) }
func actionStyle() Style  { return ColorStyle(ColorMagenta) }

// containerColors returns colors for log output prefixes.
func containerColors() []Color {
	return []Color{
		ColorCyan,
		ColorMagenta,
		ColorYellow,
		ColorGreen,
		ColorBlue,
		ColorRed,
	}
}

// Output provides structured output to the terminal.
type Output struct {
	out io.Writer
	err io.Writer
	// warnings records each warning when set, for a command that reports them in its JSON (ForJSON).
	warnings *[]string
	verbose  bool
	mu       sync.Mutex
}

// NewOutput creates a new Output instance.
func NewOutput(out, errOut io.Writer, verbose bool) *Output {
	return &Output{
		out:      out,
		err:      errOut,
		warnings: nil,
		verbose:  verbose,
		mu:       sync.Mutex{},
	}
}

// ForJSON returns an Output for work done by a command that prints JSON on stdout: what would go to stdout is dropped,
// warnings and errors still go to o's stderr, and the warnings are recorded for the JSON (Warnings).
func (o *Output) ForJSON() *Output {
	return &Output{out: io.Discard, err: o.err, warnings: &[]string{}, verbose: o.verbose, mu: sync.Mutex{}}
}

// Warnings returns the warnings printed through an Output from ForJSON, in order, and nil for other Outputs.
func (o *Output) Warnings() []string {
	o.mu.Lock()
	defer o.mu.Unlock()
	if o.warnings == nil || len(*o.warnings) == 0 {
		return nil
	}
	return append([]string(nil), *o.warnings...)
}

// DefaultOutput returns an Output configured for stdout/stderr.
func DefaultOutput(verbose bool) *Output {
	return NewOutput(os.Stdout, os.Stderr, verbose)
}

// Print writes a message to stdout.
func (o *Output) Print(msg string) {
	err := o.write(o.out, msg, false)
	if err != nil {
		o.logWriteErr(err)
	}
}

// WriteResult writes msg to stdout as it is and returns any write error. Use it for output another program reads,
// where a lost write must fail the command instead of passing unnoticed.
func (o *Output) WriteResult(msg string) error {
	return o.write(o.out, msg, false)
}

// Println writes a message to stdout with a newline.
func (o *Output) Println(msg string) {
	err := o.write(o.out, msg, true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Printf writes a formatted message to stdout.
func (o *Output) Printf(format string, args ...any) {
	err := o.write(o.out, fmt.Sprintf(format, args...), false)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Printlnf writes a formatted message to stdout with a newline.
func (o *Output) Printlnf(format string, args ...any) {
	err := o.write(o.out, fmt.Sprintf(format, args...), true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Error writes an error message to stderr.
func (o *Output) Error(msg string) {
	if Colors() {
		msg = errorStyle().Render(msg)
	}
	err := o.write(o.err, msg, true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Errorf writes a formatted error message to stderr.
func (o *Output) Errorf(format string, args ...any) {
	o.Error(fmt.Sprintf(format, args...))
}

// Errorlnf writes a formatted error message to stderr with a newline.
func (o *Output) Errorlnf(format string, args ...any) {
	o.Error(fmt.Sprintf(format, args...))
}

// Warning writes a warning message to stderr.
func (o *Output) Warning(msg string) {
	o.recordWarning(msg)
	if Colors() {
		msg = warningStyle().Render(msg)
	}
	err := o.write(o.err, msg, true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Warningf writes a formatted warning message to stderr.
func (o *Output) Warningf(format string, args ...any) {
	o.Warning(fmt.Sprintf(format, args...))
}

// Warninglnf writes a formatted warning message to stderr with a newline.
func (o *Output) Warninglnf(format string, args ...any) {
	o.Warning(fmt.Sprintf(format, args...))
}

// Success writes a success message to stdout.
func (o *Output) Success(msg string) {
	if Colors() {
		msg = successStyle().Render(msg)
	}
	err := o.write(o.out, msg, true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Successf writes a formatted success message to stdout.
func (o *Output) Successf(format string, args ...any) {
	o.Success(fmt.Sprintf(format, args...))
}

// Successlnf writes a formatted success message to stdout with a newline.
func (o *Output) Successlnf(format string, args ...any) {
	o.Success(fmt.Sprintf(format, args...))
}

// Info writes an info message to stdout.
func (o *Output) Info(msg string) {
	if Colors() {
		msg = infoStyle().Render(msg)
	}
	err := o.write(o.out, msg, true)
	if err != nil {
		o.logWriteErr(err)
	}
}

// Infof writes a formatted info message to stdout.
func (o *Output) Infof(format string, args ...any) {
	o.Info(fmt.Sprintf(format, args...))
}

// Infolnf writes a formatted info message to stdout with a newline.
func (o *Output) Infolnf(format string, args ...any) {
	o.Info(fmt.Sprintf(format, args...))
}

// Verbose writes a message to stderr only if verbose mode is enabled.
func (o *Output) Verbose(msg string) {
	if o.verbose {
		if Colors() {
			msg = dimStyle().Render(msg)
		}
		err := o.write(o.err, msg, true)
		if err != nil {
			o.logWriteErr(err)
		}
	}
}

// Verbosef writes a formatted message only if verbose mode is enabled.
func (o *Output) Verbosef(format string, args ...any) {
	o.Verbose(fmt.Sprintf(format, args...))
}

// Verboselnf writes a formatted message only if verbose mode is enabled, with a newline.
func (o *Output) Verboselnf(format string, args ...any) {
	o.Verbose(fmt.Sprintf(format, args...))
}

// ContainerPrefix returns a colored prefix for container log output.
func (o *Output) ContainerPrefix(name string, colorIndex int) string {
	if !Colors() {
		return fmt.Sprintf("%-20s | ", name)
	}

	colors := containerColors()
	color := colors[colorIndex%len(colors)]
	style := ColorStyle(color)
	return style.Render(fmt.Sprintf("%-20s", name)) + " | "
}

// Styled applies the table palette to inline text destined for stdout.
func (o *Output) Styled(text string, style CellStyle) string {
	return styledFor(o.out, text, style)
}

// Diagnostic writes a status line to stderr without coloring redirected output.
func (o *Output) Diagnostic(text string, style CellStyle) {
	if err := o.write(o.err, styledFor(o.err, text, style), true); err != nil {
		o.logWriteErr(err)
	}
}

func styledFor(target io.Writer, text string, style CellStyle) string {
	writer, ok := target.(fdWriter)
	if !ok || !isTerminalWriter(writer) || os.Getenv("TERM") == "dumb" {
		return text
	}
	return renderStyled(text, style)
}

func (o *Output) recordWarning(msg string) {
	if o.warnings == nil {
		return
	}
	o.mu.Lock()
	defer o.mu.Unlock()
	*o.warnings = append(*o.warnings, msg)
}

func (o *Output) write(target io.Writer, msg string, newline bool) error {
	o.mu.Lock()
	defer o.mu.Unlock()

	if newline {
		msg += osutil.LineBreak
	}

	_, err := io.WriteString(target, msg)
	if err != nil {
		return fmt.Errorf("write output: %w", err)
	}
	return nil
}

// logWriteErr logs a write error to stderr if verbose mode is enabled.
// The logging itself cannot be recursively logged if it fails.
func (o *Output) logWriteErr(err error) {
	if o.verbose {
		o.mu.Lock()
		defer o.mu.Unlock()
		//nolint:errcheck // final fallback: if debug logging itself fails, no recovery possible
		fmt.Fprintf(o.err, "[verbose] write error: %v%s", err, osutil.LineBreak)
	}
}
