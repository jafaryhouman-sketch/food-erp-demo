#!/usr/bin/env bash
# حاسب — تمرین بازیابی (Restore Drill) بدون دست‌کاری دیتابیس اصلی
#
# پشتیبان را در یک دیتابیس موقت و جدا بازیابی می‌کند، چند بررسی سلامت
# می‌گیرد (تعداد جدول‌ها و رکوردهای کلیدی)، زمان بازیابی را اندازه
# می‌گیرد (شاهد واقعی RTO) و دیتابیس موقت را حذف می‌کند. دیتابیس
# اصلی هرگز لمس نمی‌شود: نام دیتابیس موقت همیشه با haseb_restore_drill_
# شروع می‌شود و اگر با نام دیتابیس اصلی یکی شود اجرا متوقف می‌شود.
#
# استفاده:
#   ./scripts/restore-drill.sh                  # تازه‌ترین پشتیبان پوشه‌ی backups
#   ./scripts/restore-drill.sh backups/haseb-....dump[.age|.enc]
#   ./scripts/restore-drill.sh --keep           # دیتابیس موقت حذف نشود (عیب‌یابی)
#
# حالت‌ها مثل backup.sh/restore.sh: Docker (سرویس db) یا مستقیم
# (HASEB_DB_MODE=docker|direct، متغیرهای PGHOST/PGPORT/PGPASSWORD).
# پشتیبان رمزنگاری‌شده با HASEB_BACKUP_AGE_IDENTITY_FILE یا
# HASEB_BACKUP_PASSPHRASE_FILE رمزگشایی می‌شود؛ چک‌سام اول بررسی می‌شود.
#
# پیشنهاد: ماهی یک بار با systemd timer (haseb/deploy/systemd) یا cron
# اجرا شود و نتیجه‌اش (موفق/ناموفق + زمان) ثبت شود. راهنما:
# docs/backup-recovery-fa.md
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HASEB_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
BACKUP_DIR="${HASEB_BACKUP_DIR:-$HASEB_DIR/backups}"

log() { printf '%s\n' "$*"; }
fail() { printf 'خطا: %s\n' "$*" >&2; exit 1; }

KEEP=0
BACKUP_FILE=""
for arg in "$@"; do
  case "$arg" in
    --keep) KEEP=1 ;;
    -h|--help)
      log "استفاده: ./scripts/restore-drill.sh [--keep] [فایل پشتیبان]"
      exit 0 ;;
    -*) fail "گزینه‌ی ناشناخته: $arg" ;;
    *)
      [ -z "$BACKUP_FILE" ] || fail "فقط یک فایل پشتیبان بدهید."
      BACKUP_FILE="$arg" ;;
  esac
done

if [ -z "$BACKUP_FILE" ]; then
  # shellcheck disable=SC2012 # نام فایل‌ها را backup.sh می‌سازد
  BACKUP_FILE="$(ls -1t "$BACKUP_DIR"/haseb-*.dump "$BACKUP_DIR"/haseb-*.dump.age \
    "$BACKUP_DIR"/haseb-*.dump.enc 2>/dev/null | head -n 1)"
  [ -n "$BACKUP_FILE" ] \
    || fail "پشتیبانی در $BACKUP_DIR پیدا نشد؛ اول ./scripts/backup.sh را اجرا کنید."
fi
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
  elif command -v pg_restore >/dev/null 2>&1 && command -v psql >/dev/null 2>&1; then
    MODE="direct"
  else
    fail "نه سرویس db در Docker در حال اجراست و نه pg_restore/psql روی سیستم نصب است."
  fi
fi
case "$MODE" in docker|direct) ;; *) fail "HASEB_DB_MODE نامعتبر است: $MODE" ;; esac

# اجرای یک کوئری روی دیتابیس مشخص و گرفتن خروجی تک‌مقداری.
# $1 = نام دیتابیس، $2 = SQL
run_sql() {
  if [ "$MODE" = "docker" ]; then
    compose exec -T db psql -U "$DB_USER" -d "$1" -v ON_ERROR_STOP=1 \
      -t -A -c "$2"
  else
    psql -h "${PGHOST:-127.0.0.1}" -p "${PGPORT:-5432}" \
      -U "$DB_USER" -d "$1" -v ON_ERROR_STOP=1 -t -A -c "$2"
  fi
}

