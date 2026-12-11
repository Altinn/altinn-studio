package maskinporten

import (
	"context"
	"encoding/json"
	"testing"
	"time"

	. "github.com/onsi/gomega"
	"go.opentelemetry.io/otel/metric"
	sdkmetric "go.opentelemetry.io/otel/sdk/metric"
	"go.opentelemetry.io/otel/sdk/metric/metricdata"
	metav1 "k8s.io/apimachinery/pkg/apis/meta/v1"

	resourcesv1alpha1 "altinn.studio/operator/api/v1alpha1"
	opclock "altinn.studio/operator/internal/clock"
	"altinn.studio/operator/internal/config"
	"altinn.studio/operator/internal/crypto"
	"altinn.studio/operator/internal/maskinporten"
	"altinn.studio/operator/internal/telemetry"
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

// metricsTestRuntime gives the gauges a meter to register with and the operator's configured JWK.
type metricsTestRuntime struct {
	*rotationRolloutTestRuntime

	meter metric.Meter
	cfg   *config.ConfigMonitor
}

func (r metricsTestRuntime) Meter() metric.Meter                     { return r.meter }
func (r metricsTestRuntime) GetConfigMonitor() *config.ConfigMonitor { return r.cfg }

// The expiry gauges that the alerts use are collected with their names, unit and values, and only from the leader.
// Not parallel: it makes this process the leader, which can't be undone.
func TestExpiryGaugesAreCollected(t *testing.T) {
	g := NewWithT(t)
	clock := opclock.NewFakeClockAt(time.Date(2024, 1, 1, 0, 0, 0, 0, time.UTC))
	credentialsNotAfter := time.Date(2025, 1, 1, 0, 0, 0, 0, time.UTC)
	jwks, err := crypto.NewDefaultService(clock, testutils.NewDeterministicRand()).
		CreateJwks(crypto.CertSubject{Organization: "Digdir", CommonName: "operator"}, credentialsNotAfter)
	g.Expect(err).NotTo(HaveOccurred())
	jwk, err := json.Marshal(jwks.Keys[0])
	g.Expect(err).NotTo(HaveOccurred())
	cfg := &config.Config{}
	cfg.MaskinportenApi.Jwk = string(jwk)

	earliest := time.Date(2024, 1, 20, 0, 0, 0, 0, time.UTC)
	withExpiry := func(name string, expiresAt time.Time) *resourcesv1alpha1.MaskinportenClient {
		c := &resourcesv1alpha1.MaskinportenClient{ObjectMeta: metav1.ObjectMeta{Name: name, Namespace: "default"}}
		at := metav1.NewTime(expiresAt)
		c.Status.ActiveKeyExpiresAt = &at
		return c
	}
	reconciler := newFakeReconcilerForRotationRollout(t,
		withExpiry("ttd-a", earliest.Add(48*time.Hour)),
		withExpiry("ttd-b", earliest),
	)
	reader := sdkmetric.NewManualReader()
	reconciler.runtime = metricsTestRuntime{
		rotationRolloutTestRuntime: &rotationRolloutTestRuntime{},
		meter:                      sdkmetric.NewMeterProvider(sdkmetric.WithReader(reader)).Meter("test"),
		cfg:                        config.NewConfigMonitorForTesting(cfg),
	}
	g.Expect(reconciler.registerEarliestKeyExpiryMetric()).To(Succeed())
	g.Expect(reconciler.registerCredentialsExpiryMetric()).To(Succeed())

	collect := func() map[string]metricdata.Metrics {
		var data metricdata.ResourceMetrics
		g.Expect(reader.Collect(context.Background(), &data)).To(Succeed())
		byName := map[string]metricdata.Metrics{}
		for _, scope := range data.ScopeMetrics {
			for _, m := range scope.Metrics {
				if gauge, ok := m.Data.(metricdata.Gauge[int64]); ok && len(gauge.DataPoints) > 0 {
					byName[m.Name] = m
				}
			}
		}
		return byName
	}

	g.Expect(telemetry.IsLeader()).To(BeFalse())
	g.Expect(collect()).To(BeEmpty(), "a process that isn't the leader reports nothing")

	elected := make(chan struct{})
	close(elected)
	g.Expect(telemetry.RegisterLeader(elected)).To(Succeed())
	g.Eventually(telemetry.IsLeader).Should(BeTrue())

	got := collect()
	for name, want := range map[string]time.Time{
		EarliestKeyExpiryMetric: earliest,
		CredentialsExpiryMetric: credentialsNotAfter,
	} {
		m, ok := got[name]
		g.Expect(ok).To(BeTrue(), "%s not collected", name)
		g.Expect(m.Unit).To(Equal("s"), name)
		gauge, ok := m.Data.(metricdata.Gauge[int64])
		g.Expect(ok).To(BeTrue(), "%s is not an integer gauge", name)
		g.Expect(gauge.DataPoints).To(HaveLen(1), name)
		g.Expect(gauge.DataPoints[0].Value).To(Equal(want.Unix()), name)
	}

	cfg.MaskinportenApi.Jwk = `{"kty":"oct","k":"c2VjcmV0"}`
	g.Expect(collect()).NotTo(HaveKey(CredentialsExpiryMetric), "a key without an expiry reports nothing")
}
