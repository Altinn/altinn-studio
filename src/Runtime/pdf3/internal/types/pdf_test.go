package types

import (
	"errors"
	"testing"
)

func TestPdfRequest_Validate_Valid(t *testing.T) {
	tests := []struct {
		name string
		req  PdfRequest
	}{
		{
			name: "minimal valid request",
			req: PdfRequest{
				URL: "http://example.com",
			},
		},
		{
			name: "valid request with all fields",
			req: PdfRequest{
				URL: "http://example.com",
				Options: PdfOptions{
					Format:              "A4",
					HeaderTemplate:      "<div/>",
					FooterTemplate:      "<div/>",
					DisplayHeaderFooter: true,
					PrintBackground:     true,
					Margin: PdfMargin{
						Top:    "1in",
						Right:  "1in",
						Bottom: "1in",
						Left:   "1in",
					},
				},
				SetJavaScriptEnabled: true,
				WaitFor:              NewWaitForString("#ready"),
				Cookies: []Cookie{
					{
						Name:     "test",
						Value:    "value",
						Domain:   "example.com",
						SameSite: "Lax",
					},
				},
			},
		},
		{
			name: "valid format Letter",
			req: PdfRequest{
				URL: "http://example.com",
				Options: PdfOptions{
					Format: "Letter",
				},
			},
		},
		{
			name: "valid waitFor timeout",
			req: PdfRequest{
				URL:     "http://example.com",
				WaitFor: NewWaitForTimeout(5000),
			},
		},
		{
			name: "valid waitFor selector options",
			req: PdfRequest{
				URL: "http://example.com",
				WaitFor: NewWaitForOptions(WaitForOptions{
					Selector: "#element",
				}),
			},
		},
		{
			name: "cookie with Strict sameSite",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:     "cookie",
						Value:    "value",
						SameSite: "Strict",
					},
				},
			},
		},
		{
			name: "cookie without sameSite",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:  "cookie",
						Value: "value",
					},
				},
			},
		},
		{
			name: "sameSite None without secure on an https page",
			req: PdfRequest{
				URL: "https://example.com",
				Cookies: []Cookie{
					{Name: "test", Value: "value", SameSite: "None"},
				},
			},
		},
		{
			name: "sameSite None without secure and an https cookie url",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{Name: "test", Value: "value", SameSite: "None", Url: "https://example.com"},
				},
			},
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			err := tt.req.Validate()
			if err != nil {
				t.Errorf("Validate() should pass for valid request, got error: %v", err)
			}
		})
	}
}

func TestPdfRequest_Validate_Invalid(t *testing.T) {
	tests := []struct {
		name        string
		expectedErr string
		req         PdfRequest
	}{
		{
			name: "missing URL",
			req: PdfRequest{
				URL: "",
			},
			expectedErr: "url is required",
		},
		{
			name: "invalid format",
			req: PdfRequest{
				URL: "http://example.com",
				Options: PdfOptions{
					Format: "InvalidFormat",
				},
			},
			expectedErr: "invalid format: InvalidFormat (must be one of: [letter legal tabloid ledger a0 a1 a2 a3 a4 a5 a6])",
		},
		{
			name: "waitFor empty string",
			req: PdfRequest{
				URL:     "http://example.com",
				WaitFor: NewWaitForString(""),
			},
			expectedErr: "waitFor string must not be empty",
		},
		{
			name: "waitFor negative timeout",
			req: PdfRequest{
				URL:     "http://example.com",
				WaitFor: NewWaitForTimeout(-100),
			},
			expectedErr: "waitFor timeout must be >= 0",
		},
		{
			name: "waitFor options with empty selector",
			req: PdfRequest{
				URL: "http://example.com",
				WaitFor: NewWaitForOptions(WaitForOptions{
					Selector: "",
				}),
			},
			expectedErr: "waitFor selector must not be empty",
		},
		{
			name: "waitFor options with negative timeout",
			req: PdfRequest{
				URL: "http://example.com",
				WaitFor: func() *WaitFor {
					timeout := int32(-100)
					return NewWaitForOptions(WaitForOptions{
						Selector: "#element",
						Timeout:  &timeout,
					})
				}(),
			},
			expectedErr: "waitFor timeout must be >= 0",
		},
		{
			name: "cookie missing name",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:  "",
						Value: "value",
					},
				},
			},
			expectedErr: "cookie[0]: name is required",
		},
		{
			name: "cookie missing value",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:  "test",
						Value: "",
					},
				},
			},
			expectedErr: "cookie[0]: value is required",
		},
		{
			name: "cookie invalid sameSite",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:     "test",
						Value:    "value",
						SameSite: "Invalid",
					},
				},
			},
			expectedErr: "cookie[0]: sameSite must be 'Strict', 'Lax', or 'None', got 'Invalid'",
		},
		{
			name: "sameSite None without secure on an http page",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{Name: "test", Value: "value", SameSite: "None"},
				},
			},
			expectedErr: "cookie[0]: sameSite 'None' requires secure=true",
		},
		{
			name: "sameSite None with secure false on an https page",
			req: PdfRequest{
				URL: "https://example.com",
				Cookies: []Cookie{
					{Name: "test", Value: "value", SameSite: "None", Secure: new(false)},
				},
			},
			expectedErr: "cookie[0]: sameSite 'None' requires secure=true",
		},
		{
			name: "multiple cookies, second one invalid",
			req: PdfRequest{
				URL: "http://example.com",
				Cookies: []Cookie{
					{
						Name:  "valid",
						Value: "value",
					},
					{
						Name:  "",
						Value: "value",
					},
				},
			},
			expectedErr: "cookie[1]: name is required",
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			err := tt.req.Validate()
			if err == nil {
				t.Errorf("Validate() should fail for invalid request, but got no error")
				return
			}
			if err.Error() != tt.expectedErr {
				t.Errorf("Validate() error message = %q, want %q", err.Error(), tt.expectedErr)
			}
		})
	}
}

