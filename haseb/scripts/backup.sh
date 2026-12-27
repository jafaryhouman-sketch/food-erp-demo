#!/usr/bin/env bash
# حاسب — پشتیبان‌گیری از دیتابیس PostgreSQL (سخت‌سازی فاز B)
#
# استفاده:
#   ./scripts/backup.sh
#
# دو حالت دارد و خودش تشخیص می‌دهد:
#   ۱) Docker: اگر سرویس db در Docker Compose در حال اجرا باشد، pg_dump
#      داخل همان کانتینر اجرا می‌شود (حالت معمول سرور و Codespaces).
#   ۲) مستقیم: اگر Docker در دسترس نباشد ولی pg_dump روی سیستم نصب باشد،
#      با متغیرهای محیطی به دیتابیس وصل می‌شود.
# با HASEB_DB_MODE=docker یا HASEB_DB_MODE=direct می‌توانید حالت را تحمیل کنید.
#
# متغیرهای محیطی (همه اختیاری):
#   HASEB_BACKUP_DIR            پوشه‌ی پشتیبان‌ها (پیش‌فرض: haseb/backups)
#   HASEB_BACKUP_RETENTION_DAYS حذف پشتیبان‌های قدیمی‌تر از این روز (پیش‌فرض ۱۴؛ ۰ یعنی خاموش)
#   HASEB_BACKUP_RETENTION_COUNT نگه‌داشتن حداکثر این تعداد پشتیبان (پیش‌فرض ۳۰؛ ۰ یعنی خاموش)
#   HASEB_COMPOSE_FILE          فایل compose (پیش‌فرض: اگر .env.production باشد
#                               docker-compose.prod.yml وگرنه docker-compose.yml)
#   HASEB_ENV_FILE              فایل env متناظر (پیش‌فرض: .env.production یا .env)
#   POSTGRES_DB / POSTGRES_USER نام دیتابیس و کاربر (پیش‌فرض: از فایل env یا haseb)
#   حالت مستقیم: PGHOST (پیش‌فرض 127.0.0.1)، PGPORT (پیش‌فرض 5432)،
#   PGPASSWORD (فقط از محیط خوانده می‌شود و هرگز چاپ نمی‌شود)
#
# رمزنگاری اختیاری (پیشنهادشده برای کپی برون‌سروری):
#   HASEB_BACKUP_ENCRYPT=age     + HASEB_BACKUP_AGE_RECIPIENT=age1...
#                                (یا HASEB_BACKUP_AGE_RECIPIENT_FILE)
#   HASEB_BACKUP_ENCRYPT=openssl + HASEB_BACKUP_PASSPHRASE_FILE=/path/pass
# خروجی رمزنگاری‌شده .dump.age یا .dump.enc است و چک‌سام روی همان
# فایل رمزنگاری‌شده ساخته می‌شود. کلید خصوصی/رمز عبور را جدا از
# پشتیبان نگه دارید؛ بدون آن بازیابی ممکن نیست.
#
# خروجی: فایل haseb-YYYYMMDD-HHMMSS.dump (قالب custom خود PostgreSQL) و
# فایل هم‌نام با پسوند .sha256 برای بررسی سلامت فایل هنگام بازیابی.
# رمز دیتابیس در هیچ خروجی‌ای چاپ نمی‌شود.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HASEB_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
BACKUP_DIR="${HASEB_BACKUP_DIR:-$HASEB_DIR/backups}"
RETENTION_DAYS="${HASEB_BACKUP_RETENTION_DAYS:-14}"
RETENTION_COUNT="${HASEB_BACKUP_RETENTION_COUNT:-30}"

log() { printf '%s\n' "$*"; }
fail() { printf 'خطا: %s\n' "$*" >&2; exit 1; }

# خواندن یک مقدار از فایل env بدون اجرای آن (بدون source، برای امنیت).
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

# انتخاب فایل‌های compose و env: تولیدی اگر .env.production وجود داشته باشد.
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

# تشخیص حالت: Docker اگر سرویس db در حال اجرا باشد.
MODE="${HASEB_DB_MODE:-auto}"
if [ "$MODE" = "auto" ]; then
  if command -v docker >/dev/null 2>&1 \
     && [ -n "$(compose ps --status running -q db 2>/dev/null || true)" ]; then
    MODE="docker"
  elif command -v pg_dump >/dev/null 2>&1; then
    MODE="direct"
  else
    fail "نه سرویس db در Docker در حال اجراست و نه pg_dump روی سیستم نصب است. اول سیستم را بالا بیاورید (راهنما: docs/operations-fa.md) یا HASEB_DB_MODE را تنظیم کنید."
  fi
