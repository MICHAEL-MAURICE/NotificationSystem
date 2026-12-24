#!/usr/bin/env bash
# Reproduces the failure scenarios of docs/21-Failure-Scenarios.md against the Docker Compose stack.
#   scripts/simulate-failure.sh A        one scenario
#   scripts/simulate-failure.sh A B C    several
#   scripts/simulate-failure.sh all      A to H (scenario I is a separate experiment, see the document)
# Needs bash, curl, jq and Docker. Each scenario ends with PASS or FAIL. Use it only on a development stack: it stops
# containers and kills processes.
set -euo pipefail
cd "$(dirname "$0")/.."

[ -f .env ] && { set -a; . ./.env; set +a; }
API="http://localhost:${API_PORT:-5080}"
FCM="http://localhost:${FCM_WORKER_PORT:-5083}"
SQL_PASSWORD="${MSSQL_SA_PASSWORD:-Local_Dev_Passw0rd}"
USER_ID="sim-user-$$"

compose() { docker compose -f docker-compose.yml -f docker-compose.simulation.yml "$@"; }
quietly() { local output; output=$("$@" 2>&1) || { echo "$output" >&2; return 1; }; }
say() { printf '  %s\n' "$*"; }
title() { printf '\n=== Scenario %s\n' "$*"; }
check() { # description, condition...
  local description=$1; shift
  if "$@"; then say "PASS  $description"; else say "FAIL  $description"; FAILED=1; fi
}
FAILED=0

token() { curl -sf "$API/api/dev/token" -H 'Content-Type: application/json' -d "{\"userId\":\"$1\",\"roles\":[$2]}" | jq -r .accessToken; }
admin() { curl -sf "$API/api/admin/$1" -H "Authorization: Bearer $ADMIN"; }
sql() { compose exec -T sqlserver /opt/mssql-tools18/bin/sqlcmd -I -C -S localhost -U sa -P "$SQL_PASSWORD" -d NotificationSystem -b -h -1 -W -s '|' -Q "SET NOCOUNT ON; $1"; }

send() { # type, channels -> notification id
  curl -sf "$API/api/notifications" -H "Authorization: Bearer $ADMIN" -H 'Content-Type: application/json' -d "{
    \"notificationType\":\"$1\", \"recipientIds\":[\"$USER_ID\"], \"channels\":[$2], \"language\":\"en\",
    \"placeholders\":{\"SenderName\":\"Michael\",\"PostTitle\":\"Post\",\"Location\":\"Cairo\",\"DeviceName\":\"laptop\"}}" | jq -r .notificationId
}
details() { admin "notifications/$1/deliveries"; }
status() { details "$1" | jq -r --arg c "$2" '.deliveries[] | select(.channel == $c) | .status'; }
outbox() { details "$1" | jq -r '.deliveries[0].outbox | "\(.status), publish attempts \(.attemptCount)"'; }
wait_for() { # notification, channel, status, seconds
  local deadline=$((SECONDS + $4))
  until [ "$(status "$1" "$2")" = "$3" ]; do [ $SECONDS -lt $deadline ] || return 1; sleep 0.5; done
}
provider_calls() { # notification -> how often the provider was asked to send this delivery
  local delivery; delivery=$(details "$1" | jq -r '.deliveries[] | select(.channel == "FCM") | .id')
  compose logs --no-log-prefix fcm-worker | grep -c "devices accepted delivery $delivery" || true
}
restarts() { docker inspect -f '{{.RestartCount}}' "$(compose ps -aq "$1")"; }
log_of() { compose logs --no-log-prefix "$1" | grep -E "$2" | tail -"${3:-1}" | sed 's/^/        /'; }
recreate() { quietly compose up -d --wait --no-deps --force-recreate "$@"; }
publish_order() { # ids... -> types in publishing order
  local list; list=$(printf "'%s'," "$@")
  sql "SELECT t.Name FROM dbo.OutboxMessages o JOIN dbo.NotificationDeliveries d ON d.Id = o.NotificationDeliveryId
       JOIN dbo.NotificationMessages n ON n.Id = d.NotificationId JOIN dbo.NotificationTypes t ON t.Id = n.NotificationTypeId WHERE n.Id IN (${list%,}) ORDER BY o.PublishedAtUtc;" | paste -sd' '
}

