// Package identity tells which app sent a request, from the caller's identity in the Linkerd service mesh.
//
// Linkerd's proxy in front of the platform proxy sets l5d-client-id to the client's mTLS identity,
// <service account>.<namespace>.serviceaccount.identity.linkerd.cluster.local, and removes any value the client
// sent when the connection has no mTLS identity. It only does so for connections it handles as HTTP, so the
// platform proxy's Linkerd policy refuses every connection that is not HTTP (see the README).
//
// The service account alone does not name the app: a service owner can set serviceAccountName in an app's
// values, or add other workloads to the chart. The app is the Helm release of the one app Deployment that runs as
// the account, and every pod that runs as the account must belong to it, through its ReplicaSet. Helm sets the
// release annotation on every resource it manages, and an app cannot change it. Otherwise the caller is not
// identified, so a workload that runs as another app's account makes that app unidentified too, rather than
// getting its key.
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
	"k8s.io/apimachinery/pkg/types"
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
	// serviceAccountIndex indexes Deployments and Pods by the service account their pods run as.
	serviceAccountIndex = "serviceAccount"
	// kindReplicaSet and kindDeployment are the controllers a Deployment's pods have.
	kindReplicaSet = "ReplicaSet"
	kindDeployment = "Deployment"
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
	// SharedServiceAccount means more than one Deployment runs as the caller's service account, or a pod that
	// runs as it belongs to no app Deployment.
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

// Apps identifies callers from the app Deployments, ReplicaSets and Pods in the apps' namespace.
type Apps struct {
	deployments  cache.SharedIndexInformer
	replicaSets  cache.SharedIndexInformer
	pods         cache.SharedIndexInformer
	serviceOwner string
}

// NewApps returns an Apps that watches the apps' namespace through client. Its apps are serviceOwner's, whose
// releases are named <serviceOwner>-<app>. Call Run to start watching.
func NewApps(client kubernetes.Interface, serviceOwner string) (*Apps, error) {
	factory := informers.NewSharedInformerFactoryWithOptions(
		client,
		resyncPeriod,
		informers.WithNamespace(AppsNamespace),
	)
	a := &Apps{
		deployments:  factory.Apps().V1().Deployments().Informer(),
		replicaSets:  factory.Apps().V1().ReplicaSets().Informer(),
		pods:         factory.Core().V1().Pods().Informer(),
		serviceOwner: serviceOwner,
	}
	// Keep only what identifying callers needs. A cluster can run a thousand apps.
	transforms := []struct {
		informer  cache.SharedIndexInformer
		transform cache.TransformFunc
		index     cache.IndexFunc
	}{
		{a.deployments, slimDeployment, indexDeploymentByServiceAccount},
		{a.replicaSets, slimReplicaSet, nil},
		{a.pods, slimPod, indexPodByServiceAccount},
	}
	for _, t := range transforms {
		if err := t.informer.SetTransform(t.transform); err != nil {
			return nil, fmt.Errorf("set a transform: %w", err)
		}
		if t.index == nil {
			continue
		}
		if err := t.informer.AddIndexers(cache.Indexers{serviceAccountIndex: t.index}); err != nil {
			return nil, fmt.Errorf("index by service account: %w", err)
		}
	}
	return a, nil
}

// Run watches the apps' namespace until ctx is done.
func (a *Apps) Run(ctx context.Context) {
	go a.replicaSets.Run(ctx.Done())
	go a.pods.Run(ctx.Done())
	a.deployments.Run(ctx.Done())
}

// Synced reports whether the proxy has listed the apps' namespace once, so that it can identify callers.
func (a *Apps) Synced() bool {
	return a.deployments.HasSynced() && a.replicaSets.HasSynced() && a.pods.HasSynced()
}

