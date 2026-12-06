// Package apprelease turns a deploy of an app with a runtime version into the app's HelmRelease, as the contract in
// src/common/app-contract says. The deploy pipeline runs it through cmd/apprelease. The runtime operator will run it
// when it takes over deploys, and reads the App spec it puts on the HelmRelease.
package apprelease

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"strconv"

	"altinn.studio/common/domain/app"
)

var errInvalidRelease = errors.New("invalid release")

// ImageRelease is what Designer recorded on the release's image.
type ImageRelease struct {
	// FormsAppLibraryVersion is the version of the forms app library that the app references, if any.
	FormsAppLibraryVersion string
	// AppSpec is the image's app spec label, compacted. It is set exactly when RuntimeVersion is.
	AppSpec json.RawMessage
	// RuntimeVersion is 0 for an image without the label, which gets the legacy setup.
	RuntimeVersion int
}

// FromImageLabels reads the release from an image's labels. It fails for a runtime version this build of the contract
// does not know, and for a runtime version without a valid app spec, rather than give the app a setup it was not built
// for.
func FromImageLabels(contract app.Contract, labels map[string]string) (ImageRelease, error) {
	release := ImageRelease{FormsAppLibraryVersion: labels[contract.ImageLabels.FormsAppLibraryVersion]}
	value := labels[contract.ImageLabels.RuntimeVersion]
	if value == "" {
		return release, nil
	}
	version, err := strconv.Atoi(value)
	if err != nil {
		return release, fmt.Errorf("%w: label %s is %q", errInvalidRelease, contract.ImageLabels.RuntimeVersion, value)
	}
	if _, ok := contract.RuntimeVersion(version); !ok {
		known := make([]int, 0, len(contract.RuntimeVersions))
		for _, runtimeVersion := range contract.RuntimeVersions {
			known = append(known, runtimeVersion.Version)
		}
		return release, fmt.Errorf(
			"%w: the image has runtime version %d, and this deploy knows only %v", errInvalidRelease, version, known,
		)
	}
	label, ok := labels[contract.ImageLabels.AppSpec]
	if !ok {
		return release, fmt.Errorf(
			"%w: the image has runtime version %d and no label %s",
			errInvalidRelease,
			version,
			contract.ImageLabels.AppSpec,
		)
	}
	spec, err := app.ParseAppSpec(label)
	if err != nil {
		return release, fmt.Errorf("%w: label %s: %w", errInvalidRelease, contract.ImageLabels.AppSpec, err)
	}
	if spec.Spec.RuntimeVersion != nil && *spec.Spec.RuntimeVersion != version {
		return release, fmt.Errorf(
			"%w: the app spec has runtime version %d, and the image %d",
			errInvalidRelease,
			*spec.Spec.RuntimeVersion,
			version,
		)
	}
	var compact bytes.Buffer
	if err := json.Compact(&compact, []byte(label)); err != nil {
		return release, fmt.Errorf("%w: label %s: %w", errInvalidRelease, contract.ImageLabels.AppSpec, err)
	}
	release.RuntimeVersion = version
	release.AppSpec = compact.Bytes()
	return release, nil
}
