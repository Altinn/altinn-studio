package app

import (
	"errors"
	"fmt"
	"regexp"
)

var (
	errInvalidPackaging = errors.New("not the packaging of an image Studio built")

	// The forms of the base image's labels, as src/App/base-images writes them: the line is a folder there, and the
	// revision the UTC commit time. The reference is for people, so it only has to be one word.
	baseImageLineFormat     = regexp.MustCompile(`^[0-9]+-[0-9]+\.[0-9]+$`)
	baseImageRevisionFormat = regexp.MustCompile(`^[0-9]{14}$`)
	baseImageFormat         = regexp.MustCompile(`^\S+$`)
)

// defaultPackaging is the value of the packaging label on an image built with Studio's default Dockerfile. A later
// layout of the default gets another value.
const defaultPackaging = "default"

// DefaultPackaging says that Studio built a forms app's image with its default Dockerfile: the app's files in /App on a
// forms app base image, started as the default starts them. The build gives the label only then, and refuses an image
// whose own Dockerfile or base gives it.
type DefaultPackaging struct {
	// Base is the forms app base image the app's image was built on.
	Base BaseImage `json:"base"`
}

// BaseImage is a forms app base image, as its labels record it.
type BaseImage struct {
	// Reference is the image's immutable reference, for people.
	Reference string `json:"reference"`
	// Line is the tag apps name, such as 9-11.0.
	Line string `json:"line"`
	// Revision is when the image's source was committed, in UTC as YYYYMMDDHHMMSS. Within a line, a later revision is
	// a later image.
	Revision string `json:"revision"`
}

// ReadDefaultPackaging reads from an image's labels whether Studio built it with its default Dockerfile, and on which
// base image. It gives nil for an image without the packaging label. It refuses a packaging this build does not know,
// and default packaging without the base image's labels in their form, since the default builds on a base image that
// has them.
func ReadDefaultPackaging(labels map[string]string, contract Contract) (*DefaultPackaging, error) {
	names := contract.ImageLabels
	packaging, ok := labels[names.FormsAppPackaging]
	if !ok {
		return nil, nil //nolint:nilnil // An image built otherwise has no packaging to read.
	}
	if packaging != defaultPackaging {
		return nil, packagingError(names.FormsAppPackaging, packaging)
	}
	base := BaseImage{
		Reference: labels[names.FormsAppBaseImage],
		Line:      labels[names.FormsAppBaseImageLine],
		Revision:  labels[names.FormsAppBaseImageRevision],
	}
	for _, label := range []struct {
		format      *regexp.Regexp
		name, value string
	}{
		{baseImageFormat, names.FormsAppBaseImage, base.Reference},
		{baseImageLineFormat, names.FormsAppBaseImageLine, base.Line},
		{baseImageRevisionFormat, names.FormsAppBaseImageRevision, base.Revision},
	} {
		if !label.format.MatchString(label.value) {
			return nil, packagingError(label.name, label.value)
		}
	}
	return &DefaultPackaging{Base: base}, nil
}

func packagingError(name, value string) error {
	return fmt.Errorf("%w: label %s is %q", errInvalidPackaging, name, value)
}
