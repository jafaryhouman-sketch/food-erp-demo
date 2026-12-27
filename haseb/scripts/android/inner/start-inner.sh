#!/bin/sh
# روشن کردن حاسب داخل دبیانِ proot: PostgreSQL + API (فقط روی گوشی) + وب (شبکه محلی).
set -eu

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
haseb_load_env

mkdir -p "$HASEB_ANDROID_RUN_DIR" "$HASEB_ANDROID_LOG"
PG_BIN="$(haseb_pg_bin)" || haseb_die "PostgreSQL پیدا نشد؛ اول install.sh را اجرا کنید."

if haseb_pg_running; then
    haseb_log "PostgreSQL از قبل روشن است."
else
    haseb_log "روشن کردن PostgreSQL..."
    haseb_as_postgres "'$PG_BIN/pg_ctl' -D '$HASEB_ANDROID_PGDATA' -l '$HASEB_ANDROID_LOG/postgres.log' -w start" \
        || haseb_die "PostgreSQL بالا نیامد؛ لاگ: $HASEB_ANDROID_LOG/postgres.log"
fi

if haseb_pid_alive "$HASEB_ANDROID_RUN_DIR/api.pid"; then
    haseb_log "API از قبل روشن است."
else
    [ -f "$HASEB_ANDROID_APP_HOME/api/Haseb.Api.dll" ] \
        || haseb_die "API ساخته نشده است؛ اول install.sh را اجرا کنید."
    haseb_log "روشن کردن API (فقط روی خود گوشی، پورت $HASEB_API_PORT)..."
    ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS="http://127.0.0.1:$HASEB_API_PORT" \
    ConnectionStrings__Default="Host=127.0.0.1;Port=$HASEB_PG_PORT;Database=$POSTGRES_DB;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD" \
    HASEB_JWT_SIGNING_KEY="$HASEB_JWT_SIGNING_KEY" \
    HASEB_ADMIN_USERNAME="$HASEB_ADMIN_USERNAME" \
    HASEB_ADMIN_PASSWORD="$HASEB_ADMIN_PASSWORD" \
    HASEB_ADMIN_MUST_CHANGE_PASSWORD=false \
    DOTNET_ROOT="$HASEB_ANDROID_APP_HOME/dotnet" \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    nohup "$HASEB_ANDROID_APP_HOME/dotnet/dotnet" \
        "$HASEB_ANDROID_APP_HOME/api/Haseb.Api.dll" \
        >>"$HASEB_ANDROID_LOG/api.log" 2>&1 &
    printf '%s\n' "$!" > "$HASEB_ANDROID_RUN_DIR/api.pid"
fi

if haseb_pid_alive "$HASEB_ANDROID_RUN_DIR/web.pid"; then
    haseb_log "وب از قبل روشن است."
else
    haseb_log "روشن کردن وب روی شبکه محلی (پورت $HASEB_WEB_PORT)..."
    haseb_log "هشدار: هر دستگاهی در همین Wi-Fi می‌تواند صفحه ورود را ببیند؛"
    haseb_log "این پورت را هرگز از اینترنت (Port Forwarding) باز نکنید."
    HASEB_WEB_ROOT="$HASEB_ANDROID_APP_HOME/web" \
    HASEB_WEB_PORT="$HASEB_WEB_PORT" \
    HASEB_API_PORT="$HASEB_API_PORT" \
    nohup python3 "$HASEB_ANDROID_APP_HOME/serve.py" \
        >>"$HASEB_ANDROID_LOG/web.log" 2>&1 &
    printf '%s\n' "$!" > "$HASEB_ANDROID_RUN_DIR/web.pid"
fi

haseb_log "بررسی سلامت (تا ۶۰ ثانیه صبر می‌کنیم؛ اولین بار مهاجرت دیتابیس هم انجام می‌شود)..."
tries=0
while [ "$tries" -lt 30 ]; do
    if curl -fsS "http://127.0.0.1:$HASEB_WEB_PORT/health" >/dev/null 2>&1; then
        haseb_log "حاسب آماده است."
        exit 0
    fi
    tries=$((tries + 1))
    sleep 2
done
haseb_die "حاسب در ۶۰ ثانیه آماده نشد؛ لاگ‌ها: $HASEB_ANDROID_LOG/api.log و web.log و postgres.log"
