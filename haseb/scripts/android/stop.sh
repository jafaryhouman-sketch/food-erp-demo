#!/bin/sh
# خاموش کردن سرور آزمایشی حاسب روی گوشی (در Termux اجرا می‌شود).
set -eu

DISTRO="${HASEB_ANDROID_DISTRO:-debian}"

proot-distro login "$DISTRO" -- \
    sh /root/food-erp-demo/haseb/scripts/android/inner/stop-inner.sh

if command -v termux-wake-unlock >/dev/null 2>&1; then
    termux-wake-unlock || true
    printf '%s\n' "قفل بیداری آزاد شد؛ گوشی می‌تواند بخوابد."
fi
