#!/usr/bin/env bash
# حاسب — بالا آوردن خودکار سرویس‌ها در هر روشن‌شدن Codespace.
# اگر haseb/.env نباشد کاری نمی‌کند (راه‌اندازی اولیه با post-create است).
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [ -f "$ROOT/haseb/.env" ] && command -v docker >/dev/null 2>&1; then
  echo "حاسب: روشن‌کردن خودکار سرویس‌ها (db/api/web)..."
  (cd "$ROOT/haseb" && docker compose up -d) || \
    echo "حاسب: روشن‌کردن خودکار ناموفق بود؛ haseb/smoke-report.txt و لاگ‌ها را ببینید."
fi
