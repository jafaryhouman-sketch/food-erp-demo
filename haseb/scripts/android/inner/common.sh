# shellcheck shell=sh
# shellcheck disable=SC2034
# تنظیمات مشترک سرور آزمایشی حاسب روی اندروید (داخل دبیانِ proot اجرا می‌شود).
# این فایل فقط source می‌شود و به‌تنهایی کاری انجام نمی‌دهد.
# هشدار: این چیدمان برای آزمایش با داده نمونه است، نه داده واقعی شرکت.

# مسیرها (برای آزمون با stub قابل بازنویسی‌اند)
HASEB_ANDROID_APP_HOME="${HASEB_ANDROID_APP_HOME:-/opt/haseb-android}"
HASEB_ANDROID_DATA="${HASEB_ANDROID_DATA:-/var/lib/haseb-android}"
HASEB_ANDROID_ETC="${HASEB_ANDROID_ETC:-/etc/haseb-android}"
HASEB_ANDROID_LOG="${HASEB_ANDROID_LOG:-/var/log/haseb-android}"
HASEB_ANDROID_REPO="${HASEB_ANDROID_REPO:-/root/food-erp-demo}"
HASEB_ANDROID_ENV_FILE="$HASEB_ANDROID_ETC/haseb.env"
HASEB_ANDROID_PGDATA="$HASEB_ANDROID_DATA/pgdata"
HASEB_ANDROID_BACKUP_DIR="$HASEB_ANDROID_DATA/backups"
HASEB_ANDROID_RUN_DIR="$HASEB_ANDROID_DATA/run"

# پورت‌ها: فقط وب روی شبکه محلی باز است؛ API و دیتابیس فقط روی خود گوشی‌اند.
HASEB_WEB_PORT="${HASEB_WEB_PORT:-8080}"
HASEB_API_PORT="${HASEB_API_PORT:-18080}"
HASEB_PG_PORT="${HASEB_PG_PORT:-5432}"

haseb_log() {
    printf '%s\n' "$*"
}

haseb_die() {
    printf 'خطا: %s\n' "$*" >&2
    exit 1
}

# فایل رازها را می‌خواند. مقدارها هرگز چاپ نمی‌شوند.
haseb_load_env() {
    if [ ! -f "$HASEB_ANDROID_ENV_FILE" ]; then
        haseb_die "فایل تنظیمات پیدا نشد: $HASEB_ANDROID_ENV_FILE — اول install.sh را اجرا کنید."
    fi
    # shellcheck disable=SC1090
    . "$HASEB_ANDROID_ENV_FILE"
    : "${POSTGRES_DB:=haseb}"
    : "${POSTGRES_USER:=haseb}"
    HASEB_WEB_PORT="${HASEB_WEB_PORT:-8080}"
    HASEB_API_PORT="${HASEB_API_PORT:-18080}"
    HASEB_PG_PORT="${HASEB_PG_PORT:-5432}"
}

# مسیر ابزارهای PostgreSQL نصب‌شده از apt دبیان (نسخه به نسخه دبیان بستگی دارد).
haseb_pg_bin() {
    if [ -n "${HASEB_PG_BIN:-}" ]; then
        printf '%s\n' "$HASEB_PG_BIN"
        return 0
    fi
    for d in /usr/lib/postgresql/*/bin; do
        if [ -x "$d/pg_ctl" ]; then
            printf '%s\n' "$d"
            return 0
        fi
    done
    if command -v pg_ctl >/dev/null 2>&1; then
        dirname "$(command -v pg_ctl)"
        return 0
    fi
    return 1
}

haseb_pg_running() {
    pg_bin="$(haseb_pg_bin)" || return 1
    "$pg_bin/pg_isready" -h 127.0.0.1 -p "$HASEB_PG_PORT" >/dev/null 2>&1
}

# اجرای فرمان به‌عنوان کاربر postgres (PostgreSQL با root اجرا نمی‌شود).
# در آزمون stub، HASEB_ANDROID_PG_USER خالی یعنی اجرای مستقیم.
haseb_as_postgres() {
    if [ -n "${HASEB_ANDROID_PG_USER:-postgres}" ] && [ "$(id -u)" = "0" ] \
        && id "${HASEB_ANDROID_PG_USER:-postgres}" >/dev/null 2>&1; then
        su "${HASEB_ANDROID_PG_USER:-postgres}" -s /bin/sh -c "$1"
    else
        sh -c "$1"
    fi
}

haseb_pid_alive() {
    [ -f "$1" ] || return 1
    pid="$(cat "$1" 2>/dev/null)" || return 1
    [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null
}
