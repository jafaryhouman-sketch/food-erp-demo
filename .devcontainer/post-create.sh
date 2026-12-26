#!/usr/bin/env bash
# حاسب — راه‌اندازی خودکار Codespace (بدون دستور دستی)
#
# هنگام ساخته‌شدن Codespace خودکار اجرا می‌شود و باید سریع برگردد تا
# صفحه‌ی «Setting up your codespace» قفل نشود:
#   ۱) اگر haseb/.env نباشد ساخته می‌شود. رمز مدیر اگر راز امن Codespaces
#      با نام HASEB_ADMIN_PASSWORD تنظیم شده باشد همان رمز انتخابی کاربر
#      است؛ وگرنه رمز تصادفی قوی ساخته می‌شود. اگر .env باشد مقدارهای
#      موجود هرگز بازنویسی نمی‌شوند؛ فقط کلیدهای خالی پر می‌شوند.
#   ۲) ساخت سرویس‌های Docker و تست دود با setsid در پس‌زمینه اجرا می‌شود
#      (.devcontainer/setup-background.sh) و گزارش در
#      haseb/smoke-report.txt نوشته می‌شود.
#
# رمزها در گزارش چاپ نمی‌شوند. رمز انتخابی فقط از محیط Codespace خوانده
# و در haseb/.env با مجوز 600 ذخیره می‌شود؛ هرگز در Git یا گزارش نمی‌رود.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HASEB_DIR="$ROOT/haseb"
ENV_FILE="$HASEB_DIR/.env"
REPORT="$HASEB_DIR/smoke-report.txt"

# همه‌ی خروجی هم در ترمینال دیده می‌شود هم در گزارش ذخیره می‌شود.
exec >> "$REPORT" 2>&1

echo "=================================================="
echo "حاسب — راه‌اندازی خودکار Codespace"
echo "تاریخ: $(date '+%Y-%m-%d %H:%M:%S %Z')"
echo "=================================================="

fail_report() {
  echo ""
  echo "نتیجه: FAIL ❌ — $1"
  echo "گزارش کامل: haseb/smoke-report.txt"
  echo "این فایل را برای بررسی بفرستید (رمزها در آن نیست)."
  # خروج موفق تا بازشدن Codespace متوقف نشود؛ خطا در گزارش روشن است.
  exit 0
}

command -v docker >/dev/null 2>&1 || fail_report "Docker در این محیط پیدا نشد."
command -v openssl >/dev/null 2>&1 || fail_report "openssl پیدا نشد؛ ساخت رمز ممکن نیست."

# راز امن کاربر در GitHub Settings ← Codespaces ← Codespaces secrets.
# مقدارش فقط در همین متغیر می‌ماند و هیچ‌جا چاپ یا لاگ نمی‌شود.
USER_ADMIN_PASSWORD="${HASEB_ADMIN_PASSWORD:-}"
ADMIN_PASSWORD_SOURCE="generated"
ADMIN_MUST_CHANGE="true"

validate_user_admin_password() {
  local value="$1"
  if [ "${#value}" -lt 10 ] || [ "${#value}" -gt 128 ]; then
    fail_report "رمز انتخابی مدیر (راز HASEB_ADMIN_PASSWORD) باید بین ۱۰ تا ۱۲۸ نویسه باشد. مقدار راز را در GitHub Settings ← Codespaces ← Codespaces secrets اصلاح کنید، این Codespace را حذف کنید و از شاخه‌ی implementation-v0.1 تازه بسازید. مقدار رمز در این گزارش چاپ نشده است."
  fi
  case "$value" in
    *[A-Za-z]*) ;;
    *) fail_report "رمز انتخابی مدیر باید دست‌کم یک حرف انگلیسی داشته باشد. راز HASEB_ADMIN_PASSWORD را در تنظیمات Codespaces اصلاح کنید، این Codespace را حذف کنید و تازه بسازید." ;;
  esac
  case "$value" in
    *[0-9]*) ;;
    *) fail_report "رمز انتخابی مدیر باید دست‌کم یک رقم داشته باشد. راز HASEB_ADMIN_PASSWORD را در تنظیمات Codespaces اصلاح کنید، این Codespace را حذف کنید و تازه بسازید." ;;
  esac
  case "$value" in
    *[[:space:]]*|*'$'*|*'`'*|*'"'*|*"'"*|*'#'*|*\\*)
      fail_report "رمز انتخابی مدیر نباید فاصله یا نویسه‌های ویژه‌ی دلار، بک‌تیک، گیومه، آپاستروف، هشتگ یا بک‌اسلش داشته باشد تا در فایل تنظیمات سالم ذخیره شود. راز HASEB_ADMIN_PASSWORD را اصلاح کنید، این Codespace را حذف کنید و تازه بسازید." ;;
  esac
  if [ "$(printf '%s' "$value" | tr '[:upper:]' '[:lower:]')" = "admin" ]; then
    fail_report "رمز انتخابی مدیر نباید با نام کاربری admin یکی باشد. راز HASEB_ADMIN_PASSWORD را اصلاح کنید، این Codespace را حذف کنید و تازه بسازید."
  fi
}

