// Package attr names the attributes pdf3 puts on its spans and log records: the OpenTelemetry
// semantic conventions it sets itself, the shared Altinn vocabulary, and pdf3's own under
// altinn.pdf (https://github.com/Altinn/altinn-studio/issues/21073).
//
// A concept has one name on every signal: a log record about a request uses the key the
// request's span uses. No attribute name is a string literal at a call site. The package imports
// only the shared vocabulary, which imports nothing, so every package, including log and assert,
// can use it.
package attr

import sharedattr "altinn.studio/common/telemetry/attr"

// Semantic conventions pdf3 sets on log records. Spans and metrics take these from semconv.
const (
	DeploymentEnvironmentName = "deployment.environment.name"
	ErrorType                 = "error.type"
	HTTPResponseStatusCode    = "http.response.status_code"
	HTTPResponseContentType   = "http.response.header.content-type"
)

// Error is the key for an error value on a log record. The OpenTelemetry log bridge moves an
// error to the record's exception.message and exception.type, so it is never exported under this
// key. A value that isn't an error would be: log a recovered panic's value under Panic.
const Error = "error"

// The shared Altinn vocabulary. ServiceOwner and App are the service owner and app a PDF request
// is for, on the entry spans of the proxy and the worker, never on metrics.
const (
	ServiceOwner = sharedattr.ServiceOwner
	App          = sharedattr.App
)

const prefix = "altinn.pdf."

// The process and the part of it that logs.
const (
	Component     = prefix + "component"
	GoMaxProcs    = prefix + "gomaxprocs"
	NumCPU        = prefix + "num_cpu"
	ListenAddress = prefix + "listen_address"
	TestID        = prefix + "test.id"

	// DurationMs is how long the operation the record reports took. ElapsedMs is the time since
	// the request started, for a record in the middle of it.
	DurationMs = prefix + "duration_ms"
	ElapsedMs  = prefix + "elapsed_ms"

	// Attempt is the attempt the record is about, starting at 1 for the first try.
	Attempt    = prefix + "attempt"
	MaxRetries = prefix + "max_retries"

	// Panic is a recovered panic's value.
	Panic = prefix + "panic"
)

// Configuration read from the environment.
const (
	ConfigEnvVar  = prefix + "config.env_var"
	ConfigValue   = prefix + "config.value"
	ConfigDefault = prefix + "config.default"
)

// The PDF request: the page to print and how. The URL is the page's, not the HTTP request's,
// which url.* describes.
const (
	RequestURL                        = prefix + "request.url.full"
	RequestURLScheme                  = prefix + "request.url.scheme"
	RequestURLHost                    = prefix + "request.url.host"
	RequestURLPath                    = prefix + "request.url.path"
	RequestURLInvalid                 = prefix + "request.url.invalid"
	RequestDocumentSizeBytes          = prefix + "request.document.size_bytes"
	RequestCookiesCount               = prefix + "request.cookies.count"
	RequestCookiesNames               = prefix + "request.cookies.names"
	RequestCookiesValueLengths        = prefix + "request.cookies.value_lengths"
	RequestCookieName                 = prefix + "request.cookie.name"
	RequestSetJavaScriptEnabled       = prefix + "request.set_javascript_enabled"
	RequestOptionsFormat              = prefix + "request.options.format"
	RequestOptionsPrintBackground     = prefix + "request.options.print_background"
	RequestOptionsDisplayHeaderFooter = prefix + "request.options.display_header_footer"
	RequestOptionsHeaderTemplateLen   = prefix + "request.options.header_template_len"
	RequestOptionsFooterTemplateLen   = prefix + "request.options.footer_template_len"
	RequestOptionsMarginTop           = prefix + "request.options.margin_top"
	RequestOptionsMarginRight         = prefix + "request.options.margin_right"
	RequestOptionsMarginBottom        = prefix + "request.options.margin_bottom"
	RequestOptionsMarginLeft          = prefix + "request.options.margin_left"

	// RequestWaitForJSON is the request's waitFor as JSON, for a log record about a wait that failed.
	RequestWaitForJSON            = prefix + "request.wait_for.json"
	RequestWaitForType            = prefix + "request.wait_for.type"
	RequestWaitForSelector        = prefix + "request.wait_for.selector"
	RequestWaitForSelectorPresent = prefix + "request.wait_for.selector_present"
	RequestWaitForTimeoutMs       = prefix + "request.wait_for.timeout_ms"
	RequestWaitForVisible         = prefix + "request.wait_for.visible"
	RequestWaitForHidden          = prefix + "request.wait_for.hidden"

	// RequestKind is what the PDF is of: a page, which the browser opens, or a document that came with the request. It is
	// on the entry spans and request metrics of the proxy and the worker.
	RequestKind = prefix + "request.kind"

	// URLKind and URLRejection classify the request's URL as an app URL, on the proxy's spans
	// and request metrics.
	URLKind      = prefix + "url_kind"
	URLRejection = prefix + "url_rejection"

	// LocaltestURLRewriteReason, LocaltestURLRewriteFrom and LocaltestURLRewriteTo describe how
	// the worker rewrote a localtest request's URL.
	LocaltestURLRewriteReason = prefix + "localtest.url_rewrite.reason"
	LocaltestURLRewriteFrom   = prefix + "localtest.url_rewrite.from"
	LocaltestURLRewriteTo     = prefix + "localtest.url_rewrite.to"
)

