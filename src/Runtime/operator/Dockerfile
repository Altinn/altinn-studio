# The sources and modules that the manager and the renderer are built from
FROM --platform=$BUILDPLATFORM golang:1.27.3-trixie@sha256:fbb7ae40b62ff8afe31662df570d39b4f5052ac32b90dae8e60d7657a20a74f4 AS source

# The build context is src/: the operator builds against the shared Go modules in common/go and
# common/app-contract, which its go.mod replaces with those directories. <Dockerfile>.dockerignore
# keeps the context to the three modules.
WORKDIR /src/Runtime/operator
# Copy the Go Modules manifests
COPY common/go/go.mod common/go/go.sum /src/common/go/
COPY common/app-contract/go.mod /src/common/app-contract/
COPY Runtime/operator/go.mod Runtime/operator/go.sum ./

# cache deps before building and copying source so that we don't need to re-download as much
# and so that source changes don't invalidate our downloaded layer
RUN go mod download

# Copy the go source
COPY common/go/ /src/common/go/
COPY common/app-contract/ /src/common/app-contract/
COPY Runtime/operator/ ./

# The renderer that deploy-app.yaml runs for a release with a runtime version. It embeds the app contract.
FROM source AS apprelease-builder
ARG TARGETOS
ARG TARGETARCH
RUN CGO_ENABLED=0 GOOS=${TARGETOS:-linux} GOARCH=${TARGETARCH} go build -o /workspace/apprelease ./cmd/apprelease

FROM gcr.io/distroless/static:nonroot@sha256:d62067879de890a1def9da0e7766b7d20810a5e5555cef8506b752437d7a3e88 AS apprelease
COPY --from=apprelease-builder /workspace/apprelease /apprelease
USER 65532:65532
ENTRYPOINT ["/apprelease"]

# Build the manager binary
FROM source AS builder
ARG TARGETOS
ARG TARGETARCH

# The commit the image is built from, reported as service.version. "dev" in local builds.
ARG SERVICE_VERSION=dev

# Build
# the GOARCH has not a default value to allow the binary be built according to the host where the command
# was called. For example, if we call make docker-build in a local env which has the Apple Silicon M1 SO
# the docker BUILDPLATFORM arg will be linux/arm64 when for Apple x86 it will be linux/amd64. Therefore,
# by leaving it empty we can ensure that the container and binary shipped on it will have the same platform.
RUN CGO_ENABLED=0 GOOS=${TARGETOS:-linux} GOARCH=${TARGETARCH} go build \
    -ldflags "-X altinn.studio/operator/internal/telemetry.serviceVersion=${SERVICE_VERSION}" \
    -o /workspace/manager cmd/main.go

# Use distroless as minimal base image to package the manager binary
# Refer to https://github.com/GoogleContainerTools/distroless for more details
FROM gcr.io/distroless/static:nonroot@sha256:d62067879de890a1def9da0e7766b7d20810a5e5555cef8506b752437d7a3e88
WORKDIR /
COPY --from=builder /workspace/manager .
USER 65532:65532

ENTRYPOINT ["/manager"]
