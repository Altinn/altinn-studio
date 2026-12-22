package telemetry

import sharedattr "altinn.studio/common/telemetry/attr"

// The attributes runner-org-sync puts on its spans, metrics and log records: the semantic
// conventions and shared names it uses, and its own under altinn.runner_org_sync. A concept has one
// name on every signal.
const (
	// ErrorType is the failed step, in snake_case, on spans, metrics and log records.
	ErrorType = "error.type"
	// ServiceOwner is the service owner a Secret or a failure is for.
	ServiceOwner = sharedattr.ServiceOwner
	// Error is the key for an error value on a log record. The OpenTelemetry log bridge moves an
	// error to the record's exception.message and exception.type, so it is never exported under
	// this key.
	Error = "error"
)

const prefix = "altinn.runner_org_sync."

const (
	// Outcome is how a run ended: success, partial or failure.
	Outcome = prefix + "outcome"
	// FilterReason is why a service owner was left out of the selection.
	FilterReason = prefix + "filter_reason"
	// Changed says whether an apply changed the object.
	Changed = prefix + "changed"
	// Secret is the name of the Kubernetes Secret a record is about.
	Secret = prefix + "secret"
	// PATScope names the Gitea token a record is about: admin or keda.
	PATScope = prefix + "pat.scope"
	// PATSource says where a token was read from.
	PATSource = prefix + "pat.source"

	// OrgsDiscovered and the names after it are the counts on a run's span. The same counts are
	// metrics.
	OrgsDiscovered    = prefix + "orgs.discovered"
	OrgsDesired       = prefix + "orgs.desired"
	SecretsCreated    = prefix + "secrets.created"
	SecretsDeleted    = prefix + "secrets.deleted"
	SecretsSkipped    = prefix + "secrets.skipped"
	OrgsFailed        = prefix + "orgs.failed"
	ConfigMapChanged  = prefix + "configmap.changed"
	KedaSecretChanged = prefix + "keda_secret.changed"
)
