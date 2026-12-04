// Package identity tells which app sent a request, from the caller's identity in the Linkerd service mesh.
//
// Linkerd's proxy in front of the platform proxy sets l5d-client-id to the client's mTLS identity,
// <service account>.<namespace>.serviceaccount.identity.linkerd.cluster.local, and removes any value the client
// sent when the connection has no mTLS identity. It only does so for connections it handles as HTTP, so the
// platform proxy's Linkerd policy refuses every connection that is not HTTP (see the README).
//
// The service account alone does not name the app: a service owner can set serviceAccountName in an app's
// values. The app is the Helm release of the one app Deployment that runs as the account. Helm sets the
// release annotation on every resource it manages, and an app cannot change it. When no Deployment or more
// than one runs as the account, the caller is not identified, so an app that runs as another app's account
// makes neither of them identified rather than getting the other app's key.
package identity

import (
	"context"
	"errors"
	"fmt"
	"strings"
	"time"

	appsv1 "k8s.io/api/apps/v1"
	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/client-go/informers"
	"k8s.io/client-go/kubernetes"
	"k8s.io/client-go/tools/cache"
)

const (
	// ClientIDHeader is the header Linkerd's inbound proxy sets to the client's mTLS identity.
	ClientIDHeader = "l5d-client-id"
	// AppsNamespace is the namespace apps run in. Only callers there are apps.
	AppsNamespace = "default"
	// identitySuffix follows the service account and namespace in a Linkerd identity, in the runtime clusters'
	// trust domain, cluster.local.
	identitySuffix = ".serviceaccount.identity.linkerd.cluster.local"
	// releaseAnnotation is the Helm release that manages a resource. Helm sets it, and values cannot.
	releaseAnnotation = "meta.helm.sh/release-name"
	// defaultServiceAccount is the account a pod runs as when its spec names none.
	defaultServiceAccount = "default"
	// serviceAccountIndex indexes Deployments by the service account their pods run as.
	serviceAccountIndex = "serviceAccount"
	// resyncPeriod is 0: the informer's watch keeps the cache current, and lookups need no periodic events.
	resyncPeriod = 0
)

// Outcome is whether the proxy identified the caller, or why not. Its values are bounded, so it goes on metrics.
type Outcome string

const (
	// Identified means one app runs as the caller's service account.
	Identified Outcome = "identified"
	// NoIdentity means the request had no Linkerd identity, or one the proxy cannot read.
	NoIdentity Outcome = "no_identity"
	// OtherNamespace means the caller does not run in the apps' namespace.
	OtherNamespace Outcome = "other_namespace"
	// UnknownServiceAccount means no app Deployment runs as the caller's service account.
	UnknownServiceAccount Outcome = "unknown_service_account"
	// SharedServiceAccount means more than one Deployment runs as the caller's service account.
	SharedServiceAccount Outcome = "shared_service_account"
	// NotAnApp means the one Deployment that runs as the account is not an app of the service owner.
	NotAnApp Outcome = "not_an_app"
)

// Caller is who sent a request.
type Caller struct {
	Outcome Outcome
	// ServiceAccount is the service account the caller runs as, when its identity is in the apps' namespace.
	ServiceAccount string
	// Release is the app's Helm release, such as ttd-my-app, when the caller is identified.
	Release string
	// App is the app's name without the service owner, such as my-app, when the caller is identified.
	App string
}

var errNotAnIdentity = errors.New("not a Linkerd service account identity")

// ParseClientID returns the service account and namespace in a Linkerd identity, such as
// my-sa.default.serviceaccount.identity.linkerd.cluster.local. A service account's name may contain dots, and a
// namespace's may not, so the namespace is the last label before the suffix.
func ParseClientID(clientID string) (serviceAccount, namespace string, err error) {
	rest, ok := strings.CutSuffix(clientID, identitySuffix)
	if !ok {
		return "", "", errNotAnIdentity
	}
	dot := strings.LastIndexByte(rest, '.')
	if dot <= 0 || dot == len(rest)-1 {
		return "", "", errNotAnIdentity
	}
	return rest[:dot], rest[dot+1:], nil
}

// Apps identifies callers from the app Deployments in the apps' namespace.
type Apps struct {
	informer     cache.SharedIndexInformer
	serviceOwner string
}

