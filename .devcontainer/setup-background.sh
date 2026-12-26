#!/usr/bin/env bash
# حاسب — راه‌اندازی در پس‌زمینه (سرویس‌ها + تست دود)
#
# این اسکریپت از post-create/post-start/post-attach با setsid در پس‌زمینه
# اجرا می‌شود تا صفحه‌ی «Setting up your codespace» و بازشدن ویرایشگر
# منتظر ساخته‌شدن ایمیج‌های Docker و تست دود نماند. پیشرفت و نتیجه در
# haseb/smoke-report.txt نوشته می‌شود.
#
# درس خطای 502: اگر entrypoint راه‌انداز Docker اجرا نشده باشد daemon
# روشن نیست؛ این اسکریپت خودش daemon را (docker-init.sh یا سرویس docker)
# روشن می‌کند و تا آماده‌شدن صبر می‌کند، به‌جای اینکه بعد از ۳ دقیقه
# بی‌سروصدا شکست بخورد و پورت 5173 روی 502 بماند.
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HASEB_DIR="$ROOT/haseb"
REPORT="$HASEB_DIR/smoke-report.txt"
MODE="${1:-create}"   # create = ساخت + تست دود | start = فقط روشن‌کردن
LOCK_FILE="$HASEB_DIR/.setup.lock"

# قفل: postCreate و postStart و postAttach ممکن است نزدیک هم اجرا شوند؛
# فقط یک راه‌اندازی هم‌زمان مجاز است تا دو docker compose با هم نجنگند.
exec 9>"$LOCK_FILE" 2>/dev/null || true
if command -v flock >/dev/null 2>&1; then
  if ! flock -n 9; then
    echo "راه‌اندازی حاسب همین حالا در حال اجراست؛ اجرای دوم رد شد." >> "$REPORT" 2>/dev/null || true
    exit 0
  fi
fi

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
  echo "تا وقتی این FAIL رفع نشود پورت 5173 خطای 502 می‌دهد؛ یعنی برنامه هنوز بالا نیامده است."
  exit 0
}

command -v docker >/dev/null 2>&1 || fail_report "Docker در این محیط پیدا نشد."

docker_ready() {
  timeout 10 docker info >/dev/null 2>&1
}

# روشن‌کردن daemon اگر entrypoint آن را روشن نکرده باشد.
start_docker_daemon() {
  if [ -x /usr/local/share/docker-init.sh ]; then
    echo "راه‌انداز Docker (docker-init.sh) در پس‌زمینه اجرا می‌شود..."
    if command -v sudo >/dev/null 2>&1 && sudo -n true 2>/dev/null; then
      setsid -f sudo -n /usr/local/share/docker-init.sh sleep infinity >/tmp/haseb-docker-init.log 2>&1 || true
    else
      setsid -f /usr/local/share/docker-init.sh sleep infinity >/tmp/haseb-docker-init.log 2>&1 || true
    fi
    return 0
  fi
  if command -v service >/dev/null 2>&1; then
    echo "سرویس Docker روشن می‌شود..."
    # shellcheck disable=SC2024 # لاگ عمداً با کاربر فعلی نوشته می‌شود
    service docker start >/tmp/haseb-docker-init.log 2>&1 \
      || { command -v sudo >/dev/null 2>&1 && sudo -n service docker start >>/tmp/haseb-docker-init.log 2>&1; } \
      || true
    return 0
  fi
  echo "راه‌انداز Docker پیدا نشد (نه docker-init.sh و نه سرویس docker)."
  return 1
}

# انتظار محدود برای آماده‌شدن Docker (حداکثر ۵ دقیقه) با تلاش برای
# روشن‌کردن daemon در میانه‌ی راه؛ گیر بی‌نهایت ممنوع.
echo "در انتظار آماده‌شدن Docker..."
daemon_start_tried=0
for i in $(seq 1 60); do
  if docker_ready; then
    echo "Docker آماده است."
    break
  fi
  if [ "$i" -eq 3 ] && [ "$daemon_start_tried" -eq 0 ]; then
    daemon_start_tried=1
    start_docker_daemon || true
  fi
  sleep 5