fi

mkdir -p "$BACKUP_DIR"
TIMESTAMP="$(date +%Y%m%d-%H%M%S)"
BACKUP_FILE="$BACKUP_DIR/haseb-$TIMESTAMP.dump"
# اگر در همان ثانیه پشتیبان دیگری ساخته شده باشد، روی آن نمی‌نویسیم.
if [ -e "$BACKUP_FILE" ]; then
  BACKUP_FILE="$BACKUP_DIR/haseb-$TIMESTAMP-$$.dump"
fi
TMP_FILE="$BACKUP_FILE.partial"
trap 'rm -f "$TMP_FILE"' EXIT

log "پشتیبان‌گیری از دیتابیس «$DB_NAME» (حالت: $MODE) ..."

if [ "$MODE" = "docker" ]; then
  command -v docker >/dev/null 2>&1 || fail "docker پیدا نشد."
  # بررسی دسترسی‌پذیری دیتابیس پیش از شروع، با پیام روشن.
  if ! compose exec -T db pg_isready -U "$DB_USER" -d "$DB_NAME" >/dev/null 2>&1; then
    fail "دیتابیس در Docker پاسخ نمی‌دهد. وضعیت را بررسی کنید: docker compose -f $COMPOSE_FILE ps"
  fi
  # خروجی pg_dump مستقیم به فایل موقت می‌رود؛ رمز داخل کانتینر می‌ماند.
  if ! compose exec -T db pg_dump -U "$DB_USER" -d "$DB_NAME" -Fc > "$TMP_FILE"; then
    fail "pg_dump داخل کانتینر db ناموفق بود؛ پشتیبانی ساخته نشد."
  fi
elif [ "$MODE" = "direct" ]; then
  command -v pg_dump >/dev/null 2>&1 || fail "pg_dump روی سیستم نصب نیست (بسته‌ی postgresql-client)."
  export PGHOST="${PGHOST:-127.0.0.1}"
  export PGPORT="${PGPORT:-5432}"
  if command -v pg_isready >/dev/null 2>&1; then
    if ! pg_isready -h "$PGHOST" -p "$PGPORT" -U "$DB_USER" -d "$DB_NAME" >/dev/null 2>&1; then
      fail "دیتابیس روی $PGHOST:$PGPORT پاسخ نمی‌دهد؛ پشتیبانی ساخته نشد."
    fi
  fi
  # رمز فقط از PGPASSWORD محیط خوانده می‌شود و چاپ نمی‌شود.
  if ! pg_dump -h "$PGHOST" -p "$PGPORT" -U "$DB_USER" -d "$DB_NAME" -Fc -f "$TMP_FILE"; then
    fail "pg_dump ناموفق بود؛ پشتیبانی ساخته نشد."
  fi
else
  fail "HASEB_DB_MODE نامعتبر است: $MODE (فقط docker یا direct یا auto)"
fi

[ -s "$TMP_FILE" ] || fail "فایل پشتیبان خالی است؛ چیزی ذخیره نشد."
mv "$TMP_FILE" "$BACKUP_FILE"
trap - EXIT