// WaitForSync waits until the proxy has listed the apps' namespace, or ctx is done or timeout passes.
func (a *Apps) WaitForSync(ctx context.Context, timeout time.Duration) bool {
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	return cache.WaitForCacheSync(ctx.Done(), a.deployments.HasSynced, a.replicaSets.HasSynced, a.pods.HasSynced)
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

	deployments, err := a.deployments.GetIndexer().ByIndex(serviceAccountIndex, serviceAccount)
	if err != nil || len(deployments) == 0 {
		caller.Outcome = UnknownServiceAccount
		return caller
	}
	// The owners of the Deployments: a Helm release, or the Deployment itself when no release manages it. An
	// app's Deployments during a rename have one owner.
	owners := map[string]bool{}
	deploymentUIDs := map[string]types.UID{}
	release := ""
	for _, object := range deployments {
		deployment, ok := object.(*appsv1.Deployment)
		if !ok {
			continue
		}
		deploymentUIDs[deployment.Name] = deployment.UID
		release = deployment.Annotations[releaseAnnotation]
		if release == "" {
			owners["deployment/"+deployment.Name] = true
		} else {
			owners[release] = true
		}
	}
	if len(owners) > 1 || !a.podsBelongTo(serviceAccount, deploymentUIDs) {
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

// podsBelongTo reports whether every pod that runs as serviceAccount belongs, through its ReplicaSet, to one of
// deployments, by name and UID, and at least one pod does. A pod of another workload, such as a Job or a
// StatefulSet that names the account, a ReplicaSet the proxy has not seen yet, or one left by a deleted
// Deployment of the same name, makes it false.
func (a *Apps) podsBelongTo(serviceAccount string, deployments map[string]types.UID) bool {
	pods, err := a.pods.GetIndexer().ByIndex(serviceAccountIndex, serviceAccount)
	if err != nil || len(pods) == 0 {
		return false
	}
	replicaSets := a.replicaSets.GetStore()
	for _, object := range pods {
		pod, ok := object.(*corev1.Pod)
		if !ok {
			return false
		}
		owner := metav1.GetControllerOf(pod)
		if owner == nil || owner.Kind != kindReplicaSet {
			return false
		}
		rsObject, exists, err := replicaSets.GetByKey(AppsNamespace + "/" + owner.Name)
		if err != nil || !exists {
			return false
		}
		replicaSet, ok := rsObject.(*appsv1.ReplicaSet)
		if !ok || replicaSet.UID != owner.UID {
			return false
		}
		rsOwner := metav1.GetControllerOf(replicaSet)
		if rsOwner == nil || rsOwner.Kind != kindDeployment {
			return false
		}
		if uid, ok := deployments[rsOwner.Name]; !ok || uid != rsOwner.UID {
			return false
		}
	}
	return true
}

// serviceAccountOf returns the service account a pod spec runs as.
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

func indexDeploymentByServiceAccount(object any) ([]string, error) {
	deployment, ok := object.(*appsv1.Deployment)
	if !ok {
		return nil, nil
	}
	return []string{serviceAccountOf(&deployment.Spec.Template.Spec)}, nil
}

func indexPodByServiceAccount(object any) ([]string, error) {
	pod, ok := object.(*corev1.Pod)
	if !ok {
		return nil, nil
	}
	return []string{serviceAccountOf(&pod.Spec)}, nil
}

// slimMeta keeps the parts of an object's metadata the informers and Identify need.
func slimMeta(meta *metav1.ObjectMeta) metav1.ObjectMeta {
	slim := metav1.ObjectMeta{
		Name:            meta.Name,
		Namespace:       meta.Namespace,
		UID:             meta.UID,
		ResourceVersion: meta.ResourceVersion,
	}
	for _, owner := range meta.OwnerReferences {
		if owner.Controller != nil && *owner.Controller {
			slim.OwnerReferences = []metav1.OwnerReference{owner}
		}
	}
	return slim
}

// slimDeployment keeps a Deployment's name, release and service account. Anything else, such as a
// DeletedFinalStateUnknown, passes unchanged.
func slimDeployment(object any) (any, error) {
	deployment, ok := object.(*appsv1.Deployment)
	if !ok {
		return object, nil
	}
	slim := &appsv1.Deployment{ObjectMeta: slimMeta(&deployment.ObjectMeta)}
	if release, ok := deployment.Annotations[releaseAnnotation]; ok {
		slim.Annotations = map[string]string{releaseAnnotation: release}
	}
	slim.Spec.Template.Spec.ServiceAccountName = serviceAccountOf(&deployment.Spec.Template.Spec)
	return slim, nil
}

// slimReplicaSet keeps a ReplicaSet's name and controller.
func slimReplicaSet(object any) (any, error) {
	replicaSet, ok := object.(*appsv1.ReplicaSet)
	if !ok {
		return object, nil
	}
	return &appsv1.ReplicaSet{ObjectMeta: slimMeta(&replicaSet.ObjectMeta)}, nil
}

// slimPod keeps a pod's name, controller and service account. Its spec, which can hold secrets in environment
// variables, is not kept.
func slimPod(object any) (any, error) {
	pod, ok := object.(*corev1.Pod)
	if !ok {
		return object, nil
	}
	slim := &corev1.Pod{ObjectMeta: slimMeta(&pod.ObjectMeta)}
	slim.Spec.ServiceAccountName = serviceAccountOf(&pod.Spec)
	return slim, nil
}
