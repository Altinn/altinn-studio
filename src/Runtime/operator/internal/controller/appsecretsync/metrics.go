package appsecretsync

import (
	"context"
	"fmt"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/metric"
	"k8s.io/apimachinery/pkg/types"

	"altinn.studio/operator/internal/telemetry"
)

// state is where an app's Secret stands after its last run.
type state string

const (
	// stateCurrent is a Secret written from the latest listing of the vault.
	stateCurrent state = "current"
	// stateIncomplete is a current Secret without a name the app lists, which the vault does not have.
	stateIncomplete state = "incomplete"
	// stateKept is a Secret the operator left as it was, because it could not write a new one.
	stateKept state = "kept"
	// stateWaiting is an app without a Secret, whose pods cannot start.
	stateWaiting state = "waiting"
	// stateNoVault is the file of a new app in a cluster without a vault credential, which has no secrets. It is not
	// recorded: the app is current once its Secret is written.
	stateNoVault state = "no-vault"
)

// The operator's dashboard queries these names.
const (
	// AppsMetric is the gauge of v9 apps by the state of their Secret.
	AppsMetric = "altinn.operator.appsecretsync.apps"
	// VaultAgeMetric is the gauge of the time since the operator last listed the vault.
	VaultAgeMetric = "altinn.operator.appsecretsync.vault.age"

	attrState = attribute.Key("altinn.operator.appsecretsync.state")
)

// setState records an app's state. An empty state forgets the app.
func (r *Reconciler) setState(name types.NamespacedName, value state) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if value == "" {
		delete(r.states, name)
		return
	}
	r.states[name] = value
}

func (r *Reconciler) registerMetrics() error {
	meter := r.runtime.Meter()
	if _, err := meter.Int64ObservableGauge(
		AppsMetric,
		metric.WithDescription("v9 apps by the state of their Secret of app secrets."),
		metric.WithInt64Callback(func(_ context.Context, observer metric.Int64Observer) error {
			if !telemetry.IsLeader() {
				return nil
			}
			counts := map[state]int64{stateCurrent: 0, stateIncomplete: 0, stateKept: 0, stateWaiting: 0}
			r.mu.Lock()
			for _, value := range r.states {
				counts[value]++
			}
			r.mu.Unlock()
			for value, count := range counts {
				observer.Observe(count, metric.WithAttributes(attrState.String(string(value))))
			}
			return nil
		}),
	); err != nil {
		return fmt.Errorf("register %s: %w", AppsMetric, err)
	}
	if _, err := meter.Float64ObservableGauge(
		VaultAgeMetric,
		metric.WithUnit("s"),
		metric.WithDescription("Time since the operator last listed the service owner's vault."),
		metric.WithFloat64Callback(func(_ context.Context, observer metric.Float64Observer) error {
			r.mu.Lock()
			listedAt := r.listedAt
			r.mu.Unlock()
			if !telemetry.IsLeader() || listedAt.IsZero() {
				return nil
			}
			observer.Observe(r.runtime.GetClock().Now().Sub(listedAt).Seconds())
			return nil
		}),
	); err != nil {
		return fmt.Errorf("register %s: %w", VaultAgeMetric, err)
	}
	return nil
}