// The response to the PDF request.
const (
	ResponseRejectionReason = prefix + "response.rejection_reason"
	ResponseSizeBytes       = prefix + "response.size_bytes"

	// ErrorDetail is the problem details a failed request was answered with.
	ErrorDetail = prefix + "error.detail"
)

// The API keys the proxy requires when PDF3_API_KEYS_FILE is set, and the relay sends.
const (
	APIKeysFile  = prefix + "api_keys.file"
	APIKeysCount = prefix + "api_keys.count"
)

// UpstreamURL is the PDF endpoint the relay forwards requests to, without user information,
// query or fragment.
const UpstreamURL = prefix + "upstream.url"

// The worker that generated the PDF, as the proxy and the worker itself record it.
const (
	WorkerID      = prefix + "worker.id"
	WorkerIP      = prefix + "worker.ip"
	WorkerAddress = prefix + "worker.address"
)

// The worker's request queue.
const (
	QueueDepth    = prefix + "queue.depth"
	QueueCapacity = prefix + "queue.capacity"
)

// The printer that a document waited for and was printed by. If it was tried with an ordinary printer first, these are
// about the large one.
const (
	// PrinterSize is ordinary or large.
	PrinterSize       = prefix + "printer.size"
	PrinterWaitMs     = prefix + "printer.wait_ms"
	PrinterDurationMs = prefix + "printer.duration_ms"
)

// SessionID is the browser session a request ran in.
const SessionID = prefix + "session.id"

// What the page reported as errors while it served a request: the counts, on its entry span, and
// each error, in a log record of its own. An error's message is truncated, and its URLs, like the
// URL it came from, are without user information, query or fragment.
const (
	PageConsoleErrors   = prefix + "page.console_errors"
	PageBrowserErrors   = prefix + "page.browser_errors"
	PageJSExceptions    = prefix + "page.js_exceptions"
	PageErrorsNotLogged = prefix + "page.errors_not_logged"
	PageErrorMessage    = prefix + "page.error.message"
	PageErrorURL        = prefix + "page.error.url"

	// PageErrorKind is what reported an error: console for the page's console.error, browser for
	// an error the browser logged, such as a resource that failed to load, and exception for an
	// uncaught exception.
	PageErrorKind = prefix + "page.error.kind"

	// PageErrorLogSource is the part of the browser an error it reported came from, such as network
	// for a resource that failed to load.
	PageErrorLogSource = prefix + "page.error.log_source"
)

// The JavaScript dialogs (alert, confirm, prompt) the page opened while it served a request, which
// pdf3 dismisses: how many, the limit after which the render ends, and the first one's type.
const (
	PageDialogs      = prefix + "page.dialogs"
	PageDialogsLimit = prefix + "page.dialogs_limit"
	PageDialogType   = prefix + "page.dialog.type"
)

// WaitException is the exception the expression that waits for the request's waitFor threw,
// truncated.
const WaitException = prefix + "wait.exception"

// WaitResultBytes is the size of what the expression that waits for the request's waitFor
// returned, when it isn't the boolean it should be.
const WaitResultBytes = prefix + "wait.result_bytes"

// The cleanup after a request, which disposes of its browser context.
const (
	CleanupSkipped      = prefix + "cleanup.skipped"
	CleanupDelaySeconds = prefix + "cleanup.delay_seconds"
)

// Conversion of the PDF to PDF/A.
const (
	ConvertToPDFAEnabled         = prefix + "convert_to_pdfa.enabled"
	ConvertToPDFAApplied         = prefix + "convert_to_pdfa.applied"
	ConvertToPDFAStatus          = prefix + "convert_to_pdfa.status"
	ConvertToPDFAInputSizeBytes  = prefix + "convert_to_pdfa.input_size_bytes"
	ConvertToPDFAOutputSizeBytes = prefix + "convert_to_pdfa.output_size_bytes"
)

// The browser process. browser.* is the semantic conventions' namespace for the browser a user
// runs, so pdf3's are under altinn.pdf.browser.
const (
	BrowserVersionProduct  = prefix + "browser.version.product"
	BrowserVersionRevision = prefix + "browser.version.revision"
	BrowserVersionProtocol = prefix + "browser.version.protocol"
	BrowserPath            = prefix + "browser.path"
	BrowserDataDir         = prefix + "browser.data_dir"
	BrowserPGID            = prefix + "browser.pgid"
	BrowserArgs            = prefix + "browser.args"
	BrowserOutput          = prefix + "browser.output"

	// BrowserOutputTruncatedBytes is how much of a line of the browser's output was cut off.
	BrowserOutputTruncatedBytes = prefix + "browser.output_truncated_bytes"
)

// The Chrome DevTools Protocol connection to the browser.
const (
	CDPCommandID = prefix + "cdp.command_id"

	// CDPResultField is the field of a command's result the record is about.
	CDPResultField = prefix + "cdp.result_field"
)

// AssertMessage is a failed assertion's message.
const AssertMessage = prefix + "assert.message"
