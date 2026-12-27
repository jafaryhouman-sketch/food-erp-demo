# حاسب — راهنمای استقرار روی یک سرور (VPS)

این راهنما حاسب را روی **یک سرور لینوکسی** (VPS یا سرور اختصاصی، از هر
ارائه‌دهنده‌ای) با Docker اجرا می‌کند و جلوی آن یک پروکسی معکوس (reverse
proxy) با HTTPS می‌گذارد. هیچ وابستگی به ارائه‌دهنده‌ی خاصی وجود ندارد؛
هر سروری که Docker روی آن نصب شود کافی است.

برای اداره‌ی روزمره بعد از استقرار (پشتیبان، بازیابی، به‌روزرسانی،
عیب‌یابی) سند [عملیات](operations-fa.md) را ببینید. برای اجرای آزمایشی در
Codespaces سند [راستی‌آزمایی در Codespaces](codespaces-verification-fa.md)
را ببینید.

## تصویر کلی

```
اینترنت ──HTTPS──> پروکسی معکوس (Caddy یا nginx، پورت‌های 80/443)
                        │  http روی localhost
                        ▼
                   سرویس web (nginx، پورت WEB_PORT روی سرور)
                        │  شبکه‌ی داخلی Docker
                        ▼
                   سرویس api ──> سرویس db (PostgreSQL، بدون پورت بیرونی)
```

- فقط پروکسی معکوس از اینترنت دیده می‌شود.
- دیتابیس هیچ پورتی به بیرون ندارد و فقط از API دیده می‌شود.
- API فقط روی `127.0.0.1` سرور باز است (برای بررسی سلامت و عیب‌یابی).
- وب (nginx داخلی) روی پورت `WEB_PORT` سرور منتشر می‌شود؛ وقتی پروکسی
  معکوس دارید این پورت را روی یک پورت داخلی (مثلاً 8081) بگذارید و با
  فایروال ببندید تا فقط پروکسی به آن برسد.

## ۱) پیش‌نیازها

- یک سرور لینوکسی (Ubuntu/Debian پیشنهاد می‌شود) با حداقل ۲ گیگابایت رم
  و ۲۰ گیگابایت دیسک آزاد.
- یک دامنه (مثلاً `haseb.example.com`) که رکورد DNS آن (A) به IP سرور
  اشاره کند؛ برای صدور خودکار گواهی HTTPS لازم است.
- دسترسی SSH به سرور.

نصب Docker و افزونه‌ی Compose روی Ubuntu/Debian طبق راهنمای رسمی Docker
انجام می‌شود: <https://docs.docker.com/engine/install/ubuntu/> — بعد از نصب
این دو دستور باید بدون خطا کار کنند:

```bash
docker --version
docker compose version
```

اگر کاربر شما عضو گروه `docker` نیست، دستورها را با `sudo` بزنید یا
کاربر را به گروه اضافه کنید (`sudo usermod -aG docker $USER` و ورود مجدد).

## ۲) گرفتن کد

```bash
sudo mkdir -p /opt/haseb
sudo chown "$USER" /opt/haseb
git clone --branch implementation-v0.1 https://github.com/jafaryhouman-sketch/food-erp-demo.git /opt/haseb
cd /opt/haseb/haseb
```

> اگر ریپو خصوصی است، به‌جای HTTPS از کلید SSH سرور استفاده کنید
> (`git@github.com:jafaryhouman-sketch/food-erp-demo.git`).

## ۳) ساخت فایل تنظیمات تولیدی

```bash
cp .env.production.example .env.production
chmod 600 .env.production
```

حالا `.env.production` را با ویرایشگر باز کنید (`nano .env.production`) و
مقادیر را پر کنید. معنی هر متغیر:

