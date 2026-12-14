package config

import (
	"os"
	"strconv"
	"strings"
	"time"

	"altinn.studio/common/domain/serviceowner"

	"altinn.studio/common/telemetry"

	"altinn.studio/pdf3/internal/assert"
	"altinn.studio/pdf3/internal/log"
	"altinn.studio/pdf3/internal/telemetry/attr"
)

var logger = log.NewComponent("config")

const (
	// EnvironmentLocaltest identifies localtest execution mode.
	EnvironmentLocaltest = "localtest"
	// LocaltestPublicBaseURLEnv provides the canonical public base URL used for localtest URL rewriting.
	LocaltestPublicBaseURLEnv = "PDF3_LOCALTEST_PUBLIC_BASE_URL"
	// ServiceOwnerEnv provides the service owner for the current runtime cluster. It is unset in a
	// cluster shared by all service owners, see the serviceowner package.
	ServiceOwnerEnv = "PDF3_SERVICEOWNER"
	// APIKeysFileEnv points to a file with the API keys callers of the proxy must present, one per
	// line. When it is unset, the proxy requires no API key.
	APIKeysFileEnv = "PDF3_API_KEYS_FILE" //nolint:gosec // The name of an environment variable, not a credential.
)

// appHostnames maps environments to the hostname in app URLs, https://{org}.apps.{hostname}/{org}/{app}/,
// as GeneralSettings__HostName in infra/runtime/apps-config sets it for apps.
var appHostnames = map[string]string{
	"at22": "at22.altinn.cloud",
	"at23": "at23.altinn.cloud",
	"at24": "at24.altinn.cloud",
	"yt01": "yt01.altinn.cloud",
	"tt02": "tt02.altinn.no",
	"prod": "altinn.no",
}

var defaultPDFAConversionConfig = PDFAConversionConfig{
	Targets: []PDFATarget{
		{Environment: "tt02", ServiceOwner: "ikta"},
		{Environment: "prod", ServiceOwner: "ikta"},
	},
}

type PDFATarget struct {
	Environment  string
	ServiceOwner string
}

type PDFAConversionConfig struct {
	Targets []PDFATarget
}

type Config struct {
	Environment string
	// AppHostname is the hostname in this environment's app URLs, e.g. "tt02.altinn.no", or empty
	// where it is not known, as in localtest.
	AppHostname            string
	LocaltestPublicBaseURL string
	// ServiceOwner is the cluster's service owner, or the zero Code in a cluster shared by all service owners.
	ServiceOwner serviceowner.Code
	// APIKeysFile is the file of API keys the proxy requires, or empty if it requires none.
	APIKeysFile string
	PDFA        PDFAConversionConfig
	QueueSize   int
}

func ReadConfig() *Config {
	environment := os.Getenv("PDF3_ENVIRONMENT")
	assert.That(
		environment != "",
		"PDF3_ENVIRONMENT environment variable must be set",
	)

	queueSizeStr := os.Getenv("PDF3_QUEUE_SIZE")
	queueSize := 0
	if queueSizeStr != "" {
		if parsed, err := strconv.Atoi(queueSizeStr); err == nil && parsed >= 0 {
			queueSize = parsed
		} else {
			logger.Warn(
				"Failed to parse PDF3_QUEUE_SIZE, using default",
				attr.ConfigValue, queueSizeStr,
				attr.ConfigDefault, queueSize,
				attr.Error, err,
			)
		}
	}

	return &Config{
		Environment:            environment,
		AppHostname:            appHostnames[environment],
		QueueSize:              queueSize,
		LocaltestPublicBaseURL: os.Getenv(LocaltestPublicBaseURLEnv),
		ServiceOwner:           readServiceOwner(),
		APIKeysFile:            os.Getenv(APIKeysFileEnv),
		PDFA:                   defaultPDFAConversionConfig,
	}
}

func (c PDFAConversionConfig) EnabledFor(environment string, serviceOwner serviceowner.Code) bool {
	for _, target := range c.Targets {
		if target.matches(environment, serviceOwner.String()) {
			return true
		}
	}
	return false
}

func (t PDFATarget) matches(environment string, serviceOwner string) bool {
	if t.Environment == "" && t.ServiceOwner == "" {
		return false
	}

	if t.Environment != "" && !equalConfigValue(environment, t.Environment) {
		return false
	}

	if t.ServiceOwner != "" && !equalConfigValue(serviceOwner, t.ServiceOwner) {
		return false
	}

	return true
}

func equalConfigValue(value string, candidate string) bool {
	return strings.EqualFold(strings.TrimSpace(value), strings.TrimSpace(candidate))
}

// ResolveOTelSignals returns the signals pdf3 exports. In a cluster it exports all of them. In
// localtest, exporting is opt-in, to avoid noisy connection errors in the default setup:
// OTEL_EXPORTER_OTLP_ENDPOINT turns on every signal, and a signal's own endpoint turns on that
// signal, so no exporter falls back to a default endpoint that isn't there.
func ResolveOTelSignals(environment string) telemetry.Signals {
	if environment != EnvironmentLocaltest || os.Getenv("OTEL_EXPORTER_OTLP_ENDPOINT") != "" {
		return telemetry.AllSignals()
	}
	return telemetry.Signals{
		Traces:  os.Getenv("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT") != "",
		Metrics: os.Getenv("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT") != "",
		Logs:    os.Getenv("OTEL_EXPORTER_OTLP_LOGS_ENDPOINT") != "",
	}
}

// HostParameters contains timeout values for runtime.NewHost.
type HostParameters struct {
	ReadinessDrainDelay time.Duration
	ShutdownPeriod      time.Duration
	ShutdownHardPeriod  time.Duration
}

// ResolveHostParametersForEnvironment returns appropriate host parameters based on environment.
// Localtest uses zero timeouts for fast restarts, production uses full graceful shutdown periods.
func ResolveHostParametersForEnvironment(environment string) HostParameters {
	if environment == EnvironmentLocaltest {
		// Minimal delays for local development - fast restarts
		return HostParameters{
			ReadinessDrainDelay: 0,
			ShutdownPeriod:      0,
			ShutdownHardPeriod:  0,
		}
	}
	// Production timeouts - aligned with k8s terminationGracePeriodSeconds
	return HostParameters{
		ReadinessDrainDelay: 5 * time.Second,
		ShutdownPeriod:      45 * time.Second,
		ShutdownHardPeriod:  3 * time.Second,
	}
}

// ResolveTelemetryShutdownTimeoutForEnvironment returns how long to wait for OTel shutdown flush.
// Localtest skips graceful flush to prioritize fast restarts.
func ResolveTelemetryShutdownTimeoutForEnvironment(environment string) time.Duration {
	if environment == EnvironmentLocaltest {
		return 0
	}
	return 5 * time.Second
}

// readServiceOwner returns the service owner PDF3_SERVICEOWNER names, or the zero Code when it is unset.
func readServiceOwner() serviceowner.Code {
	value := os.Getenv(ServiceOwnerEnv)
	if value == "" {
		return serviceowner.Code{}
	}
	code, err := serviceowner.Parse(value)
	assert.That(err == nil, ServiceOwnerEnv+" must be a service owner's code, such as ttd")
	return code
}
