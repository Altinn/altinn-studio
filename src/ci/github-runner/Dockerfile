FROM ghcr.io/actions/actions-runner:2.338.2@sha256:6d0b2d80d80f143f77dcb676e50920100bbb547e39e883454d57f45ab8c31300

ARG GO_VERSION=1.27.3
# renovate: datasource=github-releases depName=kubernetes/kubernetes
ARG KUBECTL_VERSION=1.35.9
# renovate: datasource=github-releases depName=kubernetes-sigs/kind
ARG KIND_VERSION=0.33.0
# renovate: datasource=github-releases depName=helm/helm
ARG HELM_VERSION=3.22.1
# Keep YQ_SHA256 in sync with YQ_VERSION.
ARG YQ_VERSION=4.54.1
ARG YQ_SHA256=8e34fc298390875de416e6a4afcb8cabeceb25d9aa8506c1a2f9353cf702ea5f
ARG NODE_CHANNEL=22
ARG YARN_CHANNEL=stable
ARG RUST_VERSION=1.99.1
ARG RUSTUP_VERSION=1.29.3
ARG DOTNET_CHANNEL=10.0
ARG DOTNET_11_VERSION=11.0.100
# Pin an exact Stable build so the browser changes only on purpose. It lacks the fix for the
# Cypress renderer stalls; see .github/scripts/run-cypress-with-diagnostics.mjs.
# Before moving the pin, check that the Cypress version in src/App/frontend/package.json supports
# the new Chrome. A pull request's Cypress runs use the deployed image, so they cannot catch it.
ARG CHROME_FOR_TESTING_VERSION=158.0.8127.107
ARG DOTNET_INSTALL_SCRIPT_COMMIT=6f559c420847ded38591392dafe785ad511f39f5
ARG DOTNET_INSTALL_SCRIPT_SHA256=082f7685e156738a1b2e2ed8381a621870d4ce8e8c59278034556f05c186eb2e
# Kept in sync with src/App/frontend/package.json by deploy-github-runners.yaml;
# jobs fall back to `npx cypress install` when the versions drift.
ARG CYPRESS_VERSION=15.20.1
ARG CARGO_MACHETE_VERSION=0.9.2

USER root

COPY run.sh /usr/local/bin/altinn-github-runner

