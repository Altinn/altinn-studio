FROM docker.io/library/nginx:1.30.9@sha256:3365b0811db5367912f2591c660ec6b4ec3795f3a9e02f675104d1bd25bbb652

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl gnupg2 ca-certificates \
    && curl -fsSL https://nginx.org/keys/nginx_signing.key | gpg --dearmor -o /usr/share/keyrings/nginx-archive-keyring.gpg \
    && echo "deb [signed-by=/usr/share/keyrings/nginx-archive-keyring.gpg] http://nginx.org/packages/debian $(. /etc/os-release && echo $VERSION_CODENAME) nginx" > /etc/apt/sources.list.d/nginx.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends nginx-module-otel \
    && apt-get clean \
    && rm -rf /var/lib/apt/lists/*

COPY nginx.conf.template /etc/nginx/nginx.conf.template
COPY entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh && mkdir -p /etc/nginx/error-pages /etc/nginx/ssl /etc/nginx/logging

# K8s-specific configuration.
# For local development, clear these in compose.yaml entrypoint override (see compose.yaml).
COPY k8s/extra-upstreams.conf /etc/nginx/extra-upstreams/
COPY k8s/extra-locations.conf /etc/nginx/extra-locations/
COPY k8s/extra-servers.conf.template /etc/nginx/extra-servers/
COPY k8s/ssl/ /etc/nginx/ssl/
COPY k8s/logging/ /etc/nginx/logging/

# Preview's servers, which the entrypoint adds where PREVIEW_SERVER_NAME is set. The k8s ones are the clusters' own.
COPY preview/ /etc/nginx/preview-servers/
COPY k8s/preview/servers/ /etc/nginx/preview-servers-k8s/
COPY k8s/preview/ssl/ /etc/nginx/preview-ssl/

ENTRYPOINT ["/entrypoint.sh"]
