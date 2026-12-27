#!/bin/sh
# پشتیبان دیتابیس حاسب روی گوشی + کپی بیرون از گوشی (اگر تنظیم شده باشد).
# پشتیبان روی همان گوشی، پشتیبان واقعی نیست؛ حتماً یک کپی بیرون نگه دارید.
set -eu

SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
haseb_load_env

RETENTION="${HASEB_BACKUP_RETENTION:-14}"
PG_BIN="$(haseb_pg_bin)" || haseb_die "PostgreSQL پیدا نشد."
haseb_pg_running || haseb_die "PostgreSQL خاموش است؛ اول start.sh را اجرا کنید."

mkdir -p "$HASEB_ANDROID_BACKUP_DIR"
stamp="$(date +%Y%m%d-%H%M%S)"
file="$HASEB_ANDROID_BACKUP_DIR/haseb-$stamp.dump"
haseb_log "گرفتن پشتیبان..."
PGPASSWORD="$POSTGRES_PASSWORD" "$PG_BIN/pg_dump" \
    -h 127.0.0.1 -p "$HASEB_PG_PORT" -U "$POSTGRES_USER" \
    -Fc -f "$file" "$POSTGRES_DB" \
    || haseb_die "پشتیبان‌گیری ناموفق بود."
chmod 600 "$file"
sha256sum "$file" > "$file.sha256"
haseb_log "پشتیبان ساخته شد: $file ($(du -h "$file" | cut -f1))"

# نگهداری فقط آخرین RETENTION پشتیبان روی گوشی
# shellcheck disable=SC2012
ls -1t "$HASEB_ANDROID_BACKUP_DIR"/haseb-*.dump 2>/dev/null \
    | tail -n "+$((RETENTION + 1))" \
    | while IFS= read -r old; do
        rm -f "$old" "$old.sha256"
        haseb_log "پشتیبان قدیمی حذف شد: $old"
    done

copied=0
# ۱) حافظه مشترک گوشی (از Termux با --bind وصل می‌شود؛ در فایل‌ها دیده می‌شود)
if [ -n "${HASEB_BACKUP_SHARED_DIR:-}" ] && [ -d "$HASEB_BACKUP_SHARED_DIR" ]; then
    mkdir -p "$HASEB_BACKUP_SHARED_DIR/haseb-backups"
    cp "$file" "$file.sha256" "$HASEB_BACKUP_SHARED_DIR/haseb-backups/"
    haseb_log "کپی در حافظه مشترک گوشی گذاشته شد (پوشه haseb-backups)."
    haseb_log "از آنجا خودتان به جای امن دیگری (رایانه/ابر) منتقلش کنید."
    copied=1
fi
# ۲) rclone (اگر مقصد در فایل رازها تنظیم شده باشد؛ راهنما در docs/android-server-fa.md)
if [ -n "${HASEB_BACKUP_RCLONE_REMOTE:-}" ]; then
    if command -v rclone >/dev/null 2>&1; then
        rclone copy "$file" "$HASEB_BACKUP_RCLONE_REMOTE" \
            && rclone copy "$file.sha256" "$HASEB_BACKUP_RCLONE_REMOTE" \
            && copied=1 && haseb_log "کپی با rclone فرستاده شد."
    else
        haseb_log "هشدار: مقصد rclone تنظیم شده ولی rclone نصب نیست (apt install rclone)."
    fi
fi
# ۳) scp به رایانه/سرور دیگر (کلید SSH باید از قبل تنظیم شده باشد)
if [ -n "${HASEB_BACKUP_SCP_TARGET:-}" ]; then
    if command -v scp >/dev/null 2>&1; then
        scp "$file" "$file.sha256" "$HASEB_BACKUP_SCP_TARGET" \
            && copied=1 && haseb_log "کپی با scp فرستاده شد."
    else
        haseb_log "هشدار: مقصد scp تنظیم شده ولی scp نصب نیست (apt install openssh-client)."
    fi
fi
if [ "$copied" = "0" ]; then
    haseb_log "هشدار مهم: پشتیبان فقط روی همین گوشی است. اگر گوشی خراب/گم شود،"
    haseb_log "داده هم می‌رود. راه‌اندازی کپی بیرونی در راهنما آمده است."
fi
