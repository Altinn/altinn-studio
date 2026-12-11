# Building studio frontend
FROM node:lts-alpine@sha256:06d7adf3e0ef61a13f1d28682726366f97a15aa1888c934d3ecec86c33918b53 AS generate-studio-frontend
WORKDIR /build

COPY ./package.json yarn.lock ./
COPY ./.yarnrc.yml ./.yarnrc.yml
COPY ./.yarn/releases ./.yarn/releases
COPY ./.yarn/patches ./.yarn/patches

COPY src/App/frontend/package.json ./src/App/frontend/

COPY src/Designer/development/azure-devops-mock/package.json ./src/Designer/development/azure-devops-mock/
COPY src/Designer/frontend/package.json ./src/Designer/frontend/
COPY src/Designer/frontend/app-development/package.json ./src/Designer/frontend/app-development/
COPY src/Designer/frontend/app-preview/package.json ./src/Designer/frontend/app-preview/
COPY src/Designer/frontend/dashboard/package.json ./src/Designer/frontend/dashboard/
COPY src/Designer/frontend/admin/package.json ./src/Designer/frontend/admin/
COPY src/Designer/frontend/language/package.json ./src/Designer/frontend/language/
COPY src/Designer/frontend/libs/designer-assistant/package.json ./src/Designer/frontend/libs/designer-assistant/
COPY src/Designer/frontend/libs/designer-browser-storage/package.json ./src/Designer/frontend/libs/designer-browser-storage/
COPY src/Designer/frontend/libs/designer-components/package.json ./src/Designer/frontend/libs/designer-components/
COPY src/Designer/frontend/libs/designer-content-library/package.json ./src/Designer/frontend/libs/designer-content-library/
COPY src/Designer/frontend/libs/designer-feature-flags/package.json ./src/Designer/frontend/libs/designer-feature-flags/
COPY src/Designer/frontend/libs/designer-feedback-form/package.json ./src/Designer/frontend/libs/designer-feedback-form/
COPY src/Designer/frontend/libs/designer-guard/package.json ./src/Designer/frontend/libs/designer-guard/
COPY src/Designer/frontend/libs/designer-hooks/package.json ./src/Designer/frontend/libs/designer-hooks/
COPY src/Designer/frontend/libs/designer-icons/package.json ./src/Designer/frontend/libs/designer-icons/
COPY src/Designer/frontend/libs/designer-pure-functions/package.json ./src/Designer/frontend/libs/designer-pure-functions/
COPY src/Designer/frontend/libs/designer-ui-test/package.json ./src/Designer/frontend/libs/designer-ui-test/
COPY src/Designer/frontend/packages/app-builder/package.json ./src/Designer/frontend/packages/app-builder/
COPY src/Designer/frontend/packages/policy-editor/package.json ./src/Designer/frontend/packages/policy-editor/
COPY src/Designer/frontend/packages/process-editor/package.json ./src/Designer/frontend/packages/process-editor/
COPY src/Designer/frontend/packages/process-editor-v8/package.json ./src/Designer/frontend/packages/process-editor-v8/
COPY src/Designer/frontend/packages/schema-editor/package.json ./src/Designer/frontend/packages/schema-editor/
COPY src/Designer/frontend/packages/schema-model/package.json ./src/Designer/frontend/packages/schema-model/
COPY src/Designer/frontend/packages/shared/package.json ./src/Designer/frontend/packages/shared/
COPY src/Designer/frontend/packages/text-editor/package.json ./src/Designer/frontend/packages/text-editor/
COPY src/Designer/frontend/packages/ux-editor-v4/package.json ./src/Designer/frontend/packages/ux-editor-v4/
COPY src/Designer/frontend/packages/ux-editor-v3/package.json ./src/Designer/frontend/packages/ux-editor-v3/
COPY src/Designer/frontend/resourceadm/package.json ./src/Designer/frontend/resourceadm/
COPY src/Designer/frontend/resourceadm/testing/playwright/package.json ./src/Designer/frontend/resourceadm/testing/playwright/
COPY src/Designer/frontend/studio-root/package.json ./src/Designer/frontend/studio-root/
COPY src/Designer/frontend/testing/playwright/package.json ./src/Designer/frontend/testing/playwright/
COPY src/Designer/frontend/settings/package.json ./src/Designer/frontend/settings/
COPY src/common/ts/package.json ./src/common/ts/
COPY src/common/ts/form-component/package.json ./src/common/ts/form-component/
COPY src/common/ts/form-engine/package.json ./src/common/ts/form-engine/
COPY src/common/ts/http-client/package.json ./src/common/ts/http-client/
COPY src/common/ts/language/package.json ./src/common/ts/language/
COPY src/common/ts/layout-contract/package.json ./src/common/ts/layout-contract/

