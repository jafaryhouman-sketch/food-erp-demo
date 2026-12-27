#!/usr/bin/env python3
"""داده‌ی نمایشی/تستی حاسب — فقط برای محیط تست و نمایش، هرگز تولید.

این اسکریپت از راه API عمومی و با حساب مدیر سیستم داده‌ی نمونه می‌سازد:
انبارها، ۲۴ کالا با بچ و تاریخ انقضا (رسید ورود)، ۱۲ مشتری، ۲ تأمین‌کننده،
مسیر توزیع، خودرو و راننده، و کاربران نمونه‌ی هر نقش (مدیر فروش، ویزیتور،
انباردار، راننده و مشتری درگاه). همه‌ی ساخت‌ها با کد/نام کاربری و کلید
Idempotency ضدتکرارند؛ اجرای دوباره داده‌ی تکراری نمی‌سازد و رمز کاربران
موجود را عوض نمی‌کند.

امنیت:
- بدون تأیید صریح اجرا نمی‌شود: HASEB_DEMO_SEED=1 یا --confirm-demo.
- پیش‌فرض فقط به localhost وصل می‌شود؛ سرور دیگر --allow-remote می‌خواهد.
- هیچ رمزی در کد نیست. رمز مدیر از محیط می‌آید؛ رمز کاربران نمونه از
  HASEB_DEMO_PASSWORD یا به‌صورت تصادفی ساخته و فقط یک بار چاپ می‌شود.
- کاربران نمونه در اولین ورود مجبور به تغییر رمزند (رفتار خود سامانه).

استفاده (محیط تست):
  HASEB_DEMO_SEED=1 \\
  HASEB_API_URL=http://localhost:8080 \\
  HASEB_ADMIN_USERNAME=admin HASEB_ADMIN_PASSWORD='...' \\
  python3 haseb/scripts/demo-seed.py

رمز مشترک اختیاری کاربران نمونه: HASEB_DEMO_PASSWORD (دست‌کم ۱۰ نویسه،
حرف و رقم). اگر نباشد برای هر کاربر تازه رمز تصادفی چاپ می‌شود.
"""

import argparse
import datetime
import json
import os
import secrets
import string
import sys
import urllib.error
import urllib.parse
import urllib.request

# ---------------------------------------------------------------- داده‌ها
# همه‌ی کدها پیشوند DEMO- دارند تا داده‌ی نمونه از داده‌ی واقعی جدا باشد.

WAREHOUSES = [
    ("DEMO-MAIN", "انبار اصلی نمونه", "Main"),
    ("DEMO-COLD", "سردخانه نمونه", "Main"),
    ("DEMO-QUAR", "قرنطینه نمونه", "Quarantine"),
]

SUPPLIERS = [
    ("DEMO-SUP-1", "پخش مواد غذایی نمونه", "تهران", 30),
    ("DEMO-SUP-2", "تأمین‌کننده لبنیات نمونه", "کرج", 15),
]

