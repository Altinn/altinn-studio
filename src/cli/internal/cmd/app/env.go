package app

import (
	"sort"
	"strings"

	"altinn.studio/studioctl/internal/appsecrets"
	"altinn.studio/studioctl/internal/envtopology"
)

// EnvKeysDirectory is the environment variable the app libraries read their data-protection keys
// directory from.
const EnvKeysDirectory = "ALTINN_KEYS_DIRECTORY"

// Variables studioctl sets on every run, whatever the setup: that studioctl started the app, and where it listens.
const (
	envAppRun     = "STUDIOCTL_APP_RUN"
	envKestrelURL = "Kestrel__EndPoints__Http__Url"
)

type appEnv struct {
	values map[string]string
}

// altinn3LibraryEndpoint is where apps read the shared code lists and texts from, in every environment.
const altinn3LibraryEndpoint = "https://studioprodsc.blob.core.windows.net/studioprodsharedcontentcontainer/"

// The variables that make an app export its telemetry over OTLP.
const (
	envOTLPEndpoint = "OTEL_EXPORTER_OTLP_ENDPOINT"
	// envMetricExportInterval makes the app export metrics every 15 s, as deployed apps and our own services do,
	// which Grafana's queries assume. The SDK's default is 60 s.
	envMetricExportInterval = "OTEL_METRIC_EXPORT_INTERVAL"
	metricExportInterval    = "15000"
	// envUseOpenTelemetry turns OpenTelemetry on in v8 apps, which use Application Insights otherwise, and
	// envUseOpenTelemetryCollector makes them export over OTLP even when they have an Application Insights connection
	// string. v9 apps always export over OTLP and ignore both.
	envUseOpenTelemetry          = "AppSettings__UseOpenTelemetry"
	envUseOpenTelemetryCollector = "AppSettings__UseOpenTelemetryCollector"
)

// newAppRunEnv builds the environment an app without a runtime version is started with: the setup v8 apps have.
// secretsDir is required - every run is given a secrets directory, and the caller has created it by now; keysDir is
// set only where studioctl decides where the data-protection keys go. otlpEndpoint is the environment's collector
// while it runs, and empty otherwise.
func newAppRunEnv(
	current []string,
	kestrelURL string,
	topology envtopology.Local,
	appFrontendAssetBaseUrl string,
	secretsDir string,
	keysDir string,
	otlpEndpoint string,
) []string {
	env := newAppEnv(current)
	env.addRunDefaults(kestrelURL, secretsDir, keysDir)
	env.addPlatformDefaults(topology, appFrontendAssetBaseUrl)
	env.addOTLPDefaults(otlpEndpoint)
	return env.entries()
}

// localPlatformValues is the value of each key of runtime configuration that studioctl gives a local run, by the name
// of the environment variable that sets it in the setup v8 apps have, such as PlatformSettings__ApiStorageEndpoint.
// A variable from the shell wins, as it does for a v8 app.
func localPlatformValues(
	current []string,
	topology envtopology.Local,
	appFrontendAssetBaseUrl string,
) map[string]string {
	env := newAppEnv(current)
	env.addPlatformDefaults(topology, appFrontendAssetBaseUrl)
	return env.values
}

func newAppEnv(current []string) appEnv {
	values := make(map[string]string, len(current)+16)
	for _, entry := range current {
		key, value, ok := strings.Cut(entry, "=")
		if !ok || key == "" {
			continue
		}
		if _, exists := values[key]; !exists {
			values[key] = value
		}
	}
	return appEnv{values: values}
}

