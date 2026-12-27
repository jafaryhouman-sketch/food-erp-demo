#!/data/data/com.termux/files/usr/bin/sh
# قالب راه‌اندازی خودکار حاسب بعد از روشن شدن گوشی.
# پیش‌نیاز: برنامه Termux:Boot نصب و یک بار باز شده باشد.
# install.sh این فایل را در ~/.termux/boot/start-haseb.sh می‌گذارد.
# توجه: بعد از ری‌استارت، گوشی باید قفل‌گشایی شود تا Termux:Boot اجرا شود؛
# پس سرور بلافاصله بعد از روشن شدن گوشی بالا نمی‌آید.

termux-wake-lock

# کمی صبر تا Wi-Fi وصل شود.
sleep 20

# مسیر clone در Termux؛ اگر جای دیگری clone کرده‌اید این خط را اصلاح کنید.
exec sh "$HOME/food-erp-demo/haseb/scripts/android/start.sh" \
    >>"$HOME/haseb-boot.log" 2>&1
