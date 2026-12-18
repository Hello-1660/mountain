#!/usr/bin/env bash
# Renew the Mountain certificate with TLS-ALPN-01.
# Port 80 for this hostname is currently intercepted by a Tencent web-block page,
# so HTTP-01 cannot validate; TLS-ALPN-01 reaches the origin on 443.
set -euo pipefail
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin

CERT=/etc/lego/certificates/mountain.dxinfeng.top.crt
LOG=/var/log/mountain-cert-renew.log
DOMAIN=mountain.dxinfeng.top
ACCOUNT_EMAIL=admin@dxinfeng.top

log() { printf '%s %s\n' "$(date -Is)" "$*"; }
exec >>"$LOG" 2>&1

if [ "${MOUNTAIN_FORCE_RENEW:-0}" != "1" ] && [ -s "$CERT" ] \
   && openssl x509 -checkend 2592000 -noout -in "$CERT" >/dev/null 2>&1; then
  log "certificate is valid for more than 30 days; no renewal needed"
  exit 0
fi

log "renewing certificate via TLS-ALPN-01"
nginx_was_active=0
if systemctl is-active --quiet nginx; then
  nginx_was_active=1
  systemctl stop nginx
fi

restore_nginx() {
  rc=$?
  if [ "$nginx_was_active" -eq 1 ]; then
    systemctl start nginx
  fi
  exit "$rc"
}
trap restore_nginx EXIT

lego --accept-tos --email "$ACCOUNT_EMAIL" --domains "$DOMAIN" --tls --path /etc/lego \
  renew --days "${MOUNTAIN_RENEW_DAYS:-30}" --no-random-sleep
log "certificate renewed; nginx restored"
