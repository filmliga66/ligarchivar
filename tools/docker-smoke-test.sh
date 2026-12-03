#!/bin/sh
set -eu

image=${1:?Supply the LigArchivar image tag}
volume=$(docker volume create)
container=''
base_url=http://localhost:8080
cookies=/tmp/ligarchivar-smoke-cookies
event='Digitalfoto/2018/A-Albverein/A_2018-05-01_Maiwanderung'

cleanup() {
  if [ -n "$container" ]; then
    docker rm -f "$container" >/dev/null
  fi
  docker volume rm "$volume" >/dev/null
}
trap cleanup EXIT

start() {
  container=$(docker run --detach --mount "type=volume,source=$volume,target=/audit${1:-}" \
    -e AUTH_USERNAME=smoke -e AUTH_PASSWORD=smoke-persistence-test \
    -e PUID=1234 -e PGID=1234 "$image")
  if ! docker exec "$container" curl -fs --max-time 2 --retry 30 --retry-connrefused \
    --retry-delay 1 --retry-max-time 30 "$base_url/health" >/dev/null; then
    docker logs "$container"
    return 1
  fi
  docker exec "$container" curl -fsS -c "$cookies" -H 'Content-Type: application/json' \
    --data '{"username":"smoke","password":"smoke-persistence-test"}' "$base_url/api/auth/login" >/dev/null
}

seed_event() {
  docker exec "$container" install -d -o 1234 -g 1234 "/archive/$event"
  docker exec --user 1234:1234 "$container" touch "/archive/$event/first.jpg" "/archive/$event/first.dng"
}

start
docker exec "$container" ffprobe -version
seed_event
rename_url="$base_url/api/events/rename?path=$event"
rename=$(docker exec "$container" curl -fsS -b "$cookies" -H 'Content-Type: application/json' \
  --data '{"startNumber":1}' "$rename_url")
operation=$(printf '%s\n' "$rename" |
  jq -er '.rename | select(.renamed == 2 and .deleted == 0 and .missingAuditEntries == 0) | .operationId // empty')
docker rm -f "$container" >/dev/null
container=''

start ',readonly'
operations=$(docker exec "$container" curl -fsS -b "$cookies" "$base_url/api/audit")
printf '%s\n' "$operations" |
  jq -e --arg id "$operation" '.operations | length == 1 and .[0].operationId == $id and .[0].entryCount == 2' >/dev/null
details=$(docker exec "$container" curl -fsS -b "$cookies" "$base_url/api/audit/$operation")
printf '%s\n' "$details" |
  jq -e 'length == 2 and all(.[]; .account == "smoke" and .action == "rename")' >/dev/null
html=$(docker exec "$container" curl -fsS "$base_url/protokoll/$operation")
printf '%s\n' "$html" | grep -Fq '<!doctype html>'

seed_event
status=$(docker exec "$container" curl -sS -o /dev/null -w '%{http_code}' \
  -b "$cookies" -H 'Content-Type: application/json' --data '{"startNumber":1}' "$rename_url")
[ "$status" = 503 ]
docker exec "$container" test -f "/archive/$event/first.jpg"
docker exec "$container" test -f "/archive/$event/first.dng"
