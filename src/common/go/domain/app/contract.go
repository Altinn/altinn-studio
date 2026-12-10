package app

import (
	"encoding/json"
	"errors"
	"fmt"
	"reflect"
	"regexp"
	"sort"
	"strconv"
	"strings"

	"altinn.studio/common/domain/environment"
)

const (
	runtimeVersionDirectory = "runtime-versions"
	maxPort                 = 65535

	// FirstRuntimeVersion is the first runtime version.
	FirstRuntimeVersion RuntimeVersion = 9
	lastRuntimeVersion  RuntimeVersion = 9999
)

var (
	errUnknownPort     = errors.New("no port has the name")
	errInvalidContract = errors.New("not a valid contract")

	runtimeVersionFileName = regexp.MustCompile(`^([1-9][0-9]*)\.json$`)
	portName               = regexp.MustCompile(`^[a-z][a-z0-9-]{0,14}$`)

	// The placeholders a deploy fills in a template. Any other would reach the app as it is.
	placeholders = []string{"{org}", "{app}", "{appVersion}", "{runtimeVersion}", "{environment}", "{instanceId}"}
)

// RuntimeVersion is a version of the contract between an app and the runtime, such as 9.
type RuntimeVersion int

// Contract is the contract between an app and the runtime: app-contract.json and the files of runtime-versions in
// src/common/app-contract. This model reads the parts that its readers use, and refuses a contract where one of them
// is missing or not valid. The .NET model reads all of it and refuses what it does not know.
type Contract struct {
	ImageLabels     ImageLabels           `json:"imageLabels"`
	FormsApp        FormsApp              `json:"formsApp"`
	RuntimeVersions []RuntimeVersionSetup `json:"-"`
}

// ImageLabels names the labels that record a release, and how its image was built, on the image.
type ImageLabels struct {
	RuntimeVersion         string `json:"runtimeVersion"`
	FormsAppLibraryVersion string `json:"formsAppLibraryVersion"`
	AppSpec                string `json:"appSpec"`
	// FormsAppPackaging is default on a forms app's image that Studio built with its default Dockerfile, which no
	// other image has.
	FormsAppPackaging string `json:"formsAppPackaging"`
	// FormsAppBaseImage is the immutable reference of the forms app base image the image was built on.
	FormsAppBaseImage string `json:"formsAppBaseImage"`
	// FormsAppBaseImageLine is the tag apps name for that base image, such as 9-11.0.
	FormsAppBaseImageLine string `json:"formsAppBaseImageLine"`
	// FormsAppBaseImageRevision is when that base image's source was committed, in UTC as YYYYMMDDHHMMSS, which sorts
	// within a line.
	FormsAppBaseImageRevision string `json:"formsAppBaseImageRevision"`
}

// FormsApp is what the contract says about forms apps.
type FormsApp struct {
	RuntimeVersions []FormsAppRuntimeVersion `json:"runtimeVersions"`
}

// FormsAppRuntimeVersion is the runtime version that a range of versions of the forms app library implies.
type FormsAppRuntimeVersion struct {
	LibraryVersions VersionRange   `json:"libraryVersions"`
	RuntimeVersion  RuntimeVersion `json:"runtimeVersion"`
}

// VersionRange is the versions from From, inclusive, to Before, exclusive.
type VersionRange struct {
	From   string `json:"from"`
	Before string `json:"before"`
}

// RuntimeVersionSetup is what the runtime gives a deploy of a runtime version.
type RuntimeVersionSetup struct {
	// RuntimeConfiguration is the keys of runtime configuration that every app gets, by name.
	RuntimeConfiguration map[string]ConfigurationKey `json:"runtimeConfiguration"`
	FormsApp             FormsAppSetup               `json:"formsApp"`
	RuntimeDirectory     RuntimeDirectory            `json:"runtimeDirectory"`
	Health               HealthChecks                `json:"health"`
	Ports                []Port                      `json:"ports"`
	Routes               []Route                     `json:"routes"`
	StartupValues        []StartupValue              `json:"startupValues"`
	Version              RuntimeVersion              `json:"-"`
}

