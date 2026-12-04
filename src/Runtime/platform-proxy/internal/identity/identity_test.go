package identity

import (
	"context"
	"testing"
	"time"

	appsv1 "k8s.io/api/apps/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"
	"k8s.io/client-go/kubernetes/fake"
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
	objects := []runtime.Object{
		// An app on the chart's own service account.
		deployment("ttd-app-a-deployment-v2", "ttd-app-a", "ttd-app-a-deployment"),
		// An app that names an account of its own, as sfvt/dgm-gravferden does.
		deployment("ttd-custom-deployment-v2", "ttd-custom", "custom-workload-identity"),
		// Two apps on one account: one names the other's.
		deployment("ttd-app-b-deployment-v2", "ttd-app-b", "ttd-app-b-deployment"),
		deployment("ttd-app-c-deployment-v2", "ttd-app-c", "ttd-app-b-deployment"),
		// Apps that are not redeployed yet run as default.
		deployment("ttd-old-1-deployment-v2", "ttd-old-1", ""),
		deployment("ttd-old-2-deployment-v2", "ttd-old-2", ""),
		// One app with two Deployments, such as during a rename.
		deployment("ttd-app-d-deployment", "ttd-app-d", "ttd-app-d-deployment"),
		deployment("ttd-app-d-deployment-v2", "ttd-app-d", "ttd-app-d-deployment"),
		// A Deployment that Helm doesn't manage.
		deployment("kubernetes-wrapper", "", "kubernetes-wrapper"),
		// An app that names the account of a Deployment Helm doesn't manage.
		deployment("ttd-app-e-deployment-v2", "ttd-app-e", "wrapped"),
		deployment("wrapper-2", "", "wrapped"),
		// A Helm release that is not one of the service owner's apps.
		deployment("tool", "other-tool", "tool"),
		// In another namespace.
		deploymentIn("runtime-gateway", "gateway", "gateway", "gateway"),
	}
	apps := startApps(t, objects...)

	tests := []struct {
		clientID string
		want     Caller
	}{
		{
			id("ttd-app-a-deployment", "default"),
			Caller{Outcome: Identified, ServiceAccount: "ttd-app-a-deployment", Release: "ttd-app-a", App: "app-a"},
		},
		{
			id("custom-workload-identity", "default"),
			Caller{
				Outcome:        Identified,
				ServiceAccount: "custom-workload-identity",
				Release:        "ttd-custom",
				App:            "custom",
			},
		},
		{
			id("ttd-app-b-deployment", "default"),
			Caller{Outcome: SharedServiceAccount, ServiceAccount: "ttd-app-b-deployment"},
		},
		{id("default", "default"), Caller{Outcome: SharedServiceAccount, ServiceAccount: "default"}},
		{
			id("ttd-app-d-deployment", "default"),
			Caller{Outcome: Identified, ServiceAccount: "ttd-app-d-deployment", Release: "ttd-app-d", App: "app-d"},
		},
		{id("kubernetes-wrapper", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "kubernetes-wrapper"}},
		{id("wrapped", "default"), Caller{Outcome: SharedServiceAccount, ServiceAccount: "wrapped"}},
		{id("tool", "default"), Caller{Outcome: NotAnApp, ServiceAccount: "tool"}},
		{id("nobody", "default"), Caller{Outcome: UnknownServiceAccount, ServiceAccount: "nobody"}},
		{id("gateway", "runtime-gateway"), Caller{Outcome: OtherNamespace}},
		{"", Caller{Outcome: NoIdentity}},
		{"ttd-app-a-deployment", Caller{Outcome: NoIdentity}},
	}
	for _, tt := range tests {
		if got := apps.Identify(tt.clientID); got != tt.want {
			t.Errorf("Identify(%q) = %+v, want %+v", tt.clientID, got, tt.want)
		}
	}
}

// When an app starts running as another app's account, neither is identified, and when it stops, the other is
// again.
func TestIdentifyFollowsDeployments(t *testing.T) {
	apps := startApps(t, deployment("ttd-app-a-deployment-v2", "ttd-app-a", "ttd-app-a-deployment"))
	client := apps.client
	clientID := id("ttd-app-a-deployment", "default")

	intruder := deployment("ttd-app-b-deployment-v2", "ttd-app-b", "ttd-app-a-deployment")
	if _, err := client.AppsV1().
		Deployments("default").
		Create(t.Context(), intruder, metav1.CreateOptions{}); err != nil {
		t.Fatalf("create: %v", err)
	}
	waitFor(t, func() bool { return apps.Identify(clientID).Outcome == SharedServiceAccount })

	if err := client.AppsV1().
		Deployments("default").
		Delete(t.Context(), intruder.Name, metav1.DeleteOptions{}); err != nil {
		t.Fatalf("delete: %v", err)
	}
	waitFor(t, func() bool { return apps.Identify(clientID).App == "app-a" })
}

// testApps is an Apps on a fake API server.
type testApps struct {
	*Apps

	client *fake.Clientset
}

func startApps(t *testing.T, objects ...runtime.Object) testApps {
	t.Helper()
	client := fake.NewClientset(objects...)
	apps, err := NewApps(client, "ttd")
	if err != nil {
		t.Fatalf("NewApps: %v", err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	go apps.Run(ctx)
	if !apps.WaitForSync(t.Context(), 5*time.Second) {
		t.Fatal("the Deployments did not sync")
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

func deployment(name, release, serviceAccount string) *appsv1.Deployment {
	return deploymentIn(AppsNamespace, name, release, serviceAccount)
}

func deploymentIn(namespace, name, release, serviceAccount string) *appsv1.Deployment {
	d := &appsv1.Deployment{ObjectMeta: metav1.ObjectMeta{Name: name, Namespace: namespace}}
	if release != "" {
		d.Annotations = map[string]string{releaseAnnotation: release, "unrelated": "x"}
		// Pod labels an app's values can set don't count.
		d.Spec.Template.Labels = map[string]string{"release": "ttd-someone-else"}
	}
	d.Spec.Template.Spec.ServiceAccountName = serviceAccount
	return d
}
