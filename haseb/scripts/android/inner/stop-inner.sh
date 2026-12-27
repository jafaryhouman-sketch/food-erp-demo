#!/bin/sh
# خاموش کردن حاسب داخل دبیانِ proot (وب، بعد API، بعد PostgreSQL).
set -eu

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
haseb_load_env

stop_pid() {
    name="$1"
    pid_file="$HASEB_ANDROID_RUN_DIR/$name.pid"
    if haseb_pid_alive "$pid_file"; then
        pid="$(cat "$pid_file")"
        kill "$pid" 2>/dev/null || true
        tries=0
        while kill -0 "$pid" 2>/dev/null && [ "$tries" -lt 15 ]; do
            tries=$((tries + 1))
            sleep 1
        done
        if kill -0 "$pid" 2>/dev/null; then
            haseb_log "$name با درخواست عادی خاموش نشد؛ اجباری بسته می‌شود."
            kill -9 "$pid" 2>/dev/null || true
        fi
        haseb_log "$name خاموش شد."
    else
        haseb_log "$name روشن نبود."
    fi
    rm -f "$pid_file"
}

stop_pid web
stop_pid api

if haseb_pg_running; then
    PG_BIN="$(haseb_pg_bin)"
    haseb_as_postgres "'$PG_BIN/pg_ctl' -D '$HASEB_ANDROID_PGDATA' -m fast -w stop" \
        || haseb_die "PostgreSQL خاموش نشد؛ لاگ: $HASEB_ANDROID_LOG/postgres.log"
    haseb_log "PostgreSQL خاموش شد."
else
    haseb_log "PostgreSQL روشن نبود."
fi
haseb_log "حاسب خاموش است. داده‌ها سر جایشان هستند."
