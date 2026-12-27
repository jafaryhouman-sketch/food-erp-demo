#!/usr/bin/env bash
# حاسب — پشتیبان‌گیری خودکار زمان‌بندی‌شده (فاز D افزودنی‌ها)
#
# این اسکریپت برای اجرا از systemd timer یا cron است و روی backup.sh
# سوار می‌شود:
#   ۱) قفل انحصاری (flock) تا دو اجرا هم‌زمان روی هم نیفتند،
#   ۲) ساخت پشتیبان (رمزنگاری با HASEB_BACKUP_ENCRYPT=age|openssl،
#      دقیقاً مثل backup.sh)،
#   ۳) کپی برون‌سروری با rclone (اگر HASEB_BACKUP_RCLONE_REMOTE تنظیم باشد)
#      همراه فایل .sha256 و بررسی وجود/اندازه در مقصد،
#   ۴) فایل وضعیت last-success برای پایش («آخرین پشتیبان سالم کی بود؟»)،
#   ۵) هشدار شکست (و در صورت خواست موفقیت) با webhook و/یا لاگ سیستم.
#
# متغیرهای محیطی:
#   همه‌ی متغیرهای backup.sh (HASEB_BACKUP_DIR، HASEB_BACKUP_ENCRYPT، ...)
#   HASEB_BACKUP_RCLONE_REMOTE   مقصد rclone مثل remote:haseb-backups
#                                (خالی = کپی برون‌سروری انجام نمی‌شود و
#                                هشدار چاپ می‌شود؛ برای تولید اجباری است)
#   HASEB_BACKUP_RCLONE_RETENTION_DAYS
#                                حذف کپی‌های برون‌سروری قدیمی‌تر از این روز
#                                (پیش‌فرض ۰ = خاموش؛ با احتیاط روشن کنید)
#   HASEB_BACKUP_ALLOW_PLAINTEXT_OFFSITE=1
#                                اجازه‌ی کپی پشتیبان رمزنگاری‌نشده به بیرون
#                                سرور (پیش‌فرض: ممنوع و اجرا متوقف می‌شود)
#   HASEB_BACKUP_ALERT_WEBHOOK   نشانی webhook برای هشدار شکست/موفقیت
#                                (POST با JSON؛ هیچ راز یا داده‌ای فرستاده
#                                نمی‌شود، فقط وضعیت و نام فایل)
#   HASEB_BACKUP_ALERT_ON_SUCCESS=1   هشدار موفقیت هم فرستاده شود
#   HASEB_BACKUP_STATUS_FILE     فایل وضعیت (پیش‌فرض:
#                                <backup-dir>/last-success.txt)
#   HASEB_BACKUP_LOG_FILE        اگر تنظیم باشد، خروجی در این فایل هم
#                                نوشته می‌شود (برای cron بدون journal)
#
# کد خروج: ۰ یعنی پشتیبان ساخته شد و (اگر مقصد تنظیم بود) کپی و بررسی
# شد. هر شکست دیگری کد ناصفر دارد تا systemd/cron آن را ببیند.
# راهنمای کامل: docs/backup-recovery-fa.md
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HASEB_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
BACKUP_DIR="${HASEB_BACKUP_DIR:-$HASEB_DIR/backups}"
STATUS_FILE="${HASEB_BACKUP_STATUS_FILE:-$BACKUP_DIR/last-success.txt}"
REMOTE="${HASEB_BACKUP_RCLONE_REMOTE:-}"
START_EPOCH="$(date +%s)"
HOST_NAME="$(hostname 2>/dev/null || printf 'unknown')"

mkdir -p "$BACKUP_DIR"

log() {
  local line
  line="$(date '+%Y-%m-%dT%H:%M:%S%z') $*"
  printf '%s\n' "$line"
  if [ -n "${HASEB_BACKUP_LOG_FILE:-}" ]; then
    printf '%s\n' "$line" >> "$HASEB_BACKUP_LOG_FILE" 2>/dev/null || true
  fi
}