scenario_A() {
  title "A: RabbitMQ is unavailable while the API receives requests"
  quietly compose stop rabbitmq
  local ids=() id
  for _ in 1 2 3; do ids+=("$(send CommentCreated '"FCM"')"); done
  check "the API accepted 3 notifications without a broker" [ "${#ids[@]}" = 3 ]
  sleep 4
  say "outbox while the broker is down: $(outbox "${ids[0]}")"
  check "they wait in the outbox and no attempt was used" [ "$(outbox "${ids[0]}")" = "Pending, publish attempts 0" ]
  quietly compose start rabbitmq
  local ok=true; for id in "${ids[@]}"; do wait_for "$id" FCM ProviderAccepted 90 || ok=false; done
  check "all were delivered after the broker returned" $ok
}

scenario_B() {
  title "B: the outbox worker crashes after claiming, before publishing"
  OUTBOX_CRASH_AT=OutboxAfterClaim recreate outbox-worker
  local id; id=$(send CommentCreated '"FCM"')
  check "the message was delivered after the lease expired" wait_for "$id" FCM ProviderAccepted 60
  log_of outbox-worker 'Fault injection|Recovered' 2
  check "the worker process was killed and restarted once" [ "$(restarts outbox-worker)" = 1 ]
  say "outbox: $(outbox "$id")"
  check "the second attempt published it" [ "$(outbox "$id")" = "Published, publish attempts 2" ]
  check "the provider was called once" [ "$(provider_calls "$id")" = 1 ]
  recreate outbox-worker
}

scenario_C() {
  title "C: the outbox worker crashes after publishing, before recording it"
  OUTBOX_CRASH_AT=OutboxAfterPublish recreate outbox-worker
  local id message; id=$(send CommentCreated '"FCM"')
  check "the message was delivered" wait_for "$id" FCM ProviderAccepted 60
  local deadline=$((SECONDS + 40)); until [[ $(outbox "$id") == Published* ]] || [ $SECONDS -gt $deadline ]; do sleep 0.5; done
  sleep 2
  message=$(details "$id" | jq -r '.deliveries[0].outbox.messageId')
  log_of fcm-worker "Message $message received|Duplicate message $message" 4
  say "outbox: $(outbox "$id")"
  check "it was published twice" [ "$(outbox "$id")" = "Published, publish attempts 2" ]
  check "the consumer recognized the duplicate and called the provider once" [ "$(provider_calls "$id")" = 1 ]
  recreate outbox-worker
}

scenario_D() {
  title "D: a consumer crashes after claiming, before delivering"
  CONSUMER_CRASH_AT=ConsumerAfterClaim recreate fcm-worker
  local id; id=$(send CommentCreated '"FCM"')
  check "the message was delivered after the consumer lease expired" wait_for "$id" FCM ProviderAccepted 90
  log_of fcm-worker 'Fault injection|redelivered True|processed elsewhere' 3
  check "the process was killed and restarted once" [ "$(restarts fcm-worker)" = 1 ]
  check "the provider was called once" [ "$(provider_calls "$id")" = 1 ]
  recreate fcm-worker
}

scenario_E() {
  title "E: a consumer crashes after the provider accepted, before recording it"
  CONSUMER_CRASH_AT=ConsumerAfterDelivery recreate fcm-worker
  local id; id=$(send CommentCreated '"FCM"')
  check "the delivery was completed after a restart" wait_for "$id" FCM ProviderAccepted 90
  log_of fcm-worker 'Fault injection|devices accepted' 3
  say "calls to the provider for this one delivery: $(provider_calls "$id")"
  check "the provider was called twice: this window cannot be closed (docs/17-Delivery-Guarantees.md)" [ "$(provider_calls "$id")" = 2 ]
  recreate fcm-worker
}