# Agent Sandboxes mount their CA bundle here; the Yarn and Cypress downloads in this step trust it.
RUN if [ -r /run/agent/tls/ca-bundle.pem ]; then \
      export NODE_EXTRA_CA_CERTS=/run/agent/tls/ca-bundle.pem; \
    fi; \
    apt-get update \
    && apt-get install -y --no-install-recommends \
      build-essential \
      ca-certificates \
      curl \
      docker.io \
      docker-compose-v2 \
      fonts-liberation \
      git \
      iproute2 \
      iptables \
      jq \
      libasound2t64 \
      libatk-bridge2.0-0 \
      libatk1.0-0 \
      libcap-ng-dev \
      libcairo2 \
      libcups2 \
      libdbus-1-3 \
      libexpat1 \
      libfontconfig1 \
      libgbm-dev \
      libgbm1 \
      libglib2.0-0 \
      libgtk-3-0 \
      libicu74 \
      libnotify-dev \
      libnspr4 \
      libnss3 \
      libpango-1.0-0 \
      libpangocairo-1.0-0 \
      libx11-6 \
      libx11-xcb1 \
      libxcb1 \
      libxcomposite1 \
      libxcursor1 \
      libxdamage1 \
      libxext6 \
      libxfixes3 \
      libxi6 \
      libxrandr2 \
      libxrender1 \
      libxss1 \
      libxtst6 \
      lsb-release \
      make \
      pkg-config \
      shellcheck \
      tar \
      unzip \
      util-linux \
      wget \
      xauth \
      xdg-utils \
      xz-utils \
      xvfb \
      zstd \
    && curl -fsSL "https://storage.googleapis.com/chrome-for-testing-public/${CHROME_FOR_TESTING_VERSION}/linux64/chrome-linux64.zip" \
      -o /tmp/chrome-for-testing.zip \
    && mkdir -p /opt/chrome-for-testing \
    && unzip -q /tmp/chrome-for-testing.zip -d /opt/chrome-for-testing \
    && rm -f /tmp/chrome-for-testing.zip \
    && test "$(/opt/chrome-for-testing/chrome-linux64/chrome --product-version)" = "${CHROME_FOR_TESTING_VERSION}" \
    && mkdir -p /opt/google/chrome \
    && ln -s /opt/chrome-for-testing/chrome-linux64/chrome /opt/google/chrome/chrome \
    && ln -s /opt/chrome-for-testing/chrome-linux64/chrome /usr/bin/google-chrome \
    && ln -s /opt/chrome-for-testing/chrome-linux64/chrome /usr/bin/chrome \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p \
      /home/runner/.cache/go-build \
      /home/runner/.npm \
      /home/runner/.cache/yarn \
      /home/runner/.cargo \
      /home/runner/.nuget/packages \
      /home/runner/.rustup \
      /home/runner/go/pkg/mod \
      /home/runner/_work/_temp \
      /usr/share/dotnet \
      /opt/corepack \
    && test -n "${GO_VERSION}" \
    && GO_SHA256="$(curl -fsSL "https://go.dev/dl/?mode=json&include=all" \
      | jq -r --arg version "go${GO_VERSION}" --arg filename "go${GO_VERSION}.linux-amd64.tar.gz" '.[] | select(.version == $version) | .files[] | select(.filename == $filename) | .sha256')" \
    && test -n "${GO_SHA256}" \
    && test "${GO_SHA256}" != "null" \
    && curl -fsSL "https://go.dev/dl/go${GO_VERSION}.linux-amd64.tar.gz" -o /tmp/go.tar.gz \
    && echo "${GO_SHA256}  /tmp/go.tar.gz" | sha256sum -c - \
    && mkdir -p "/opt/tools/go/${GO_VERSION}/x64" \
    && tar -xzf /tmp/go.tar.gz --strip-components=1 -C "/opt/tools/go/${GO_VERSION}/x64" \
    && rm -f /tmp/go.tar.gz \
    && touch "/opt/tools/go/${GO_VERSION}/x64.complete" \
    && ln -s "/opt/tools/go/${GO_VERSION}/x64" /opt/tools/go/current \
    && NODE_VERSION="$(curl -fsSL "https://nodejs.org/dist/index.json" \
      | jq -r --arg channel "v${NODE_CHANNEL}." '[.[] | select(.version | startswith($channel))][0].version | sub("^v"; "")')" \
    && test -n "${NODE_VERSION}" \
    && test "${NODE_VERSION}" != "null" \
    && curl -fsSL "https://nodejs.org/dist/v${NODE_VERSION}/SHASUMS256.txt" -o /tmp/node-shasums.txt \
    && NODE_SHA256="$(grep " node-v${NODE_VERSION}-linux-x64.tar.xz\$" /tmp/node-shasums.txt | awk '{ print $1 }')" \
    && test -n "${NODE_SHA256}" \
    && curl -fsSL "https://nodejs.org/dist/v${NODE_VERSION}/node-v${NODE_VERSION}-linux-x64.tar.xz" -o /tmp/node.tar.xz \
    && echo "${NODE_SHA256}  /tmp/node.tar.xz" | sha256sum -c - \
    && mkdir -p "/opt/tools/node/${NODE_VERSION}/x64" \
    && tar -xJf /tmp/node.tar.xz --strip-components=1 -C "/opt/tools/node/${NODE_VERSION}/x64" \
    && rm -f /tmp/node.tar.xz /tmp/node-shasums.txt \
    && touch "/opt/tools/node/${NODE_VERSION}/x64.complete" \
    && ln -s "/opt/tools/node/${NODE_VERSION}/x64" /opt/tools/node/current \
    && RUSTUP_INIT_URL="https://static.rust-lang.org/rustup/archive/${RUSTUP_VERSION}/x86_64-unknown-linux-gnu/rustup-init" \
    && curl -fsSL "${RUSTUP_INIT_URL}" -o /tmp/rustup-init \
    && RUSTUP_INIT_SHA256="$(curl -fsSL "${RUSTUP_INIT_URL}.sha256" | awk '{ print $1 }')" \
    && test -n "${RUSTUP_INIT_SHA256}" \
    && echo "${RUSTUP_INIT_SHA256}  /tmp/rustup-init" | sha256sum -c - \
    && chmod +x /tmp/rustup-init \
    && CARGO_HOME=/home/runner/.cargo RUSTUP_HOME=/home/runner/.rustup \
      /tmp/rustup-init -y --no-modify-path --profile minimal \
        --default-toolchain "${RUST_VERSION}" --component clippy,rustfmt \
    && rm -f /tmp/rustup-init \
    && curl -fsSL "https://raw.githubusercontent.com/dotnet/install-scripts/${DOTNET_INSTALL_SCRIPT_COMMIT}/src/dotnet-install.sh" -o /tmp/dotnet-install.sh \
    && echo "${DOTNET_INSTALL_SCRIPT_SHA256}  /tmp/dotnet-install.sh" | sha256sum -c - \
    && chmod +x /tmp/dotnet-install.sh \
    && /tmp/dotnet-install.sh --install-dir /usr/share/dotnet --channel "${DOTNET_CHANNEL}" --quality GA \
    && /tmp/dotnet-install.sh --install-dir /usr/share/dotnet --version "${DOTNET_11_VERSION}" \
    && rm -f /tmp/dotnet-install.sh \
    && PATH="/opt/tools/node/current/bin:${PATH}" COREPACK_HOME=/opt/corepack corepack enable \
    && PATH="/opt/tools/node/current/bin:${PATH}" COREPACK_HOME=/opt/corepack corepack prepare "yarn@${YARN_CHANNEL}" --activate \
    && PATH="/opt/tools/node/current/bin:${PATH}" npm_config_cache=/tmp/npm-cache \
      CYPRESS_CACHE_FOLDER=/home/runner/.cache/Cypress \
      npx --yes "cypress@${CYPRESS_VERSION}" install \
    && rm -rf /tmp/npm-cache \
    && CARGO_HOME=/home/runner/.cargo RUSTUP_HOME=/home/runner/.rustup \
      PATH="/home/runner/.cargo/bin:${PATH}" \
      cargo install cargo-machete --version "${CARGO_MACHETE_VERSION}" --locked \
    && rm -rf /home/runner/.cargo/registry /home/runner/.cargo/git \
    && git config --system checkout.workers 4 \
    && git config --system checkout.thresholdForParallelism 100 \
    && usermod -aG docker runner \
    && chown -R runner:runner /home/runner/.cache /home/runner/.cargo /home/runner/.npm /home/runner/.nuget /home/runner/.rustup /home/runner/go /home/runner/_work /opt/tools /opt/corepack /usr/share/dotnet

