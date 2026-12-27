#!/bin/sh
# وضعیت سرور آزمایشی حاسب روی گوشی (در Termux اجرا می‌شود).
set -eu

DISTRO="${HASEB_ANDROID_DISTRO:-debian}"
WEB_PORT="${HASEB_WEB_PORT:-8080}"

status_code=0
proot-distro login "$DISTRO" -- \
    sh /root/food-erp-demo/haseb/scripts/android/inner/status-inner.sh \
    || status_code=$?

lan_ip=""
if command -v ip >/dev/null 2>&1; then
    lan_ip="$(ip -4 addr show wlan0 2>/dev/null \
        | sed -n 's/.*inet \([0-9.]*\)\/.*/\1/p' | head -n 1)"
fi
if [ -n "$lan_ip" ]; then
    printf 'نشانی شبکه محلی: http://%s:%s\n' "$lan_ip" "$WEB_PORT"
fi
exit "$status_code"
