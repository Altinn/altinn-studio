package identity

import (
	"context"
	"strings"
	"testing"
	"time"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"
	"k8s.io/client-go/kubernetes/fake"

	"altinn.studio/common/app"
	"altinn.studio/common/serviceowner"
)

func TestParseClientID(t *testing.T) {
	valid := map[string][2]string{
		"ttd-app-deployment.default.serviceaccount.identity.linkerd.cluster.local": {"ttd-app-deployment", "default"},
		"a.b.c.default.serviceaccount.identity.linkerd.cluster.local":              {"a.b.c", "default"},
		"gateway.runtime-gateway.serviceaccount.identity.linkerd.cluster.local":    {"gateway", "runtime-gateway"},
	}
	for clientID, want := range valid {
		serviceAccount, namespace, err := ParseClientID(clientID)
		if err != nil || serviceAccount != want[0] || namespace != want[1] {
			t.Errorf("ParseClientID(%q) = %q, %q, %v, want %q", clientID, serviceAccount, namespace, err, want)
		}
	}
	invalid := []string{
		"",
		"ttd-app-deployment",
		"default.serviceaccount.identity.linkerd.cluster.local",
		".default.serviceaccount.identity.linkerd.cluster.local",
		"app.default.serviceaccount.identity.linkerd.other.domain",
		"app.default.serviceaccount.identity.linkerd.cluster.local.evil",
		"spiffe://cluster.local/ns/default/sa/app",
	}
	for _, clientID := range invalid {
		if _, _, err := ParseClientID(clientID); err == nil {
			t.Errorf("ParseClientID(%q) succeeded", clientID)
		}
	}
}

func TestIdentify(t *testing.T) {
	longRelease := "ttd-" + strings.Repeat("a", 30)
	apps := startApps(t,
		// The app chart's account for each app.
		chartAccount("ttd-app-a"),
		chartAccount(longRelease),
		// The namespace's own account, which apps that name no account run as.
		account("default", nil, nil),
		// An app's account that another chart, or a person, created: Helm's annotation without the chart's label.
		account("ttd-app-b-deployment", map[string]string{releaseAnnotation: "ttd-app-b"}, nil),
		// An account that claims another release than its name says.
		account("ttd-app-c-deployment",
			map[string]string{releaseAnnotation: "ttd-app-a"}, map[string]string{releaseLabel: "ttd-app-a"}),
		// A Helm release that is not one of the service owner's apps.
		chartAccount("kubernetes-wrapper"),
		chartAccount("ikta-app-d"),
		// A release whose app name doesn't follow the rule for apps.
		chartAccount("ttd-x"),
		// In another namespace.
		inNamespace(chartAccount("ttd-gateway"), "runtime-gateway"),
	)

	tests := []struct {
		clientID string
		want     Caller
	}{
		{id("ttd-app-a-deployment", "default"), identified("ttd-app-a-deployment", "ttd/app-a")},
		{id(accountName(longRelease), "default"), identified(accountName(longRelease), "ttd/"+longRelease[4:])},
		{id("default", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "default"}},
		{id("ttd-app-b-deployment", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "ttd-app-b-deployment"}},
		{id("ttd-app-c-deployment", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "ttd-app-c-deployment"}},
		{
			id("kubernetes-wrapper-deployment", "default"),
			Caller{Outcome: NotAnApp, ServiceAccount: "kubernetes-wrapper-deployment"},
		},
		{id("ikta-app-d-deployment", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "ikta-app-d-deployment"}},
		{id("ttd-x-deployment", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "ttd-x-deployment"}},
		{id("nobody", "default"), Caller{Outcome: UnknownServiceAccount, ServiceAccount: "nobody"}},
		{id("ttd-gateway-deployment", "runtime-gateway"), Caller{Outcome: OtherNamespace}},
		{"", Caller{Outcome: NoIdentity}},
		{"ttd-app-a-deployment", Caller{Outcome: NoIdentity}},
	}
	for _, tt := range tests {
		if got := apps.Identify(tt.clientID); got != tt.want {
			t.Errorf("Identify(%q) = %+v, want %+v", tt.clientID, got, tt.want)
		}
	}
}

