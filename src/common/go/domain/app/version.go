package app

import (
	"strconv"
	"strings"
)

// libraryVersion is a version of the forms app library, as the contract and the record write it: a semantic version.
type libraryVersion struct {
	preRelease []string
	numbers    [3]int64
}

// parseLibraryVersion reads a semantic version, and says whether it is one.
func parseLibraryVersion(text string) (libraryVersion, bool) {
	if !libraryVersionFormat.MatchString(text) {
		return libraryVersion{}, false
	}
	withoutBuild, _, _ := strings.Cut(text, "+")
	core, preRelease, hasPreRelease := strings.Cut(withoutBuild, "-")
	var version libraryVersion
	for i, part := range strings.Split(core, ".") {
		number, err := strconv.ParseInt(part, 10, 64)
		if err != nil {
			return libraryVersion{}, false
		}
		version.numbers[i] = number
	}
	if hasPreRelease {
		version.preRelease = strings.Split(preRelease, ".")
	}
	return version, true
}

// compare orders two versions as NuGet does, since NuGet decides which version an app gets: by the numbers, then a
// pre-release before its release, then the pre-release identifiers one by one. An identifier is a number when a
// 32-bit int holds it, and a number comes before a text. Texts are compared without regard to case. The build does
// not count.
func (v libraryVersion) compare(other libraryVersion) int {
	for i := range v.numbers {
		if v.numbers[i] != other.numbers[i] {
			return sign(v.numbers[i] - other.numbers[i])
		}
	}
	if (len(v.preRelease) == 0) != (len(other.preRelease) == 0) {
		if len(v.preRelease) == 0 {
			return 1
		}
		return -1
	}
	for i := 0; i < len(v.preRelease) && i < len(other.preRelease); i++ {
		if c := compareIdentifiers(v.preRelease[i], other.preRelease[i]); c != 0 {
			return c
		}
	}
	return sign(int64(len(v.preRelease) - len(other.preRelease)))
}

func compareIdentifiers(left, right string) int {
	l, leftErr := strconv.ParseInt(left, 10, 32)
	r, rightErr := strconv.ParseInt(right, 10, 32)
	switch {
	case leftErr == nil && rightErr == nil:
		return sign(l - r)
	case leftErr == nil:
		return -1
	case rightErr == nil:
		return 1
	default:
		return strings.Compare(strings.ToLower(left), strings.ToLower(right))
	}
}

func sign(n int64) int {
	switch {
	case n < 0:
		return -1
	case n > 0:
		return 1
	default:
		return 0
	}
}
