// Package serviceowner determines the service owner a PDF request is for.
//
// In a service owner's own cluster, PDF3_SERVICEOWNER names it. A pdf3 shared by all service
// owners has no such setting: the relay in each service owner's cluster sends its own
// PDF3_SERVICEOWNER in Header, and the proxy passes the header on to the worker.
package serviceowner

import (
	"context"

	sharedserviceowner "altinn.studio/common/domain/serviceowner"
)

// Header carries the service owner from the relay to a shared pdf3.
const Header = "X-Altinn-Service-Owner"

// FromHeader returns the service owner in a request's Header value, or the zero Code if it isn't a valid one.
func FromHeader(value string) sharedserviceowner.Code {
	code, err := sharedserviceowner.Parse(value)
	if err != nil {
		return sharedserviceowner.Code{}
	}
	return code
}

// Resolve returns the service owner of a request: configured, the PDF3_SERVICEOWNER of the
// cluster pdf3 runs in, if it is set, and otherwise the one in the request's Header value.
// It returns the zero Code when neither is known.
func Resolve(configured sharedserviceowner.Code, header string) sharedserviceowner.Code {
	if !configured.IsZero() {
		return configured
	}
	return FromHeader(header)
}

type contextKey struct{}

// WithContext returns ctx carrying the request's service owner.
func WithContext(ctx context.Context, serviceOwner sharedserviceowner.Code) context.Context {
	return context.WithValue(ctx, contextKey{}, serviceOwner)
}

// FromContext returns the service owner WithContext put on ctx, or the zero Code.
func FromContext(ctx context.Context) sharedserviceowner.Code {
	if serviceOwner, ok := ctx.Value(contextKey{}).(sharedserviceowner.Code); ok {
		return serviceOwner
	}
	return sharedserviceowner.Code{}
}
