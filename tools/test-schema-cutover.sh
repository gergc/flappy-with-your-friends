#!/bin/sh
set -eu
previous_image=${1:?Pass the previous ORM image as the first argument}
candidate_image=${2:?Pass the candidate ORM image as the second argument}
helper=docker:28-cli
wait_game() {
  docker run --rm --network host "$helper" sh -ec '
    for attempt in $(seq 1 35); do
      if wget -q -O /dev/null "http://127.0.0.1:$1/$2"; then exit 0; fi
      sleep 1
    done
    exit 1
  ' status "$1" "$2"
}

restore_previous() (
  previous=$1
  name=$2
  renamed=$3
  stopped=$4
  format=$5
  if [ "$renamed" = true ]; then docker rename "$previous" "$name"; fi
  if [ "$stopped" = true ]; then
    docker start "$previous" >/dev/null
    binding=$(docker port "$previous" 8080/tcp | sed -n '1s/.*://p')
    case "$binding" in ''|*[!0-9]*) return 1;; esac
    if [ "$format" = ef-postgres ]; then wait_game "$binding" ready; fi
    wait_game "$binding" health
    echo 'Verified readiness of the recovered game.'
  fi
)

# All state in this check belongs to a new, unexposed Postgres container.
name=flappy-cutover-test-$(date +%s)-$$
pg_id=
old=
bad=
cleanup() {
  for id in "$bad" "$old" "$pg_id"; do
    if [ -n "$id" ]; then docker rm -fv "$id" >/dev/null || true; fi
  done
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM
POSTGRES_PASSWORD=$(od -An -N20 -tx1 /dev/urandom | tr -d ' \n')
export POSTGRES_PASSWORD
pg_id=$(docker run -d --tmpfs /var/lib/postgresql -e POSTGRES_PASSWORD postgres:18-alpine)
host=$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$pg_id")
for n in $(seq 1 40); do
  if docker exec "$pg_id" pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1; then break; fi
  sleep 1
done
connect_fixture() {
  FLAPPY_POSTGRES="Host=$host;Database=$1;Username=postgres;Password=$POSTGRES_PASSWORD;Timeout=4"
  export FLAPPY_POSTGRES
}
docker exec "$pg_id" createdb -U postgres flappy
connect_fixture flappy
docker run --rm -e FLAPPY_POSTGRES "$previous_image" --migrate
docker exec "$pg_id" psql -v ON_ERROR_STOP=1 -U postgres -d flappy -c "INSERT INTO flappy_store_state(name) VALUES ('cutover-witness')" >/dev/null
old=$(docker run -d --name "$name" -p 127.0.0.1::8080 -e FLAPPY_POSTGRES "$previous_image")
binding=$(docker port "$old" 8080/tcp)
wait_game "${binding##*:}" ready
docker stop "$old" >/dev/null
docker rename "$old" "$name-previous"
docker exec "$pg_id" pg_dump -Fc -U postgres -d flappy -f /tmp/cutover.dump
docker exec "$pg_id" createdb -U postgres flappy_stage_test
docker exec "$pg_id" pg_restore --single-transaction --exit-on-error -U postgres -d flappy_stage_test /tmp/cutover.dump
connect_fixture flappy_stage_test
# A normal candidate start must upgrade the restored copy before serving.
bad=$(docker run -d --name "$name" -p 127.0.0.1::8080 -e FLAPPY_POSTGRES "$candidate_image")
binding=$(docker port "$bad" 8080/tcp)
wait_game "${binding##*:}" ready
docker stop "$bad" >/dev/null
docker rm -v "$bad" >/dev/null
bad=
# A staged schema change followed by startup failure must leave the previous
# database immediately serviceable, even when the old binary rejects the new history.
docker exec "$pg_id" psql -v ON_ERROR_STOP=1 -U postgres -d flappy_stage_test -c 'INSERT INTO "__EFMigrationsHistory" VALUES ('"'"'99999999999999_Rehearsal'"'"','"'"'10.0'"'"')' >/dev/null
bad=$(docker run -d --name "$name" -e FLAPPY_POSTGRES "$candidate_image")
for n in $(seq 1 20); do
  if [ "$(docker inspect -f '{{.State.Running}}' "$bad")" = false ]; then break; fi
  sleep 1
done
[ "$(docker inspect -f '{{.State.Status}}' "$bad")" = exited ]
[ "$(docker inspect -f '{{.State.ExitCode}}' "$bad")" != 0 ]
docker rm -v "$bad" >/dev/null
bad=
restore_previous "$old" "$name" true true ef-postgres
[ "$(docker exec "$pg_id" psql -U postgres -d flappy -XAtqc "SELECT count(*) FROM flappy_store_state WHERE name='cutover-witness'")" = 1 ]
echo 'Verified failed post-migration startup and previous-image recovery on disposable PostgreSQL.'