# (کد، نام، دسته، واحد، قیمت تومان، عمر مفید روز، نیازمند سردخانه)
PRODUCTS = [
    ("DEMO-P01", "روغن مایع آفتابگردان ۹۰۰ میلی‌لیتر", "روغن", "عدد", 98500, 365, False),
    ("DEMO-P02", "برنج ایرانی درجه یک ۱۰ کیلوگرم", "غلات", "بسته", 1450000, 540, False),
    ("DEMO-P03", "شکر سفید ۱ کیلوگرم", "غلات", "بسته", 62000, 720, False),
    ("DEMO-P04", "چای سیاه ۵۰۰ گرم", "نوشیدنی", "بسته", 285000, 730, False),
    ("DEMO-P05", "رب گوجه‌فرنگی ۸۰۰ گرم", "کنسرو", "عدد", 94000, 540, False),
    ("DEMO-P06", "ماکارونی ۷۰۰ گرم", "غلات", "بسته", 58000, 720, False),
    ("DEMO-P07", "تن ماهی ۱۸۰ گرم", "کنسرو", "عدد", 112000, 730, False),
    ("DEMO-P08", "شیر کم‌چرب ۱ لیتر", "لبنیات", "عدد", 47000, 14, True),
    ("DEMO-P09", "ماست کم‌چرب ۹۰۰ گرم", "لبنیات", "عدد", 68000, 21, True),
    ("DEMO-P10", "پنیر سفید ۴۰۰ گرم", "لبنیات", "عدد", 96000, 60, True),
    ("DEMO-P11", "کره حیوانی ۱۰۰ گرم", "لبنیات", "عدد", 84000, 90, True),
    ("DEMO-P12", "دوغ گازدار ۱٫۵ لیتر", "نوشیدنی", "عدد", 39000, 30, True),
    ("DEMO-P13", "نوشابه کولا ۱٫۵ لیتر", "نوشیدنی", "عدد", 34000, 180, False),
    ("DEMO-P14", "آب معدنی ۱٫۵ لیتر (شش‌تایی)", "نوشیدنی", "بسته", 78000, 365, False),
    ("DEMO-P15", "بیسکویت کرم‌دار ۲۴ عددی", "تنقلات", "بسته", 45000, 270, False),
    ("DEMO-P16", "شکلات تخته‌ای ۱۰۰ گرم", "تنقلات", "عدد", 72000, 365, False),
    ("DEMO-P17", "چیپس سیب‌زمینی ۶۰ گرم", "تنقلات", "عدد", 28000, 180, False),
    ("DEMO-P18", "خرمای مضافتی ۶۵۰ گرم", "خشکبار", "بسته", 168000, 270, False),
    ("DEMO-P19", "کشمش پلویی ۵۰۰ گرم", "خشکبار", "بسته", 142000, 365, False),
    ("DEMO-P20", "عدس ۹۰۰ گرم", "حبوبات", "بسته", 89000, 720, False),
    ("DEMO-P21", "لوبیا چیتی ۹۰۰ گرم", "حبوبات", "بسته", 118000, 720, False),
    ("DEMO-P22", "آرد گندم ۱ کیلوگرم", "غلات", "بسته", 41000, 365, False),
    ("DEMO-P23", "تخم‌مرغ ۳۰ عددی", "پروتئین", "شانه", 215000, 30, True),
    ("DEMO-P24", "مرغ منجمد ۱٫۸ کیلوگرم", "پروتئین", "عدد", 342000, 180, True),
]

# (کد، نام، نوع، شهر، سقف اعتبار تومان، مهلت پرداخت روز)
CUSTOMERS = [
    ("DEMO-C01", "سوپرمارکت نمونه مرکزی", "Retail", "تهران", 500_000_000, 30),
    ("DEMO-C02", "فروشگاه زنجیره‌ای نمونه شمال", "Wholesale", "تهران", 2_000_000_000, 45),
    ("DEMO-C03", "هایپرمارکت نمونه غرب", "Wholesale", "تهران", 1_500_000_000, 30),
    ("DEMO-C04", "سوپرمارکت نمونه شرق", "Retail", "تهران", 300_000_000, 15),
    ("DEMO-C05", "فروشگاه نمونه کرج", "Retail", "کرج", 250_000_000, 30),
    ("DEMO-C06", "پخش نمونه شهرستان", "Distributor", "قم", 3_000_000_000, 60),
    ("DEMO-C07", "سوپرمارکت نمونه جنوب", "Retail", "تهران", 200_000_000, 15),
    ("DEMO-C08", "فروشگاه نمونه پردیس", "Retail", "پردیس", 180_000_000, 30),
    ("DEMO-C09", "هایپر نمونه اسلامشهر", "Wholesale", "اسلامشهر", 900_000_000, 45),
    ("DEMO-C10", "سوپرمارکت نمونه ورامین", "Retail", "ورامین", 150_000_000, 15),
    ("DEMO-C11", "فروشگاه نمونه شهریار", "Retail", "شهریار", 220_000_000, 30),
    ("DEMO-C12", "مشتری نقدی نمونه", "Other", "تهران", 0, 0),
]

