package appcontract_test

import (
	"net/url"
	"reflect"
	"strconv"
	"testing"

	appcontract "altinn.studio/app-contract"
	"altinn.studio/common/domain/app"
)

func TestParseContractReadsTheContract(t *testing.T) {
	contract := load(t)

	if contract.ImageLabels.RuntimeVersion != "studio.altinn.app-runtime.version" ||
		contract.ImageLabels.FormsAppLibraryVersion != "studio.altinn.forms-app.library.version" ||
		contract.ImageLabels.AppSpec != "studio.altinn.app.spec" ||
		contract.ImageLabels.FormsAppPackaging != "studio.altinn.forms-app.packaging" ||
		contract.ImageLabels.FormsAppBaseImage != "studio.altinn.forms-app.base-image" ||
		contract.ImageLabels.FormsAppBaseImageLine != "studio.altinn.forms-app.base-image.line" ||
		contract.ImageLabels.FormsAppBaseImageRevision != "studio.altinn.forms-app.base-image.revision" {
		t.Errorf("the image labels are %+v", contract.ImageLabels)
	}
	for _, formsApp := range contract.FormsApp.RuntimeVersions {
		if _, ok := contract.Find(formsApp.RuntimeVersion); !ok {
			t.Errorf(
				"library %s implies runtime version %d, which has no file",
				formsApp.LibraryVersions.From,
				formsApp.RuntimeVersion,
			)
		}
	}
}

func TestParseContractReadsRuntimeVersionNine(t *testing.T) {
	nine, ok := load(t).Find(9)
	if !ok {
		t.Fatal("runtime version 9 is missing")
	}

	if len(nine.Ports) != 1 || nine.Ports[0] != (app.Port{Name: "http", Number: 5005}) {
		t.Errorf("the ports are %+v", nine.Ports)
	}
	if nine.Health != (app.HealthChecks{
		Startup:   app.HealthCheck{Port: "http", Path: "/health/startup"},
		Readiness: app.HealthCheck{Port: "http", Path: "/health/ready"},
		Liveness:  app.HealthCheck{Port: "http", Path: "/health/live"},
	}) {
		t.Errorf("the health checks are %+v", nine.Health)
	}
	if nine.RuntimeDirectory.ProvisionedSecrets.Name != "provisioned-secrets" {
		t.Errorf("the runtime directory is %+v", nine.RuntimeDirectory)
	}
	for _, value := range nine.StartupValues {
		if value.Name == "" || !isOne(value.Deployed) {
			t.Errorf("startup value %q does not have one source in a deploy: %+v", value.Name, value.Deployed)
		}
	}
}

// An app listens where Kestrel__EndPoints__Http__Url says, which has to be the port the routes and the health checks
// lead to. ASPNETCORE_HTTP_PORTS is empty, so that a port the app's image sets doesn't make Kestrel warn at every start.
func TestRuntimeVersionNineListensOnItsPort(t *testing.T) {
	nine, _ := load(t).Find(9)
	deployed := map[string]app.ValueSource{}
	for _, value := range nine.StartupValues {
		deployed[value.Name] = value.Deployed
	}
	endpoint := deployed["Kestrel__EndPoints__Http__Url"].Value
	if endpoint == nil {
		t.Fatal("Kestrel__EndPoints__Http__Url has no value")
	}
	address, err := url.Parse(*endpoint)
	if err != nil {
		t.Fatal(err)
	}
	for _, port := range nine.Ports {
		if port.Name == nine.Routes[0].Port &&
			(address.Scheme != "http" || address.Port() != strconv.Itoa(port.Number)) {
			t.Errorf("the app listens on %s, but the routes lead to %s, port %d", *endpoint, port.Name, port.Number)
		}
	}
	if ports := deployed["ASPNETCORE_HTTP_PORTS"].Value; ports == nil || *ports != "" {
		t.Error("ASPNETCORE_HTTP_PORTS is not empty")
	}
}

func TestFindSaysWhenItDoesNotKnowAVersion(t *testing.T) {
	if _, ok := load(t).Find(10); ok {
		t.Error("runtime version 10 is not in the contract yet")
	}
}

func isOne(v app.ValueSource) bool {
	set := 0
	for _, isSet := range []bool{
		v.Value != nil, v.ByEnvironment != nil, v.Format != nil, v.Attributes != nil,
	} {
		if isSet {
			set++
		}
	}
	return set == 1
}

// Go reads only the parts of the contract it uses, and ignores keys it doesn't know. A key the files rename would leave
// its field empty everywhere, so each field must be set somewhere in the files. A field that is zero in some places,
// such as optional, is still set in others.
func TestEveryFieldOfTheContractIsSetInTheFiles(t *testing.T) {
	fields := map[string]bool{}
	visit(reflect.ValueOf(load(t)), fields)
	if len(fields) == 0 {
		t.Fatal("the walk found no fields")
	}
	for field, set := range fields {
		if !set {
			t.Errorf("%s is empty everywhere in the contract files. Is its key renamed?", field)
		}
	}
}

// visit records each exported field of the structs it reaches, and whether any of them sets it.
func visit(value reflect.Value, fields map[string]bool) {
	kind := value.Kind()
	if kind == reflect.Pointer && !value.IsNil() {
		visit(value.Elem(), fields)
		return
	}
	if kind == reflect.Struct {
		for i := range value.NumField() {
			field := value.Type().Field(i)
			if !field.IsExported() {
				continue
			}
			name := value.Type().Name() + "." + field.Name
			fields[name] = fields[name] || !value.Field(i).IsZero()
			visit(value.Field(i), fields)
		}
		return
	}
	if kind == reflect.Slice || kind == reflect.Array {
		for i := range value.Len() {
			visit(value.Index(i), fields)
		}
		return
	}
	if kind == reflect.Map {
		for _, key := range value.MapKeys() {
			visit(value.MapIndex(key), fields)
		}
	}
}

// load reads the contract files as a host does.
func load(t *testing.T) app.Contract {
	t.Helper()
	contract, err := app.ParseContract(appcontract.Contract, appcontract.RuntimeVersions())
	if err != nil {
		t.Fatal(err)
	}
	return contract
}
