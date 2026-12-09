# The build stage of a forms app's image: Microsoft's .NET SDK image on the Ubuntu release of the last stage.
FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112

# Builds on our infrastructure send no usage data to Microsoft.
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1

# This image's immutable tag.
ARG BASE_IMAGE
LABEL studio.altinn.forms-app.base-image=${BASE_IMAGE}