RUN KUBECTL_SHA256="$(curl -fsSL \
      "https://dl.k8s.io/release/v${KUBECTL_VERSION}/bin/linux/amd64/kubectl.sha256")" \
    && curl -fsSL \
      "https://dl.k8s.io/release/v${KUBECTL_VERSION}/bin/linux/amd64/kubectl" \
      -o /tmp/kubectl \
    && echo "${KUBECTL_SHA256}  /tmp/kubectl" | sha256sum -c - \
    && install -m 0755 /tmp/kubectl /usr/local/bin/kubectl \
    && KIND_SHA256="$(curl -fsSL \
      "https://github.com/kubernetes-sigs/kind/releases/download/v${KIND_VERSION}/kind-linux-amd64.sha256sum" \
      | awk '{ print $1 }')" \
    && curl -fsSL \
      "https://github.com/kubernetes-sigs/kind/releases/download/v${KIND_VERSION}/kind-linux-amd64" \
      -o /tmp/kind \
    && echo "${KIND_SHA256}  /tmp/kind" | sha256sum -c - \
    && install -m 0755 /tmp/kind /usr/local/bin/kind \
    && HELM_ARCHIVE="helm-v${HELM_VERSION}-linux-amd64.tar.gz" \
    && HELM_SHA256="$(curl -fsSL \
      "https://get.helm.sh/${HELM_ARCHIVE}.sha256sum" \
      | awk '{ print $1 }')" \
    && curl -fsSL "https://get.helm.sh/${HELM_ARCHIVE}" \
      -o /tmp/helm.tar.gz \
    && echo "${HELM_SHA256}  /tmp/helm.tar.gz" | sha256sum -c - \
    && tar -xzf /tmp/helm.tar.gz -C /tmp \
    && install -m 0755 /tmp/linux-amd64/helm /usr/local/bin/helm \
    && curl -fsSL \
      "https://github.com/mikefarah/yq/releases/download/v${YQ_VERSION}/yq_linux_amd64" \
      -o /tmp/yq \
    && echo "${YQ_SHA256}  /tmp/yq" | sha256sum -c - \
    && install -m 0755 /tmp/yq /usr/local/bin/yq \
    && rm -rf /tmp/kubectl /tmp/kind /tmp/helm.tar.gz /tmp/linux-amd64 /tmp/yq \
    && chmod 0755 /usr/local/bin/altinn-github-runner

ENV CGO_ENABLED=1
ENV CARGO_HOME=/home/runner/.cargo
ENV RUSTUP_HOME=/home/runner/.rustup
ENV DOTNET_ROOT=/usr/share/dotnet
ENV DOTNET_INSTALL_DIR=/usr/share/dotnet
ENV COREPACK_HOME=/opt/corepack
ENV RUNNER_TOOL_CACHE=/opt/tools
ENV CHROME_PATH=/opt/chrome-for-testing/chrome-linux64/chrome
ENV PUPPETEER_EXECUTABLE_PATH=/opt/chrome-for-testing/chrome-linux64/chrome
ENV CYPRESS_CACHE_FOLDER=/home/runner/.cache/Cypress
ENV TMPDIR=/tmp
ENV TMP=/tmp
ENV TEMP=/tmp
ENV PATH=/opt/tools/go/current/bin:/opt/tools/node/current/bin:/home/runner/.cargo/bin:/usr/share/dotnet:${PATH}

USER runner
WORKDIR /home/runner

ENTRYPOINT ["/usr/local/bin/altinn-github-runner"]
