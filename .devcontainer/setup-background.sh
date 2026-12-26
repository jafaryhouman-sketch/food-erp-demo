#!/usr/bin/env bash
# حاسب — راه‌اندازی در پس‌زمینه (سرویس‌ها + تست دود)
#
# این اسکریپت از post-create/post-start با nohup در پس‌زمینه اجرا می‌شود تا
# صفحه‌ی «Setting up your codespace» و بازشدن ویرایشگر منتظر ساخته‌شدن
# ایمیج‌های Docker و تست دود نماند. پیشرفت و نتیجه در
# haseb/smoke-report.txt نوشته می‌شود.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HASEB_DIR="$ROOT/haseb"
REPORT="$HASEB_DIR/smoke-report.txt"
MODE="${1:-create}"   # create = ساخت + تست دود | start = فقط روشن‌کردن

exec >> "$REPORT" 2>&1

echo ""
echo "--------------------------------------------------"
echo "راه‌اندازی پس‌زمینه شروع شد: $(date '+%Y-%m-%d %H:%M:%S %Z') (حالت: $MODE)"
echo "ویرایشگر نباید منتظر این مرحله بماند؛ آماده‌شدن برنامه چند دقیقه طول می‌کشد."
echo "--------------------------------------------------"

fail_report() {
  echo ""
  echo "نتیجه: FAIL ❌ — $1"
  echo "گزارش کامل: haseb/smoke-report.txt (رمزها در آن نیست)."
  exit 0
}

command -v docker >/dev/null 2>&1 || fail_report "Docker در این محیط پیدا نشد."

# انتظار محدود برای آماده‌شدن Docker (حداکثر ۳ دقیقه)؛ گیر بی‌نهایت ممنوع.
echo "در انتظار آماده‌شدن Docker..."
for _ in $(seq 1 36); do
  if timeout 10 docker info >/dev/null 2>&1; then
    echo "Docker آماده است."
    break
  fi
  sleep 5
done
timeout 10 docker info >/dev/null 2>&1 || fail_report "Docker پس از ۳ دقیقه آماده نشد."

cd "$HASEB_DIR" || fail_report "پوشه haseb پیدا نشد."

if [ "$MODE" = "start" ]; then
  echo "روشن‌کردن سرویس‌ها (db/api/web)..."
  if timeout 600 docker compose up -d; then
    timeout 30 docker compose ps || true
    echo "نتیجه: سرویس‌ها روشن شدند ✅ — سایت: تب PORTS ← پورت 5173"
  else
    timeout 30 docker compose ps || true
    fail_report "روشن‌کردن سرویس‌ها ناموفق یا بیش از ۱۰ دقیقه طول کشید."
  fi
  exit 0
fi

# حالت create: ساخت ایمیج‌ها (سقف ۲۰ دقیقه) + تست دود (سقف ۱۰ دقیقه)
echo "ساخت و روشن‌کردن سرویس‌ها (db/api/web)؛ بار اول روی ماشین ۲ هسته‌ای ممکن است ۵ تا ۱۵ دقیقه طول بکشد..."
if ! timeout 1200 docker compose up -d --build; then
  timeout 30 docker compose ps || true
  timeout 30 docker compose logs --tail=50 api || true
  fail_report "docker compose up ناموفق بود یا بیش از ۲۰ دقیقه طول کشید؛ لاگ بالا را ببینید."
fi
timeout 30 docker compose ps || true

echo ""
echo "اجرای تست دود سرتاسری (سقف ۱۰ دقیقه)..."
chmod +x scripts/smoke-test.sh scripts/backup.sh 2>/dev/null || true
if timeout 600 bash scripts/smoke-test.sh; then
  echo ""
  echo "=================================================="
  echo "نتیجه: PASS ✅ — حاسب آماده است."
  echo "سایت: تب PORTS ← پورت 5173 ← آیکون کره‌ی زمین"
  echo "ورود: نام کاربری admin — رمز در فایل haseb/.env"
  echo "گزارش: haseb/smoke-report.txt"
  echo "=================================================="
else
  timeout 30 docker compose ps || true
  timeout 30 docker compose logs --tail=50 api || true
  fail_report "تست دود ناموفق بود یا بیش از ۱۰ دقیقه طول کشید؛ قدم ناموفق و لاگ API بالا مشخص است."
fi
