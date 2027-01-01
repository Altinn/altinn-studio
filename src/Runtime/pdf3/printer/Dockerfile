# The printer and its fonts, without anything to run them on. Dockerfile.worker copies them from here.

FROM --platform=$BUILDPLATFORM rust:1.99.1-bookworm@sha256:e6f2cff35d0f309acf8433b4f05878ed77092602c5065cc81801177da0bb3a9c AS profile
ARG BUILDARCH
RUN apt-get update && \
    apt-get install -y --no-install-recommends unzip \
        $([ "$BUILDARCH" = amd64 ] && echo gcc-aarch64-linux-gnu libc6-dev-arm64-cross) && \
    rm -rf /var/lib/apt/lists/*
RUN rustup component add llvm-tools

WORKDIR /printer
COPY fetch-fonts.sh fonts.sha256 ./
RUN ./fetch-fonts.sh /fonts
COPY . ./
RUN ./train.sh /fonts /printer.profdata

# Compiled for the image's architecture on the build machine's, since that takes hours under emulation. The profile only
# fits the build machine's own architecture (see train.sh), which is the clusters' too. The other is for developers.
FROM --platform=$BUILDPLATFORM profile AS build
ARG BUILDARCH TARGETARCH
ENV CARGO_TARGET_AARCH64_UNKNOWN_LINUX_GNU_LINKER=aarch64-linux-gnu-gcc
RUN if [ "$TARGETARCH" = "$BUILDARCH" ]; then \
        RUSTFLAGS=-Cprofile-use=/printer.profdata cargo build --release --locked && \
        cp target/release/printer /printer.out; \
    else \
        case $TARGETARCH in amd64) arch=x86_64 ;; arm64) arch=aarch64 ;; esac && \
        target=$arch-unknown-linux-gnu && \
        rustup target add $target && \
        cargo build --release --locked --target $target && \
        cp target/$target/release/printer /printer.out; \
    fi

FROM scratch
COPY --from=profile /fonts/ /fonts/
COPY --from=build /printer.out /printer
