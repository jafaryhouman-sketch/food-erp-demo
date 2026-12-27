#!/usr/bin/env bash
# حاسب — بازیابی دیتابیس از پشتیبان (سخت‌سازی فاز B)
#
# ⚠️ هشدار: بازیابی، داده‌ی فعلی دیتابیس را با داده‌ی داخل فایل پشتیبان
# جایگزین می‌کند. هر چیزی که بعد از زمان پشتیبان ثبت شده باشد از بین می‌رود.
# به همین دلیل اسکریپت:
#   ۱) بدون تأیید صریح اجرا نمی‌شود (پرچم --yes یا تایپ‌کردن کلمه‌ی RESTORE)،
#   ۲) اول چک‌سام فایل را بررسی می‌کند (اگر فایل .sha256 کنارش باشد)،
#   ۳) پیش از بازیابی، از وضعیت فعلی یک پشتیبان «پیش از بازیابی» می‌گیرد،
#   ۴) در حالت Docker سرویس api را موقتاً متوقف و بعد دوباره روشن می‌کند.
#
# استفاده:
#   ./scripts/restore.sh backups/haseb-20261226-120000.dump
#   ./scripts/restore.sh --yes backups/haseb-20261226-120000.dump   # برای اجرای خودکار
#
# گزینه‌ها:
#   --yes          تأیید صریح بدون پرسش تعاملی
#   --no-snapshot  نگرفتن پشتیبان پیش از بازیابی (توصیه نمی‌شود)
#
# پشتیبان رمزنگاری‌شده (.dump.age با HASEB_BACKUP_AGE_IDENTITY_FILE و
# .dump.enc با HASEB_BACKUP_PASSPHRASE_FILE) اول در فایل موقت رمزگشایی
# و بعد از بازیابی حذف می‌شود؛ چک‌سام روی فایل رمزنگاری‌شده بررسی می‌شود.
#
# متغیرهای محیطی همان‌های backup.sh هستند (HASEB_DB_MODE، HASEB_COMPOSE_FILE،
# HASEB_ENV_FILE، POSTGRES_DB، POSTGRES_USER و در حالت مستقیم PGHOST/PGPORT/PGPASSWORD).
# رمز دیتابیس هرگز چاپ نمی‌شود.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HASEB_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"

log() { printf '%s\n' "$*"; }
fail() { printf 'خطا: %s\n' "$*" >&2; exit 1; }

ASSUME_YES=0
SNAPSHOT=1
BACKUP_FILE=""
for arg in "$@"; do
  case "$arg" in
    --yes) ASSUME_YES=1 ;;
    --no-snapshot) SNAPSHOT=0 ;;
    -h|--help)
      log "استفاده: ./scripts/restore.sh [--yes] [--no-snapshot] <فایل پشتیبان .dump>"
      exit 0 ;;
    -*) fail "گزینه‌ی ناشناخته: $arg" ;;
    *)
      [ -z "$BACKUP_FILE" ] || fail "فقط یک فایل پشتیبان بدهید."
      BACKUP_FILE="$arg" ;;
  esac
done
[ -n "$BACKUP_FILE" ] || fail "فایل پشتیبان را مشخص کنید: ./scripts/restore.sh backups/haseb-....dump"
[ -f "$BACKUP_FILE" ] || fail "فایل پشتیبان پیدا نشد: $BACKUP_FILE"
[ -s "$BACKUP_FILE" ] || fail "فایل پشتیبان خالی است: $BACKUP_FILE"
BACKUP_FILE="$(cd "$(dirname "$BACKUP_FILE")" && pwd)/$(basename "$BACKUP_FILE")"

read_env_value() {
  local file="$1" key="$2" line value
  [ -f "$file" ] || return 0
  line="$(grep -E "^[[:space:]]*${key}=" "$file" | tail -n 1 || true)"
  [ -n "$line" ] || return 0
  value="${line#*=}"
  value="${value%\"}"; value="${value#\"}"
  value="${value%\'}"; value="${value#\'}"
  printf '%s' "$value"
}

if [ -n "${HASEB_COMPOSE_FILE:-}" ]; then
  COMPOSE_FILE="$HASEB_COMPOSE_FILE"
  ENV_FILE="${HASEB_ENV_FILE:-$HASEB_DIR/.env}"
elif [ -f "$HASEB_DIR/.env.production" ]; then
  COMPOSE_FILE="$HASEB_DIR/docker-compose.prod.yml"
  ENV_FILE="${HASEB_ENV_FILE:-$HASEB_DIR/.env.production}"
else
  COMPOSE_FILE="$HASEB_DIR/docker-compose.yml"
  ENV_FILE="${HASEB_ENV_FILE:-$HASEB_DIR/.env}"
fi

