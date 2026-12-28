package subscriptionkey

import (
	"context"
	"errors"
	"testing"
	"time"

	corev1 "k8s.io/api/core/v1"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"
	"k8s.io/apimachinery/pkg/runtime"
	"k8s.io/client-go/kubernetes/fake"

	"altinn.studio/common/domain/app"
)

const namespace = "runtime-platform-proxy"

func TestKey(t *testing.T) {
	keys, client := startKeys(t,
		secret(namespace, "ttd-app-a", "key-a\n"),
		// In another namespace.
		secret("default", "ttd-app-c", "key-c"),
		secret(namespace, "ttd-empty", " \n"),
		secret(namespace, "ttd-newline", "key\nwith a newline"),
		// The key under another name.
		&corev1.Secret{
			ObjectMeta: metav1.ObjectMeta{Name: "ttd-old-key", Namespace: namespace},
			Data:       map[string][]byte{"subscription-key": []byte("key")},
		},
	)

	tests := map[string]struct {
		err error
		key string
	}{
		"ttd-app-a":   {nil, "key-a"},
		"ttd-app-c":   {ErrNoSecret, ""},
		"ttd-empty":   {ErrInvalid, ""},
		"ttd-newline": {ErrInvalid, ""},
		"ttd-missing": {ErrNoSecret, ""},
		"ttd-old-key": {ErrInvalid, ""},
	}
	for release, want := range tests {
		key, err := keys.Key(app.MustParseRelease(release))
		if key != want.key || !errors.Is(err, want.err) {
			t.Errorf("Key(%q) = %q, %v, want %q, %v", release, key, err, want.key, want.err)
		}
	}

	// A key written after the proxy started, and a rotated one.
	created := secret(namespace, "ttd-app-d", "key-d")
	if _, err := client.CoreV1().Secrets(namespace).Create(t.Context(), created, metav1.CreateOptions{}); err != nil {
		t.Fatalf("create: %v", err)
	}
	waitForKey(t, keys, "ttd-app-d", "key-d")
	rotated := secret(namespace, "ttd-app-a", "key-a-2")
	if _, err := client.CoreV1().Secrets(namespace).Update(t.Context(), rotated, metav1.UpdateOptions{}); err != nil {
		t.Fatalf("update: %v", err)
	}
	waitForKey(t, keys, "ttd-app-a", "key-a-2")
	if err := client.CoreV1().Secrets(namespace).Delete(t.Context(), "ttd-app-a", metav1.DeleteOptions{}); err != nil {
		t.Fatalf("delete: %v", err)
	}
	waitForKey(t, keys, "ttd-app-a", "")
}

func startKeys(t *testing.T, objects ...runtime.Object) (*Keys, *fake.Clientset) {
	t.Helper()
	client := fake.NewClientset(objects...)
	keys, err := New(client, namespace)
	if err != nil {
		t.Fatalf("New: %v", err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	t.Cleanup(cancel)
	go keys.Run(ctx)
	if !keys.WaitForSync(t.Context(), 5*time.Second) {
		t.Fatal("the Secrets did not sync")
	}
	return keys, client
}

func waitForKey(t *testing.T, keys *Keys, release, want string) {
	t.Helper()
	deadline := time.Now().Add(5 * time.Second)
	for {
		if key, err := keys.Key(app.MustParseRelease(release)); key == want && (err == nil) == (want != "") {
			return
		}
		if time.Now().After(deadline) {
			t.Fatalf("Key(%q) never became %q", release, want)
		}
		time.Sleep(10 * time.Millisecond)
	}
}

func secret(namespace, name, key string) *corev1.Secret {
	return &corev1.Secret{
		ObjectMeta: metav1.ObjectMeta{Name: name, Namespace: namespace},
		Data:       map[string][]byte{DataKey: []byte(key), "other": []byte("x")},
	}
}

func TestKeyBeforeTheSecretsAreListed(t *testing.T) {
	keys, err := New(fake.NewClientset(secret(namespace, "ttd-app-a", "key-a")), namespace)
	if err != nil {
		t.Fatalf("New: %v", err)
	}
	if key, err := keys.Key(app.MustParseRelease("ttd-app-a")); !errors.Is(err, ErrNotLoaded) {
		t.Errorf("Key before Run = %q, %v, want ErrNotLoaded", key, err)
	}
}