if [ -n "$USER_ADMIN_PASSWORD" ]; then
  validate_user_admin_password "$USER_ADMIN_PASSWORD"
  ADMIN_PASSWORD_SOURCE="codespaces-secret"
  # رمز را خود کاربر انتخاب کرده و می‌داند؛ تغییر اجباری اولین ورود لازم
  # نیست و تست دود هم نباید آن را با رمز ناشناخته عوض کند.
  ADMIN_MUST_CHANGE="false"
  echo "رمز انتخابی مدیر از راز امن Codespaces دریافت شد (مقدار چاپ نمی‌شود)."
else
  echo "راز HASEB_ADMIN_PASSWORD تنظیم نشده است؛ رمز مدیر تصادفی ساخته می‌شود."
fi

read_env_value() {
  local key="$1"
  [ -f "$ENV_FILE" ] || return 0
  grep -E "^[[:space:]]*${key}=" "$ENV_FILE" | tail -n 1 | cut -d= -f2- || true
}

# پر کردن یک کلید فقط اگر خالی یا غایب باشد؛ مقدار موجود هرگز عوض نمی‌شود.
fill_if_empty() {
  local key="$1" value="$2" current
  current="$(read_env_value "$key")"
  if [ -n "$current" ]; then
    return 0
  fi
  if grep -qE "^[[:space:]]*${key}=" "$ENV_FILE" 2>/dev/null; then
    # جایگزینی خط موجود بدون افشای مقدار در خروجی
    local tmp="$ENV_FILE.tmp"
    grep -vE "^[[:space:]]*${key}=" "$ENV_FILE" > "$tmp" || true
    printf '%s=%s\n' "$key" "$value" >> "$tmp"
    chmod 600 "$tmp"
    mv "$tmp" "$ENV_FILE"
  else
    printf '%s=%s\n' "$key" "$value" >> "$ENV_FILE"
  fi
  echo "کلید $key در haseb/.env تنظیم شد (مقدار چاپ نمی‌شود)."
}

# --- قدم ۱: فایل تنظیمات ---
if [ ! -f "$ENV_FILE" ]; then
  # اگر volume دیتابیس از قبل هست ولی .env نیست، رمز تازه با دیتابیس
  # موجود نمی‌خواند و داده در خطر است؛ حدس نمی‌زنیم و متوقف می‌شویم.
  if timeout 20 docker volume ls --format '{{.Name}}' 2>/dev/null | grep -q 'haseb_db'; then
    fail_report "volume دیتابیس قبلی وجود دارد ولی haseb/.env نیست. برای حفاظت از داده متوقف شدم: رمز قبلی دیتابیس را در haseb/.env (کلید POSTGRES_PASSWORD) برگردانید و دوباره راه‌اندازی کنید. هرگز volume را حذف نکنید."
  fi
  echo "فایل haseb/.env نیست؛ ساخته می‌شود..."
  if [ "$ADMIN_PASSWORD_SOURCE" = "codespaces-secret" ]; then
    admin_password="$USER_ADMIN_PASSWORD"
  else
    admin_password="Haseb-$(openssl rand -hex 12)9"
  fi
  umask 077
  {
    printf '%s\n' '# ساخته‌شده خودکار توسط .devcontainer/post-create.sh — این فایل را کامیت نکنید.'
    printf '%s\n' 'POSTGRES_DB=haseb'
    printf '%s\n' 'POSTGRES_USER=haseb'
    printf 'POSTGRES_PASSWORD=%s\n' "$(openssl rand -hex 24)"
    printf 'HASEB_JWT_SIGNING_KEY=%s\n' "$(openssl rand -base64 48)"
    printf '%s\n' 'HASEB_ADMIN_USERNAME=admin'
    printf 'HASEB_ADMIN_PASSWORD=%s\n' "$admin_password"
    printf 'HASEB_ADMIN_PASSWORD_SOURCE=%s\n' "$ADMIN_PASSWORD_SOURCE"
    printf 'HASEB_ADMIN_MUST_CHANGE_PASSWORD=%s\n' "$ADMIN_MUST_CHANGE"
  } > "$ENV_FILE"
  chmod 600 "$ENV_FILE"
  unset admin_password
  if [ "$ADMIN_PASSWORD_SOURCE" = "codespaces-secret" ]; then
    echo "haseb/.env ساخته شد. ورود مدیر: admin با همان رمز انتخابی خودتان."
  else
    echo "haseb/.env ساخته شد. نام کاربری مدیر: admin — رمز تصادفی در همان فایل است."
  fi
