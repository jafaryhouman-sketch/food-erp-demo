# فعال‌کردن تست خودکار (CI) — راهنمای دو دقیقه‌ای

فایل آماده‌ی تست خودکار در همین پوشه است: [`erp-tests.yml`](erp-tests.yml).
ابزار خودکاری که کد را به GitHub می‌فرستد اجازه‌ی نوشتن در پوشه‌ی
`.github/workflows` را ندارد، پس این یک قدم را باید خودتان انجام دهید.
فقط یک بار لازم است؛ بعد از آن با هر push روی شاخه‌ی `implementation-v0.1`
و هر Pull Request، تست‌ها و تست دود سرتاسری Docker کاملاً خودکار اجرا
می‌شوند و هیچ دستور دستی دیگری لازم نیست.

لینک مستقیم متن خام فایل آماده (برای کپی):
https://raw.githubusercontent.com/jafaryhouman-sketch/food-erp-demo/implementation-v0.1/docs/ci/erp-tests.yml

## روش اول: از سایت GitHub (ساده‌ترین)

۱. در مرورگر به مخزن بروید: `jafaryhouman-sketch/food-erp-demo`
۲. شاخه را روی `implementation-v0.1` بگذارید.
۳. فایل `docs/ci/erp-tests.yml` را باز کنید و دکمه‌ی کپی (Copy raw file)
   یا دکمه‌ی «Raw» و سپس انتخاب همه و کپی را بزنید تا متن کامل فایل کپی شود.
۴. به صفحه‌ی اصلی مخزن برگردید و از دکمه‌ی **Add file** گزینه‌ی
   **Create new file** را انتخاب کنید.
۵. در کادر نام فایل دقیقاً بنویسید:

   ```
   .github/workflows/erp-tests.yml
   ```

   نکته: فایلی با همین نام از قبل وجود دارد (فقط تست‌های Node ریشه را اجرا
   می‌کند). اگر GitHub گفت فایل وجود دارد، به‌جای ساخت فایل جدید، همان فایل
   موجود را باز کنید، مداد ویرایش را بزنید، همه‌ی متن را پاک کنید و متن
   جدید را بچسبانید.
۶. متن کپی‌شده را در بدنه‌ی فایل بچسبانید.
۷. پایین صفحه **Commit changes** را بزنید (مستقیم روی `implementation-v0.1`).
۸. به تب **Actions** بروید؛ باید اجرای «ERP Automated Tests» را ببینید.
   پنج بخش دارد: تست‌های ریشه، بک‌اند، فرانت‌اند، اعتبارسنجی Compose و
   تست دود سرتاسری Docker. سبز شدن هر پنج یعنی همه‌چیز سالم است.

## روش دوم: از Codespaces

در ترمینال Codespaces (از ریشه‌ی مخزن) این دو دستور را اجرا کنید:

```bash
cp docs/ci/erp-tests.yml .github/workflows/erp-tests.yml
git add .github/workflows/erp-tests.yml
git commit -m "ci: full ERP tests (backend, frontend, compose)"
git push
```

بعد در تب **Actions** نتیجه را ببینید.

## چه چیزهایی تست می‌شود؟

| بخش | دستور | چه چیزی را ثابت می‌کند |
|---|---|---|
| تست‌های ریشه | `npm test` | موتور سفارش جاوااسکریپت (`test/order-engine.test.js`) |
| بک‌اند | `dotnet build` + `dotnet test` روی `haseb/backend/Haseb.Api.Tests` | کامپایل API و تست‌های خودکار .NET |
| فرانت‌اند | `npm ci` + `npm run build` در `haseb/frontend` | تایپ‌چک TypeScript و ساخت React |
| Compose | `docker compose config` برای توسعه، تولید و تولید+TLS و `shellcheck` اسکریپت‌ها | سالم بودن فایل‌های اجرا، متغیرهای اجباری و اسکریپت پشتیبان/بازیابی |
| تست دود Docker | `docker compose up` + `haseb/scripts/smoke-test.sh` | کل سیستم واقعاً بالا می‌آید و چرخه‌ی ورود تا فاکتور و وصول و پشتیبان‌گیری کار می‌کند |

تست‌ها روی هر push به `implementation-v0.1` و شاخه‌های `fix/**` و `feature/**` و هر Pull Request به `implementation-v0.1`
اجرا می‌شوند و از تب Actions هم می‌شود دستی اجراشان کرد (workflow_dispatch).

## پیشنهاد: محافظت از شاخه (Branch protection)

بعد از سبز شدن اولین اجرا، این تنظیم جلوی ادغام کد خراب را می‌گیرد:

۱. در مخزن: **Settings → Branches → Add branch protection rule**
   (یا در رابط جدید: **Settings → Rules → Rulesets → New ruleset**).
۲. الگوی شاخه: `implementation-v0.1`
۳. گزینه‌ی **Require status checks to pass before merging** را روشن کنید و
   هر پنج بررسی «ERP Automated Tests» را انتخاب کنید.
۴. ذخیره کنید.

از آن به بعد، Pull Requestی که تست‌هایش قرمز باشد قابل ادغام نیست؛ اول باید
علت قرمزی رفع شود. اگر روزی لازم شد این قانون را بردارید، از همان صفحه
می‌شود غیرفعالش کرد.

## اگر اجرا قرمز شد

- روی اجرای قرمز در تب Actions کلیک کنید؛ بخش ناموفق و خطای دقیقش مشخص است.
- قرمزی یعنی یا کد واقعاً خراب است یا محیط تست مشکلی دارد؛ متن خطا را نگه
  دارید و برای بررسی بفرستید. تست قرمز را نادیده نگیرید و قانون محافظت
  شاخه را برای ردکردنش خاموش نکنید.