ROUTE = ("DEMO-R1", "مسیر نمونه تهران مرکزی", "تهران", "مرکز")
VEHICLE_PLATE = "DEMO-101"
DRIVER_NAME = "راننده نمونه"
DRIVER_PHONE = "09120000101"

# (نام کاربری، نام نمایشی، نقش) — مشتری درگاه جدا و وصل به DEMO-C01 است.
STAFF_USERS = [
    ("demo.sales.manager", "مدیر فروش نمونه", "sales-manager"),
    ("demo.visitor", "ویزیتور نمونه", "sales-rep"),
    ("demo.storekeeper", "انباردار نمونه", "storekeeper"),
    ("demo.driver", "راننده نمونه", "driver"),
]
PORTAL_USERNAME = "demo.customer"
PORTAL_CUSTOMER_CODE = "DEMO-C01"


# ---------------------------------------------------------------- کلاینت API

class ApiError(Exception):
    pass


class Api:
    def __init__(self, base_url):
        self.base = base_url.rstrip("/")
        self.token = None

    def call(self, method, path, body=None):
        url = self.base + path
        data = None
        headers = {"Accept": "application/json"}
        if body is not None:
            data = json.dumps(body, ensure_ascii=False).encode("utf-8")
            headers["Content-Type"] = "application/json"
        if self.token:
            headers["Authorization"] = "Bearer " + self.token
        request = urllib.request.Request(
            url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                text = response.read().decode("utf-8")
                return response.status, json.loads(text) if text else None
        except urllib.error.HTTPError as error:
            text = error.read().decode("utf-8", "replace")
            try:
                payload = json.loads(text) if text else {}
            except json.JSONDecodeError:
                payload = {"error": text}
            return error.code, payload
        except urllib.error.URLError as error:
            raise ApiError(f"اتصال به API برقرار نشد ({url}): {error}") from error

    def ok(self, method, path, body=None, what=""):
        status, payload = self.call(method, path, body)
        if status >= 400:
            message = ""
            if isinstance(payload, dict):
                message = payload.get("error") or payload.get("code") or ""
            raise ApiError(f"{what or path} ناموفق بود (HTTP {status}): {message}")
        return payload


def items_of(payload):
    if isinstance(payload, list):
        return payload
    if isinstance(payload, dict) and isinstance(payload.get("items"), list):
        return payload["items"]
    return []


def find_by(items, key, value):
    for item in items:
        if str(item.get(key, "")).lower() == str(value).lower():
            return item
    return None


def ensure(api, list_path, key, value, create_path, body, what):
    """اگر با همان کد/نام هست برگردان، وگرنه بساز. (موجود, تازه‌ساخته‌شده)"""
    existing = find_by(items_of(api.ok("GET", list_path, what=what)), key, value)
    if existing:
        return existing, False
    status, payload = api.call("POST", create_path, body)
    if status < 400:
        return payload, True
    if status == 409:  # هم‌زمان ساخته شده؛ دوباره بخوان
        existing = find_by(
            items_of(api.ok("GET", list_path, what=what)), key, value)
        if existing:
            return existing, False
    message = payload.get("error", "") if isinstance(payload, dict) else ""
    raise ApiError(f"ساخت {what} ناموفق بود (HTTP {status}): {message}")


def generate_password():
    alphabet = string.ascii_letters + string.digits
    return "Demo-" + "".join(secrets.choice(alphabet) for _ in range(14)) + "7"


# ---------------------------------------------------------------- اجرا

def main():
    parser = argparse.ArgumentParser(
        description="داده‌ی نمایشی حاسب (فقط محیط تست/نمایش)")
    parser.add_argument("--confirm-demo", action="store_true",
                        help="تأیید صریح ساخت داده‌ی نمونه")
    parser.add_argument("--allow-remote", action="store_true",
                        help="اجازه‌ی اتصال به سروری غیر از localhost")
    args = parser.parse_args()

    if os.environ.get("HASEB_DEMO_SEED") != "1" and not args.confirm_demo:
        print("اجرا نشد: این اسکریپت داده‌ی نمونه می‌سازد و فقط برای محیط "
              "تست/نمایش است.\nبرای اجرا HASEB_DEMO_SEED=1 بگذارید یا "
              "--confirm-demo بدهید.", file=sys.stderr)
        return 2
    if os.environ.get("ASPNETCORE_ENVIRONMENT", "").lower() == "production":
        print("اجرا نشد: محیط Production اعلام شده است؛ داده‌ی نمونه "
              "در تولید ساخته نمی‌شود.", file=sys.stderr)
        return 2

    base_url = os.environ.get("HASEB_API_URL", "http://localhost:8080")
    host = urllib.parse.urlparse(base_url).hostname or ""
    if host not in ("localhost", "127.0.0.1", "::1") and not args.allow_remote:
        print(f"اجرا نشد: نشانی API محلی نیست ({host}). اگر واقعاً محیط تست "
              "است --allow-remote بدهید.", file=sys.stderr)
        return 2

    admin_username = os.environ.get("HASEB_ADMIN_USERNAME", "")
    admin_password = os.environ.get("HASEB_ADMIN_PASSWORD", "")
    if not admin_username or not admin_password:
        print("اجرا نشد: HASEB_ADMIN_USERNAME و HASEB_ADMIN_PASSWORD "
              "(حساب مدیر سیستم محیط تست) لازم است.", file=sys.stderr)
        return 2
    shared_password = os.environ.get("HASEB_DEMO_PASSWORD") or None
    if shared_password and (len(shared_password) < 10
                             or not any(c.isalpha() for c in shared_password)
                             or not any(c.isdigit() for c in shared_password)):
        print("اجرا نشد: HASEB_DEMO_PASSWORD باید دست‌کم ۱۰ نویسه و دارای "
              "حرف و رقم باشد.", file=sys.stderr)
        return 2

    api = Api(base_url)
    login = api.ok("POST", "/api/v1/auth/login", {
        "username": admin_username, "password": admin_password,
        "clientType": "mobile",
    }, what="ورود مدیر")
    api.token = login["accessToken"]
    roles = [r.get("code") for r in login.get("user", {}).get("roles", [])]
    if "system-admin" not in roles:
        print("اجرا نشد: حساب داده‌شده مدیر سیستم نیست؛ داده‌ی نمونه با "
              "حساب مدیر ساخته می‌شود.", file=sys.stderr)
        return 2
    if login.get("user", {}).get("mustChangePassword"):
        print("اجرا نشد: رمز مدیر موقت است و باید اول عوض شود؛ بعد از "
              "تغییر رمز دوباره اجرا کنید.", file=sys.stderr)
        return 2

    created, existed = [], []

    def note(what, is_new):
        (created if is_new else existed).append(what)

    # انبارها
    warehouses = {}
    for code, name, kind in WAREHOUSES:
        warehouse, is_new = ensure(
            api, "/api/v1/warehouses", "code", code, "/api/v1/warehouses",
            {"code": code, "name": name, "type": kind, "isActive": True},
            f"انبار {code}")
        warehouses[code] = warehouse
        note(f"انبار {code}", is_new)

    # تأمین‌کننده‌ها
    suppliers = {}
    for code, name, city, terms in SUPPLIERS:
        supplier, is_new = ensure(
            api, "/api/v1/suppliers?search=DEMO&pageSize=500", "code", code,
            "/api/v1/suppliers",
            {"code": code, "name": name, "city": city,
             "phone": "02100000000", "paymentTermsDays": terms,
             "isActive": True, "idempotencyKey": f"demo-seed-{code.lower()}"},
            f"تأمین‌کننده {code}")
        suppliers[code] = supplier
        note(f"تأمین‌کننده {code}", is_new)

    # کالاها
    products = {}
    for code, name, category, unit, price, shelf_life, refrigerated in PRODUCTS:
        product, is_new = ensure(
            api, "/api/v1/products", "code", code, "/api/v1/products",
            {"code": code, "name": name, "category": category, "unit": unit,
             "price": price, "isActive": True, "trackBatch": True,
             "trackExpiry": True, "shelfLifeDays": shelf_life,
             "requiresRefrigeration": refrigerated,
             "weightKgPerUnit": 1},
            f"کالا {code}")
        products[code] = product
        note(f"کالا {code}", is_new)

    # رسید ورود با بچ و انقضا؛ کلید Idempotency ثابت یعنی اجرای دوباره
    # موجودی را دو برابر نمی‌کند. بچ نزدیک انقضا برای دیدن هشدار FEFO است.
    today = datetime.date.today()
    receipt_count = 0
    for index, (code, _name, _cat, _unit, price, shelf_life,
                refrigerated) in enumerate(PRODUCTS):
        supplier = suppliers[SUPPLIERS[index % len(SUPPLIERS)][0]]
        main_warehouse = warehouses["DEMO-COLD" if refrigerated else "DEMO-MAIN"]
        batches = [
            ("A", 120, max(7, min(25, shelf_life // 2))),
            ("B", 240, max(60, shelf_life)),
        ]
        for suffix, quantity, expiry_days in batches:
            api.ok("POST", "/api/v1/inventory/receipts", {
                "productId": products[code]["id"],
                "warehouseId": main_warehouse["id"],
                "quantity": quantity,
                "batchCode": f"DEMO-{code}-{suffix}",
                "productionDate": (today - datetime.timedelta(days=10)).isoformat(),
                "expiryDate": (today + datetime.timedelta(days=expiry_days)).isoformat(),
                "unitCost": round(price * 0.72),
                "supplierId": supplier["id"],
                "description": "رسید داده‌ی نمونه",
                "idempotencyKey": f"demo-seed-receipt-{code.lower()}-{suffix.lower()}",
            }, what=f"رسید {code} بچ {suffix}")
            receipt_count += 1

    # مشتری‌ها
    customers = {}
    for index, (code, name, kind, city, credit, terms) in enumerate(CUSTOMERS):
        customer, is_new = ensure(
            api, "/api/v1/customers?search=DEMO&pageSize=500", "code", code,
            "/api/v1/customers",
            {"code": code, "name": name, "type": kind, "city": city,
             "contactName": "مسئول خرید نمونه",
             "phone": f"091200001{index + 1:02d}",
             "address": "نشانی نمونه",
             "creditLimit": credit, "paymentTermsDays": terms,
             "isActive": True, "idempotencyKey": f"demo-seed-{code.lower()}"},
            f"مشتری {code}")
        customers[code] = customer
        note(f"مشتری {code}", is_new)

    # مسیر توزیع و انتساب شش مشتری اول
    route, is_new = ensure(
        api, "/api/v1/fleet/routes?search=DEMO", "code", ROUTE[0],
        "/api/v1/fleet/routes",
        {"code": ROUTE[0], "name": ROUTE[1], "city": ROUTE[2],
         "area": ROUTE[3], "isActive": True,
         "idempotencyKey": "demo-seed-route"},
        "مسیر توزیع")
    note(f"مسیر {ROUTE[0]}", is_new)
    api.ok("PUT", f"/api/v1/fleet/routes/{route['id']}/customers",
           {"customerIds": [customers[c[0]]["id"] for c in CUSTOMERS[:6]]},
           what="انتساب مشتری به مسیر")

    # کاربران نمونه‌ی هر نقش
    new_passwords = {}

    def ensure_user(username, display_name, role, customer_id=None):
        existing = find_by(
            items_of(api.ok("GET", "/api/v1/users", what="فهرست کاربران")),
            "username", username)
        if existing:
            note(f"کاربر {username}", False)
            return existing
        password = shared_password or generate_password()
        body = {"username": username, "displayName": display_name,
                "temporaryPassword": password, "roleCodes": [role]}
        if customer_id is not None:
            body["customerId"] = customer_id
        user = api.ok("POST", "/api/v1/users", body,
                      what=f"کاربر {username}")
        new_passwords[username] = password
        note(f"کاربر {username} ({role})", True)
        return user

    users = {}
    for username, display_name, role in STAFF_USERS:
        users[username] = ensure_user(username, display_name, role)

    # خودرو و راننده (راننده به حساب کاربری‌اش وصل است)
    vehicle, is_new = ensure(
        api, "/api/v1/fleet/vehicles", "plateNumber", VEHICLE_PLATE,
        "/api/v1/fleet/vehicles",
        {"plateNumber": VEHICLE_PLATE, "type": "Pickup",
         "capacityWeightKg": 1500, "capacityVolumeM3": 6,
         "isRefrigerated": True, "status": "Active",
         "notes": "خودروی نمونه", "idempotencyKey": "demo-seed-vehicle"},
        "خودرو")
    note(f"خودرو {VEHICLE_PLATE}", is_new)

    driver, is_new = ensure(
        api, "/api/v1/fleet/drivers?search=" + urllib.parse.quote(DRIVER_PHONE),
        "phone", DRIVER_PHONE, "/api/v1/fleet/drivers",
        {"fullName": DRIVER_NAME, "phone": DRIVER_PHONE,
         "licenseNumber": "DEMO-LIC-1", "licenseType": "پایه دو",
         "licenseExpiryDate": (today + datetime.timedelta(days=365)).isoformat(),
         "isActive": True, "userId": users["demo.driver"]["id"],
         "notes": "راننده نمونه", "idempotencyKey": "demo-seed-driver"},
        "راننده")
    note("راننده نمونه", is_new)
    if driver.get("userId") != users["demo.driver"]["id"]:
        api.ok("PUT", f"/api/v1/fleet/drivers/{driver['id']}", {
            "fullName": DRIVER_NAME, "phone": DRIVER_PHONE,
            "licenseNumber": "DEMO-LIC-1", "licenseType": "پایه دو",
            "licenseExpiryDate": (today + datetime.timedelta(days=365)).isoformat(),
            "isActive": True, "userId": users["demo.driver"]["id"],
            "notes": "راننده نمونه",
        }, what="اتصال راننده به حساب کاربری")

    # مشتری درگاه، وصل به اولین مشتری نمونه
    portal_customer = customers[PORTAL_CUSTOMER_CODE]
    ensure_user(PORTAL_USERNAME, "مشتری نمونه (درگاه)", "customer-portal",
                customer_id=portal_customer["id"])

    print("داده‌ی نمونه آماده است.")
    print(f"  تازه ساخته شد: {len(created)} مورد"
          + (f" ({'، '.join(created[:8])}…)" if len(created) > 8 else
             f" ({'، '.join(created)})" if created else ""))
    print(f"  از قبل بود و دست نخورد: {len(existed)} مورد")
    print(f"  رسید ورود (ضدتکرار): {receipt_count} رسید بچ‌دار")
    if new_passwords:
        print("\nرمز موقت کاربران تازه (فقط همین یک بار چاپ می‌شود؛ "
              "در اولین ورود باید عوض شود):")
        for username, password in new_passwords.items():
            print(f"  {username}: {password}")
    else:
        print("\nکاربر تازه‌ای ساخته نشد؛ رمز کاربران موجود عوض نشده است.")
    print(f"\nمشتری درگاه: {PORTAL_USERNAME} ← {PORTAL_CUSTOMER_CODE} "
          f"({portal_customer.get('name', '')})")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except ApiError as error:
        print(f"خطا: {error}", file=sys.stderr)
        sys.exit(1)