| متغیر | اجباری؟ | توضیح |
|---|---|---|
| `POSTGRES_DB` | بله (پیش‌فرض `haseb`) | نام دیتابیس |
| `POSTGRES_USER` | بله (پیش‌فرض `haseb`) | کاربر دیتابیس |
| `POSTGRES_PASSWORD` | **بله** | رمز دیتابیس، دست‌کم ۱۶ نویسه‌ی تصادفی: `openssl rand -base64 24` |
| `HASEB_JWT_SIGNING_KEY` | **بله** | کلید امضای توکن ورود، دست‌کم ۳۲ نویسه: `openssl rand -base64 48` — ثابت نگهش دارید؛ عوض‌کردنش همه‌ی نشست‌ها را باطل می‌کند |
| `HASEB_ADMIN_USERNAME` | اجرای اول | نام کاربری مدیر اولیه (مثلاً `admin`)؛ فقط وقتی هیچ کاربری در سیستم نیست ساخته می‌شود |
| `HASEB_ADMIN_PASSWORD` | اجرای اول | رمز موقت مدیر، دست‌کم ۱۰ نویسه با حرف و رقم؛ در اولین ورود مجبور به تغییرش می‌شوید |
| `HASEB_ADMIN_DISPLAY_NAME` | خیر | نام نمایشی مدیر اولیه (پیش‌فرض «مدیر سیستم») |
| `WEB_PORT` | خیر (پیش‌فرض 80) | پورتی که وب روی سرور دیده می‌شود؛ پشت پروکسی معکوس آن را `8081` بگذارید |
| `API_PORT` | خیر (پیش‌فرض 8080) | پورت API فقط روی localhost سرور |
| `HASEB_CORS_ORIGINS` | خیر | خالی بگذارید؛ فقط اگر کلاینت جداگانه‌ای روی دامنه‌ی دیگری دارید، مبدأ دقیق آن را بنویسید (مثل `https://app.example.com`). `*` پذیرفته نمی‌شود |
| `HASEB_REFRESH_COOKIE_SECURE` | خیر | خالی یعنی خودکار: پشت HTTPS کوکی نشست امن می‌شود. دست نزنید |
| `Purchasing__TaxRatePercent` | خیر (پیش‌فرض 10) | نرخ مالیات خرید (درصد) |
| `Purchasing__DefaultPaymentTermsDays` | خیر (پیش‌فرض 30) | مهلت پرداخت پیش‌فرض تأمین‌کننده (روز) |
| `Purchasing__InvoicePriceTolerancePercent` | خیر (پیش‌فرض 2) | تلرانس مغایرت بهای فاکتور خرید (درصد) |

نکته‌های مهم:

- هیچ رمزی مقدار پیش‌فرض ندارد؛ نبودن متغیر اجباری، compose یا خود API را
  با خطای روشن متوقف می‌کند (fail-fast). این رفتار عمدی و امن است.
- `.env.production` در `.gitignore` هست و نباید وارد Git شود.
- اگر volume دیتابیس از قبل ساخته شده، تغییر `POSTGRES_PASSWORD` رمز داخل
  دیتابیس موجود را عوض نمی‌کند؛ اول رمز را داخل خود PostgreSQL عوض کنید،
  بعد اینجا (جزئیات در [عملیات، بخش چرخش رمزها](operations-fa.md)).
- `HASEB_TRUST_PROXY` را لازم نیست در این فایل بنویسید: در
  `docker-compose.prod.yml` از قبل `true` است، چون API فقط از nginx داخلی
  و localhost در دسترس است و هدرهای پروکسی (IP واقعی و https) قابل
  اعتمادند. همین تنظیم باعث می‌شود پشت HTTPS کوکی نشست به‌صورت خودکار
  امن شود.
- چون وب و API هم‌مبدأند (nginx داخلی درخواست‌های `/api` را به API
  می‌فرستد)، `HASEB_CORS_ORIGINS` برای دامنه‌ی اصلی خالی می‌ماند؛ CORS
  فقط برای کلاینت روی مبدأ دیگر لازم است.

برای کوتاه‌شدن دستورهای تولیدی، در هر نشست ترمینال این را بزنید:

```bash
alias dc='docker compose --env-file .env.production -f docker-compose.prod.yml'
```

## ۴) روشن‌کردن

```bash
cd /opt/haseb/haseb
dc up -d --build
dc ps
```

ساخت اولین بار چند دقیقه طول می‌کشد. در `dc ps` هر سه سرویس (`db`،
`api`، `web`) باید `running` و `api` و `web` باید `(healthy)` باشند؛ وب
فقط وقتی بالا می‌آید که API سالم باشد. مهاجرت‌های دیتابیس هنگام شروع
API خودکار اجرا می‌شوند.

بررسی سلامت روی خود سرور:

```bash
curl http://127.0.0.1:8080/health        # فقط زنده‌بودن فرایند API
curl http://127.0.0.1:8080/health/ready  # آماده‌بودن واقعی، شامل اتصال به دیتابیس
curl -I http://127.0.0.1:8081/           # وب (اگر WEB_PORT=8081 گذاشته‌اید)
```

`/health` سالم ولی `/health/ready` خطا یعنی API بالاست ولی به دیتابیس
نمی‌رسد؛ بخش عیب‌یابی [عملیات](operations-fa.md) را ببینید.

## ۵) پروکسی معکوس و HTTPS

یکی از دو روش زیر را انتخاب کنید. در هر دو، `WEB_PORT=8081` در
`.env.production` فرض شده و پروکسی به `127.0.0.1:8081` وصل می‌شود.
دامنه‌ی خودتان را جای `haseb.example.com` بگذارید.