DB_NAME="${POSTGRES_DB:-$(read_env_value "$ENV_FILE" POSTGRES_DB)}"
DB_NAME="${DB_NAME:-haseb}"
DB_USER="${POSTGRES_USER:-$(read_env_value "$ENV_FILE" POSTGRES_USER)}"
DB_USER="${DB_USER:-haseb}"

compose() {
  if [ -f "$ENV_FILE" ]; then
    docker compose --env-file "$ENV_FILE" -f "$COMPOSE_FILE" "$@"
  else
    docker compose -f "$COMPOSE_FILE" "$@"
  fi
}

MODE="${HASEB_DB_MODE:-auto}"
if [ "$MODE" = "auto" ]; then
  if command -v docker >/dev/null 2>&1 \
     && [ -n "$(compose ps --status running -q db 2>/dev/null || true)" ]; then
    MODE="docker"
  elif command -v pg_restore >/dev/null 2>&1; then
    MODE="direct"
  else
    fail "نه سرویس db در Docker در حال اجراست و نه pg_restore روی سیستم نصب است. اول سیستم را بالا بیاورید (راهنما: docs/operations-fa.md)."
  fi
fi
case "$MODE" in docker|direct) ;; *) fail "HASEB_DB_MODE نامعتبر است: $MODE" ;; esac

# ۱) بررسی چک‌سام، اگر فایلش کنار پشتیبان باشد.
if [ -f "$BACKUP_FILE.sha256" ]; then
  log "بررسی چک‌سام فایل پشتیبان ..."
  if command -v sha256sum >/dev/null 2>&1; then
    (cd "$(dirname "$BACKUP_FILE")" && sha256sum -c "$(basename "$BACKUP_FILE").sha256" >/dev/null) \
      || fail "چک‌سام فایل پشتیبان درست نیست؛ فایل خراب یا دست‌کاری شده است. بازیابی انجام نشد."
  elif command -v shasum >/dev/null 2>&1; then
    (cd "$(dirname "$BACKUP_FILE")" && shasum -a 256 -c "$(basename "$BACKUP_FILE").sha256" >/dev/null) \
      || fail "چک‌سام فایل پشتیبان درست نیست؛ فایل خراب یا دست‌کاری شده است. بازیابی انجام نشد."
  else
    log "هشدار: ابزار چک‌سام پیدا نشد؛ بررسی سلامت فایل ممکن نیست."
  fi
  log "چک‌سام درست است."
else
  log "هشدار: فایل چک‌سام (.sha256) کنار پشتیبان نیست؛ سلامت فایل بررسی نشد."
fi

# ۱٫۵) رمزگشایی پشتیبان رمزنگاری‌شده به فایل موقت (حذف در پایان).
DECRYPTED_FILE=""
cleanup_decrypted() {
  [ -n "$DECRYPTED_FILE" ] && rm -f "$DECRYPTED_FILE"
}
case "$BACKUP_FILE" in
  *.dump.age)
    command -v age >/dev/null 2>&1 || fail "ابزار age نصب نیست."
    [ -n "${HASEB_BACKUP_AGE_IDENTITY_FILE:-}" ] || fail "برای بازیابی .age باید HASEB_BACKUP_AGE_IDENTITY_FILE (کلید خصوصی age) تنظیم شود."
    [ -f "$HASEB_BACKUP_AGE_IDENTITY_FILE" ] || fail "فایل کلید خصوصی age پیدا نشد."
    DECRYPTED_FILE="$(mktemp "${TMPDIR:-/tmp}/haseb-restore-XXXXXX.dump")"
    chmod 600 "$DECRYPTED_FILE"
    trap cleanup_decrypted EXIT
    age -d -i "$HASEB_BACKUP_AGE_IDENTITY_FILE" -o "$DECRYPTED_FILE" "$BACKUP_FILE" \
      || fail "رمزگشایی age ناموفق بود؛ بازیابی انجام نشد."
    BACKUP_FILE="$DECRYPTED_FILE"
    ;;
  *.dump.enc)
    command -v openssl >/dev/null 2>&1 || fail "ابزار openssl نصب نیست."
    [ -n "${HASEB_BACKUP_PASSPHRASE_FILE:-}" ] || fail "برای بازیابی .enc باید HASEB_BACKUP_PASSPHRASE_FILE تنظیم شود."
    [ -f "$HASEB_BACKUP_PASSPHRASE_FILE" ] || fail "فایل رمز عبور پشتیبان پیدا نشد."
    DECRYPTED_FILE="$(mktemp "${TMPDIR:-/tmp}/haseb-restore-XXXXXX.dump")"
    chmod 600 "$DECRYPTED_FILE"
    trap cleanup_decrypted EXIT
    openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 \
      -pass "file:$HASEB_BACKUP_PASSPHRASE_FILE" \
      -in "$BACKUP_FILE" -out "$DECRYPTED_FILE" \
      || fail "رمزگشایی openssl ناموفق بود (رمز عبور اشتباه؟)؛ بازیابی انجام نشد."
    BACKUP_FILE="$DECRYPTED_FILE"
    ;;
