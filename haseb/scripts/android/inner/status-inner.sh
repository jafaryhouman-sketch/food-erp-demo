#!/bin/sh
# وضعیت حاسب داخل دبیانِ proot (بدون نمایش هیچ رازی).
set -eu

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
haseb_load_env

ok=0
if haseb_pg_running; then
    haseb_log "PostgreSQL: روشن (فقط روی گوشی، پورت $HASEB_PG_PORT)"
else
    haseb_log "PostgreSQL: خاموش"
    ok=1
fi
if haseb_pid_alive "$HASEB_ANDROID_RUN_DIR/api.pid"; then
    haseb_log "API: روشن (فقط روی گوشی، پورت $HASEB_API_PORT)"
else
    haseb_log "API: خاموش"
    ok=1
fi
if haseb_pid_alive "$HASEB_ANDROID_RUN_DIR/web.pid"; then
    haseb_log "وب: روشن (شبکه محلی، پورت $HASEB_WEB_PORT)"
else
    haseb_log "وب: خاموش"
    ok=1
fi
if curl -fsS "http://127.0.0.1:$HASEB_WEB_PORT/health" >/dev/null 2>&1; then
    haseb_log "بررسی سلامت: پاسخ می‌دهد."
else
    haseb_log "بررسی سلامت: پاسخ نمی‌دهد (شاید هنوز در حال بالا آمدن است)."
    ok=1
fi
haseb_log "لاگ‌ها: $HASEB_ANDROID_LOG"
haseb_log "پشتیبان‌ها: $HASEB_ANDROID_BACKUP_DIR"
exit "$ok"
