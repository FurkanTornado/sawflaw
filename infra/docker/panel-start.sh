#!/bin/sh
set -eu
: "${PANEL_PORT:?PANEL_PORT gerekli}" "${API_INTERNAL_URL:?API_INTERNAL_URL gerekli}"
envsubst '${PANEL_PORT} ${API_INTERNAL_URL}' < /etc/nginx/sawflaw.conf.template > /tmp/sawflaw.conf
exec nginx -c /tmp/sawflaw.conf -g 'daemon off;'
