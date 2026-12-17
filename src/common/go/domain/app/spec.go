package app

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"reflect"

	"altinn.studio/common/domain/environment"
)

// The app spec's apiVersion and kind.
const (
	APIVersion = "altinn.studio/v1"
	Kind       = "App"
)

var (
	errNotOneVariant = errors.New("set exactly one of the choices")
	errTrailingData  = errors.New("the spec has data after its object")
	errOtherKind     = errors.New("the app spec is not " + APIVersion + " " + Kind)
	errNoRecord      = errors.New("the app spec was not read from a record")
)

// Spec is an app spec Designer accepted: what an app needs from the runtime, from its deployment/app.yaml. Only
// ReadRecord and UnmarshalJSON make one, from the record Designer wrote on the release's image. The
// fixtures in src/common/app-contract/testdata/app-yaml show the record of each example.
type Spec struct {
	body   specBody
	record string
}

type specDocument struct {
	Spec       specBody `json:"spec"`
	APIVersion string   `json:"apiVersion"`
	Kind       string   `json:"kind"`
}

type specBody struct {
	Settings

	RuntimeVersion *RuntimeVersion                  `json:"runtimeVersion,omitempty"`
	Environments   map[environment.Runtime]Settings `json:"environments,omitempty"`
}

// Settings are the settings an environment can set differently. In the spec, a nil field gets the runtime's default.
// In an environment, a nil field keeps the spec's setting.
type Settings struct {
	Scaling      *Scaling            `json:"scaling,omitempty"`
	Secrets      *Secrets            `json:"secrets,omitempty"`
	Identity     *WorkloadIdentity   `json:"identity,omitempty"`
	Routes       *Routes             `json:"routes,omitempty"`
	HealthChecks *HealthCheckTimings `json:"healthChecks,omitempty"`
	Shutdown     *Shutdown           `json:"shutdown,omitempty"`
	Network      *Network            `json:"network,omitempty"`
}

// WorkloadIdentity is the identity the app has in the cloud. One field is set.
type WorkloadIdentity struct {
	Azure *AzureIdentity `json:"azure,omitempty"`
}

// AzureIdentity is a managed identity or app registration in the service owner's Microsoft Entra ID, which has a
// federated credential for the app's own service account.
type AzureIdentity struct {
	ClientID string `json:"clientId"`
}

// Routes are more ways into the app than its own path on its service owner's host. The app answers on each of its
// hosts under each of its paths. Designer writes both lists, also when one is empty.
type Routes struct {
	// HostNames are other names of the service owner, each the first part of a host in the environment's domain.
	HostNames []string `json:"hostNames"`
	// Paths are other paths, such as /api/, each with everything under it.
	Paths []string `json:"paths"`
}

// HealthCheckTimings are the timings of the health checks. A nil check gets the runtime's default.
type HealthCheckTimings struct {
	Startup   *HealthCheckTiming `json:"startup,omitempty"`
	Readiness *HealthCheckTiming `json:"readiness,omitempty"`
	Liveness  *HealthCheckTiming `json:"liveness,omitempty"`
}

// HealthCheckTiming is how often a check runs, how long it waits for an answer, and how many checks in a row fail
// before the runtime acts. A nil field gets the runtime's default.
type HealthCheckTiming struct {
	IntervalSeconds *int `json:"intervalSeconds,omitempty"`
	TimeoutSeconds  *int `json:"timeoutSeconds,omitempty"`
	Failures        *int `json:"failures,omitempty"`
}

// Shutdown is how the app stops: how long it has from when it is asked to stop until it is killed. The runtime keeps
// the last 10 seconds of it for the network proxy.
type Shutdown struct {
	GracePeriodSeconds int `json:"gracePeriodSeconds"`
}

// Network is how the app's connections behave: how long a connection it opens may take to open.
type Network struct {
	ConnectTimeoutSeconds int `json:"connectTimeoutSeconds"`
}

// Scaling is how the app scales. A nil direction gets the runtime's default.
type Scaling struct {
	Horizontal *HorizontalScaling `json:"horizontal,omitempty"`
	Vertical   *VerticalScaling   `json:"vertical,omitempty"`
}

// HorizontalScaling is how many replicas the app has. One field is set.
type HorizontalScaling struct {
	Fixed       *FixedReplicas `json:"fixed,omitempty"`
	Autoscaling *Autoscaling   `json:"autoscaling,omitempty"`
	Single      *Single        `json:"single,omitempty"`
}

// Single is one instance. A deploy stops the running instance before it starts the new one, so the app is down for a
// moment. An instance the cluster replaces, such as when a pod is evicted or its machine drained, can run beside its
// replacement for a moment. FixedReplicas with one replica runs two side by side for a moment during a deploy instead.
type Single struct{}

