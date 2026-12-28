package maskinporten

import (
	"regexp"
	"strings"
	"time"

	"altinn.studio/operator/internal/crypto"
)

type ClientResponse struct {
	RefreshTokenUsage                 *RefreshTokenUsage       `json:"refresh_token_usage,omitempty"`
	Jwks                              *crypto.Jwks             `json:"jwks,omitempty"`
	ClientOrgno                       *string                  `json:"client_orgno,omitempty"`
	SupplierOrgno                     *string                  `json:"supplier_orgno,omitempty"`
	CodeChallengeMethod               *CodeChallengeMethod     `json:"code_challenge_method,omitempty"`
	Active                            *bool                    `json:"active,omitempty"`
	Created                           *time.Time               `json:"created,omitempty"`
	LastUpdated                       *time.Time               `json:"last_updated,omitempty"`
	ApplicationType                   *ApplicationType         `json:"application_type,omitempty"`
	IntegrationType                   *IntegrationType         `json:"integration_type,omitempty"`
	SsoDisabled                       *bool                    `json:"sso_disabled,omitempty"`
	FrontchannelLogoutUri             *string                  `json:"frontchannel_logout_uri,omitempty"`
	ClientName                        *string                  `json:"client_name,omitempty"`
	FrontchannelLogoutSessionRequired *bool                    `json:"frontchannel_logout_session_required,omitempty"`
	Description                       *string                  `json:"description,omitempty"`
	AccessTokenLifetime               *int64                   `json:"access_token_lifetime,omitempty"`
	AuthorizationLifetime             *int64                   `json:"authorization_lifetime,omitempty"`
	RefreshTokenLifetime              *int64                   `json:"refresh_token_lifetime,omitempty"`
	ClientSecret                      *string                  `json:"client_secret,omitempty"`
	TokenEndpointAuthMethod           *TokenEndpointAuthMethod `json:"token_endpoint_auth_method,omitempty"`
	JwksUri                           *string                  `json:"jwks_uri,omitempty"`
	LogoUri                           *string                  `json:"logo_uri,omitempty"`
	ClientId                          string                   `json:"client_id"`
	RedirectUris                      []string                 `json:"redirect_uris,omitempty"`
	OnBehalfOf                        []ClientOnBehalfOf       `json:"onbehalfof,omitempty"`
	PostLogoutRedirectUris            []string                 `json:"post_logout_redirect_uris,omitempty"`
	GrantTypes                        []GrantType              `json:"grant_types,omitempty"`
	Scopes                            []string                 `json:"scopes,omitempty"`
}

type ClientOnBehalfOf struct {
	OnBehalfOf       *string    `json:"onbehalfof,omitempty"`
	Name             *string    `json:"name,omitempty"`
	Orgno            *string    `json:"orgno,omitempty"`
	OrganizationName *string    `json:"organization_name,omitempty"`
	Description      *string    `json:"description,omitempty"`
	LogoUri          *string    `json:"logo_uri,omitempty"`
	Created          *time.Time `json:"created,omitempty"`
	LastUpdated      *time.Time `json:"last_updated,omitempty"`
}

type OidcJwksRequestResponse = crypto.Jwks

type ApiError struct {
	ErrorMessage    *string `json:"errorMessage,omitempty"`
	IsFieldError    *bool   `json:"isFieldError,omitempty"`
	ObjectName      *string `json:"objectName,omitempty"`
	FieldIdentifier *string `json:"fieldIdentifier,omitempty"`
}

type ApiErrorResponse struct {
	Status           *int32     `json:"status,omitempty"`
	Timestamp        *time.Time `json:"timestamp,omitempty"`
	CorrelationId    *string    `json:"correlation_id,omitempty"`
	Error            *string    `json:"error,omitempty"`
	ErrorDescription *string    `json:"error_description,omitempty"`
	Errors           []ApiError `json:"errors,omitempty"`
}

// apiErrorBody holds the fields of an error response that the operator reports. It leaves out the rest,
// so that a field it doesn't use, such as a timestamp in an unexpected format, can't fail the decoding.
// The self-service API and Maskinporten's token endpoint both answer in this shape.
type apiErrorBody struct {
	CorrelationId    *string    `json:"correlation_id,omitempty"`
	Error            *string    `json:"error,omitempty"`
	ErrorDescription *string    `json:"error_description,omitempty"`
	Errors           []ApiError `json:"errors,omitempty"`
}

// maxErrorDetailRunes bounds the API's explanation in an error. The error ends up in a status condition
// message, which the CRD limits to 32768 characters.
const maxErrorDetailRunes = 1000

// traceIdSuffix matches the "(trace_id: ...)" that Maskinporten's token endpoint appends to its
// error description.
var traceIdSuffix = regexp.MustCompile(`\s*\(trace_id:\s*([^)\s]+)\)\s*$`)

// describe returns what the API says went wrong, its field errors or else its error description, and the
// ID Digdir gave the call, which differs on every call.
func (r *apiErrorBody) describe() (detail string, callId string) {
	if r.CorrelationId != nil {
		callId = *r.CorrelationId
	}
	detail = describeFieldErrors(r.Errors)
	for _, text := range []*string{r.ErrorDescription, r.Error} {
		if detail != "" {
			break
		}
		if text == nil {
			continue
		}
		var traceId string
		detail, traceId = splitTraceId(*text)
		if callId == "" {
			callId = traceId
		}
	}
	if runes := []rune(detail); len(runes) > maxErrorDetailRunes {
		detail = string(runes[:maxErrorDetailRunes]) + "…"
	}
	return detail, callId
}

func describeFieldErrors(errs []ApiError) string {
	var parts []string
	for _, e := range errs {
		switch {
		case e.ErrorMessage == nil || *e.ErrorMessage == "":
		case e.FieldIdentifier != nil && *e.FieldIdentifier != "":
			parts = append(parts, *e.FieldIdentifier+": "+*e.ErrorMessage)
		default:
			parts = append(parts, *e.ErrorMessage)
		}
	}
	return strings.Join(parts, "; ")
}

// splitTraceId separates an error description from the trace ID the token endpoint appends to it.
func splitTraceId(text string) (description string, traceId string) {
	if m := traceIdSuffix.FindStringSubmatchIndex(text); m != nil {
		traceId = text[m[2]:m[3]]
		text = text[:m[0]]
	}
	// The self-service API prefixes its description with ", " when it joins field errors into it.
	return strings.Trim(text, " ,"), traceId
}
