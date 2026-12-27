#!/bin/sh
# روشن کردن سرور آزمایشی حاسب روی گوشی (در Termux اجرا می‌شود).
set -eu

DISTRO="${HASEB_ANDROID_DISTRO:-debian}"
WEB_PORT="${HASEB_WEB_PORT:-8080}"

log() { printf '%s\n' "$*"; }

# جلوگیری از خوابیدن گوشی (اگر Termux:API نصب باشد).
if command -v termux-wake-lock >/dev/null 2>&1; then
    termux-wake-lock || true
    log "قفل بیداری (wakelock) فعال شد."
else
    log "هشدار: termux-wake-lock پیدا نشد؛ گوشی ممکن است بخوابد و سرور قطع شود."
    log "برنامه Termux:API را نصب کنید و در Termux بزنید: pkg install termux-api"
fi

proot-distro login "$DISTRO" -- \
    sh /root/food-erp-demo/haseb/scripts/android/inner/start-inner.sh

# نشانی شبکه محلی گوشی
lan_ip=""
if command -v ip >/dev/null 2>&1; then
    lan_ip="$(ip -4 addr show wlan0 2>/dev/null \
        | sed -n 's/.*inet \([0-9.]*\)\/.*/\1/p' | head -n 1)"
fi
if [ -z "$lan_ip" ] && command -v hostname >/dev/null 2>&1; then
    lan_ip="$(hostname -I 2>/dev/null | awk '{print $1}')"
fi

log ""
if [ -n "$lan_ip" ]; then
    log "حاسب روشن است. از دستگاه‌های دیگرِ همین Wi-Fi این نشانی را باز کنید:"
    log "  http://$lan_ip:$WEB_PORT"
else
    log "حاسب روشن است ولی نشانی IP گوشی پیدا نشد؛ در تنظیمات Wi-Fi گوشی"
    log "نشانی IP را ببینید و http://<IP>:$WEB_PORT را باز کنید."
fi
log "هشدار: فقط شبکه محلی؛ این پورت را از اینترنت باز نکنید (Port Forwarding ممنوع)."
log "گوشی باید به شارژر وصل بماند و بهینه‌سازی باتری Termux خاموش باشد."