# ۱) چک‌سام (اگر کنار فایل باشد) — مثل restore.sh.
if [ -f "$BACKUP_FILE.sha256" ]; then
  if command -v sha256sum >/dev/null 2>&1; then
    (cd "$(dirname "$BACKUP_FILE")" \
      && sha256sum -c "$(basename "$BACKUP_FILE").sha256" >/dev/null) \
      || fail "چک‌سام فایل پشتیبان درست نیست؛ تمرین بازیابی انجام نشد."
    log "چک‌سام درست است."
  else
    log "هشدار: sha256sum پیدا نشد؛ سلامت فایل بررسی نشد."
  fi
else
  log "هشدار: فایل چک‌سام کنار پشتیبان نیست؛ سلامت فایل بررسی نشد."
fi

# ۲) رمزگشایی به فایل موقت (حذف در پایان)، اگر رمزنگاری‌شده باشد.
DECRYPTED_FILE=""
# shellcheck disable=SC2317 # cleanup از trap صدا زده می‌شود
cleanup() {
  [ -n "$DECRYPTED_FILE" ] && rm -f "$DECRYPTED_FILE"
  if [ -n "${DRILL_DB:-}" ] && [ "$KEEP" -ne 1 ]; then
    run_sql postgres \
      "DROP DATABASE IF EXISTS \"$DRILL_DB\" WITH (FORCE)" >/dev/null 2>&1 \
      || log "هشدار: حذف دیتابیس موقت $DRILL_DB ناموفق بود؛ دستی حذفش کنید."
  fi
}
trap cleanup EXIT

case "$BACKUP_FILE" in
  *.dump.age)
    command -v age >/dev/null 2>&1 || fail "ابزار age نصب نیست."
    [ -n "${HASEB_BACKUP_AGE_IDENTITY_FILE:-}" ] \
      || fail "برای تمرین بازیابی .age باید HASEB_BACKUP_AGE_IDENTITY_FILE تنظیم شود."
    [ -f "$HASEB_BACKUP_AGE_IDENTITY_FILE" ] \
      || fail "فایل کلید خصوصی age پیدا نشد."
    DECRYPTED_FILE="$(mktemp "${TMPDIR:-/tmp}/haseb-drill-XXXXXX.dump")"
    chmod 600 "$DECRYPTED_FILE"
    age -d -i "$HASEB_BACKUP_AGE_IDENTITY_FILE" \
      -o "$DECRYPTED_FILE" "$BACKUP_FILE" \
      || fail "رمزگشایی age ناموفق بود؛ تمرین بازیابی انجام نشد."
    BACKUP_FILE="$DECRYPTED_FILE"
    ;;
  *.dump.enc)
    command -v openssl >/dev/null 2>&1 || fail "ابزار openssl نصب نیست."
    [ -n "${HASEB_BACKUP_PASSPHRASE_FILE:-}" ] \
      || fail "برای تمرین بازیابی .enc باید HASEB_BACKUP_PASSPHRASE_FILE تنظیم شود."
    [ -f "$HASEB_BACKUP_PASSPHRASE_FILE" ] \
      || fail "فایل رمز عبور پشتیبان پیدا نشد."
    DECRYPTED_FILE="$(mktemp "${TMPDIR:-/tmp}/haseb-drill-XXXXXX.dump")"
    chmod 600 "$DECRYPTED_FILE"
    openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 \
      -pass "file:$HASEB_BACKUP_PASSPHRASE_FILE" \
      -in "$BACKUP_FILE" -out "$DECRYPTED_FILE" \
      || fail "رمزگشایی openssl ناموفق بود (رمز عبور اشتباه؟)؛ تمرین انجام نشد."
    BACKUP_FILE="$DECRYPTED_FILE"
    ;;
esac
[ -s "$BACKUP_FILE" ] || fail "فایل پشتیبان پس از رمزگشایی خالی است."