func (e appEnv) addRunDefaults(kestrelURL string, secretsDir string, keysDir string) {
	e.values[envAppRun] = "1"
	// Where the app's secrets are and what every file in that directory is called, named for the app exactly
	// as the platform names them for a deployed app - the same variables the operator's configuration map
	// sets in every environment (infra/runtime/apps-config/base/apps-runtime-common-env.yaml), because
	// studioctl is the platform for a local run. All three are set on every run: the app libraries require
	// them and fall back to nothing, and the directory is there by the time a spec is built, holding the
	// callback verification codes studioctl provisions for every local run. The Maskinporten client stored
	// with `studioctl app maskinporten set` lands under the name advertised here, and a client stored while
	// the app runs is picked up without a restart. None of the three is taken from the inherited
	// environment: the contract is studioctl's to state, not the shell's.
	e.values[appsecrets.EnvSecretsDir] = secretsDir
	e.values[appsecrets.EnvMaskinportenFileName] = appsecrets.MaskinportenFileName
	e.values[appsecrets.EnvAppCodesFileName] = appsecrets.AppCodesFileName
	// Where the app persists its data-protection keys, which is the one part a run can leave unsaid: a
	// native run keeps the app libraries' default, the developer's own home directory, and only a container
	// run is told a directory, the one studioctl mounts for it, as the platform tells a deployed app.
	if keysDir != "" {
		e.values[EnvKeysDirectory] = keysDir
	}
	e.setDefault("ASPNETCORE_ENVIRONMENT", "Development")
	e.setDefault(envKestrelURL, kestrelURL)
}

func (e appEnv) addPlatformDefaults(topology envtopology.Local, appFrontendAssetBaseUrl string) {
	endpoints := newAppEndpointConfig(topology)
	if appFrontendAssetBaseUrl != "" {
		e.values["AppSettings__AppFrontendAssetBaseUrl"] = appFrontendAssetBaseUrl
	}
	e.setDefault("AppSettings__OpenIdWellKnownEndpoint", endpoints.platform+"/authentication/api/v1/openid/")
	e.setDefault("GeneralSettings__ExternalAppBaseUrl", topology.AppBaseURL())
	e.setDefault("GeneralSettings__HostName", topology.AppHostName())
	e.setDefault("PlatformSettings__ApiStorageEndpoint", endpoints.platform+"/storage/api/v1/")
	e.setDefault("PlatformSettings__ApiRegisterEndpoint", endpoints.platform+"/register/api/v1/")
	e.setDefault("PlatformSettings__ApiProfileEndpoint", endpoints.platform+"/profile/api/v1/")
	e.setDefault("PlatformSettings__ApiAuthenticationEndpoint", endpoints.platform+"/authentication/api/v1/")
	e.setDefault("PlatformSettings__ApiAuthorizationEndpoint", endpoints.platform+"/authorization/api/v1/")
	e.setDefault("PlatformSettings__ApiEventsEndpoint", endpoints.platform+"/events/api/v1/")
	e.setDefault("PlatformSettings__ApiPdf2Endpoint", endpoints.pdf)
	e.setDefault("PlatformSettings__ApiNotificationEndpoint", endpoints.platform+"/notifications/api/v1/")
	e.setDefault("PlatformSettings__ApiCorrespondenceEndpoint", endpoints.platform+"/correspondence/api/v1/")
	e.setDefault("PlatformSettings__ApiAccessManagementEndpoint", endpoints.platform+"/accessmanagement/api/v1/")
	e.setDefault("PlatformSettings__ApiWorkflowEngineEndpoint", endpoints.workflowEngine)
	// A base URL from the shell chooses another Nets, and then studioctl provisions nothing of the fake.
	if _, shellChoseNets := e.values[envNetsBaseURL]; !shellChoseNets {
		for key, value := range netsFakeDefaults(endpoints) {
			e.setDefault(key, value)
		}
	}
	// The app frontend takes every platform link from PlatformFrontendSettings and shows one that is not configured as
	// visibly broken, with an alert naming the missing setting. Localtest has no Arbeidsflate and no logout page of its
	// own, so the inbox and logout links go to localtest's start page - the fallback the frontend used to derive from
	// the page's host (http://<host>/). The dialog link falls back to the inbox link in the frontend; the profile and
	// parties links stay unset, so they show as not configured.
	localtestStartPage := topology.LocaltestURL() + "/"
	e.setDefault("PlatformFrontendSettings__ArbeidsflateInboxUrl", localtestStartPage)
	e.setDefault("PlatformFrontendSettings__LogoutUrl", localtestStartPage)
	// The values that are the same in every environment, as runtime version 9's common runtime configuration has
	// them (infra/runtime/apps-config/base/runtime-version-9-runtime-configuration.yaml). A v8 app has the same in its
	// appsettings.json.
	e.setDefault("PlatformSettings__Altinn3LibraryApiEndpoint", altinn3LibraryEndpoint)
	e.setDefault("AppSettings__RuntimeCookieName", "AltinnStudioRuntime")
	e.setDefault("GeneralSettings__AltinnPartyCookieName", "AltinnPartyId")
	e.setDefault("PlatformFrontendSettings__PostalCodesUrl", "https://altinncdn.no/postcodes/registry.json")
	e.setDefault("PlatformFrontendSettings__AltinnLogoUrl", "https://altinncdn.no/img/Altinn-logo-blue.svg")
	e.setDefault(
		"PlatformFrontendSettings__HelpCircleIllustrationUrl",
		"https://altinncdn.no/img/illustration-help-circle.svg",
	)
	// The page the app sends a user to when they must log in, with {goTo} for where to return. localtest serves
	// it at the same path as the platform.
	e.setDefault(
		"PlatformFrontendSettings__LoginUrl",
		endpoints.platform+"/authentication/api/v1/authentication?goto={goTo}",
	)
}