# رمزنگاری اختیاری: فایل خام فقط بعد از موفقیت رمزنگاری حذف می‌شود.
ENCRYPT="${HASEB_BACKUP_ENCRYPT:-}"
if [ -n "$ENCRYPT" ]; then
  case "$ENCRYPT" in
    age)
      command -v age >/dev/null 2>&1 || fail "ابزار age نصب نیست."
      if [ -n "${HASEB_BACKUP_AGE_RECIPIENT_FILE:-}" ]; then
        [ -f "$HASEB_BACKUP_AGE_RECIPIENT_FILE" ] || fail "فایل گیرنده‌ی age پیدا نشد."
        age -R "$HASEB_BACKUP_AGE_RECIPIENT_FILE" -o "$BACKUP_FILE.age.partial" "$BACKUP_FILE" \
          || fail "رمزنگاری age ناموفق بود؛ فایل خام نگه داشته شد: $BACKUP_FILE"
      elif [ -n "${HASEB_BACKUP_AGE_RECIPIENT:-}" ]; then
        age -r "$HASEB_BACKUP_AGE_RECIPIENT" -o "$BACKUP_FILE.age.partial" "$BACKUP_FILE" \
          || fail "رمزنگاری age ناموفق بود؛ فایل خام نگه داشته شد: $BACKUP_FILE"
      else
        fail "برای age باید HASEB_BACKUP_AGE_RECIPIENT یا HASEB_BACKUP_AGE_RECIPIENT_FILE تنظیم شود."
      fi
      mv "$BACKUP_FILE.age.partial" "$BACKUP_FILE.age"
      rm -f "$BACKUP_FILE"
      BACKUP_FILE="$BACKUP_FILE.age"
      ;;
    openssl)
      command -v openssl >/dev/null 2>&1 || fail "ابزار openssl نصب نیست."
      [ -n "${HASEB_BACKUP_PASSPHRASE_FILE:-}" ] || fail "برای openssl باید HASEB_BACKUP_PASSPHRASE_FILE (فایل رمز عبور، chmod 600) تنظیم شود؛ رمز در خط فرمان داده نمی‌شود."
      [ -f "$HASEB_BACKUP_PASSPHRASE_FILE" ] || fail "فایل رمز عبور پشتیبان پیدا نشد."
      openssl enc -aes-256-cbc -pbkdf2 -iter 200000 -salt \
        -pass "file:$HASEB_BACKUP_PASSPHRASE_FILE" \
        -in "$BACKUP_FILE" -out "$BACKUP_FILE.enc.partial" \
        || fail "رمزنگاری openssl ناموفق بود؛ فایل خام نگه داشته شد: $BACKUP_FILE"
      mv "$BACKUP_FILE.enc.partial" "$BACKUP_FILE.enc"
      rm -f "$BACKUP_FILE"
      BACKUP_FILE="$BACKUP_FILE.enc"
      ;;
    *) fail "HASEB_BACKUP_ENCRYPT نامعتبر است: $ENCRYPT (فقط age یا openssl یا خالی)" ;;
  esac
  log "پشتیبان رمزنگاری شد ($ENCRYPT): $BACKUP_FILE"
fi

# چک‌سام برای تشخیص خرابی/دست‌کاری فایل هنگام بازیابی.
if command -v sha256sum >/dev/null 2>&1; then
  (cd "$BACKUP_DIR" && sha256sum "$(basename "$BACKUP_FILE")" > "$(basename "$BACKUP_FILE").sha256")
elif command -v shasum >/dev/null 2>&1; then
  (cd "$BACKUP_DIR" && shasum -a 256 "$(basename "$BACKUP_FILE")" > "$(basename "$BACKUP_FILE").sha256")
else
  log "هشدار: sha256sum پیدا نشد؛ فایل چک‌سام ساخته نشد."
fi

SIZE="$(du -h "$BACKUP_FILE" | cut -f1)"
log "پشتیبان ساخته شد: $BACKUP_FILE ($SIZE)"

# پاک‌سازی پشتیبان‌های قدیمی (فقط فایل‌های haseb-*.dump همین پوشه).
prune() {
  local old
  if [ "$RETENTION_DAYS" -gt 0 ] 2>/dev/null; then
    find "$BACKUP_DIR" -maxdepth 1 \( -name 'haseb-*.dump' -o -name 'haseb-*.dump.age' -o -name 'haseb-*.dump.enc' \) -type f \
      -mtime "+$RETENTION_DAYS" -print | while IFS= read -r old; do
        log "حذف پشتیبان قدیمی (بیش از $RETENTION_DAYS روز): $old"
        rm -f "$old" "$old.sha256"
      done
  fi
  if [ "$RETENTION_COUNT" -gt 0 ] 2>/dev/null; then
    # جدیدترین‌ها می‌مانند؛ بقیه حذف می‌شوند. تازه‌ترین پشتیبان هرگز حذف نمی‌شود.
    # shellcheck disable=SC2012 # نام فایل‌ها را خودمان می‌سازیم (تاریخ و پسوند ثابت)
    { ls -1t "$BACKUP_DIR"/haseb-*.dump "$BACKUP_DIR"/haseb-*.dump.age "$BACKUP_DIR"/haseb-*.dump.enc 2>/dev/null || true; } | tail -n "+$((RETENTION_COUNT + 1))" \
      | while IFS= read -r old; do
          [ "$old" = "$BACKUP_FILE" ] && continue
          log "حذف پشتیبان اضافی (بیش از $RETENTION_COUNT عدد): $old"
          rm -f "$old" "$old.sha256"
        done
  fi
}
prune

log "تمام شد. این فایل را به جایی بیرون از همین سرور هم کپی کنید (راهنما: docs/operations-fa.md)."
