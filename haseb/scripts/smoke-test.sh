#!/usr/bin/env bash
# حاسب — تست دود خودکار سرتاسری (Smoke Test)
#
# روی سیستم در حال اجرا (Docker Compose یا API محلی) چرخه‌ی کامل را
# خودکار آزمایش می‌کند: سلامت سرویس، ورود مدیر، ساخت کالا، رسید انبار،
# مشتری، سفارش و رزرو، بارگیری، تحویل و فاکتور، دریافت وجه، داشبورد و
# در پایان پشتیبان‌گیری. هیچ دستور دستی لازم نیست.
#
# استفاده:
#   ./scripts/smoke-test.sh
#
# متغیرهای محیطی (همه اختیاری):
#   HASEB_API_URL             نشانی API (پیش‌فرض http://127.0.0.1:8080)
#   HASEB_SMOKE_USERNAME      نام کاربری (پیش‌فرض: از haseb/.env یا admin)
#   HASEB_SMOKE_PASSWORD      رمز (پیش‌فرض: HASEB_ADMIN_PASSWORD از haseb/.env)
#   HASEB_SMOKE_NEW_PASSWORD  اگر رمز موقت و تغییر اجباری باشد، رمز تازه؛
#                             اگر داده نشود و فایل .env قابل نوشتن باشد،
#                             خودکار ساخته و در همان .env ذخیره می‌شود تا
#                             ورود بعدی شما با همان فایل ممکن باشد.
#   HASEB_ENV_FILE            مسیر فایل env (پیش‌فرض: haseb/.env)
#   HASEB_SMOKE_WAIT_SECONDS  حداکثر انتظار برای آماده‌شدن API (پیش‌فرض ۱۸۰)
#   HASEB_SMOKE_SKIP_BACKUP   اگر 1 باشد، قدم پشتیبان‌گیری رد می‌شود
#                             (مثلاً وقتی pg_dump/Docker در دسترس نیست).
#   اگر HASEB_ADMIN_PASSWORD_SOURCE=codespaces-secret در .env باشد، رمز
#   انتخابی کاربر حفظ می‌شود و تست دود آن را با رمز ناشناخته عوض نمی‌کند.
#
# هر اجرا کدهای یکتا می‌سازد، پس اجرای دوباره روی همان دیتابیس امن است.
# رمزها هرگز چاپ نمی‌شوند. خروجی نهایی PASS/FAIL و کد خروج 0 یا 1 است.
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
HASEB_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
export HASEB_DIR

command -v python3 >/dev/null 2>&1 || {
  echo "FAIL: python3 پیدا نشد؛ تست دود به python3 نیاز دارد." >&2
  exit 1
}

exec python3 - "$@" <<'PYEOF'
import json, os, secrets, string, subprocess, sys, time, urllib.request, urllib.error
from datetime import date, timedelta

API = os.environ.get("HASEB_API_URL", "http://127.0.0.1:8080").rstrip("/")
HASEB_DIR = os.environ.get("HASEB_DIR", ".")
ENV_FILE = os.environ.get("HASEB_ENV_FILE", os.path.join(HASEB_DIR, ".env"))
WAIT = int(os.environ.get("HASEB_SMOKE_WAIT_SECONDS", "180"))
RUN = time.strftime("%Y%m%d%H%M%S") + "-" + secrets.token_hex(2)

results = []
def record(name, ok, detail=""):
    results.append((name, ok))
    mark = "PASS" if ok else "FAIL"
    print(f"[{mark}] {name}" + (f" — {detail}" if detail else ""), flush=True)
    return ok

def read_env(path):
    values = {}
    try:
        with open(path, encoding="utf-8") as fh:
            for line in fh:
                line = line.strip()
                if line and not line.startswith("#") and "=" in line:
                    key, _, value = line.partition("=")
                    values[key.strip()] = value.strip().strip('"').strip("'")
    except OSError:
        pass
    return values