else
  echo "haseb/.env از قبل هست؛ دست نمی‌خورد (فقط کلیدهای خالی پر می‌شوند)."
  # رمز دیتابیس موجود هرگز خودکار عوض نمی‌شود.
  if [ -z "$(read_env_value POSTGRES_PASSWORD)" ]; then
    fail_report "POSTGRES_PASSWORD در haseb/.env خالی است. اگر دیتابیس قبلی دارید همان رمز قبلی را بگذارید؛ اگر اولین اجراست یک رمز قوی بگذارید."
  fi
  fill_if_empty HASEB_JWT_SIGNING_KEY "$(openssl rand -base64 48)"
  fill_if_empty HASEB_ADMIN_USERNAME "admin"
  if [ -z "$(read_env_value HASEB_ADMIN_PASSWORD)" ]; then
    if [ "$ADMIN_PASSWORD_SOURCE" = "codespaces-secret" ]; then
      fill_if_empty HASEB_ADMIN_PASSWORD "$USER_ADMIN_PASSWORD"
    else
      fill_if_empty HASEB_ADMIN_PASSWORD "Haseb-$(openssl rand -hex 12)9"
    fi
    fill_if_empty HASEB_ADMIN_PASSWORD_SOURCE "$ADMIN_PASSWORD_SOURCE"
    fill_if_empty HASEB_ADMIN_MUST_CHANGE_PASSWORD "$ADMIN_MUST_CHANGE"
  else
    # رمز موجود هرگز با راز تازه بازنویسی نمی‌شود؛ مدیر ساخته‌شده در
    # دیتابیس هم با تغییر .env عوض نمی‌شود.
    if [ "$ADMIN_PASSWORD_SOURCE" = "codespaces-secret" ] \
       && [ "$(read_env_value HASEB_ADMIN_PASSWORD_SOURCE)" != "codespaces-secret" ]; then
      echo "هشدار: haseb/.env از قبل رمز مدیر دارد؛ رمز انتخابی تازه روی این Codespace اعمال نشد."
      echo "برای استفاده از رمز انتخابی، این Codespace را حذف و از implementation-v0.1 تازه بسازید."
    fi
    fill_if_empty HASEB_ADMIN_PASSWORD_SOURCE "generated"
    fill_if_empty HASEB_ADMIN_MUST_CHANGE_PASSWORD "true"
  fi
fi

# --- قدم ۲: راه‌اندازی در پس‌زمینه و برگشت فوری ---
echo ""
echo "تنظیمات آماده است. ساخت سرویس‌ها و تست دود در پس‌زمینه ادامه پیدا می‌کند؛"
echo "ویرایشگر همین حالا باز می‌شود. پیشرفت: haseb/smoke-report.txt"
echo "وقتی در گزارش PASS آمد، سایت از تب PORTS پورت 5173 باز می‌شود."
unset USER_ADMIN_PASSWORD HASEB_ADMIN_PASSWORD
setsid -f bash "$ROOT/.devcontainer/setup-background.sh" create >/dev/null 2>&1 </dev/null
echo "راه‌اندازی پس‌زمینه شروع شد (جلسه‌ی جدا با setsid تا با پایان این دستور کشته نشود)."
exit 0