// FixedReplicas is the same number of replicas all the time. Zero means the app is deployed but does not run.
type FixedReplicas struct {
	Replicas int `json:"replicas"`
}

// Autoscaling is between Min and Max replicas, by the app's CPU use in percent of the CPU it requests, and by its
// memory use in percent of the memory it requests when MemoryUtilization is set.
type Autoscaling struct {
	CPUUtilization    *int         `json:"cpuUtilization,omitempty"`
	MemoryUtilization *int         `json:"memoryUtilization,omitempty"`
	ScaleUp           *ScalingPace `json:"scaleUp,omitempty"`
	ScaleDown         *ScalingPace `json:"scaleDown,omitempty"`
	Min               int          `json:"min"`
	Max               int          `json:"max"`
}

// ScalingPace is how fast autoscaling changes the number of replicas in one direction: how long the app's use has to
// ask for a change before it is made, and the most replicas changed in a period. A nil field gets the runtime's
// default.
type ScalingPace struct {
	WaitSeconds *int         `json:"waitSeconds,omitempty"`
	Rate        *ScalingRate `json:"rate,omitempty"`
}

// ScalingRate is at most Replicas replicas in PeriodSeconds seconds.
type ScalingRate struct {
	Replicas      int `json:"replicas"`
	PeriodSeconds int `json:"periodSeconds"`
}

// VerticalScaling is how much CPU and memory each replica has. One field is set.
type VerticalScaling struct {
	Fixed *FixedResources `json:"fixed,omitempty"`
}

// FixedResources are the same requests and limits all the time. A nil field gets the runtime's default.
type FixedResources struct {
	Requests *ComputeResources `json:"requests,omitempty"`
	Limits   *ComputeResources `json:"limits,omitempty"`
}

// ComputeResources are an amount of CPU, in millicores such as 250m or in cores such as 0.5, and of memory, in Mi or
// Gi such as 512Mi. An empty field gets the runtime's default.
type ComputeResources struct {
	CPU    string `json:"cpu,omitempty"`
	Memory string `json:"memory,omitempty"`
}

// Secrets says which of the service owner's shared secrets the app reads, besides its own, whose names start with its
// prefix: the Names, none when Names is empty, or All.
type Secrets struct {
	Names []string `json:"names,omitempty"`
	All   bool     `json:"all,omitempty"`
}

// ReadRecord reads the record of an accepted spec, such as the image's label. It refuses fields it does not know, so a
// record from a later version of Designer is never half read. It also refuses a record without a field Designer
// always writes, with a null, with a key twice in one object, or with a key in another case than Designer writes it.
func ReadRecord(record string) (Spec, error) {
	if err := checkShape([]byte(record), reflect.TypeFor[specDocument](), true); err != nil {
		return Spec{}, fmt.Errorf("read the app spec: %w", err)
	}
	var document specDocument
	if err := decodeStrict([]byte(record), &document); err != nil {
		return Spec{}, fmt.Errorf("read the app spec: %w", err)
	}
	if document.APIVersion != APIVersion || document.Kind != Kind {
		return Spec{}, fmt.Errorf("%w: it is %s %s", errOtherKind, document.APIVersion, document.Kind)
	}
	return Spec{record: record, body: document.Spec}, nil
}

// Record returns the record the spec was read from.
func (s Spec) Record() string { return s.record }

// MarshalJSON writes the record, so that a spec can be part of other JSON. A Spec that no reader made has no record,
// and is an error.
func (s Spec) MarshalJSON() ([]byte, error) {
	if s.record == "" {
		return nil, errNoRecord
	}
	return []byte(s.record), nil
}

// UnmarshalJSON reads a record as ReadRecord does.
func (s *Spec) UnmarshalJSON(data []byte) error {
	spec, err := ReadRecord(string(data))
	if err != nil {
		return err
	}
	*s = spec
	return nil
}

// RuntimeVersion returns the runtime version the spec sets, which only an app that is not a forms app does. The image's
// label has the release's runtime version.
func (s Spec) RuntimeVersion() (RuntimeVersion, bool) {
	if s.body.RuntimeVersion == nil {
		return 0, false
	}
	return *s.body.RuntimeVersion, true
}

// ForEnvironment returns the settings in an environment. A setting the environment has replaces the same setting as a
// whole: horizontal, vertical, secrets, identity, routes, shutdown or network, and each health check. The settings
// are a copy, so changing them does not change the spec.
func (s Spec) ForEnvironment(in environment.Runtime) Settings {
	return copySettings(s.body.forEnvironment(in))
}