def update_env_password(path, new_password):
    """رمز تازه را در .env می‌نویسد تا ورود بعدی با همان فایل ممکن باشد."""
    try:
        with open(path, encoding="utf-8") as fh:
            lines = fh.readlines()
    except OSError:
        return False
    found = False
    for i, line in enumerate(lines):
        if line.strip().startswith("HASEB_ADMIN_PASSWORD="):
            lines[i] = f"HASEB_ADMIN_PASSWORD={new_password}\n"
            found = True
    if not found:
        lines.append(f"HASEB_ADMIN_PASSWORD={new_password}\n")
    tmp = path + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as fh:
            fh.writelines(lines)
        os.chmod(tmp, 0o600)
        os.replace(tmp, path)
        return True
    except OSError:
        return False

def strong_password():
    alphabet = string.ascii_letters + string.digits
    return "Haseb-" + "".join(secrets.choice(alphabet) for _ in range(18)) + "9"

class Api:
    def __init__(self):
        self.token = None
    def call(self, method, path, body=None, timeout=30):
        data = json.dumps(body).encode() if body is not None else None
        req = urllib.request.Request(API + path, data=data, method=method)
        req.add_header("Content-Type", "application/json")
        if self.token:
            req.add_header("Authorization", "Bearer " + self.token)
        try:
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                raw = resp.read().decode("utf-8", "replace")
                return resp.status, json.loads(raw) if raw else {}
        except urllib.error.HTTPError as err:
            raw = err.read().decode("utf-8", "replace")
            try:
                return err.code, json.loads(raw) if raw else {}
            except json.JSONDecodeError:
                return err.code, {"error": raw[:300]}
        except Exception as err:  # اتصال برقرار نشد
            return 0, {"error": str(err)}

def expect(name, status, body, wanted=(200, 201)):
    if status in wanted:
        return record(name, True)
    detail = body.get("error") if isinstance(body, dict) else str(body)
    return record(name, False, f"HTTP {status}: {detail}")

api = Api()
print(f"=== تست دود حاسب (اجرا: {RUN}) — API: {API} ===")

# ۱) سلامت و آماده‌به‌کار بودن (با انتظار برای بالا آمدن کانتینرها)
deadline = time.time() + WAIT
ready = False
while time.time() < deadline:
    status, body = api.call("GET", "/health/ready", timeout=5)
    if status == 200:
        ready = True
        break
    time.sleep(3)
if not record("سلامت API و اتصال دیتابیس (/health/ready)", ready,
              "" if ready else f"پس از {WAIT} ثانیه آماده نشد"):
    print("\nنتیجه: FAIL — اول لاگ‌ها را ببینید: docker compose logs --tail=100 api")
    sys.exit(1)

# ۲) ورود مدیر (رمز از محیط یا .env؛ هرگز چاپ نمی‌شود)
env = read_env(ENV_FILE)
username = os.environ.get("HASEB_SMOKE_USERNAME") or env.get("HASEB_ADMIN_USERNAME") or "admin"
password = os.environ.get("HASEB_SMOKE_PASSWORD") or env.get("HASEB_ADMIN_PASSWORD") or ""
if not password:
    record("ورود مدیر", False, "رمز پیدا نشد؛ HASEB_SMOKE_PASSWORD یا haseb/.env را تنظیم کنید")
    print("\nنتیجه: FAIL")
    sys.exit(1)

status, body = api.call("POST", "/api/v1/auth/login",
                        {"username": username, "password": password, "clientType": "mobile"})
if not expect("ورود مدیر", status, body):
    print("\nنتیجه: FAIL — نام کاربری/رمز مدیر درست نیست یا حساب قفل است.")
    sys.exit(1)
api.token = body["accessToken"]

# تغییر رمز اجباری اولین ورود:
# - رمز تصادفی: خودکار عوض و رمز تازه در .env ذخیره می‌شود.
# - رمز انتخابی کاربر از راز Codespaces: در پایان همان رمز انتخابی باقی
#   می‌ماند. اگر پرچم تغییر اجباری هنوز فعال باشد، اول به یک رمز موقت
#   قوی و بلافاصله به همان رمز انتخابی برگردانده می‌شود تا بقیه‌ی تست
#   دود مجاز شود و کاربر با رمز خودش وارد شود.
preserve_password = (
    env.get("HASEB_ADMIN_PASSWORD_SOURCE") == "codespaces-secret"
    or os.environ.get("HASEB_SMOKE_PRESERVE_PASSWORD") == "1")
