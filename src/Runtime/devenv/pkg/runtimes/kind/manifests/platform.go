package manifests

import (
	corev1 "k8s.io/api/core/v1"
	"k8s.io/apimachinery/pkg/api/resource"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"
)

const appNamespace = "default"

// BuildAppPlatform creates what the platform team's cluster configuration gives apps in a runtime cluster, which the
// app chart mounts: the keys volume, the access token, and the v8 settings with the service owner's vault credential.
// That configuration lives outside this repository, so these stand in for it, with local values and no credential.
func BuildAppPlatform() []runtime.Object {
	return []runtime.Object{
		&corev1.PersistentVolumeClaim{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "PersistentVolumeClaim"},
			ObjectMeta: metav1.ObjectMeta{Name: "keys", Namespace: appNamespace},
			Spec: corev1.PersistentVolumeClaimSpec{
				AccessModes: []corev1.PersistentVolumeAccessMode{corev1.ReadWriteOnce},
				Resources: corev1.VolumeResourceRequirements{
					Requests: corev1.ResourceList{corev1.ResourceStorage: resource.MustParse("10Mi")},
				},
			},
		},
		&corev1.Secret{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "Secret"},
			ObjectMeta: metav1.ObjectMeta{Name: "accesstoken", Namespace: appNamespace},
			StringData: map[string]string{"token": "local"},
		},
		&corev1.Secret{
			TypeMeta:   metav1.TypeMeta{APIVersion: "v1", Kind: "Secret"},
			ObjectMeta: metav1.ObjectMeta{Name: "altinn-appsettings-secret", Namespace: appNamespace},
			StringData: map[string]string{"altinn-appsettings-secret.json": "{}"},
		},
	}
}
