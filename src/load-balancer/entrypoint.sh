#!/bin/sh
VARS='${DESIGNER_HOST} ${DASHBOARD_HOST} ${EDITOR_HOST} ${PREVIEW_HOST} ${ADMIN_HOST} ${INFO_HOST} ${RESOURCEADM_HOST} ${SETTINGS_HOST} ${REPOS_HOST} ${SERVER_NAME} ${PREVIEW_SERVER_NAME} ${PREVIEW_SERVICE_HOST} ${RESOLVER} ${DESIGNER_SERVER_PARAMETERS} ${LISTEN_DIRECTIVE} ${OTEL_ENDPOINT} ${OTEL_SERVICE_NAME} ${OTEL_TRACE}'

certificate_checksum() {
  cert_checksum="$(cksum "$SSL_CERTIFICATE_PATH")" || return 1
  key_checksum="$(cksum "$SSL_CERTIFICATE_KEY_PATH")" || return 1

  preview_checksum=""
  if [ -n "${PREVIEW_SSL_CERTIFICATE_PATH:-}" ]; then
    preview_checksum="$(cksum "$PREVIEW_SSL_CERTIFICATE_PATH" "$PREVIEW_SSL_CERTIFICATE_KEY_PATH")" || return 1
  fi

  printf '%s\n%s\n%s\n' "$cert_checksum" "$key_checksum" "$preview_checksum"
}

reload_nginx_on_certificate_change() {
  previous_checksum="$(certificate_checksum)" || {
    echo "Certificate reload watcher could not read the certificate files" >&2
    return 1
  }

  while sleep "$SSL_CERT_RELOAD_INTERVAL_SECONDS"; do
    current_checksum="$(certificate_checksum)" || {
      echo "Certificate reload watcher could not read the certificate files" >&2
      continue
    }

    [ "$current_checksum" = "$previous_checksum" ] && continue

    if nginx -t && nginx -s reload; then
      previous_checksum="$current_checksum"
      echo "Reloaded nginx after the TLS certificate changed"
    else
      echo "Nginx rejected the updated TLS certificate; keeping the current configuration" >&2
    fi
  done
}

# Use the container's first IPv4 nameserver in both Kubernetes and Compose.
# Resolving the DNS server by name can use up the startup delay before nginx looks up any backends.
RESOLVER="$(awk '$1 == "nameserver" && $2 ~ /^[0-9.]+$/ { print $2; exit }' /etc/resolv.conf)"
if [ -z "$RESOLVER" ]; then
  echo "No IPv4 nameserver found in /etc/resolv.conf" >&2
  exit 1
fi
export RESOLVER

# Preview's servers, only where the environment has a preview host name, since only there is its certificate.
if [ -n "${PREVIEW_SERVER_NAME:-}" ]; then
  for tpl in /etc/nginx/preview-servers/*.conf.template /etc/nginx/preview-servers-k8s/*.conf.template; do
    [ -f "$tpl" ] && cp "$tpl" /etc/nginx/extra-servers/
  done
fi

for tpl in /etc/nginx/*.template /etc/nginx/extra-*/*.conf.template; do
  [ -f "$tpl" ] && envsubst "$VARS" < "$tpl" > "${tpl%.template}"
done

if [ "${SSL_CERT_RELOAD_ENABLED:-false}" = "true" ]; then
  SSL_CERTIFICATE_PATH="${SSL_CERTIFICATE_PATH:-/etc/nginx/ssl/altinn_studio/star.altinn.studio.cert}"
  SSL_CERTIFICATE_KEY_PATH="${SSL_CERTIFICATE_KEY_PATH:-/etc/nginx/ssl/altinn_studio/star.altinn.studio.key}"
  SSL_CERT_RELOAD_INTERVAL_SECONDS="${SSL_CERT_RELOAD_INTERVAL_SECONDS:-60}"

  if [ -n "${PREVIEW_SERVER_NAME:-}" ]; then
    PREVIEW_SSL_CERTIFICATE_PATH="${PREVIEW_SSL_CERTIFICATE_PATH:-/etc/nginx/ssl/preview/preview.cert}"
    PREVIEW_SSL_CERTIFICATE_KEY_PATH="${PREVIEW_SSL_CERTIFICATE_KEY_PATH:-/etc/nginx/ssl/preview/preview.key}"
  fi

  export SSL_CERTIFICATE_PATH SSL_CERTIFICATE_KEY_PATH SSL_CERT_RELOAD_INTERVAL_SECONDS
  export PREVIEW_SSL_CERTIFICATE_PATH PREVIEW_SSL_CERTIFICATE_KEY_PATH
  reload_nginx_on_certificate_change &
fi

exec nginx -g 'daemon off;'
