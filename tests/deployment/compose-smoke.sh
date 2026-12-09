#!/usr/bin/env bash
set -euo pipefail

export SMS_GATEWAY_IMAGE="${1:?Podaj tag zbudowanego obrazu testowego}"
export SMS_GATEWAY_HOST_PORT=0
export SMS_GATEWAY_BIND=127.0.0.1
export SMS_GATEWAY_ENVIRONMENT=Development
export SMS_GATEWAY_AUTO_MIGRATE=false
export SMS_GATEWAY_HEALTH_INTERVAL=2s
export SMS_GATEWAY_RESTART=no
export SMS_GATEWAY_ALLOW_LIVE_PROVIDERS=false
export SMS_GATEWAY_SMSIK_CONTRACT_APPROVED=false
export Gateway__Bootstrap__UserName="fixture-admin"
export Gateway__Bootstrap__Password="Aa1!$(openssl rand -hex 20)"
project="smsgw-qa-$(openssl rand -hex 6)"

compose() { docker compose --env-file /dev/null -p "$project" "$@"; }
cleanup() { compose down --volumes > /dev/null; }
trap cleanup EXIT

compose config --quiet
compose run --rm --no-deps gateway --migrate-only
compose run --rm --no-deps -e Gateway__Bootstrap__UserName -e Gateway__Bootstrap__Password gateway --bootstrap-admin
compose up -d --no-build --wait --wait-timeout 30
test "$(compose exec -T gateway id -u | tr -d '\r')" != 0
address=$(compose port gateway 8080)
curl -fsS "http://$address/health/ready"
curl -fsS "http://$address/admin/login" > /dev/null
compose up -d --no-build --force-recreate --wait --wait-timeout 30
snapshot="fixture-$(openssl rand -hex 6).sqlite"
compose run --rm --no-deps gateway --backup "$snapshot"
compose stop gateway
export SMS_GATEWAY_DATABASE_FILE="restored-$snapshot"
compose run --rm --no-deps gateway --restore "$snapshot"
compose run --rm --no-deps gateway --migrate-only
compose up -d --no-build --wait --wait-timeout 30
address=$(compose port gateway 8080)
curl -fsS "http://$address/health/ready"
echo
echo "Compose QA passed: health, non-root, recreate, backup and restore."