// addOTLPDefaults points the app at the environment's collector while one runs, and leaves the telemetry variables
// unset otherwise, so an app exports exactly when it has somewhere to export to. An endpoint from the shell wins,
// and an app with an endpoint, the collector's or the shell's, gets the other settings unless the shell sets them.
// An empty endpoint is no endpoint, as the SDK reads it.
func (e appEnv) addOTLPDefaults(otlpEndpoint string) {
	if e.values[envOTLPEndpoint] == "" && otlpEndpoint != "" {
		e.values[envOTLPEndpoint] = otlpEndpoint
	}
	if e.values[envOTLPEndpoint] != "" {
		e.setDefault(envMetricExportInterval, metricExportInterval)
		e.setDefault(envUseOpenTelemetry, "true")
		e.setDefault(envUseOpenTelemetryCollector, "true")
	}
}

// The settings that point the app's Nets payment processor at localtest's Nets Easy fake, by the name of the
// environment variable that sets each.
const (
	envNetsBaseURL      = "NetsPaymentSettings__BaseUrl"
	envNetsSecretAPIKey = "NetsPaymentSettings__SecretApiKey"
	// netsFakeSecretAPIKey is a placeholder: the fake accepts any key, but the app libraries need one.
	netsFakeSecretAPIKey = "localtest-nets-fake-key"
)

// netsFakeDefaults points the app's payment provider at localtest's Nets Easy fake, as the platform endpoints point
// at localtest's platform services. The base URL is localtest's root, since the processor's client calls the Payment
// API with absolute paths. Every app gets them: in an app without payments, they only register a processor that
// nothing selects. A deployed app gets its Nets settings from its own configuration, not from the runtime, so a v9
// app gets these as a provisioned service (netsServiceFile) rather than as runtime configuration.
func netsFakeDefaults(endpoints appEndpointConfig) map[string]string {
	return map[string]string{
		envNetsBaseURL:      endpoints.platform + "/",
		envNetsSecretAPIKey: netsFakeSecretAPIKey,
	}
}

// netsChosenByShell is whether the shell points the app at a Nets other than localtest's fake, such as Nets' test
// environment, by setting its base URL. studioctl then provisions nothing of the fake: neither its settings, so
// that the developer's own key, such as a .NET user secret, applies, nor the payments callback code, so that the app
// registers no webhook, which Nets could not deliver to a local address.
func netsChosenByShell(shell []string) bool {
	_, set := newAppEnv(shell).values[envNetsBaseURL]
	return set
}

func (e appEnv) setDefault(key, value string) {
	if _, exists := e.values[key]; exists {
		return
	}
	e.values[key] = value
}

func (e appEnv) entries() []string {
	keys := make([]string, 0, len(e.values))
	for key := range e.values {
		keys = append(keys, key)
	}
	sort.Strings(keys)

	entries := make([]string, 0, len(keys))
	for _, key := range keys {
		entries = append(entries, key+"="+e.values[key])
	}
	return entries
}