// FormsAppSetup is what a runtime version has for the forms app library, which other apps can leave alone. This model
// reads its features and its keys of runtime configuration.
type FormsAppSetup struct {
	// Features is what an app can turn on that needs runtime configuration, by name, such as eFormidling.
	Features map[string]Feature `json:"features"`
	// RuntimeConfiguration is the keys of runtime configuration that only the library reads, by name.
	RuntimeConfiguration map[string]ConfigurationKey `json:"runtimeConfiguration"`
}

// Feature is something an app turns on in its own files, which needs runtime configuration only when it is on.
type Feature struct {
	// OnlyIn is the only environments that supply its configuration, or empty when every environment and a local run
	// do. An app that turns it on elsewhere fails its startup check.
	OnlyIn []environment.Runtime `json:"onlyIn,omitempty"`
}

// ConfigurationKey is a key of runtime configuration, such as PlatformSettings:ApiStorageEndpoint, which the runtime
// supplies and the app does not.
type ConfigurationKey struct {
	// Required is when the app's startup check requires it.
	Required KeyRequirement `json:"required"`
	// Deployed is the file of runtime-config that supplies it in a deploy, or "" for none.
	Deployed RuntimeConfigurationFile `json:"deployed,omitempty"`
	// UnavailableIn is the environments that do not supply it.
	UnavailableIn []environment.Runtime `json:"unavailableIn,omitempty"`
	// AppliesWhileRunning is whether a change reaches a running app without a restart.
	AppliesWhileRunning bool `json:"appliesWhileRunning"`
	// LocalRun is whether studioctl supplies it in a local run.
	LocalRun bool `json:"localRun"`
}

// KeyRequirement is when the startup check requires a key: always, never, or when the app has turned Feature on. The
// contract writes it as "always", "optional" or {"feature": name}.
type KeyRequirement struct {
	Feature string `json:"feature"`
	Always  bool   `json:"-"`
}

// RuntimeConfigurationFile is a file of runtime-config that the deploy writes.
type RuntimeConfigurationFile string

const (
	// CommonConfiguration is 10-common.json, the same in every environment.
	CommonConfiguration RuntimeConfigurationFile = "common"
	// EnvironmentConfiguration is 20-environment.json, for the environment.
	EnvironmentConfiguration RuntimeConfigurationFile = "environment"
)

// UnmarshalJSON reads "always", "optional" or {"feature": name}.
func (r *KeyRequirement) UnmarshalJSON(data []byte) error {
	var word string
	if json.Unmarshal(data, &word) == nil {
		if word != "always" && word != "optional" {
			return fmt.Errorf("%w: %q is not always, optional or a feature", errInvalidContract, word)
		}
		*r = KeyRequirement{Always: word == "always"}
		return nil
	}
	var feature struct {
		Feature string `json:"feature"`
	}
	if err := json.Unmarshal(data, &feature); err != nil || feature.Feature == "" {
		return fmt.Errorf("%w: a requirement is always, optional or a feature", errInvalidContract)
	}
	*r = KeyRequirement{Feature: feature.Feature}
	return nil
}

// Port is a port the app listens on. Only apps and services in the runtime reach it, unless a Route leads to it: a
// port is public only through a route.
type Port struct {
	Name   string `json:"name"`
	Number int    `json:"port"`
}

// Route is a public path, with {org} and {app} in it, that leads to the port with the name Port. The app gets the
// requests with the path as it is.
type Route struct {
	Path string `json:"path"`
	Port string `json:"port"`
}

// HealthChecks is how the runtime checks the app's health. It waits for Startup to pass before it starts the other
// checks, sends the app traffic only while Readiness passes, and restarts the app when Liveness fails.
type HealthChecks struct {
	Startup   HealthCheck `json:"startup"`
	Readiness HealthCheck `json:"readiness"`
	Liveness  HealthCheck `json:"liveness"`
}

// HealthCheck is a request to Path on the port with the name Port, which passes when the app answers with success.
type HealthCheck struct {
	Port string `json:"port"`
	Path string `json:"path"`
}

// StartupValue is an environment variable the runtime sets, in the order the runtime sets them.
type StartupValue struct {
	// LocalRun is where the value comes from in a local run, or nil when a local run does not set it.
	LocalRun *ValueSource `json:"localRun,omitempty"`
	Name     string       `json:"name"`
	Deployed ValueSource  `json:"deployed"`
}