if body.get("user", {}).get("mustChangePassword") and preserve_password:
    temporary_password = strong_password()
    status, body = api.call("POST", "/api/v1/auth/change-password",
                            {"currentPassword": password,
                             "newPassword": temporary_password,
                             "clientType": "mobile"})
    if status not in (200, 201):
        record("حفظ رمز انتخابی مدیر در تست دود", False,
               f"HTTP {status}: {body.get('error') if isinstance(body, dict) else body}")
        print("\nنتیجه: FAIL")
        sys.exit(1)
    api.token = body["accessToken"]
    status, body = api.call("POST", "/api/v1/auth/change-password",
                            {"currentPassword": temporary_password,
                             "newPassword": password,
                             "clientType": "mobile"})
    if status in (200, 201):
        api.token = body["accessToken"]
        record("حفظ رمز انتخابی مدیر در تست دود", True,
               "ورود با admin و همان رمز انتخابی خودتان")
    else:
        # رمز فعلی موقت است؛ در .env ذخیره می‌شود تا گم نشود، ولی دیگر
        # رمز انتخابی کاربر نیست و باید روشن گزارش شود.
        update_env_password(ENV_FILE, temporary_password)
        record("حفظ رمز انتخابی مدیر در تست دود", False,
               f"بازگرداندن رمز انتخابی ناموفق بود (HTTP {status})؛ رمز موقت در haseb/.env ذخیره شد")
        print("\nنتیجه: FAIL")
        sys.exit(1)
elif body.get("user", {}).get("mustChangePassword"):
    new_password = os.environ.get("HASEB_SMOKE_NEW_PASSWORD") or strong_password()
    status, body = api.call("POST", "/api/v1/auth/change-password",
                            {"currentPassword": password, "newPassword": new_password,
                             "clientType": "mobile"})
    if expect("تغییر رمز اجباری اولین ورود", status, body):
        api.token = body["accessToken"]
        if update_env_password(ENV_FILE, new_password):
            print("       رمز تازه‌ی مدیر در haseb/.env ذخیره شد؛ برای ورود به سایت همان فایل را ببینید.")
        else:
            print("       هشدار: رمز عوض شد ولی در .env ذخیره نشد؛ رمز تازه را از مدیر سیستم بگیرید.")
    else:
        print("\nنتیجه: FAIL")
        sys.exit(1)
elif preserve_password:
    record("حفظ رمز انتخابی مدیر در تست دود", True,
           "ورود با admin و همان رمز انتخابی خودتان")

suffix = RUN.replace("-", "")
# ۳) انبار اصلی
status, warehouses = api.call("GET", "/api/v1/warehouses")
main = next((w for w in warehouses if isinstance(warehouses, list)
             and w.get("type") == "Main" and w.get("isActive")), None)
if not record("یافتن انبار اصلی", main is not None):
    print("\nنتیجه: FAIL"); sys.exit(1)

# ۴) کالا + رسید بچ‌محور
status, product = api.call("POST", "/api/v1/products", {
    "code": f"SMK-P-{suffix}", "name": "کالای تست دود", "category": "تست",
    "unit": "عدد", "price": 1000, "isActive": True,
    "trackBatch": True, "trackExpiry": True, "shelfLifeDays": 180})
if not expect("ساخت کالا", status, product):
    print("\nنتیجه: FAIL"); sys.exit(1)

expiry = (date.today() + timedelta(days=180)).isoformat()
status, receipt = api.call("POST", "/api/v1/inventory/receipts", {
    "productId": product["id"], "warehouseId": main["id"], "quantity": 20,
    "batchCode": f"SMK-B-{suffix}", "expiryDate": expiry, "unitCost": 600,
    "description": "رسید تست دود", "idempotencyKey": f"smoke-receipt-{RUN}"})
expect("رسید انبار (بچ + انقضا)", status, receipt)

# ۵) مشتری + سفارش + تأیید و رزرو
status, customer = api.call("POST", "/api/v1/customers", {
    "code": f"SMK-C-{suffix}", "name": "مشتری تست دود", "city": "تهران",
    "creditLimit": 10000000, "paymentTermsDays": 30, "isActive": True})