done
if ! docker_ready; then
  echo "--- آخرین خط‌های لاگ راه‌انداز Docker ---"
  tail -n 30 /tmp/haseb-docker-init.log 2>/dev/null || echo "(لاگی نیست)"
  echo "--- پایان لاگ ---"
  fail_report "Docker پس از ۵ دقیقه آماده نشد. علت محتمل: کانتینر privileged نیست یا entrypoint راه‌انداز Docker اجرا نشده است (در devcontainer.json باید overrideCommand=false و privileged=true باشد). Codespace را حذف و از شاخه‌ی implementation-v0.1 تازه بسازید تا تنظیم تازه اعمال شود."
fi

cd "$HASEB_DIR" || fail_report "پوشه haseb پیدا نشد."

# بررسی پاسخ‌دادن سایت روی 5173 (حداکثر ۳ دقیقه).
wait_for_web() {
  echo "در انتظار پاسخ‌دادن سایت روی پورت 5173..."
  for _ in $(seq 1 36); do
    if timeout 5 bash -c 'exec 3<>/dev/tcp/127.0.0.1/5173' 2>/dev/null; then
      echo "سایت روی پورت 5173 پاسخ می‌دهد ✅"
      return 0
    fi
    sleep 5
  done
  return 1
}

if [ "$MODE" = "start" ]; then
  echo "روشن‌کردن سرویس‌ها (db/api/web)..."
  if timeout 900 docker compose up -d --build; then
    timeout 30 docker compose ps || true
    if wait_for_web; then
      echo "نتیجه: سرویس‌ها روشن شدند ✅ — سایت: تب PORTS ← پورت 5173"
    else
      timeout 30 docker compose logs --tail=50 web || true
      fail_report "سرویس‌ها روشن شدند ولی سایت روی 5173 پاسخ نداد؛ لاگ web بالا را ببینید."
    fi
  else
    timeout 30 docker compose ps || true
    timeout 30 docker compose logs --tail=50 api || true
    fail_report "روشن‌کردن سرویس‌ها ناموفق یا بیش از ۱۵ دقیقه طول کشید."
  fi
  exit 0
fi

# حالت create: ساخت ایمیج‌ها (سقف ۲۰ دقیقه) + تست دود (سقف ۱۰ دقیقه)
echo "ساخت و روشن‌کردن سرویس‌ها (db/api/web)؛ بار اول روی ماشین ۲ هسته‌ای ممکن است ۵ تا ۱۵ دقیقه طول بکشد..."
if ! timeout 1200 docker compose up -d --build; then
  echo "تلاش اول ناموفق بود؛ یک بار دیگر تلاش می‌شود..."
  timeout 30 docker compose ps || true
  if ! timeout 1200 docker compose up -d --build; then
    timeout 30 docker compose ps || true
    timeout 30 docker compose logs --tail=50 api || true
    fail_report "docker compose up ناموفق بود یا بیش از ۲۰ دقیقه طول کشید؛ لاگ بالا را ببینید."
  fi
fi
timeout 30 docker compose ps || true
wait_for_web || echo "هشدار: سایت هنوز روی 5173 پاسخ نمی‌دهد؛ تست دود ادامه پیدا می‌کند."

echo ""
echo "اجرای تست دود سرتاسری (سقف ۱۰ دقیقه)..."
chmod +x scripts/smoke-test.sh scripts/backup.sh 2>/dev/null || true
if timeout 600 bash scripts/smoke-test.sh; then
  echo ""
  echo "=================================================="
  echo "نتیجه: PASS ✅ — حاسب آماده است."
  echo "سایت: تب PORTS ← پورت 5173 ← آیکون کره‌ی زمین"
  echo "یا لینک مستقیم: نشانی Codespace را با پسوند -5173.app.github.dev باز کنید."
  if grep -q '^HASEB_ADMIN_PASSWORD_SOURCE=codespaces-secret$' "$HASEB_DIR/.env" 2>/dev/null; then
    echo "ورود: نام کاربری admin — با همان رمز انتخابی خودتان در راز امن Codespaces"
  else
    echo "ورود: نام کاربری admin — رمز تصادفی در فایل haseb/.env"
  fi
  echo "گزارش: haseb/smoke-report.txt"
  echo "=================================================="
else
  timeout 30 docker compose ps || true
  timeout 30 docker compose logs --tail=50 api || true
  fail_report "تست دود ناموفق بود یا بیش از ۱۰ دقیقه طول کشید؛ قدم ناموفق و لاگ API بالا مشخص است."
fi