// ValueSource is where a startup value comes from in a deploy. One field is set. A template has the placeholders
// {org}, {app}, {appVersion}, {runtimeVersion}, {environment} for the environment's name as deployment/app.yaml names
// it, such as production or tt02, and {instanceId} for the id of the running instance of the app.
type ValueSource struct {
	Value         *string        `json:"value,omitempty"`
	ByEnvironment *ByEnvironment `json:"byEnvironment,omitempty"`
	Format        *string        `json:"format,omitempty"`
	// Studioctl is, in a local run, a value studioctl chooses, such as a directory it creates.
	Studioctl  *StudioctlSource `json:"studioctl,omitempty"`
	Attributes []Attribute      `json:"attributes,omitempty"`
}

// StudioctlSource is a value studioctl chooses in a local run.
type StudioctlSource struct {
	// Optional is whether studioctl may leave the value unset.
	Optional bool `json:"optional"`
}

// ByEnvironment is a value for each of some environments, by the names Designer uses, and Otherwise for the rest.
type ByEnvironment struct {
	Values    map[string]string `json:"values"`
	Otherwise string            `json:"otherwise"`
}

// Attribute is an OpenTelemetry resource attribute, whose value is a template.
type Attribute struct {
	Name  string `json:"name"`
	Value string `json:"value"`
}

// RuntimeDirectory is the runtime directory's subdirectories.
type RuntimeDirectory struct {
	RuntimeConfiguration Subdirectory `json:"runtimeConfiguration"`
	AppSecrets           Subdirectory `json:"appSecrets"`
	ProvisionedSecrets   Subdirectory `json:"provisionedSecrets"`
}

// Subdirectory is a subdirectory of the runtime directory.
type Subdirectory struct {
	Name  string        `json:"name"`
	Files []RuntimeFile `json:"files"`
}

// RuntimeFile is a file the runtime writes into a subdirectory.
type RuntimeFile struct {
	Name     string `json:"name"`
	Optional bool   `json:"optional,omitempty"`
}

// ParseContract reads a contract from app-contract.json and the files of runtime-versions by their names, such as
// 9.json. A host loads them, such as from altinn.studio/app-contract. Every field this model reads has to be there, by
// its name in the same case, once and not null, since the .NET model refuses a contract where it is not.
func ParseContract(contract []byte, runtimeVersionFiles map[string][]byte) (Contract, error) {
	if err := checkShape(contract, reflect.TypeFor[Contract](), false); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	var parsed Contract
	if err := json.Unmarshal(contract, &parsed); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	for name, content := range runtimeVersionFiles {
		setup, err := parseRuntimeVersionSetup(name, content)
		if err != nil {
			return Contract{}, err
		}
		parsed.RuntimeVersions = append(parsed.RuntimeVersions, setup)
	}
	sort.Slice(parsed.RuntimeVersions, func(i, j int) bool {
		return parsed.RuntimeVersions[i].Version < parsed.RuntimeVersions[j].Version
	})
	if err := parsed.check(); err != nil {
		return Contract{}, fmt.Errorf("read app-contract.json: %w", err)
	}
	return parsed, nil
}

// Find returns the setup of a runtime version. An older build does not know a later version, and returns false.
func (c Contract) Find(version RuntimeVersion) (RuntimeVersionSetup, bool) {
	for _, setup := range c.RuntimeVersions {
		if setup.Version == version {
			return setup, true
		}
	}
	return RuntimeVersionSetup{}, false
}