# ۳) دیتابیس موقت با نام یکتا و محافظه‌کارانه.
DRILL_DB="haseb_restore_drill_$(date +%Y%m%d%H%M%S)_$$"
[ "$DRILL_DB" != "$DB_NAME" ] || fail "نام دیتابیس موقت با اصلی یکی شد؛ اجرا متوقف شد."
case "$DRILL_DB" in
  haseb_restore_drill_*) ;;
  *) fail "نام دیتابیس موقت معتبر نیست؛ اجرا متوقف شد." ;;
esac

log "تمرین بازیابی از: $BACKUP_FILE"
log "دیتابیس موقت: $DRILL_DB (دیتابیس اصلی «$DB_NAME» لمس نمی‌شود؛ حالت: $MODE)"

run_sql postgres "CREATE DATABASE \"$DRILL_DB\"" >/dev/null \
  || fail "ساخت دیتابیس موقت ناموفق بود (دسترسی کاربر $DB_USER را بررسی کنید)."

START_EPOCH="$(date +%s)"
if [ "$MODE" = "docker" ]; then
  if ! compose exec -T db pg_restore -U "$DB_USER" -d "$DRILL_DB" \
        --no-owner --exit-on-error < "$BACKUP_FILE"; then
    fail "بازیابی در دیتابیس موقت ناموفق بود؛ این پشتیبان قابل اتکا نیست."
  fi
else
  if ! pg_restore -h "${PGHOST:-127.0.0.1}" -p "${PGPORT:-5432}" \
         -U "$DB_USER" -d "$DRILL_DB" --no-owner --exit-on-error \
         "$BACKUP_FILE"; then
    fail "بازیابی در دیتابیس موقت ناموفق بود؛ این پشتیبان قابل اتکا نیست."
  fi
fi
DURATION=$(( $(date +%s) - START_EPOCH ))

# ۴) بررسی سلامت: جدول‌ها و رکوردهای کلیدی باید خوانا باشند.
TABLES="$(run_sql "$DRILL_DB" \
  "SELECT count(*) FROM information_schema.tables WHERE table_schema='public'")" \
  || fail "خواندن فهرست جدول‌های دیتابیس موقت ناموفق بود."
[ "${TABLES:-0}" -gt 0 ] 2>/dev/null \
  || fail "دیتابیس بازیابی‌شده هیچ جدولی ندارد؛ پشتیبان خراب است."
log "تعداد جدول‌ها: $TABLES"

for table in Products Customers SalesOrders Users AuditLogs; do
  exists="$(run_sql "$DRILL_DB" \
    "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_name='$table'")"
  if [ "$exists" = "1" ]; then
    count="$(run_sql "$DRILL_DB" "SELECT count(*) FROM \"$table\"")"
    log "  $table: $count رکورد"
  else
    log "  $table: جدول نیست (پشتیبان قدیمی‌تر از این ماژول؟)"
  fi
done

MIGRATIONS="$(run_sql "$DRILL_DB" \
  "SELECT count(*) FROM information_schema.tables WHERE table_schema='public' AND table_name='__EFMigrationsHistory'")"
if [ "$MIGRATIONS" = "1" ]; then
  LAST_MIGRATION="$(run_sql "$DRILL_DB" \
    "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1")"
  log "آخرین مهاجرت داخل پشتیبان: $LAST_MIGRATION"
fi

if [ "$KEEP" -eq 1 ]; then
  log "دیتابیس موقت نگه داشته شد (--keep): $DRILL_DB — بعد از عیب‌یابی دستی حذفش کنید."
fi

log "تمرین بازیابی موفق بود: بازیابی در ${DURATION} ثانیه انجام شد."
log "این زمان، شاهد اندازه‌گیری‌شده‌ی RTO برای همین اندازه‌ی داده است (docs/backup-recovery-fa.md)."
# نتیجه‌ی ماشین‌خوان برای ثبت در پایش/گزارش ماهانه:
printf 'restore_drill=ok duration_seconds=%s tables=%s\n' "$DURATION" "$TABLES"
exit 0
