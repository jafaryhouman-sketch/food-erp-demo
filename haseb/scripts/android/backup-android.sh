#!/bin/sh
# پشتیبان دیتابیس حاسب روی گوشی (در Termux اجرا می‌شود).
# اگر دسترسی حافظه مشترک داده شده باشد (termux-setup-storage)، یک کپی هم
# در پوشه haseb-backups حافظه گوشی گذاشته می‌شود تا به جای امن منتقلش کنید.
set -eu

DISTRO="${HASEB_ANDROID_DISTRO:-debian}"

if [ -d "$HOME/storage/shared" ]; then
    proot-distro login "$DISTRO" \
        --bind "$HOME/storage/shared:/mnt/shared" -- \
        env HASEB_BACKUP_SHARED_DIR=/mnt/shared \
        sh /root/food-erp-demo/haseb/scripts/android/inner/backup-inner.sh
else
    printf '%s\n' "هشدار: دسترسی حافظه مشترک نیست؛ پشتیبان فقط داخل دبیان می‌ماند."
    printf '%s\n' "برای فعال‌سازی در Termux بزنید: termux-setup-storage"
    proot-distro login "$DISTRO" -- \
        sh /root/food-erp-demo/haseb/scripts/android/inner/backup-inner.sh
fi