# هشدار: webhook (اختیاری) + لاگ سیستم (logger، اگر باشد). شکست خودِ
# هشدار هرگز نتیجه‌ی پشتیبان را عوض نمی‌کند، ولی در لاگ دیده می‌شود.
alert() {
  local status="$1" message="$2"
  if command -v logger >/dev/null 2>&1; then
    logger -t haseb-backup "status=$status $message" 2>/dev/null || true
  fi
  if [ -n "${HASEB_BACKUP_ALERT_WEBHOOK:-}" ]; then
    if command -v curl >/dev/null 2>&1; then
      # JSON ساده و بدون راز؛ message از قبل کنترل‌شده است (نام فایل/خطای ثابت).
      local payload
      payload="$(printf '{"service":"haseb-backup","status":"%s","host":"%s","message":"%s","at":"%s"}' \
        "$status" "$HOST_NAME" "$message" "$(date -u '+%Y-%m-%dT%H:%M:%SZ')")"
      if ! curl -fsS -m 15 -H 'Content-Type: application/json' \
          -d "$payload" "$HASEB_BACKUP_ALERT_WEBHOOK" >/dev/null 2>&1; then
        log "هشدار: ارسال webhook هشدار ناموفق بود (وضعیت پشتیبان: $status)."
      fi
    else
      log "هشدار: curl نصب نیست؛ webhook هشدار فرستاده نشد."
    fi
  fi
}

fail() {
  log "خطا: $*"
  alert "failed" "$1"
  exit 1
}

# قفل انحصاری: اجرای دوم هم‌زمان (مثلاً timer + اجرای دستی) رد می‌شود
# تا دو pg_dump و پاک‌سازی retention روی هم نیفتند.
exec 9>"$BACKUP_DIR/.backup-automated.lock"
if command -v flock >/dev/null 2>&1; then
  if ! flock -n 9; then
    log "اجرای دیگری از پشتیبان خودکار در حال انجام است؛ این اجرا رد شد."
    exit 0
  fi
else
  log "هشدار: flock پیدا نشد؛ قفل انحصاری اعمال نشد."
fi

# پشتیبان رمزنگاری‌نشده نباید بی‌صدا از سرور بیرون برود.
if [ -n "$REMOTE" ] && [ -z "${HASEB_BACKUP_ENCRYPT:-}" ] \
   && [ "${HASEB_BACKUP_ALLOW_PLAINTEXT_OFFSITE:-}" != "1" ]; then
  fail "کپی برون‌سروری تنظیم است ولی پشتیبان رمزنگاری نمی‌شود. HASEB_BACKUP_ENCRYPT=age یا openssl را تنظیم کنید (docs/backup-recovery-fa.md) یا آگاهانه HASEB_BACKUP_ALLOW_PLAINTEXT_OFFSITE=1 بدهید."
fi

log "شروع پشتیبان خودکار حاسب روی $HOST_NAME ..."
BACKUP_OUTPUT="$("$SCRIPT_DIR/backup.sh" 2>&1)"
BACKUP_RC=$?
printf '%s\n' "$BACKUP_OUTPUT"
if [ -n "${HASEB_BACKUP_LOG_FILE:-}" ]; then
  printf '%s\n' "$BACKUP_OUTPUT" >> "$HASEB_BACKUP_LOG_FILE" 2>/dev/null || true
fi
[ "$BACKUP_RC" -eq 0 ] || fail "backup.sh ناموفق بود (کد $BACKUP_RC)؛ جزئیات در لاگ بالاست."

# تازه‌ترین فایل پشتیبان همین اجرا (backup.sh نامش را چاپ می‌کند، ولی
# به متن فارسی وابسته نمی‌مانیم: جدیدترین فایل پوشه را می‌گیریم).
# shellcheck disable=SC2012 # نام فایل‌ها را backup.sh می‌سازد (تاریخ و پسوند ثابت)
BACKUP_FILE="$(ls -1t "$BACKUP_DIR"/haseb-*.dump "$BACKUP_DIR"/haseb-*.dump.age \
  "$BACKUP_DIR"/haseb-*.dump.enc 2>/dev/null | head -n 1)"
if [ -z "$BACKUP_FILE" ] || [ ! -s "$BACKUP_FILE" ]; then
  fail "پشتیبان ساخته شد ولی فایلش در $BACKUP_DIR پیدا نشد."
fi
BACKUP_NAME="$(basename "$BACKUP_FILE")"
BACKUP_SIZE="$(stat -c %s "$BACKUP_FILE" 2>/dev/null || stat -f %z "$BACKUP_FILE")"
log "پشتیبان محلی آماده است: $BACKUP_NAME ($BACKUP_SIZE بایت)"