if not expect("ساخت مشتری", status, customer):
    print("\nنتیجه: FAIL"); sys.exit(1)

status, order = api.call("POST", "/api/v1/orders", {
    "customerId": customer["id"], "warehouseId": main["id"],
    "lines": [{"productId": product["id"], "quantity": 5}],
    "notes": "سفارش تست دود", "idempotencyKey": f"smoke-order-{RUN}"})
if not expect("ساخت سفارش فروش", status, order):
    print("\nنتیجه: FAIL"); sys.exit(1)

status, confirmed = api.call("POST", f"/api/v1/orders/{order['id']}/confirm",
                             {"idempotencyKey": f"smoke-confirm-{RUN}"})
ok = status == 200 and confirmed.get("reservationId")
record("تأیید سفارش و رزرو خودکار موجودی", bool(ok),
       f"وضعیت: {confirmed.get('statusLabel', confirmed.get('status'))}" if status == 200
       else f"HTTP {status}: {confirmed.get('error')}")

# ۶) بارگیری + تحویل + فاکتور
status, loaded = api.call("POST", f"/api/v1/orders/{order['id']}/load",
                          {"idempotencyKey": f"smoke-load-{RUN}"})
expect("بارگیری سفارش", status, loaded)

status, delivered = api.call("POST", f"/api/v1/orders/{order['id']}/deliver",
                             {"receiverName": "تحویل‌گیرنده تست دود",
                              "idempotencyKey": f"smoke-deliver-{RUN}"})
invoice = delivered.get("invoice", {}) if isinstance(delivered, dict) else {}
record("تحویل و صدور فاکتور", status == 200 and bool(invoice.get("id")),
       f"فاکتور {invoice.get('invoiceNumber')} به مبلغ {invoice.get('grandTotal')}"
       if invoice.get("id") else f"HTTP {status}: {delivered.get('error')}")

# ۷) دریافت وجه کامل روی فاکتور
if invoice.get("id"):
    status, payment = api.call("POST", "/api/v1/payments", {
        "customerId": customer["id"], "amount": invoice["grandTotal"],
        "method": "Cash", "reference": f"SMK-{suffix}",
        "allocations": [{"invoiceId": invoice["id"], "amount": invoice["grandTotal"]}],
        "idempotencyKey": f"smoke-payment-{RUN}"})
    expect("دریافت وجه و تسویه فاکتور", status, payment)

    status, balance = api.call("GET", f"/api/v1/customers/{customer['id']}/balance")
    record("مانده مشتری پس از تسویه صفر است",
           status == 200 and float(balance.get("balance", -1)) == 0,
           f"مانده: {balance.get('balance')}")

# ۸) داشبورد و گزارش فروش
status, dashboard = api.call("GET", "/api/v1/finance/dashboard?period=today")
expect("داشبورد مدیریتی", status, dashboard)
status, sales = api.call("GET", "/api/v1/finance/reports/sales")
expect("گزارش فروش", status, sales)

# ۹) پشتیبان‌گیری (قابل رد کردن با HASEB_SMOKE_SKIP_BACKUP=1)
if os.environ.get("HASEB_SMOKE_SKIP_BACKUP") == "1":
    print("[SKIP] پشتیبان‌گیری (HASEB_SMOKE_SKIP_BACKUP=1)")
else:
    backup = os.path.join(HASEB_DIR, "scripts", "backup.sh")
    try:
        proc = subprocess.run(["bash", backup], capture_output=True, text=True, timeout=300)
        detail = (proc.stdout.strip().splitlines() or [""])[-1]
        record("پشتیبان‌گیری دیتابیس", proc.returncode == 0,
               detail if proc.returncode == 0 else (proc.stderr.strip()[-300:] or detail))
    except Exception as err:
        record("پشتیبان‌گیری دیتابیس", False, str(err))

passed = sum(1 for _, ok in results if ok)
total = len(results)
print(f"\n=== نتیجه تست دود: {passed}/{total} قدم موفق — "
      f"{'PASS ✅' if passed == total else 'FAIL ❌'} ===")
sys.exit(0 if passed == total else 1)
PYEOF
