// Package serviceowner holds what Go services know about service owners.
package serviceowner

const maxLength = 63

// Valid reports whether s can be a service owner's code, such as ttd: a lowercase DNS label, since a
// service owner's code names its runtime cluster's resources.
func Valid(s string) bool {
	if s == "" || len(s) > maxLength || s[0] == '-' || s[len(s)-1] == '-' {
		return false
	}
	for _, c := range s {
		if (c < 'a' || c > 'z') && (c < '0' || c > '9') && c != '-' {
			return false
		}
	}
	return true
}