func (s specBody) forEnvironment(in environment.Runtime) Settings {
	settings := s.Settings
	override, ok := s.Environments[in]
	if !ok {
		return settings
	}
	if override.Scaling != nil {
		scaling := Scaling{}
		if settings.Scaling != nil {
			scaling = *settings.Scaling
		}
		if override.Scaling.Horizontal != nil {
			scaling.Horizontal = override.Scaling.Horizontal
		}
		if override.Scaling.Vertical != nil {
			scaling.Vertical = override.Scaling.Vertical
		}
		settings.Scaling = &scaling
	}
	if override.Secrets != nil {
		settings.Secrets = override.Secrets
	}
	if override.Identity != nil {
		settings.Identity = override.Identity
	}
	if override.Routes != nil {
		settings.Routes = override.Routes
	}
	if override.HealthChecks != nil {
		checks := HealthCheckTimings{}
		if settings.HealthChecks != nil {
			checks = *settings.HealthChecks
		}
		if override.HealthChecks.Startup != nil {
			checks.Startup = override.HealthChecks.Startup
		}
		if override.HealthChecks.Readiness != nil {
			checks.Readiness = override.HealthChecks.Readiness
		}
		if override.HealthChecks.Liveness != nil {
			checks.Liveness = override.HealthChecks.Liveness
		}
		settings.HealthChecks = &checks
	}
	if override.Shutdown != nil {
		settings.Shutdown = override.Shutdown
	}
	if override.Network != nil {
		settings.Network = override.Network
	}
	return settings
}

// UnmarshalJSON reads azure.
func (w *WorkloadIdentity) UnmarshalJSON(data []byte) error {
	type plain WorkloadIdentity
	var value plain
	if err := decodeStrict(data, &value); err != nil {
		return err
	}
	if value.Azure == nil {
		return fmt.Errorf("identity: %w", errNotOneVariant)
	}
	*w = WorkloadIdentity(value)
	return nil
}

// UnmarshalJSON reads one of fixed, autoscaling and single.
func (h *HorizontalScaling) UnmarshalJSON(data []byte) error {
	type plain HorizontalScaling
	var value plain
	if err := decodeStrict(data, &value); err != nil {
		return err
	}
	set := 0
	for _, isSet := range []bool{value.Fixed != nil, value.Autoscaling != nil, value.Single != nil} {
		if isSet {
			set++
		}
	}
	if set != 1 {
		return fmt.Errorf("horizontal: %w", errNotOneVariant)
	}
	*h = HorizontalScaling(value)
	return nil
}

// UnmarshalJSON reads fixed.
func (v *VerticalScaling) UnmarshalJSON(data []byte) error {
	type plain VerticalScaling
	var value plain
	if err := decodeStrict(data, &value); err != nil {
		return err
	}
	if value.Fixed == nil {
		return fmt.Errorf("vertical: %w", errNotOneVariant)
	}
	*v = VerticalScaling(value)
	return nil
}

// UnmarshalJSON reads exactly one of names and all, and all only as true, as Designer writes them.
func (s *Secrets) UnmarshalJSON(data []byte) error {
	var value struct {
		All   *bool    `json:"all"`
		Names []string `json:"names"`
	}
	if err := decodeStrict(data, &value); err != nil {
		return err
	}
	if (value.Names == nil) == (value.All == nil) || (value.All != nil && !*value.All) {
		return fmt.Errorf("secrets: %w", errNotOneVariant)
	}
	*s = Secrets{Names: value.Names, All: value.All != nil}
	return nil
}

// MarshalJSON writes names when they are set, also when there are none.
func (s Secrets) MarshalJSON() ([]byte, error) {
	if s.All {
		return []byte(`{"all":true}`), nil
	}
	names := s.Names
	if names == nil {
		names = []string{}
	}
	encoded, err := json.Marshal(struct {
		Names []string `json:"names"`
	}{names})
	if err != nil {
		return nil, fmt.Errorf("write secrets: %w", err)
	}
	return encoded, nil
}

func decodeStrict(data []byte, target any) error {
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err := decoder.Decode(target); err != nil {
		return fmt.Errorf("decode: %w", err)
	}
	if _, err := decoder.Token(); !errors.Is(err, io.EOF) {
		return errTrailingData
	}
	return nil
}

// copySettings copies through JSON, which the types already read and write without loss.
func copySettings(settings Settings) Settings {
	encoded, err := json.Marshal(settings)
	if err != nil {
		panic(err)
	}
	var copied Settings
	if err := json.Unmarshal(encoded, &copied); err != nil {
		panic(err)
	}
	return copied
}
