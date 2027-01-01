package http

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"

	"altinn.studio/pdf3/internal/types"
)

// ReadPdfRequest reads a PDF request, and returns its body too, or what is wrong with it.
func ReadPdfRequest(w http.ResponseWriter, r *http.Request) (types.PdfRequest, []byte, *ProblemDetails) {
	body, problem := ReadBody(w, r)
	if problem != nil {
		return types.PdfRequest{}, nil, problem
	}
	var req types.PdfRequest
	if err := json.NewDecoder(bytes.NewReader(body)).Decode(&req); err != nil {
		return types.PdfRequest{}, nil, invalidJSON(err)
	}
	if req.Document == nil && len(body) > types.MaxPageRequestSize {
		return types.PdfRequest{}, nil, requestTooLarge(types.MaxPageRequestSize)
	}
	return req, body, nil
}

// ReadBody reads the body of a PDF request, or returns what is wrong with it.
func ReadBody(w http.ResponseWriter, r *http.Request) ([]byte, *ProblemDetails) {
	if r.ContentLength > types.MaxRequestSize {
		return nil, requestTooLarge(types.MaxRequestSize)
	}
	body, err := io.ReadAll(http.MaxBytesReader(w, r.Body, types.MaxRequestSize))
	if _, isTooLarge := errors.AsType[*http.MaxBytesError](err); isTooLarge {
		return nil, requestTooLarge(types.MaxRequestSize)
	}
	if err != nil {
		return nil, invalidJSON(err)
	}
	return body, nil
}

func invalidJSON(err error) *ProblemDetails {
	return &ProblemDetails{
		Type:                 "https://tools.ietf.org/html/rfc7231#section-6.5.1",
		Title:                "Bad Request",
		Status:               http.StatusBadRequest,
		Detail:               fmt.Sprintf("Invalid JSON payload: %v", err),
		TraceRejectionReason: "invalid_json",
	}
}

func requestTooLarge(maxSize int) *ProblemDetails {
	return &ProblemDetails{
		Type:                 "https://tools.ietf.org/html/rfc7231#section-6.5.11",
		Title:                "Request Entity Too Large",
		Status:               http.StatusRequestEntityTooLarge,
		Detail:               fmt.Sprintf("Request body too large (max %d bytes)", maxSize),
		TraceRejectionReason: "request_entity_too_large",
	}
}

// GenerationProblem says why no PDF was made, with the status that the worker answers with.
func GenerationProblem(status int, detail string) ProblemDetails {
	problem := ProblemDetails{Status: status, Detail: detail}
	switch {
	case status == http.StatusTooManyRequests:
		problem.Type = "https://tools.ietf.org/html/rfc6585#section-4"
		problem.Title = "Too Many Requests"
	case status == http.StatusUnprocessableEntity:
		problem.Type = "https://tools.ietf.org/html/rfc4918#section-11.2"
		problem.Title = "Unprocessable Entity"
	case status == http.StatusFailedDependency:
		problem.Type = "https://tools.ietf.org/html/rfc4918#section-11.4"
		problem.Title = "Failed Dependency"
	case status >= 400 && status < 500:
		problem.Type = "https://tools.ietf.org/html/rfc7231#section-6.5.1"
		problem.Title = "Bad Request"
	default:
		problem.Type = "https://tools.ietf.org/html/rfc7231#section-6.6.1"
		problem.Title = "Internal Server Error"
	}
	return problem
}