scenario_F() {
  title "F: FCM is unavailable while SignalR keeps working"
  curl -sf -X PUT "$FCM/dev/fake-fcm/Outage"
  local id; id=$(send CommentCreated '"SignalR","FCM"')
  check "SignalR was dispatched during the outage" wait_for "$id" SignalR Dispatched 20
  check "FCM waits for a retry" wait_for "$id" FCM RetryScheduled 20
  say "overall status: $(details "$id" | jq -r .overallStatus)"
  curl -sf -X PUT "$FCM/dev/fake-fcm/Normal"
  check "FCM was delivered after the outage" wait_for "$id" FCM ProviderAccepted 90
  say "FCM attempts: $(details "$id" | jq -r '[.deliveries[] | select(.channel == "FCM") | .attempts[] | .errorCode // .status] | join(", ")')"
}

scenario_G() {
  title "G: an important message overtakes a backlog"
  OUTBOX_BATCH_SIZE=1 quietly compose up --no-start --no-deps --force-recreate outbox-worker
  local ids=()
  for type in LikeReceived LikeReceived CommentCreated MentionCreated SecurityAlert; do ids+=("$(send $type '"FCM"')"); done
  say "created:   LikeReceived LikeReceived CommentCreated MentionCreated SecurityAlert"
  quietly compose start outbox-worker
  for id in "${ids[@]}"; do wait_for "$id" FCM ProviderAccepted 40 || true; done
  local order; order=$(publish_order "${ids[@]}")
  say "published: $order"
  check "published by rank, not by age" [ "$order" = "SecurityAlert MentionCreated CommentCreated LikeReceived LikeReceived" ]
  recreate outbox-worker
}

scenario_H() {
  title "H: waiting raises the effective score (calculated when read; the stored base score stays 20)"
  OUTBOX_BATCH_SIZE=1 quietly compose up --no-start --no-deps --force-recreate outbox-worker
  local old young comment ids
  old=$(send LikeReceived '"FCM"'); young=$(send LikeReceived '"FCM"'); comment=$(send CommentCreated '"FCM"')
  # The controlled clock: pretend that these two were created 100 and 50 minutes ago.
  local age="UPDATE o SET CreatedAtUtc = DATEADD(MINUTE, -%s, SYSUTCDATETIME()) FROM dbo.OutboxMessages o
    JOIN dbo.NotificationDeliveries d ON d.Id = o.NotificationDeliveryId WHERE d.NotificationId = '%s';"
  # shellcheck disable=SC2059
  sql "$(printf "$age" 100 "$old") $(printf "$age" 50 "$young")"
  score() { admin 'outbox?status=Pending&take=200' | jq -r --arg id "$1" '.[] | select(.notificationId == $id) | "base \(.baseRankingScore), effective \(.effectiveRankingScore)"'; }
  say "LikeReceived,   100 minutes old: $(score "$old")"
  say "LikeReceived,    50 minutes old: $(score "$young")"
  say "CommentCreated,  0 minutes old: $(score "$comment")"
  check "100 minutes add 40 points" [ "$(score "$old")" = "base 20, effective 60" ]
  quietly compose start outbox-worker
  ids=("$old" "$young" "$comment")
  for id in "${ids[@]}"; do wait_for "$id" FCM ProviderAccepted 40 || true; done
  local order; order=$(publish_order "${ids[@]}")
  say "published: $order"
  check "the oldest one overtook the comment, the younger one did not" [ "$order" = "LikeReceived CommentCreated LikeReceived" ]
  recreate outbox-worker
}

[ $# -gt 0 ] || { sed -n '2,7p' "$0" | sed 's/^# \?//'; exit 2; }
[ "$1" = all ] && set -- A B C D E F G H
command -v jq > /dev/null || { echo 'jq is required.' >&2; exit 2; }

echo 'Starting the stack with the simulation settings...'
quietly compose up -d --wait
ADMIN=$(token simulator '"admin","producer"')
DEVICE_OWNER=$(token "$USER_ID" '')
curl -sf -o /dev/null "$API/api/devices" -H "Authorization: Bearer $DEVICE_OWNER" -H 'Content-Type: application/json' \
  -d "{\"deviceToken\":\"fake-$USER_ID\",\"platform\":\"Android\"}"

for scenario in "$@"; do "scenario_$scenario"; done
[ $FAILED = 0 ] && echo && echo 'All checks passed.' || { echo; echo 'Some checks FAILED.'; exit 1; }