func (c Contract) check() error {
	labels := []string{
		c.ImageLabels.RuntimeVersion,
		c.ImageLabels.FormsAppLibraryVersion,
		c.ImageLabels.AppSpec,
		c.ImageLabels.FormsAppPackaging,
		c.ImageLabels.FormsAppBaseImage,
		c.ImageLabels.FormsAppBaseImageLine,
		c.ImageLabels.FormsAppBaseImageRevision,
	}
	seen := map[string]bool{}
	for _, label := range labels {
		if label == "" || seen[label] {
			return fmt.Errorf("%w: imageLabels names %d different labels", errInvalidContract, len(labels))
		}
		seen[label] = true
	}
	if len(c.FormsApp.RuntimeVersions) == 0 {
		return fmt.Errorf("%w: formsApp gives the forms app library no runtime version", errInvalidContract)
	}
	for _, supported := range c.FormsApp.RuntimeVersions {
		if supported.LibraryVersions.From == "" || supported.LibraryVersions.Before == "" {
			return fmt.Errorf(
				"%w: runtime version %d has no library versions",
				errInvalidContract,
				supported.RuntimeVersion,
			)
		}
		// Go decides nothing from the range. The .NET model, which does, also checks that from comes before before.
		if !libraryVersionFormat.MatchString(supported.LibraryVersions.From) ||
			!libraryVersionFormat.MatchString(supported.LibraryVersions.Before) {
			return fmt.Errorf(
				"%w: the library versions of runtime version %d are not semantic versions",
				errInvalidContract,
				supported.RuntimeVersion,
			)
		}
		if _, ok := c.Find(supported.RuntimeVersion); !ok {
			return fmt.Errorf(
				"%w: runtime version %d has no %s/%d.json",
				errInvalidContract,
				supported.RuntimeVersion,
				runtimeVersionDirectory,
				supported.RuntimeVersion,
			)
		}
	}
	return nil
}

