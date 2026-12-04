// Package apprelease turns a deploy of an app with a runtime version into the app's HelmRelease, as the contract in
// src/common/app-contract says. The deploy pipeline runs it through cmd/apprelease. The runtime operator will run it
// when it takes over deploys, and reads the App spec it puts on the HelmRelease.
package apprelease

import (
	"errors"
	"fmt"
	"strconv"

	appcontract "altinn.studio/app-contract"
)

var errInvalidRuntimeVersion = errors.New("invalid runtime version")

// ImageVersions are what the build recorded on the app's image.
type ImageVersions struct {
	AltinnAppVersion string
	// RuntimeVersion is 0 for an image without the label, which gets the legacy setup.
	RuntimeVersion int
}

// FromImageLabels reads the runtime version and the Altinn.App version from an image's labels. It fails for a
// runtime version the runtime does not serve, rather than give the app a setup it was not built for.
func FromImageLabels(contract appcontract.Contract, labels map[string]string) (ImageVersions, error) {
	versions := ImageVersions{AltinnAppVersion: labels[contract.ImageLabels.AltinnAppVersion.Name]}
	value := labels[contract.ImageLabels.RuntimeVersion.Name]
	if value == "" {
		return versions, nil
	}
	version, err := strconv.Atoi(value)
	if err != nil {
		return versions, fmt.Errorf(
			"%w: label %s is %q", errInvalidRuntimeVersion, contract.ImageLabels.RuntimeVersion.Name, value,
		)
	}
	if _, ok := contract.RuntimeVersion(version); !ok {
		return versions, fmt.Errorf("%w: the runtime does not serve %d", errInvalidRuntimeVersion, version)
	}
	versions.RuntimeVersion = version
	return versions, nil
}