### روش آماده‌ی داخل پروژه: لایه‌ی TLS با Caddy (ساده‌ترین)

فایل `docker-compose.tls.yml` و `tls/Caddyfile` در پروژه هست. در
`.env.production` بگذارید `HASEB_DOMAIN=haseb.example.com` و
`WEB_PORT=127.0.0.1:8081`، بعد:

```bash
docker compose --env-file .env.production \
  -f docker-compose.prod.yml -f docker-compose.tls.yml up -d --build
```

Caddy گواهی Let's Encrypt را خودکار می‌گیرد و تمدید می‌کند، http را
به https می‌فرستد و هدر HSTS می‌گذارد؛ وب داخلی فقط روی localhost
می‌ماند. پیش‌شرط: رکورد DNS دامنه به IP سرور اشاره کند و پورت‌های
۸۰ و ۴۴۳ از بیرون باز باشند. بدون دامنه‌ی واقعی این لایه را روشن
نکنید.

### روش اول: Caddy روی میزبان (گواهی خودکار)

نصب طبق راهنمای رسمی: <https://caddyserver.com/docs/install> — سپس فایل
`/etc/caddy/Caddyfile` را این‌طور بنویسید:

```
haseb.example.com {
    reverse_proxy 127.0.0.1:8081
}
```

```bash
sudo systemctl reload caddy
```

Caddy خودش گواهی Let's Encrypt می‌گیرد و تمدید می‌کند و هدرهای
`X-Forwarded-For` و `X-Forwarded-Proto` را می‌فرستد؛ با
`HASEB_TRUST_PROXY=true` در compose تولیدی، API IP واقعی و https را
درست تشخیص می‌دهد.

### روش دوم: nginx + certbot

```bash
sudo apt update
sudo apt install -y nginx certbot python3-certbot-nginx
```

فایل `/etc/nginx/sites-available/haseb` را بسازید:

```nginx
server {
    listen 80;
    server_name haseb.example.com;

    client_max_body_size 20m;

    location / {
        proxy_pass http://127.0.0.1:8081;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

```bash
sudo ln -s /etc/nginx/sites-available/haseb /etc/nginx/sites-enabled/
sudo nginx -t && sudo systemctl reload nginx
sudo certbot --nginx -d haseb.example.com
```

certbot گواهی می‌گیرد، تنظیم HTTPS و ریدایرکت از http را خودش اضافه
می‌کند و تمدید خودکار را زمان‌بندی می‌کند.

> حاسب را روی اینترنت بدون HTTPS اجرا نکنید: رمزها و توکن نشست روی http
> ساده قابل شنودند.

## ۶) فایروال

فقط SSH و 80/443 از بیرون باز باشند؛ پورت وب داخلی (8081) و بقیه بسته:

```bash
sudo ufw allow OpenSSH
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw enable
sudo ufw status
```

دیتابیس پورتی به بیرون ندارد و API فقط روی localhost است، پس چیزی برای
بستن اضافه نمی‌ماند؛ ولی اگر `WEB_PORT` را 80 گذاشته‌اید و پروکسی معکوس
ندارید، وب مستقیم از اینترنت دیده می‌شود و HTTPS هم ندارید — برای
استفاده‌ی واقعی حتماً یکی از دو روش بخش ۵ را انجام دهید.

## ۷) اولین ورود و ساخت کاربران واقعی

1. در مرورگر `https://haseb.example.com` را باز کنید.
2. با `HASEB_ADMIN_USERNAME` و رمز موقت `HASEB_ADMIN_PASSWORD` وارد شوید؛
   سیستم شما را مجبور به تغییر رمز می‌کند. رمز قوی و یکتا بگذارید.
3. از بخش مدیریت کاربران، برای هر نفر کاربر جدا با نقش مناسب بسازید
   (انباردار، فروش، مالی و…)؛ حساب مدیر را برای کار روزمره استفاده
   نکنید و رمز هیچ‌کس را به اشتراک نگذارید.
4. بعد از ساخته‌شدن مدیر و تغییر رمز، `HASEB_ADMIN_USERNAME` و
   `HASEB_ADMIN_PASSWORD` را در `.env.production` خالی کنید و سرویس را
   دوباره بالا بیاورید (`dc up -d`). این دو متغیر بعد از ساخته‌شدن اولین
   کاربر اثری ندارند، ولی خالی‌کردنشان سطح خطر را کم می‌کند.

## ۸) پشتیبان‌گیری خودکار و کپی بیرون از سرور

اسکریپت‌های آماده در `haseb/scripts/` هستند (`backup.sh` و `restore.sh`؛
جزئیات کامل در [عملیات](operations-fa.md)). زمان‌بندی شبانه با cron:

