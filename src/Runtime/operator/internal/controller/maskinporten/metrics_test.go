package maskinporten

import (
	"encoding/json"
	"testing"
	"time"

	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/maskinporten"
	"altinn.studio/operator/internal/testutils"
)

func TestClientReadiness(t *testing.T) {
	t.Parallel()

	for _, tc := range []struct {
		name       string
		want       string
		conditions []metav1.Condition
	}{
		{name: "no condition yet", want: "unknown"},
		{
			name:       "ready",
			want:       "ready",
			conditions: []metav1.Condition{{Type: maskinporten.ConditionTypeReady, Status: metav1.ConditionTrue}},
		},
		{
			name:       "failed",
			want:       "not_ready",
			conditions: []metav1.Condition{{Type: maskinporten.ConditionTypeReady, Status: metav1.ConditionFalse}},
		},
		{
			name:       "unknown status",
			want:       "unknown",
			conditions: []metav1.Condition{{Type: maskinporten.ConditionTypeReady, Status: metav1.ConditionUnknown}},
		},
		{
			name:       "other conditions only",
			want:       "unknown",
			conditions: []metav1.Condition{{Type: maskinporten.ConditionTypeSecretSynced, Status: metav1.ConditionTrue}},
		},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			client := &resourcesv1alpha1.MaskinportenClient{}
			client.Status.Conditions = tc.conditions
			if got := clientReadiness(client); got != tc.want {
				t.Errorf("clientReadiness() = %q, want %q", got, tc.want)
			}
		})
	}
}

func TestEarliestKeyExpiry(t *testing.T) {
	t.Parallel()

	at := func(day int) *metav1.Time {
		expiresAt := metav1.NewTime(time.Date(2024, 1, day, 0, 0, 0, 0, time.UTC))
		return &expiresAt
	}
	client := func(expiresAt *metav1.Time, deleting bool) resourcesv1alpha1.MaskinportenClient {
		c := resourcesv1alpha1.MaskinportenClient{}
		c.Status.ActiveKeyExpiresAt = expiresAt
		if deleting {
			now := metav1.Now()
			c.DeletionTimestamp = &now
		}
		return c
	}

	for _, tc := range []struct {
		want    *metav1.Time
		name    string
		clients []resourcesv1alpha1.MaskinportenClient
	}{
		{name: "no clients"},
		{name: "no keys yet", clients: []resourcesv1alpha1.MaskinportenClient{client(nil, false)}},
		{
			name:    "earliest of several",
			clients: []resourcesv1alpha1.MaskinportenClient{client(at(20), false), client(at(5), false), client(nil, false)},
			want:    at(5),
		},
		{
			name:    "a client being deleted doesn't count",
			clients: []resourcesv1alpha1.MaskinportenClient{client(at(20), false), client(at(5), true)},
			want:    at(20),
		},
	} {
		t.Run(tc.name, func(t *testing.T) {
			t.Parallel()

			got, ok := earliestKeyExpiry(tc.clients)
			if tc.want == nil {
				if ok {
					t.Errorf("earliestKeyExpiry() = %v, want none", got)
				}
				return
			}
			if !ok || !got.Equal(tc.want.Time) {
				t.Errorf("earliestKeyExpiry() = %v, %v, want %v", got, ok, tc.want.Time)
			}
		})
	}
}

func TestCredentialsExpiry(t *testing.T) {
	t.Parallel()

	clock := opclock.NewFakeClockAt(time.Date(2024, 1, 1, 0, 0, 0, 0, time.UTC))
	notAfter := time.Date(2025, 1, 1, 0, 0, 0, 0, time.UTC)
	jwks, err := crypto.NewDefaultService(clock, testutils.NewDeterministicRand()).
		CreateJwks(crypto.CertSubject{Organization: "Digdir", CommonName: "operator"}, notAfter)
	if err != nil {
		t.Fatal(err)
	}
	withCertificate, err := json.Marshal(jwks.Keys[0])
	if err != nil {
		t.Fatal(err)
	}
	withoutCertificate, err := json.Marshal(jwks.Keys[0].Public())
	if err != nil {
		t.Fatal(err)
	}
	var withoutExp map[string]any
	if err = json.Unmarshal(withoutCertificate, &withoutExp); err != nil {
		t.Fatal(err)
	}
	delete(withoutExp, "exp")
	withoutExpiry, err := json.Marshal(withoutExp)
	if err != nil {
		t.Fatal(err)
	}

	if got, ok, err := credentialsExpiry(string(withCertificate)); err != nil || !ok || !got.Equal(notAfter) {
		t.Errorf("with a certificate: credentialsExpiry() = %v, %v, %v, want %v", got, ok, err, notAfter)
	}
	if got, ok, err := credentialsExpiry(string(withoutExpiry)); err != nil || ok {
		t.Errorf("with no certificate or exp: credentialsExpiry() = %v, %v, %v, want none", got, ok, err)
	}
	if _, _, err := credentialsExpiry("not json"); err == nil {
		t.Error("invalid JSON: credentialsExpiry() returned no error")
	}
}