func parseRuntimeVersionSetup(name string, content []byte) (RuntimeVersionSetup, error) {
	number := 0
	if match := runtimeVersionFileName.FindStringSubmatch(name); match != nil {
		if parsed, err := strconv.Atoi(match[1]); err == nil {
			number = parsed
		}
	}
	version := RuntimeVersion(number)
	if version < FirstRuntimeVersion || version > lastRuntimeVersion {
		return RuntimeVersionSetup{}, fmt.Errorf(
			"%w: %s/%s is not named for a runtime version, such as 9.json",
			errInvalidContract,
			runtimeVersionDirectory,
			name,
		)
	}
	if err := checkShape(content, reflect.TypeFor[RuntimeVersionSetup](), false); err != nil {
		return RuntimeVersionSetup{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	var setup RuntimeVersionSetup
	if err := json.Unmarshal(content, &setup); err != nil {
		return RuntimeVersionSetup{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	setup.Version = version
	if err := setup.check(); err != nil {
		return RuntimeVersionSetup{}, fmt.Errorf("read %s/%s: %w", runtimeVersionDirectory, name, err)
	}
	return setup, nil
}

func (v RuntimeVersionSetup) check() error {
	if err := v.checkPorts(); err != nil {
		return err
	}
	if err := v.checkPortNames(); err != nil {
		return err
	}
	paths := make([]string, 0, 3+len(v.Routes))
	paths = append(paths, v.Health.Startup.Path, v.Health.Readiness.Path, v.Health.Liveness.Path)
	for _, route := range v.Routes {
		paths = append(paths, route.Path)
	}
	for _, path := range paths {
		if !strings.HasPrefix(path, "/") {
			return fmt.Errorf("%w: the path %q does not start with /", errInvalidContract, path)
		}
	}
	if err := v.checkStartupValues(); err != nil {
		return err
	}
	for _, directory := range []Subdirectory{
		v.RuntimeDirectory.RuntimeConfiguration, v.RuntimeDirectory.AppSecrets, v.RuntimeDirectory.ProvisionedSecrets,
	} {
		if directory.Name == "" {
			return fmt.Errorf("%w: a subdirectory of the runtime directory has no name", errInvalidContract)
		}
		for _, file := range directory.Files {
			if file.Name == "" {
				return fmt.Errorf("%w: a file in %s has no name", errInvalidContract, directory.Name)
			}
		}
	}
	return v.checkConfiguration()
}

// Each key names a file the deploy writes. Only the forms app library has features, so only its keys can depend on
// one, and only on one it has.
func (v RuntimeVersionSetup) checkConfiguration() error {
	for _, section := range []struct {
		keys     map[string]ConfigurationKey
		features map[string]Feature
	}{{v.RuntimeConfiguration, nil}, {v.FormsApp.RuntimeConfiguration, v.FormsApp.Features}} {
		for name, key := range section.keys {
			if _, ok := section.features[key.Required.Feature]; key.Required.Feature != "" && !ok {
				return fmt.Errorf("%w: %s requires %s, which is not a feature here", errInvalidContract, name,
					key.Required.Feature)
			}
			if key.Deployed != "" && key.Deployed != CommonConfiguration && key.Deployed != EnvironmentConfiguration {
				return fmt.Errorf("%w: %s is deployed in %q, not common or environment", errInvalidContract, name,
					key.Deployed)
			}
		}
	}
	return nil
}

func (v RuntimeVersionSetup) checkPorts() error {
	if len(v.Ports) == 0 {
		return fmt.Errorf("%w: the app listens on no port", errInvalidContract)
	}
	names := map[string]bool{}
	numbers := map[int]bool{}
	for _, port := range v.Ports {
		if !portName.MatchString(port.Name) || port.Number < 1 || port.Number > maxPort {
			return fmt.Errorf("%w: port %q, %d", errInvalidContract, port.Name, port.Number)
		}
		if names[port.Name] || numbers[port.Number] {
			return fmt.Errorf("%w: port %q or its number is there twice", errInvalidContract, port.Name)
		}
		names[port.Name] = true
		numbers[port.Number] = true
	}
	return nil
}

// A route or a health check that names no port would lead nowhere.
func (v RuntimeVersionSetup) checkPortNames() error {
	names := map[string]bool{}
	for _, port := range v.Ports {
		names[port.Name] = true
	}
	used := make([]string, 0, 3+len(v.Routes))
	used = append(used, v.Health.Startup.Port, v.Health.Readiness.Port, v.Health.Liveness.Port)
	for _, route := range v.Routes {
		used = append(used, route.Port)
	}
	for _, name := range used {
		if !names[name] {
			return fmt.Errorf("%w: %q", errUnknownPort, name)
		}
	}
	return nil
}

func (v RuntimeVersionSetup) checkStartupValues() error {
	names := map[string]bool{}
	for _, value := range v.StartupValues {
		if value.Name == "" || names[value.Name] {
			return fmt.Errorf("%w: a startup value has no name, or one that is there twice", errInvalidContract)
		}
		names[value.Name] = true
		if err := value.Deployed.check(false); err != nil {
			return fmt.Errorf("startup value %s: %w", value.Name, err)
		}
		if value.LocalRun != nil {
			if err := value.LocalRun.check(true); err != nil {
				return fmt.Errorf("startup value %s in a local run: %w", value.Name, err)
			}
		}
	}
	return nil
}

// One field is set. Only a local run has values studioctl chooses, and only a deploy has values by environment, or
// the environment and the instance in a template.
func (s ValueSource) check(localRun bool) error {
	if s.sources() != 1 {
		return fmt.Errorf(
			"%w: a source sets one of value, byEnvironment, format, attributes and studioctl",
			errInvalidContract,
		)
	}
	if localRun && s.ByEnvironment != nil {
		return fmt.Errorf("%w: a local run has no environments to choose by", errInvalidContract)
	}
	if !localRun && s.Studioctl != nil {
		return fmt.Errorf("%w: only a local run has values studioctl chooses", errInvalidContract)
	}
	templates := make([]string, 0, 1+len(s.Attributes))
	if s.Format != nil {
		templates = append(templates, *s.Format)
	}
	for _, attribute := range s.Attributes {
		templates = append(templates, attribute.Value)
	}
	for _, template := range templates {
		if err := checkTemplate(template); err != nil {
			return err
		}
		if localRun && (strings.Contains(template, "{environment}") || strings.Contains(template, "{instanceId}")) {
			return fmt.Errorf("%w: %q names a deploy's environment or instance in a local run", errInvalidContract,
				template)
		}
	}
	return nil
}

// sources is how many of the fields are set.
func (s ValueSource) sources() int {
	set := 0
	for _, isSet := range []bool{
		s.Value != nil, s.ByEnvironment != nil, s.Format != nil, s.Attributes != nil, s.Studioctl != nil,
	} {
		if isSet {
			set++
		}
	}
	return set
}

// Each { starts one of the placeholders.
func checkTemplate(template string) error {
	rest := template
	for {
		start := strings.IndexByte(rest, '{')
		if start < 0 {
			return nil
		}
		rest = rest[start:]
		length := 0
		for _, placeholder := range placeholders {
			if strings.HasPrefix(rest, placeholder) {
				length = len(placeholder)
				break
			}
		}
		if length == 0 {
			return fmt.Errorf(
				"%w: %q has a placeholder that is not one of %s",
				errInvalidContract,
				template,
				strings.Join(placeholders, ", "),
			)
		}
		rest = rest[length:]
	}
}