// NewApps returns an Apps that watches Deployments through client. Its apps are serviceOwner's, whose releases
// are named <serviceOwner>-<app>. Call Run to start watching.
func NewApps(client kubernetes.Interface, serviceOwner string) (*Apps, error) {
	factory := informers.NewSharedInformerFactoryWithOptions(
		client,
		resyncPeriod,
		informers.WithNamespace(AppsNamespace),
	)
	informer := factory.Apps().V1().Deployments().Informer()
	// Keep only what identifying callers needs. A cluster can run a thousand apps.
	if err := informer.SetTransform(slimDeployment); err != nil {
		return nil, fmt.Errorf("set the Deployment transform: %w", err)
	}
	err := informer.AddIndexers(cache.Indexers{serviceAccountIndex: indexByServiceAccount})
	if err != nil {
		return nil, fmt.Errorf("index Deployments by service account: %w", err)
	}
	return &Apps{informer: informer, serviceOwner: serviceOwner}, nil
}

// Run watches Deployments until ctx is done.
func (a *Apps) Run(ctx context.Context) {
	a.informer.Run(ctx.Done())
}

// Synced reports whether the proxy has listed the Deployments once, so that it can identify callers.
func (a *Apps) Synced() bool {
	return a.informer.HasSynced()
}

// WaitForSync waits until the proxy has listed the Deployments, or ctx is done or timeout passes.
func (a *Apps) WaitForSync(ctx context.Context, timeout time.Duration) bool {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return cache.WaitForCacheSync(ctx.Done(), a.informer.HasSynced)
}

// Identify returns the caller whose Linkerd identity is clientID, the value of l5d-client-id.
func (a *Apps) Identify(clientID string) Caller {
	serviceAccount, namespace, err := ParseClientID(clientID)
	if err != nil {
		return Caller{Outcome: NoIdentity}
	}
	if namespace != AppsNamespace {
		return Caller{Outcome: OtherNamespace}
	}
	caller := Caller{ServiceAccount: serviceAccount}

	deployments, err := a.informer.GetIndexer().ByIndex(serviceAccountIndex, serviceAccount)
	if err != nil || len(deployments) == 0 {
		caller.Outcome = UnknownServiceAccount
		return caller
	}
	// The owners of the Deployments: a Helm release, or the Deployment itself when no release manages it. An
	// app's Deployments during a rename have one owner.
	owners := map[string]bool{}
	release := ""
	for _, object := range deployments {
		deployment, ok := object.(*appsv1.Deployment)
		if !ok {
			continue
		}
		release = deployment.Annotations[releaseAnnotation]
		if release == "" {
			owners["deployment/"+deployment.Name] = true
		} else {
			owners[release] = true
		}
	}
	if len(owners) > 1 {
		caller.Outcome = SharedServiceAccount
		return caller
	}
	app, ok := strings.CutPrefix(release, a.serviceOwner+"-")
	if !ok || app == "" {
		caller.Outcome = NotAnApp
		return caller
	}
	caller.Outcome, caller.Release, caller.App = Identified, release, app
	return caller
}

// serviceAccountOf returns the service account a Deployment's pods run as.
func serviceAccountOf(spec *corev1.PodSpec) string {
	switch {
	case spec.ServiceAccountName != "":
		return spec.ServiceAccountName
	case spec.DeprecatedServiceAccount != "":
		return spec.DeprecatedServiceAccount
	default:
		return defaultServiceAccount
	}
}

func indexByServiceAccount(object any) ([]string, error) {
	deployment, ok := object.(*appsv1.Deployment)
	if !ok {
		return nil, nil
	}
	return []string{serviceAccountOf(&deployment.Spec.Template.Spec)}, nil
}

// slimDeployment keeps a Deployment's name, release and service account. Anything else, such as a
// DeletedFinalStateUnknown, passes unchanged.
func slimDeployment(object any) (any, error) {
	deployment, ok := object.(*appsv1.Deployment)
	if !ok {
		return object, nil
	}
	slim := &appsv1.Deployment{
		ObjectMeta: metav1.ObjectMeta{
			Name:            deployment.Name,
			Namespace:       deployment.Namespace,
			UID:             deployment.UID,
			ResourceVersion: deployment.ResourceVersion,
		},
	}
	if release, ok := deployment.Annotations[releaseAnnotation]; ok {
		slim.Annotations = map[string]string{releaseAnnotation: release}
	}
	slim.Spec.Template.Spec.ServiceAccountName = serviceAccountOf(&deployment.Spec.Template.Spec)
	return slim, nil
}
