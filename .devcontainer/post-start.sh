#!/usr/bin/env bash
# حاسب — بالا آوردن خودکار سرویس‌ها در هر روشن‌شدن Codespace، در پس‌زمینه
# تا بازشدن ویرایشگر منتظر Docker نماند.
# اگر haseb/.env نباشد کاری نمی‌کند (راه‌اندازی اولیه با post-create است).
set -uo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [ -f "$ROOT/haseb/.env" ] && command -v docker >/dev/null 2>&1; then
  echo "حاسب: روشن‌کردن سرویس‌ها در پس‌زمینه شروع شد؛ پیشرفت در haseb/smoke-report.txt"
  setsid -f bash "$ROOT/.devcontainer/setup-background.sh" start >/dev/null 2>&1 </dev/null
fi
exit 0