// TestCookie_SecureOn checks which cookies pdf3 sets as Secure, and that the scheme is read as
// Chrome reads it, also from a URL that net/url rejects.
func TestCookie_SecureOn(t *testing.T) {
	tests := []struct {
		name    string
		cookie  Cookie
		pageURL string
		want    bool
	}{
		{name: "https page", pageURL: "https://example.com/", want: true},
		{name: "http page", pageURL: "http://example.com/", want: false},
		{name: "uppercase scheme", pageURL: "HTTPS://example.com/", want: true},
		{name: "malformed escape in the fragment", pageURL: "https://example.com/#100%", want: true},
		{name: "space before and newline inside the scheme", pageURL: " ht\ntps://example.com/", want: true},
		{name: "https only inside the query", pageURL: "http://example.com/?next=https://example.com/", want: false},
		{
			name:    "secure false on an https page",
			cookie:  Cookie{Secure: new(false)},
			pageURL: "https://example.com/",
			want:    false,
		},
		{
			name:    "secure true on an http page",
			cookie:  Cookie{Secure: new(true)},
			pageURL: "http://example.com/",
			want:    true,
		},
		{
			name:    "https cookie url on an http page",
			cookie:  Cookie{Url: "https://example.com/"},
			pageURL: "http://example.com/",
			want:    true,
		},
		{
			name:    "http cookie url on an https page",
			cookie:  Cookie{Url: "http://example.com/"},
			pageURL: "https://example.com/",
			want:    false,
		},
	}

	for _, tt := range tests {
		t.Run(tt.name, func(t *testing.T) {
			if got := tt.cookie.SecureOn(tt.pageURL); got != tt.want {
				t.Errorf("SecureOn(%q) = %v, want %v", tt.pageURL, got, tt.want)
			}
		})
	}
}

func TestPdfRequest_Validate_AllFormats(t *testing.T) {
	for _, format := range ValidFormats {
		t.Run("format_"+format, func(t *testing.T) {
			req := PdfRequest{
				URL: "http://example.com",
				Options: PdfOptions{
					Format: format,
				},
			}
			err := req.Validate()
			if err != nil {
				t.Errorf("Validate() should pass for format %s, got error: %v", format, err)
			}
		})
	}
}

var errTestCause = errors.New("cause")

func TestPDFError_Error(t *testing.T) {
	cause := errTestCause
	tests := map[string]struct {
		err  *PDFError
		want string
	}{
		"type only":         {NewPDFError(ErrTimeout, "", nil), ErrTimeout.Error()},
		"with message":      {NewPDFError(ErrTimeout, "page load", nil), ErrTimeout.Error() + ": page load"},
		"with cause":        {NewPDFError(ErrTimeout, "", cause), ErrTimeout.Error() + ": cause"},
		"message and cause": {NewPDFError(ErrTimeout, "page load", cause), ErrTimeout.Error() + ": page load: cause"},
	}
	for name, tt := range tests {
		if got := tt.err.Error(); got != tt.want {
			t.Errorf("%s: Error() = %q, want %q", name, got, tt.want)
		}
	}
	if got := NewPDFError(ErrQueueFull, "", nil).ErrorType(); got != "queue_full" {
		t.Errorf("ErrorType() = %q, want queue_full", got)
	}
}
