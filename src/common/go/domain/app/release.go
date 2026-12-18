package app

import (
	"errors"
	"fmt"
	"regexp"
	"strconv"
)

var (
	errInvalidReleaseRecord = errors.New("not the record of an accepted release")

	// The forms of the labels' values, as Designer writes them. The library's version is a semantic version as the .NET
	// model's SemanticVersion reads it, which allows a pre-release number with a leading zero.
	runtimeVersionFormat = regexp.MustCompile(`^[1-9][0-9]*$`)
	libraryVersionFormat = regexp.MustCompile(
		`^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)` +
			`(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?` +
			`(\+[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$`,
	)
)

// ReleaseRecord is the record of a release Designer accepted, from the labels the build wrote on its image. It
// is a ReleaseWithoutRuntimeVersion or a ReleaseOnRuntimeVersion, and only ReadReleaseRecord makes one.
type ReleaseRecord interface {
	// LibraryVersion returns the exact version of the forms app library, for a forms app that references one.
	LibraryVersion() (string, bool)
	releaseRecord()
}

// ReleaseWithoutRuntimeVersion is a release without a runtime version, which gets the setup v8 apps have and has no app
// spec.
type ReleaseWithoutRuntimeVersion interface {
	ReleaseRecord
	withoutRuntimeVersion()
}

// ReleaseOnRuntimeVersion is a release on a runtime version, with its app spec and the setup the runtime gives it.
type ReleaseOnRuntimeVersion interface {
	ReleaseRecord
	RuntimeVersion() RuntimeVersion
	Setup() RuntimeVersionSetup
	Spec() Spec
}

type releaseWithoutRuntimeVersion struct {
	libraryVersion string
}

type releaseOnRuntimeVersion struct {
	spec           Spec
	libraryVersion string
	setup          RuntimeVersionSetup
}

// ReadReleaseRecord reads the record of a release from its image's labels, by the contract's names for them. It refuses
// a record that Designer never writes: a spec without a runtime version or the other way around, a runtime version
// this contract does not know, a spec that sets another runtime version, or a label of the wrong form. A release on a
// runtime version gets it from the forms app library or from its spec, so it has the library's label or a spec that
// sets the runtime version, and never both or neither.
//
//nolint:ireturn // A ReleaseRecord is one of two kinds, which a caller tells apart with a type switch.
func ReadReleaseRecord(labels map[string]string, contract Contract) (ReleaseRecord, error) {
	library, ok := labels[contract.ImageLabels.FormsAppLibraryVersion]
	if ok && !libraryVersionFormat.MatchString(library) {
		return nil, labelError(contract.ImageLabels.FormsAppLibraryVersion, library)
	}

	value, hasVersion := labels[contract.ImageLabels.RuntimeVersion]
	specRecord, hasSpec := labels[contract.ImageLabels.AppSpec]
	if hasVersion != hasSpec {
		return nil, fmt.Errorf(
			"%w: it has one of the labels %s and %s without the other",
			errInvalidReleaseRecord,
			contract.ImageLabels.RuntimeVersion,
			contract.ImageLabels.AppSpec,
		)
	}
	if !hasVersion {
		return releaseWithoutRuntimeVersion{libraryVersion: library}, nil
	}

	if !runtimeVersionFormat.MatchString(value) {
		return nil, labelError(contract.ImageLabels.RuntimeVersion, value)
	}
	number, err := strconv.Atoi(value)
	if err != nil {
		return nil, labelError(contract.ImageLabels.RuntimeVersion, value)
	}
	setup, ok := contract.Find(RuntimeVersion(number))
	if !ok {
		return nil, fmt.Errorf(
			"%w: runtime version %d is one this build of the contract does not know", errInvalidReleaseRecord, number,
		)
	}
	spec, err := ReadRecord(specRecord)
	if err != nil {
		return nil, fmt.Errorf(
			"%w: label %s: %w",
			errInvalidReleaseRecord,
			contract.ImageLabels.AppSpec,
			err,
		)
	}
	declared, set := spec.RuntimeVersion()
	if set && declared != setup.Version {
		return nil, fmt.Errorf(
			"%w: the app spec sets runtime version %d, and the label %d", errInvalidReleaseRecord, declared, number,
		)
	}
	if set == (library != "") {
		return nil, fmt.Errorf(
			"%w: a release on a runtime version has the label %s or a spec that sets the runtime version, not both or "+
				"neither",
			errInvalidReleaseRecord,
			contract.ImageLabels.FormsAppLibraryVersion,
		)
	}

	return releaseOnRuntimeVersion{spec: spec, libraryVersion: library, setup: setup}, nil
}

func (r releaseWithoutRuntimeVersion) LibraryVersion() (string, bool) {
	return r.libraryVersion, r.libraryVersion != ""
}

func (releaseWithoutRuntimeVersion) releaseRecord() {}

func (releaseWithoutRuntimeVersion) withoutRuntimeVersion() {}

func (r releaseOnRuntimeVersion) LibraryVersion() (string, bool) {
	return r.libraryVersion, r.libraryVersion != ""
}

func (releaseOnRuntimeVersion) releaseRecord() {}

func (r releaseOnRuntimeVersion) RuntimeVersion() RuntimeVersion {
	return r.setup.Version
}

func (r releaseOnRuntimeVersion) Setup() RuntimeVersionSetup {
	return r.setup
}

func (r releaseOnRuntimeVersion) Spec() Spec {
	return r.spec
}

func labelError(name, value string) error {
	return fmt.Errorf("%w: label %s is %q", errInvalidReleaseRecord, name, value)
}