OFFSITE="none"
if [ -n "$REMOTE" ]; then
  command -v rclone >/dev/null 2>&1 \
    || fail "rclone نصب نیست ولی HASEB_BACKUP_RCLONE_REMOTE تنظیم شده است."
  log "کپی برون‌سروری با rclone به $REMOTE ..."
  # فقط همین پشتیبان و چک‌سامش؛ --checksum یعنی مقایسه با هش مقصد اگر
  # پشتیبانی شود، وگرنه اندازه/زمان. کپی ناقص کد ناصفر می‌دهد.
  if ! rclone copy "$BACKUP_FILE" "$REMOTE" --checksum --retries 3 \
       --low-level-retries 5; then
    fail "کپی برون‌سروری $BACKUP_NAME با rclone ناموفق بود؛ پشتیبان محلی سالم است ولی بیرون سرور کپی نشد."
  fi
  if [ -f "$BACKUP_FILE.sha256" ]; then
    rclone copy "$BACKUP_FILE.sha256" "$REMOTE" --checksum --retries 3 \
      || fail "کپی فایل چک‌سام $BACKUP_NAME.sha256 ناموفق بود."
  fi
  # بررسی مقصد: فایل باید با همان اندازه در مقصد دیده شود؛ «کپی شد»
  # بدون این بررسی، اعتماد کاذب می‌سازد.
  REMOTE_SIZE="$(rclone size "$REMOTE/$BACKUP_NAME" --json 2>/dev/null \
    | sed -n 's/.*"bytes":\([0-9]*\).*/\1/p')"
  if [ "$REMOTE_SIZE" != "$BACKUP_SIZE" ]; then
    fail "بررسی کپی برون‌سروری ناموفق بود: اندازه‌ی مقصد (${REMOTE_SIZE:-نامشخص}) با محلی ($BACKUP_SIZE) یکی نیست."
  fi
  OFFSITE="$REMOTE"
  log "کپی برون‌سروری بررسی شد: $REMOTE/$BACKUP_NAME"

  REMOTE_RETENTION="${HASEB_BACKUP_RCLONE_RETENTION_DAYS:-0}"
  if [ "$REMOTE_RETENTION" -gt 0 ] 2>/dev/null; then
    log "حذف کپی‌های برون‌سروری قدیمی‌تر از $REMOTE_RETENTION روز ..."
    # فقط فایل‌های پشتیبان حاسب؛ هرگز کل مقصد پاک نمی‌شود.
    rclone delete "$REMOTE" --min-age "${REMOTE_RETENTION}d" \
      --include 'haseb-*.dump*' \
      || log "هشدار: پاک‌سازی کپی‌های قدیمی برون‌سروری ناموفق بود."
  fi
else
  log "هشدار: HASEB_BACKUP_RCLONE_REMOTE تنظیم نیست؛ پشتیبان فقط روی همین سرور است. برای تولید، کپی برون‌سروری اجباری است (docs/backup-recovery-fa.md)."
fi

DURATION=$(( $(date +%s) - START_EPOCH ))
# فایل وضعیت برای پایش: اگر این فایل کهنه شد، یعنی پشتیبان خودکار
# خراب است حتی اگر کسی لاگ را نبیند (آستانه‌ی پیشنهادی: ۲۶ ساعت).
{
  printf 'status=ok\n'
  printf 'finished_at=%s\n' "$(date -u '+%Y-%m-%dT%H:%M:%SZ')"
  printf 'file=%s\n' "$BACKUP_NAME"
  printf 'size_bytes=%s\n' "$BACKUP_SIZE"
  printf 'offsite=%s\n' "$OFFSITE"
  printf 'duration_seconds=%s\n' "$DURATION"
} > "$STATUS_FILE.tmp" && mv "$STATUS_FILE.tmp" "$STATUS_FILE"

log "پشتیبان خودکار تمام شد: $BACKUP_NAME در ${DURATION} ثانیه (برون‌سروری: $OFFSITE)."
if [ "${HASEB_BACKUP_ALERT_ON_SUCCESS:-}" = "1" ]; then
  alert "ok" "backup $BACKUP_NAME completed"
fi
exit 0
