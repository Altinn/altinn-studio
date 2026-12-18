# The last stage of a forms app's image: Microsoft's Chiseled ASP.NET Core image with ICU and tzdata.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra@sha256:62902a8f21a98ade71a906ba685357939da9c385528ca7b36a3708f04e676e7f

# This image's immutable tag, the tag apps name and when its source was committed. Every app image built on it
# inherits the labels. The names are in src/common/app-contract.
ARG BASE_IMAGE
ARG BASE_IMAGE_LINE
ARG BASE_IMAGE_REVISION
LABEL studio.altinn.forms-app.base-image=${BASE_IMAGE} \
      studio.altinn.forms-app.base-image.line=${BASE_IMAGE_LINE} \
      studio.altinn.forms-app.base-image.revision=${BASE_IMAGE_REVISION}