// The chart cuts a long release's account name at 63 characters, so the name alone can't say the release.
func TestIdentifyAnAppWithALongRelease(t *testing.T) {
	org, name := strings.Repeat("o", 40), "a"+strings.Repeat("b", 28)+"c"
	release := org + "-" + name
	apps := startAppsOf(t, org, chartAccount(release))
	account := accountName(release)
	if len(account) != maxNameLength {
		t.Fatalf("accountName(%q) = %q, want it cut at %d characters", release, account, maxNameLength)
	}
	if got := apps.Identify(id(account, "default")); got != identified(account, org+"/"+name) {
		t.Errorf("Identify(%q) = %+v", account, got)
	}
}

// An account the chart creates after the proxy started identifies its app, and one it deletes no longer does.
func TestIdentifyFollowsServiceAccounts(t *testing.T) {
	apps := startApps(t)
	clientID := id("ttd-app-a-deployment", "default")
	if got := apps.Identify(clientID).Outcome; got != UnknownServiceAccount {
		t.Fatalf("Identify before the account exists = %s", got)
	}

	created := chartAccount("ttd-app-a")
	_, err := apps.client.CoreV1().ServiceAccounts("default").Create(t.Context(), created, metav1.CreateOptions{})
	if err != nil {
		t.Fatalf("create: %v", err)
	}
	waitFor(t, func() bool { return apps.Identify(clientID).App.String() == "ttd/app-a" })

	err = apps.client.CoreV1().ServiceAccounts("default").Delete(t.Context(), created.Name, metav1.DeleteOptions{})
	if err != nil {
		t.Fatalf("delete: %v", err)
	}
	waitFor(t, func() bool { return apps.Identify(clientID).Outcome == UnknownServiceAccount })
}

// testApps is an Apps on a fake API server.
type testApps struct {
	*Apps

	client *fake.Clientset
}

func startApps(t *testing.T, objects ...runtime.Object) testApps {
	t.Helper()
	return startAppsOf(t, "ttd", objects...)
}

func startAppsOf(t *testing.T, owner string, objects ...runtime.Object) testApps {
	t.Helper()
	client := fake.NewClientset(objects...)
	code, err := serviceowner.Parse(owner)
	if err != nil {
		t.Fatal(err)
	}
	apps, err := NewApps(client, code)
	if err != nil {
		t.Fatalf("NewApps: %v", err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	go apps.Run(ctx)
	if !apps.WaitForSync(t.Context(), 5*time.Second) {
		t.Fatal("the service accounts did not sync")
	}
	return testApps{Apps: apps, client: client}
}

func waitFor(t *testing.T, condition func() bool) {
	t.Helper()
	deadline := time.Now().Add(5 * time.Second)
	for !condition() {
		if time.Now().After(deadline) {
			t.Fatal("timed out")
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func id(serviceAccount, namespace string) string {
	return serviceAccount + "." + namespace + identitySuffix
}

func identified(serviceAccount, appID string) Caller {
	return Caller{Outcome: Identified, ServiceAccount: serviceAccount, App: mustApp(appID)}
}

// chartAccount is the service account the app chart creates for release, as Helm installs it.
func chartAccount(release string) *corev1.ServiceAccount {
	return account(accountName(release),
		map[string]string{releaseAnnotation: release, "unrelated": "x"},
		map[string]string{releaseLabel: release, "chart": "deployment-3.14.0"})
}

func account(name string, annotations, labels map[string]string) *corev1.ServiceAccount {
	return &corev1.ServiceAccount{ObjectMeta: metav1.ObjectMeta{
		Name:        name,
		Namespace:   AppsNamespace,
		Annotations: annotations,
		Labels:      labels,
	}}
}

func inNamespace(a *corev1.ServiceAccount, namespace string) *corev1.ServiceAccount {
	a.Namespace = namespace
	return a
}

// mustApp returns the app org/app.
func mustApp(appID string) app.ID {
	id, err := app.ParseRelease(strings.Replace(appID, "/", "-", 1))
	if err != nil {
		panic(err)
	}
	return id
}
