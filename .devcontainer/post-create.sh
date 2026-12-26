#!/usr/bin/env bash
# حاسب — راه‌اندازی خودکار Codespace (بدون دستور دستی)
#
# هنگام ساخته‌شدن Codespace خودکار اجرا می‌شود و باید سریع برگردد تا
# صفحه‌ی «Setting up your codespace» قفل نشود:
#   ۱) اگر haseb/.env نباشد، با رمزهای تصادفی قوی ساخته می‌شود
#      (اگر .env باشد هرگز دست نمی‌خورد؛ فقط کلیدهای خالی پر می‌شوند).
#   ۲) ساخت سرویس‌های Docker و تست دود با setsid در پس‌زمینه اجرا می‌شود
#      (.devcontainer/setup-background.sh) و گزارش در
#      haseb/smoke-report.txt نوشته می‌شود.
#
# رمزها در گزارش چاپ نمی‌شوند؛ رمز مدیر در خود haseb/.env است.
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
  echo "فایل haseb/.env نیست؛ با رمزهای تصادفی ساخته می‌شود..."
  umask 077
  cat > "$ENV_FILE" <<EOF
# ساخته‌شده خودکار توسط .devcontainer/post-create.sh — این فایل را کامیت نکنید.
POSTGRES_DB=haseb
POSTGRES_USER=haseb
POSTGRES_PASSWORD=$(openssl rand -hex 24)
HASEB_JWT_SIGNING_KEY=$(openssl rand -base64 48)
HASEB_ADMIN_USERNAME=admin
HASEB_ADMIN_PASSWORD=Haseb-$(openssl rand -hex 12)9
EOF
  chmod 600 "$ENV_FILE"
  echo "haseb/.env ساخته شد. نام کاربری مدیر: admin — رمز در همان فایل است."
else
  echo "haseb/.env از قبل هست؛ دست نمی‌خورد (فقط کلیدهای خالی پر می‌شوند)."
  # رمز دیتابیس موجود هرگز خودکار عوض نمی‌شود.
  if [ -z "$(read_env_value POSTGRES_PASSWORD)" ]; then
    fail_report "POSTGRES_PASSWORD در haseb/.env خالی است. اگر دیتابیس قبلی دارید همان رمز قبلی را بگذارید؛ اگر اولین اجراست یک رمز قوی بگذارید."
  fi
  fill_if_empty HASEB_JWT_SIGNING_KEY "$(openssl rand -base64 48)"
  fill_if_empty HASEB_ADMIN_USERNAME "admin"
  fill_if_empty HASEB_ADMIN_PASSWORD "Haseb-$(openssl rand -hex 12)9"
fi

# --- قدم ۲: راه‌اندازی در پس‌زمینه و برگشت فوری ---
echo ""
echo "تنظیمات آماده است. ساخت سرویس‌ها و تست دود در پس‌زمینه ادامه پیدا می‌کند؛"
echo "ویرایشگر همین حالا باز می‌شود. پیشرفت: haseb/smoke-report.txt"
echo "وقتی در گزارش PASS آمد، سایت از تب PORTS پورت 5173 باز می‌شود."
setsid -f bash "$ROOT/.devcontainer/setup-background.sh" create >/dev/null 2>&1 </dev/null
echo "راه‌اندازی پس‌زمینه شروع شد (جلسه‌ی جدا با setsid تا با پایان این دستور کشته نشود)."
exit 0
