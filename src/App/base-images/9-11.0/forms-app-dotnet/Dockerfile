# The last stage of a forms app's image: Microsoft's Chiseled ASP.NET Core image with ICU and tzdata.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra@sha256:7155f29d8f7a7e45497d1b47ff8ea880919f1a8879d02368cd63bec71ef8d5f0

# Apps listen where their Kestrel configuration says. Without this, Kestrel warns on every start that the
# configuration replaces the upstream image's port.
ENV ASPNETCORE_HTTP_PORTS=

# This image's immutable tag, the tag apps name and when its source was committed. Every app image built on it
# inherits the labels. The names are in src/common/app-contract.
ARG BASE_IMAGE
ARG BASE_IMAGE_LINE
ARG BASE_IMAGE_REVISION
LABEL studio.altinn.forms-app.base-image=${BASE_IMAGE} \
      studio.altinn.forms-app.base-image.line=${BASE_IMAGE_LINE} \
      studio.altinn.forms-app.base-image.revision=${BASE_IMAGE_REVISION}