ARG CYPRESS_INSTALL_BINARY=0
ARG PUPPETEER_SKIP_DOWNLOAD=true
ENV CYPRESS_INSTALL_BINARY=${CYPRESS_INSTALL_BINARY}
ENV PUPPETEER_SKIP_DOWNLOAD=${PUPPETEER_SKIP_DOWNLOAD}

# Agent Sandboxes mount their CA bundle here; this step's Node downloads trust it.
RUN if [ -r /run/agent/tls/ca-bundle.pem ]; then \
      export NODE_EXTRA_CA_CERTS=/run/agent/tls/ca-bundle.pem; \
    fi; \
    yarn --immutable

COPY . .
RUN cd src/Designer/frontend && yarn build

# Building the backend
# The same Ubuntu as the final image, so that what dotnet publish builds for the build machine, such as the native
# launcher, also runs there.
FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute@sha256:667f3cee6f24afb202d3e32c7941e3800bbac57dd70bb68f89e52a6245aff88f AS generate-studio-backend
ARG DESIGNER_VERSION=''
WORKDIR /build
COPY src/common/dotnet/Altinn.Studio.Common ./src/common/dotnet/Altinn.Studio.Common
COPY src/common/app-contract/app-contract.props src/common/app-contract/app-contract.json ./src/common/app-contract/
COPY src/common/app-contract/runtime-versions ./src/common/app-contract/runtime-versions
COPY src/common/dotnet/Altinn.Studio.Common.Telemetry ./src/common/dotnet/Altinn.Studio.Common.Telemetry
COPY src/cli/.editorconfig src/cli/Directory.Build.props src/cli/Directory.Packages.props ./src/cli/
COPY src/cli/common/dotnet/Directory.Build.props ./src/cli/common/dotnet/
COPY src/cli/common/dotnet/Altinn.Studio.AppDist ./src/cli/common/dotnet/Altinn.Studio.AppDist
COPY src/Designer/backend ./src/Designer/backend
RUN dotnet publish src/Designer/backend/src/Designer/Designer.csproj -c Release -o /app_output /p:CSharpier_Bypass=true \
  /p:RunAnalyzers=false \
  "/p:InformationalVersion=${DESIGNER_VERSION:-dev}"
RUN rm -f /app_output/Altinn.Studio.Designer.staticwebassets.runtime.json
# Create version file
WORKDIR /version
RUN echo "{\"version\": \"${DESIGNER_VERSION}\"}" > version.json

# Prepare app templates, one release tree per selectable template.
# The "<id>/src" shape mirrors src/App/template exactly, so a locally run Designer can point straight
# at the repository folder without a second path convention. rsync will not create intermediate
# directories, hence the mkdir.
FROM alpine@sha256:69447917796609cfd4bc55d0e4989e311549510ca3c5ee4eb768e25dce5f78bc AS app-template-release
RUN apk add --no-cache rsync
RUN mkdir -p /app-template-release/v8 /app-template-release/v9

COPY ./src/App/template/v8/src /app-template-dotnet-src/v8
WORKDIR /app-template-dotnet-src/v8
RUN rsync . -rv --exclude-from=.releaseignore --exclude-from=.gitignore /app-template-release/v8/src

