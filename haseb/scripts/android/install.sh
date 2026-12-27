#!/bin/sh
# نصب سرور آزمایشی حاسب روی گوشی اندرویدی — این اسکریپت در Termux اجرا می‌شود.
# Docker روی اندروید اجرا نمی‌شود؛ به‌جای آن دبیان داخل proot می‌نشیند و
# PostgreSQL + API + وب آنجا اجرا می‌شوند. فقط برای آزمایش با داده نمونه است.
# اجرای دوباره امن است: رازها و دیتابیس موجود حفظ می‌شوند، کد تازه می‌شود.
set -eu

DISTRO="${HASEB_ANDROID_DISTRO:-debian}"
REPO_URL="${HASEB_REPO_URL:-https://github.com/jafaryhouman-sketch/food-erp-demo.git}"
REPO_BRANCH="${HASEB_REPO_BRANCH:-implementation-v0.1}"

log() { printf '%s\n' "$*"; }
die() { printf 'خطا: %s\n' "$*" >&2; exit 1; }

if [ -z "${PREFIX:-}" ] || [ ! -d "${PREFIX:-/nonexistent}" ]; then
    die "این اسکریپت باید داخل Termux روی گوشی اجرا شود، نه روی رایانه."
fi
case "$(uname -m)" in
    aarch64|arm64) ;;
    *) die "این بسته برای گوشی ARM64 است؛ معماری فعلی: $(uname -m)" ;;
esac

log "== نصب ابزارهای Termux =="
log "ممکن است ۲۰ تا ۶۰ دقیقه طول بکشد و چند گیگابایت فضا بگیرد."
log "گوشی را به شارژر وصل کنید و Wi-Fi را روشن نگه دارید."
pkg update -y
pkg install -y proot-distro git curl

if [ -d "$PREFIX/var/lib/proot-distro/installed-rootfs/$DISTRO" ]; then
    log "دبیان از قبل نصب است."
else
    log "== نصب دبیان داخل proot =="
    proot-distro install "$DISTRO"
fi

log "== نصب حاسب داخل دبیان (رمز مدیر را همان‌جا خودتان انتخاب می‌کنید) =="
# کد داخل دبیان clone می‌شود تا اسکریپت‌های داخلی از همان نسخه باشند.
proot-distro login "$DISTRO" -- sh -c '
set -eu
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends git ca-certificates >/dev/null
if [ -d /root/food-erp-demo/.git ]; then
    git -C /root/food-erp-demo fetch --depth 1 origin "'"$REPO_BRANCH"'"
    git -C /root/food-erp-demo checkout -B "'"$REPO_BRANCH"'" "origin/'"$REPO_BRANCH"'"
else
    git clone --depth 1 --branch "'"$REPO_BRANCH"'" "'"$REPO_URL"'" /root/food-erp-demo
fi
exec sh /root/food-erp-demo/haseb/scripts/android/inner/install-inner.sh
'

# راه‌اندازی خودکار بعد از روشن شدن گوشی (اگر برنامه Termux:Boot نصب باشد).
BOOT_DIR="$HOME/.termux/boot"
SCRIPT_DIR="$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)"
if [ -f "$SCRIPT_DIR/termux-boot-start-haseb.sh" ]; then
    mkdir -p "$BOOT_DIR"
    cp "$SCRIPT_DIR/termux-boot-start-haseb.sh" "$BOOT_DIR/start-haseb.sh"
    chmod +x "$BOOT_DIR/start-haseb.sh"
    log "اسکریپت بوت گذاشته شد؛ برای کار کردنش برنامه Termux:Boot را هم نصب"
    log "و یک بار بازش کنید (راهنما: docs/android-server-fa.md)."
fi

log ""
log "نصب تمام شد. برای روشن کردن حاسب:"
log "  sh ~/food-erp-demo/haseb/scripts/android/start.sh"