```bash
cd /opt/haseb/haseb
chmod +x scripts/backup.sh scripts/restore.sh   # فقط بار اول
./scripts/backup.sh                             # یک بار دستی برای اطمینان
ls -lh backups/
crontab -e
```

خط زیر را در crontab اضافه کنید (هر شب ساعت ۲ بامداد به وقت سرور):

```cron
0 2 * * * cd /opt/haseb/haseb && ./scripts/backup.sh >> /var/log/haseb-backup.log 2>&1
```

پشتیبانی که فقط روی همان سرور باشد با خرابی دیسک از بین می‌رود؛ حتماً یک
کپی بیرون از سرور داشته باشید: کپی خودکار روزانه به فضای ابری/سرور دیگر
(مثلاً با `rclone` یا `scp`) یا دست‌کم دانلود هفتگی فایل‌های `.dump` و
`.sha256` به رایانه‌ی شخصی. ماهی یک بار هم بازیابی را روی یک دیتابیس
آزمایشی تمرین کنید؛ پشتیبانی که بازیابی‌اش تست نشده، پشتیبان محسوب
نمی‌شود.

## ۹) به‌روزرسانی و بازگشت

ترتیب امن به‌روزرسانی همیشه این است: **پشتیبان ← گرفتن کد جدید ←
بازسازی ← بررسی سلامت**:

```bash
cd /opt/haseb/haseb
./scripts/backup.sh
ls -lh backups/ | tail
cd /opt/haseb && git pull && cd haseb
dc up -d --build
curl http://127.0.0.1:8080/health/ready
dc logs --tail=100 api
```

بعد یک ورود آزمایشی و یک عملیات ساده (مثلاً دیدن فهرست محصولات) انجام
دهید. مهاجرت‌های دیتابیس هنگام شروع API خودکار اجرا می‌شوند.

**احتیاط در بازگشت (rollback):** مهاجرت‌ها معمولاً یک‌طرفه‌اند. برگرداندن
کد به commit قبلی (`git checkout <commit قبلی>` و `dc up -d --build`)
ممکن است روی دیتابیس جدید کار کند یا نکند؛ ولی برگرداندن دیتابیس یعنی از
دست رفتن همه‌ی داده‌های بعد از پشتیبان. اگر به‌روزرسانی مهاجرت دیتابیسی
داشته و مشکلی پیش آمده، اول با توسعه‌دهنده مشورت کنید؛ راه مطمئن،
بازیابی پشتیبانِ پیش از به‌روزرسانی است — با آگاهی از اینکه داده‌های بعد
از آن از بین می‌رود. برای همین پشتیبان پیش از به‌روزرسانی حذف‌شدنی نیست.

> ⛔ هرگز `dc down -v` نزنید مگر آگاهانه بخواهید همه‌ی داده‌ها پاک شود؛
> گزینه‌ی `-v` volume دیتابیس را حذف می‌کند و برگشتی ندارد.

## ۱۰) دیدن لاگ‌ها

```bash
dc logs -f api            # لاگ زنده‌ی API
dc logs --tail=200 db     # ۲۰۰ خط آخر دیتابیس
dc logs --since=1h api    # لاگ یک ساعت گذشته
dc logs --tail=100 web    # لاگ nginx داخلی
```

در تولید لاگ API ساخت‌یافته (JSON) است و هر کانتینر حداکثر ۳ فایل
۱۰ مگابایتی نگه می‌دارد. هنگام گزارش مشکل، چند خط آخر لاگ `api` و `db`
را همراه زمان وقوع نگه دارید — ولی رمزها و محتوای `.env.production` را
در پیام عمومی نفرستید.

## چک‌لیست پایان استقرار

- [ ] `dc ps` هر سه سرویس را سالم نشان می‌دهد و `/health/ready` پاسخ سالم می‌دهد.
- [ ] سایت با `https://` و گواهی معتبر باز می‌شود و http به https می‌رود.
- [ ] فایروال فقط SSH و 80/443 را از بیرون باز گذاشته است.
- [ ] رمز مدیر اولیه عوض شده، کاربران واقعی با نقش ساخته شده‌اند و
      متغیرهای مدیر اولیه در `.env.production` خالی شده‌اند.
- [ ] پشتیبان شبانه در cron هست، یک پشتیبان دستی گرفته شده و کپی بیرون
      از سرور برقرار است (ترجیحاً رمزنگاری‌شده با age یا openssl).
- [ ] پایش بیرونی `/health/ready` و هشدار آن به مسئول سرور می‌رسد
      (راهنما: عملیات، بخش پایش و هشدار).
- [ ] `.env.production` مجوز `600` دارد و وارد Git نشده است.