COPY ./src/App/template/v9/src /app-template-dotnet-src/v9
WORKDIR /app-template-dotnet-src/v9
RUN rsync . -rv --exclude-from=.releaseignore --exclude-from=.gitignore /app-template-release/v9/src

# git, which the repository cleanup runs git gc with. The chiseled image has no package manager, so chisel adds git's
# slice to a copy of its file system, as https://github.com/dotnet/dotnet-docker/blob/main/documentation/ubuntu-chiseled.md
# says, and only the files that differ from the image go on to the final stage.
FROM mcr.microsoft.com/dotnet/sdk:10.0-resolute@sha256:667f3cee6f24afb202d3e32c7941e3800bbac57dd70bb68f89e52a6245aff88f AS chiseled-git
ARG TARGETARCH
ARG CHISEL_VERSION=v1.5.1
ARG CHISEL_WRAPPER_VERSION=v1.2.1
RUN apt-get update \
  && apt-get install -y --no-install-recommends file rsync \
  && rm -rf /var/lib/apt/lists/*
RUN chisel_url=https://github.com/canonical/chisel/releases/download/${CHISEL_VERSION}/chisel_${CHISEL_VERSION}_linux_${TARGETARCH}.tar.gz \
  && curl -fSLO "${chisel_url}" \
  && curl -fSL "${chisel_url}.sha384" | sha384sum -c - \
  && tar -xzf "chisel_${CHISEL_VERSION}_linux_${TARGETARCH}.tar.gz" -C /usr/bin/ chisel \
  && curl -fSL --output /usr/bin/chisel-wrapper "https://raw.githubusercontent.com/canonical/rocks-toolbox/${CHISEL_WRAPPER_VERSION}/chisel-wrapper" \
  && chmod 755 /usr/bin/chisel-wrapper
COPY --from=mcr.microsoft.com/dotnet/aspnet:10.0-resolute-chiseled-extra@sha256:88c80a373b34893952cf9c01f5fe8e4271695842b8d5cc8f7eb85294f59b21ed / /base/
RUN cp -a /base /rootfs \
  && chisel-wrapper --generate-dpkg-status /rootfs/var/lib/dpkg/status -- \
    --release ubuntu-26.04 --root /rootfs/ \
    git_bins \
  && rsync -a --checksum --prune-empty-dirs --compare-dest=/base/ /rootfs/ /git/

# Building the final image. The chiseled image has no shell or package manager, so this stage only copies files.
# Its -extra variant adds ICU and time zones, which Designer needs.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-resolute-chiseled-extra@sha256:88c80a373b34893952cf9c01f5fe8e4271695842b8d5cc8f7eb85294f59b21ed AS final
COPY --from=chiseled-git /git /
WORKDIR /app
# Designer's database connections never use Kerberos. Without this, Npgsql looks for the Kerberos library, which the
# image does not have, and the runtime prints an error at startup. A connection string can still set the mode.
ENV PGGSSENCMODE=disable

COPY --from=generate-studio-backend /app_output .

COPY --from=generate-studio-frontend /build/src/Designer/frontend/app-development/dist ./wwwroot/editor/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/admin/dist ./wwwroot/admin/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/dashboard/dist ./wwwroot/dashboard/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/studio-root/dist ./wwwroot/info/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/app-preview/dist ./wwwroot/preview/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/resourceadm/dist ./wwwroot/resourceadm/
COPY --from=generate-studio-frontend /build/src/Designer/frontend/settings/dist ./wwwroot/settings/

COPY --from=generate-studio-backend /version/version.json ./wwwroot/designer/version.json

## Copying app templates. GeneralSettings decides which one new applications default to.
COPY --from=app-template-release /app-template-release ./Templates/AspNet

USER $APP_UID
ENTRYPOINT ["dotnet", "Altinn.Studio.Designer.dll"]
