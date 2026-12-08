package appsecretsync

import (
	"context"
	"fmt"

	"go.opentelemetry.io/otel/metric"

	"altinn.studio/operator/internal/telemetry"
)

// VaultAgeMetric is the gauge of the time since the operator last listed the service owner's vault successfully.
const VaultAgeMetric = "altinn.operator.appsecretsync.vault.age"

func (r *Reconciler) registerMetrics() error {
	if _, err := r.runtime.Meter().Float64ObservableGauge(
		VaultAgeMetric,
		metric.WithUnit("s"),
		metric.WithDescription("Time since the operator last listed the service owner's vault successfully."),
		metric.WithFloat64Callback(func(_ context.Context, observer metric.Float64Observer) error {
			state := r.refresher.latest.Load()
			if !telemetry.IsLeader() || state == nil || state.lastListed.IsZero() {
				return nil
			}
			observer.Observe(r.runtime.GetClock().Now().Sub(state.lastListed).Seconds())
			return nil
		}),
	); err != nil {
		return fmt.Errorf("register %s: %w", VaultAgeMetric, err)
	}
	return nil
}
