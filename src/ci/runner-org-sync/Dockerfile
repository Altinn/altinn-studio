# syntax=docker/dockerfile:1.29@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# --- build ------------------------------------------------------------------
FROM golang:1.27.3-alpine@sha256:b8c9b82affbbb82a020bbcf998dad2ba9516944ac7e883524642a481a9505e9c AS build

# The build context is src/: runner-org-sync builds against the shared Go module in common/go,
# which its go.mod replaces with that directory. Dockerfile.dockerignore keeps the context to the
# two modules.
WORKDIR /src/ci/runner-org-sync

RUN apk add --no-cache ca-certificates

# Module cache: download deps first so source changes don't re-download.
COPY common/go/go.mod common/go/go.sum /src/common/go/
COPY ci/runner-org-sync/go.mod ci/runner-org-sync/go.sum ./
RUN --mount=type=cache,target=/go/pkg/mod \
    go mod download

COPY common/go/ /src/common/go/
COPY ci/runner-org-sync/ ./

# Static binary so we can run on distroless/static without a libc.
# -trimpath strips local paths from stack traces, -s -w trims symbol tables.
# SERVICE_VERSION is the commit the image is built from, reported as service.version. "dev" in
# local builds.
ARG SERVICE_VERSION=dev
RUN --mount=type=cache,target=/go/pkg/mod \
    --mount=type=cache,target=/root/.cache/go-build \
    CGO_ENABLED=0 GOOS=linux go build \
        -trimpath \
        -ldflags="-s -w -X altinn.studio/runner-org-sync/internal/telemetry.serviceVersion=${SERVICE_VERSION}" \
        -o /out/runner-org-sync \
        ./cmd/runner-org-sync

# --- runtime ----------------------------------------------------------------
# Scratch is enough for the static Go binary. Copy the CA bundle explicitly
# because the service talks to Azure KV, the CDN, Kubernetes, and OTLP over TLS.
FROM scratch

COPY --from=build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/
COPY --from=build /out/runner-org-sync /runner-org-sync

USER 65532:65532
ENTRYPOINT ["/runner-org-sync"]
