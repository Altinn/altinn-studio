package appsecretsync

import (
	"context"
	"fmt"
	"sync/atomic"
	"time"

	"go.opentelemetry.io/otel/attribute"
	"go.opentelemetry.io/otel/metric"
	"k8s.io/apimachinery/pkg/types"

	"altinn.studio/operator/internal/telemetry"
)

// state is where an app's Secret stands after its last run.
type state string

const (
	// stateCurrent is a Secret written from the latest listing of the vault, or the empty file of a new app in a
	// cluster without a vault credential.
	stateCurrent state = "current"
	// stateIncomplete is a current Secret without a name the app lists, which the vault does not have.
	stateIncomplete state = "incomplete"
	// stateKept is a Secret the operator left as it was, because it could not write a new one.
	stateKept state = "kept"
	// stateWaiting is an app without a Secret, whose pods cannot start.
	stateWaiting state = "waiting"
)

// The operator's dashboard queries these names.
const (
	// AppsMetric is the gauge of v9 apps by the state of their Secret.
	AppsMetric = "altinn.operator.appsecretsync.apps"
	// VaultAgeMetric is the gauge of the time since the operator last listed the vault successfully.
	VaultAgeMetric = "altinn.operator.appsecretsync.vault.age"

	attrState = attribute.Key("altinn.operator.appsecretsync.state")
)

// appStates is each v9 app's state, and the number of apps in each state, which the metric reads.
type appStates struct {
	states map[types.NamespacedName]state
	// counts has a counter for every state. Its keys never change, so the metric reads it without a lock.
	counts map[state]*atomic.Int64
}

func newAppStates() *appStates {
	counts := map[state]*atomic.Int64{}
	for _, value := range []state{stateCurrent, stateIncomplete, stateKept, stateWaiting} {
		counts[value] = &atomic.Int64{}
	}
	return &appStates{states: map[types.NamespacedName]state{}, counts: counts}
}

// set records an app's state.
func (a *appStates) set(name types.NamespacedName, value state) {
	a.forget(name)
	a.states[name] = value
	a.counts[value].Add(1)
}

// forget stops counting an app.
func (a *appStates) forget(name types.NamespacedName) {
	if previous, ok := a.states[name]; ok {
		a.counts[previous].Add(-1)
		delete(a.states, name)
	}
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
			for value, count := range r.apps.counts {
				observer.Observe(count.Load(), metric.WithAttributes(attrState.String(string(value))))
			}
			return nil
		}),
	); err != nil {
		return fmt.Errorf("register %s: %w", AppsMetric, err)
	}
	if _, err := meter.Float64ObservableGauge(
		VaultAgeMetric,
		metric.WithUnit("s"),
		metric.WithDescription("Time since the operator last listed the service owner's vault successfully."),
		metric.WithFloat64Callback(func(_ context.Context, observer metric.Float64Observer) error {
			listedAt := r.vault.lastListed.Load()
			if !telemetry.IsLeader() || listedAt == 0 {
				return nil
			}
			observer.Observe(r.runtime.GetClock().Now().Sub(time.Unix(0, listedAt)).Seconds())
			return nil
		}),
	); err != nil {
		return fmt.Errorf("register %s: %w", VaultAgeMetric, err)
	}
	return nil
}