esac
[ -s "$BACKUP_FILE" ] || fail "فایل پشتیبان پس از رمزگشایی خالی است؛ بازیابی انجام نشد."

# ۲) تأیید صریح: بازیابی مخرب است و برگشت خودکار ندارد.
log ""
log "⚠️  بازیابی دیتابیس «$DB_NAME» از فایل:"
log "    $BACKUP_FILE"
log "    داده‌ی فعلی جایگزین می‌شود و هرچه بعد از زمان این پشتیبان ثبت شده باشد از بین می‌رود."
if [ "$ASSUME_YES" -ne 1 ]; then
  printf 'برای ادامه دقیقاً کلمه‌ی RESTORE را تایپ کنید: '
  read -r CONFIRM || CONFIRM=""
  [ "$CONFIRM" = "RESTORE" ] || fail "تأیید داده نشد؛ بازیابی انجام نشد."
fi

# ۳) پشتیبان پیش از بازیابی از وضعیت فعلی (راه برگشت اگر اشتباه کرده باشید).
if [ "$SNAPSHOT" -eq 1 ]; then
  log "گرفتن پشتیبان پیش از بازیابی از وضعیت فعلی ..."
  if ! HASEB_DB_MODE="$MODE" HASEB_COMPOSE_FILE="$COMPOSE_FILE" HASEB_ENV_FILE="$ENV_FILE" \
       POSTGRES_DB="$DB_NAME" POSTGRES_USER="$DB_USER" \
       "$SCRIPT_DIR/backup.sh"; then
    fail "پشتیبان پیش از بازیابی ساخته نشد؛ برای امنیت بازیابی متوقف شد. اگر آگاهانه می‌خواهید بدون آن ادامه دهید: --no-snapshot"
  fi
else
  log "هشدار: پشتیبان پیش از بازیابی گرفته نمی‌شود (--no-snapshot)."
fi

# ۴) خود بازیابی. در حالت Docker اول api متوقف می‌شود تا وسط بازیابی
#    چیزی روی دیتابیس ننویسد؛ در پایان (حتی اگر خطا رخ دهد) دوباره روشن می‌شود.
API_STOPPED=0
restart_api() {
  if [ "$API_STOPPED" -eq 1 ]; then
    log "روشن‌کردن دوباره‌ی سرویس api ..."
    compose start api >/dev/null 2>&1 || compose up -d api >/dev/null 2>&1 || true
  fi
}
trap 'restart_api; cleanup_decrypted' EXIT

log "در حال بازیابی ... (این کار ممکن است چند دقیقه طول بکشد)"
if [ "$MODE" = "docker" ]; then
  command -v docker >/dev/null 2>&1 || fail "docker پیدا نشد."
  if ! compose exec -T db pg_isready -U "$DB_USER" -d "$DB_NAME" >/dev/null 2>&1; then
    fail "دیتابیس در Docker پاسخ نمی‌دهد؛ بازیابی انجام نشد."
  fi
  if [ -n "$(compose ps --status running -q api 2>/dev/null || true)" ]; then
    log "متوقف‌کردن موقت سرویس api ..."
    compose stop api >/dev/null
    API_STOPPED=1
  fi
  # فایل پشتیبان از ورودی استاندارد به pg_restore داخل کانتینر می‌رسد.
  if ! compose exec -T db pg_restore -U "$DB_USER" -d "$DB_NAME" \
        --clean --if-exists --no-owner --exit-on-error < "$BACKUP_FILE"; then
    fail "بازیابی ناموفق بود. داده ممکن است ناقص باشد؛ از پشتیبان پیش از بازیابی استفاده کنید و لاگ بالا را نگه دارید."
  fi
else
  command -v pg_restore >/dev/null 2>&1 || fail "pg_restore روی سیستم نصب نیست (بسته‌ی postgresql-client)."
  export PGHOST="${PGHOST:-127.0.0.1}"
  export PGPORT="${PGPORT:-5432}"
  log "توجه: در حالت مستقیم، خودتان مطمئن شوید API متوقف است و کسی به دیتابیس وصل نیست."
  if ! pg_restore -h "$PGHOST" -p "$PGPORT" -U "$DB_USER" -d "$DB_NAME" \
        --clean --if-exists --no-owner --exit-on-error "$BACKUP_FILE"; then
    fail "بازیابی ناموفق بود. داده ممکن است ناقص باشد؛ از پشتیبان پیش از بازیابی استفاده کنید و لاگ بالا را نگه دارید."
  fi
fi

restart_api
trap - EXIT
cleanup_decrypted
log "بازیابی تمام شد."
log "حالا سلامت سیستم را بررسی کنید:"
log "  curl http://127.0.0.1:8080/health/ready"
log "و با یک کاربر وارد شوید و چند رکورد مهم (محصول/مشتری/سفارش) را چشمی بررسی کنید."
