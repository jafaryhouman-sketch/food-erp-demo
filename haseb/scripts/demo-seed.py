#!/usr/bin/env python3
"""داده‌ی نمایشی/تستی حاسب — فقط برای محیط تست و نمایش، هرگز تولید.

این اسکریپت از راه API عمومی و با حساب مدیر سیستم داده‌ی نمونه می‌سازد:
انبارها، ۴۰ کالا با بارکد و بچ و تاریخ انقضا (نزدیک، دور و منقضی در
قرنطینه)، ۱۸ مشتری، ۶ تأمین‌کننده، لیست قیمت، سفارش در وضعیت‌های مختلف،
سفارش خرید، مسیر و سفر توزیع، خودرو و راننده، فاکتور و چک دریافتی/پرداختی،
شیفت و فروش صندوق، قفسه‌های پلانوگرام و یک مشاهده‌ی تصویری، و کاربران
نمونه‌ی نقش‌ها (مدیر فروش، ویزیتور، انباردار، راننده، صندوق‌دار، مالی،
خرید، توزیع و مشتری درگاه). همه‌ی ساخت‌ها با کد/نام کاربری و کلید
Idempotency ضدتکرارند؛ اجرای دوباره داده‌ی تکراری نمی‌سازد و رمز کاربران
موجود را عوض نمی‌کند. شیفت صندوق عمداً باز می‌ماند تا بستن روز تست شود.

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
    ("DEMO-BRANCH", "انبار شعبه نمونه", "Main"),
    ("DEMO-QUAR", "قرنطینه نمونه", "Quarantine"),
]

SUPPLIERS = [
    ("DEMO-SUP-1", "پخش مواد غذایی نمونه", "تهران", 30),
    ("DEMO-SUP-2", "تأمین‌کننده لبنیات نمونه", "کرج", 15),
    ("DEMO-SUP-3", "کارخانه کنسرو نمونه", "قزوین", 45),
    ("DEMO-SUP-4", "پخش نوشیدنی نمونه", "تهران", 20),
    ("DEMO-SUP-5", "تأمین‌کننده خشکبار نمونه", "مشهد", 60),
    ("DEMO-SUP-6", "پخش پروتئین منجمد نمونه", "تهران", 10),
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
    ("DEMO-P25", "سس کچاپ ۵۰۰ گرم", "چاشنی", "عدد", 66000, 365, False),
    ("DEMO-P26", "خیارشور ۶۸۰ گرم", "کنسرو", "عدد", 72000, 540, False),
    ("DEMO-P27", "کنسرو لوبیا چیتی ۴۲۰ گرم", "کنسرو", "عدد", 68000, 730, False),
    ("DEMO-P28", "آبمیوه پرتقال ۱ لیتر", "نوشیدنی", "عدد", 59000, 180, False),
    ("DEMO-P29", "قهوه فوری ۱۰۰ گرم", "نوشیدنی", "عدد", 238000, 730, False),
    ("DEMO-P30", "عسل طبیعی ۵۰۰ گرم", "صبحانه", "عدد", 390000, 1095, False),
    ("DEMO-P31", "مربای آلبالو ۳۰۰ گرم", "صبحانه", "عدد", 84000, 540, False),
    ("DEMO-P32", "پنیر پیتزا رنده‌شده ۵۰۰ گرم", "لبنیات", "بسته", 196000, 120, True),
    ("DEMO-P33", "بستنی وانیلی ۱ لیتر", "لبنیات", "عدد", 118000, 180, True),
    ("DEMO-P34", "سبزی مخلوط منجمد ۴۰۰ گرم", "منجمد", "بسته", 64000, 365, True),
    ("DEMO-P35", "ماهی قزل‌آلا منجمد ۱ کیلوگرم", "پروتئین", "بسته", 485000, 270, True),
    ("DEMO-P36", "پسته اکبری ۵۰۰ گرم", "خشکبار", "بسته", 720000, 365, False),
    ("DEMO-P37", "ادویه کاری ۱۰۰ گرم", "چاشنی", "بسته", 54000, 730, False),
    ("DEMO-P38", "نمک تصفیه‌شده ۵۰۰ گرم", "چاشنی", "بسته", 18000, 1095, False),
    ("DEMO-P39", "دستمال کاغذی ۱۰۰ برگ", "بهداشتی", "بسته", 46000, 1095, False),
    ("DEMO-P40", "مایع ظرفشویی ۱ لیتر", "شوینده", "عدد", 88000, 730, False),
]

# تبدیل واحد خرید/فروش برای چند کالا: کد کالا ← (نام واحد، ضریب به واحد پایه)
UNIT_CONVERSIONS = {
    "DEMO-P01": ("کارتن", 12),
    "DEMO-P05": ("کارتن", 12),
    "DEMO-P07": ("کارتن", 24),
    "DEMO-P13": ("باکس", 6),
    "DEMO-P14": ("پالت", 60),
    "DEMO-P15": ("کارتن", 24),
}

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
    ("DEMO-C13", "رستوران نمونه ونک", "Other", "تهران", 400_000_000, 15),
    ("DEMO-C14", "کترینگ نمونه صنعتی", "Wholesale", "شهر قدس", 1_200_000_000, 30),
    ("DEMO-C15", "سوپرمارکت نمونه سعادت‌آباد", "Retail", "تهران", 350_000_000, 20),
    ("DEMO-C16", "پخش نمونه البرز", "Distributor", "کرج", 2_500_000_000, 45),
    ("DEMO-C17", "فروشگاه نمونه دماوند", "Retail", "دماوند", 120_000_000, 10),
    ("DEMO-C18", "مشتری غیرفعال نمونه", "Retail", "تهران", 100_000_000, 30),
]
# مشتری غیرفعال برای تست اینکه سفارش تازه نمی‌گیرد.
INACTIVE_CUSTOMERS = {"DEMO-C18"}

ROUTES = [
    ("DEMO-R1", "مسیر نمونه تهران مرکزی", "تهران", "مرکز"),
    ("DEMO-R2", "مسیر نمونه غرب و کرج", "کرج", "غرب"),
]
VEHICLE_PLATE = "DEMO-101"
VEHICLE2_PLATE = "DEMO-102"
DRIVER_NAME = "راننده نمونه"
DRIVER_PHONE = "09120000101"

# (نام کاربری، نام نمایشی، نقش) — مشتری درگاه جدا و وصل به DEMO-C01 است.
STAFF_USERS = [
    ("demo.sales.manager", "مدیر فروش نمونه", "sales-manager"),
    ("demo.visitor", "ویزیتور نمونه", "sales-rep"),
    ("demo.storekeeper", "انباردار نمونه", "storekeeper"),
    ("demo.driver", "راننده نمونه", "driver"),
    ("demo.cashier", "صندوق‌دار نمونه", "pos-cashier"),
    ("demo.finance", "مدیر مالی نمونه", "finance-manager"),
    ("demo.purchasing", "مدیر خرید نمونه", "purchasing-manager"),
    ("demo.distribution", "مدیر توزیع نمونه", "distribution-manager"),
]
PORTAL_USERNAME = "demo.customer"
PORTAL_CUSTOMER_CODE = "DEMO-C01"

# قفسه‌های پلانوگرام در انبار پیش‌فرض سامانه (MAIN) چون صفحه‌ی صندوق و
# انبارگردانی تصویری همان انبار را نشان می‌دهد.
# (کد قفسه، محل، نوع محل، کد کالا، ظرفیت، آستانه‌ی کمبود، موجودی خرده‌فروشی)
SHELF_SLOTS = [
    ("DEMO-S01", "قفسه نوشیدنی طبقه ۱", "Shelf", "DEMO-P13", 60, 12, 90),
    ("DEMO-S02", "قفسه کنسرو طبقه ۲", "Shelf", "DEMO-P05", 48, 10, 40),
    ("DEMO-S03", "قفسه تنقلات طبقه ۱", "Shelf", "DEMO-P15", 40, 10, 6),
    ("DEMO-S04", "یخچال لبنیات طبقه ۱", "Fridge", "DEMO-P08", 48, 12, 36),
    ("DEMO-S05", "یخچال لبنیات طبقه ۲", "Fridge", "DEMO-P09", 36, 9, 30),
    ("DEMO-S06", "استند کنار صندوق", "Stand", "DEMO-P16", 30, 6, 24),
    ("DEMO-S07", "قفسه روغن طبقه ۱", "Shelf", "DEMO-P01", 36, 8, 30),
    ("DEMO-S08", "قفسه چای و قهوه", "Shelf", "DEMO-P04", 24, 6, 18),
]

# سفارش‌های نمونه: (کلید ضدتکرار، کد مشتری، وضعیت هدف، [(کد کالا، تعداد)])
# کالاها از انبار اصلی نمونه و غیرسردخانه‌ای‌اند تا رزرو/بارگیری ممکن باشد.
DEMO_ORDERS = [
    ("demo-order-1", "DEMO-C01", "Draft",
     [("DEMO-P01", 12), ("DEMO-P06", 20)]),
    ("demo-order-2", "DEMO-C02", "Reserved",
     [("DEMO-P13", 30), ("DEMO-P05", 24), ("DEMO-P15", 20)]),
    ("demo-order-3", "DEMO-C03", "Reserved",
     [("DEMO-P02", 5), ("DEMO-P04", 10)]),
    ("demo-order-4", "DEMO-C01", "Delivered",
     [("DEMO-P01", 10), ("DEMO-P13", 12), ("DEMO-P07", 12)]),
    ("demo-order-5", "DEMO-C04", "Cancelled",
     [("DEMO-P03", 15)]),
    ("demo-order-6", "DEMO-C05", "PartiallyDelivered",
     [("DEMO-P06", 20), ("DEMO-P20", 10)]),
    ("demo-order-7", "DEMO-C13", "Loaded",
     [("DEMO-P25", 12), ("DEMO-P27", 12)]),
]


# ---------------------------------------------------------------- کلاینت API

class ApiError(Exception):
    pass


class Api:
    def __init__(self, base_url):
        self.base = base_url.rstrip("/")
        self.token = None

    def call(self, method, path, body=None, extra_headers=None):
        url = self.base + path
        data = None
        headers = {"Accept": "application/json"}
        if extra_headers:
            headers.update(extra_headers)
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

    def ok(self, method, path, body=None, what="", extra_headers=None):
        status, payload = self.call(method, path, body, extra_headers)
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


def demo_barcode(index):
    """بارکد EAN-13 معتبر و ثابت برای کالای نمونه (پیشوند 626 ایران)."""
    base = f"626{index + 1:09d}"  # ۱۲ رقم؛ رقم سیزدهم رقم کنترل است
    total = sum(int(digit) * (1 if position % 2 == 0 else 3)
                for position, digit in enumerate(base))
    return base + str((10 - total % 10) % 10)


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

    # کالاها (با بارکد؛ کالای موجودِ بدون بارکد فقط بارکد می‌گیرد و
    # بقیه‌ی فیلدهایش دست نمی‌خورد)
    products = {}
    for index, (code, name, category, unit, price, shelf_life,
                refrigerated) in enumerate(PRODUCTS):
        barcode = demo_barcode(index)
        conversion = UNIT_CONVERSIONS.get(code)
        conversions = ([{"unitName": conversion[0],
                         "factorToBase": conversion[1],
                         "isDefaultForPurchase": True,
                         "isDefaultForSale": False}]
                       if conversion else [])
        product, is_new = ensure(
            api, "/api/v1/products", "code", code, "/api/v1/products",
            {"code": code, "name": name, "barcode": barcode,
             "category": category, "unit": unit,
             "price": price, "isActive": True, "trackBatch": True,
             "trackExpiry": True, "shelfLifeDays": shelf_life,
             "requiresRefrigeration": refrigerated,
             "weightKgPerUnit": 1, "unitConversions": conversions},
            f"کالا {code}")
        if not is_new and not product.get("barcode"):
            product = api.ok("PUT", f"/api/v1/products/{product['id']}", {
                "code": product["code"], "name": product["name"],
                "barcode": barcode, "category": product.get("category") or "",
                "unit": product.get("unit") or unit,
                "price": product.get("price", price),
                "isActive": product.get("isActive", True),
                "trackBatch": product.get("trackBatch", True),
                "trackExpiry": product.get("trackExpiry", True),
                "shelfLifeDays": product.get("shelfLifeDays"),
                "taxRatePercent": product.get("taxRatePercent"),
                "weightKgPerUnit": product.get("weightKgPerUnit"),
                "volumeM3PerUnit": product.get("volumeM3PerUnit"),
                "requiresRefrigeration":
                    product.get("requiresRefrigeration", refrigerated),
                "unitConversions": [
                    {"unitName": c["unitName"],
                     "factorToBase": c["factorToBase"],
                     "isDefaultForPurchase": c.get("isDefaultForPurchase", False),
                     "isDefaultForSale": c.get("isDefaultForSale", False)}
                    for c in product.get("unitConversions") or []],
            }, what=f"بارکد کالای {code}")
            note(f"بارکد کالا {code}", True)
        products[code] = product
        note(f"کالا {code}", is_new)

    # لیست قیمت عمده‌ی نمونه و ردیف‌هایش (قیمت کمتر از قیمت پایه)
    price_list, is_new = ensure(
        api, "/api/v1/price-lists", "code", "DEMO-WHOLESALE",
        "/api/v1/price-lists",
        {"code": "DEMO-WHOLESALE", "name": "لیست قیمت عمده نمونه",
         "description": "قیمت توافقی مشتریان عمده‌ی نمونه",
         "isActive": True, "isDefault": False,
         "idempotencyKey": "demo-seed-price-list"},
        "لیست قیمت نمونه")
    note("لیست قیمت DEMO-WHOLESALE", is_new)
    existing_items = items_of(api.ok(
        "GET", f"/api/v1/price-lists/{price_list['id']}/items",
        what="ردیف‌های لیست قیمت"))
    priced_product_ids = {item.get("productId") for item in existing_items}
    for code, _name, _cat, _unit, price, _life, _cold in PRODUCTS[:12]:
        if products[code]["id"] in priced_product_ids:
            continue
        api.ok("POST", f"/api/v1/price-lists/{price_list['id']}/items",
               {"productId": products[code]["id"],
                "unitPrice": round(price * 0.92),
                "effectiveFrom": None, "effectiveTo": None},
               what=f"ردیف قیمت {code}")
        note(f"ردیف قیمت {code}", True)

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

    # بچ‌های خاص برای هشدارها: منقضی در قرنطینه (با دلیل) و نزدیک انقضای
    # خیلی نزدیک در سردخانه.
    special_receipts = [
        ("DEMO-P08", "DEMO-QUAR", 18, "DEMO-EXPIRED-1", -5,
         "شیر منقضی نمونه؛ در انتظار تعیین تکلیف قرنطینه"),
        ("DEMO-P15", "DEMO-QUAR", 25, "DEMO-EXPIRED-2", -12,
         "بیسکویت منقضی نمونه؛ در انتظار سند حذف"),
        ("DEMO-P09", "DEMO-COLD", 40, "DEMO-NEAR-EXPIRY", 3,
         "ماست نزدیک انقضای نمونه برای هشدار FEFO"),
    ]
    price_of = {code: price for code, _n, _c, _u, price, _l, _r in PRODUCTS}
    for code, warehouse_code, quantity, batch_code, expiry_days, reason in \
            special_receipts:
        api.ok("POST", "/api/v1/inventory/receipts", {
            "productId": products[code]["id"],
            "warehouseId": warehouses[warehouse_code]["id"],
            "quantity": quantity, "batchCode": batch_code,
            "productionDate": (today - datetime.timedelta(days=30)).isoformat(),
            "expiryDate": (today + datetime.timedelta(days=expiry_days)).isoformat(),
            "unitCost": round(price_of[code] * 0.72),
            "supplierId": suppliers["DEMO-SUP-2"]["id"],
            "description": reason,
            "idempotencyKey": f"demo-seed-{batch_code.lower()}",
        }, what=f"رسید خاص {batch_code}")
        receipt_count += 1

    # موجودی خرده‌فروشی در انبار پیش‌فرض سامانه (MAIN)؛ صفحه‌ی صندوق و
    # انبارگردانی تصویری همان انبار را می‌بیند، نه انبار نمونه‌ی پخش.
    api.ok("GET", "/api/v1/pos/products", what="انبار پیش‌فرض صندوق")
    all_warehouses = items_of(api.ok("GET", "/api/v1/warehouses",
                                     what="فهرست انبارها"))
    retail_warehouse = find_by(all_warehouses, "code", "MAIN") \
        or warehouses["DEMO-MAIN"]
    for slot_code, _loc, _kind, product_code, _cap, _low, quantity in \
            SHELF_SLOTS:
        api.ok("POST", "/api/v1/inventory/receipts", {
            "productId": products[product_code]["id"],
            "warehouseId": retail_warehouse["id"],
            "quantity": quantity,
            "batchCode": f"DEMO-RETAIL-{slot_code}",
            "productionDate": (today - datetime.timedelta(days=5)).isoformat(),
            "expiryDate": (today + datetime.timedelta(days=45)).isoformat(),
            "unitCost": round(price_of[product_code] * 0.72),
            "supplierId": suppliers["DEMO-SUP-1"]["id"],
            "description": "موجودی قفسه‌ی نمونه برای صندوق و انبارگردانی تصویری",
            "idempotencyKey": f"demo-seed-retail-{slot_code.lower()}",
        }, what=f"موجودی قفسه {slot_code}")
        receipt_count += 1
    # حداقل موجودی چند کالا تا هشدار کمبود در نمای موجودی دیده شود.
    for code, minimum in [("DEMO-P15", 20), ("DEMO-P16", 30),
                          ("DEMO-P13", 50)]:
        api.ok("PUT", f"/api/v1/inventory/{products[code]['id']}/minimum",
               {"minimumQuantity": minimum}, what=f"حداقل موجودی {code}")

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
             "priceListId": price_list["id"]
             if kind in ("Wholesale", "Distributor") else None,
             "isActive": code not in INACTIVE_CUSTOMERS,
             "idempotencyKey": f"demo-seed-{code.lower()}"},
            f"مشتری {code}")
        customers[code] = customer
        note(f"مشتری {code}", is_new)

    # مسیرهای توزیع و انتساب مشتری‌ها (شش مشتری اول مسیر یک، بعدی‌ها مسیر دو)
    routes = {}
    for route_index, (route_code, route_name, route_city, route_area) in \
            enumerate(ROUTES):
        route, is_new = ensure(
            api, "/api/v1/fleet/routes?search=DEMO", "code", route_code,
            "/api/v1/fleet/routes",
            {"code": route_code, "name": route_name, "city": route_city,
             "area": route_area, "isActive": True,
             "idempotencyKey": f"demo-seed-route-{route_index + 1}"},
            "مسیر توزیع")
        routes[route_code] = route
        note(f"مسیر {route_code}", is_new)
        members = CUSTOMERS[:6] if route_index == 0 else CUSTOMERS[6:12]
        api.ok("PUT", f"/api/v1/fleet/routes/{route['id']}/customers",
               {"customerIds": [customers[c[0]]["id"] for c in members]},
               what="انتساب مشتری به مسیر")
    route = routes["DEMO-R1"]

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
    vehicle2, is_new = ensure(
        api, "/api/v1/fleet/vehicles", "plateNumber", VEHICLE2_PLATE,
        "/api/v1/fleet/vehicles",
        {"plateNumber": VEHICLE2_PLATE, "type": "Van",
         "capacityWeightKg": 2500, "capacityVolumeM3": 10,
         "isRefrigerated": False, "status": "Active",
         "notes": "خودروی دوم نمونه (بدون یخچال)",
         "idempotencyKey": "demo-seed-vehicle-2"},
        "خودروی دوم")
    note(f"خودرو {VEHICLE2_PLATE}", is_new)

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

    # ---- سفارش‌های فروش در وضعیت‌های مختلف ----
    orders = {}
    for order_key, customer_code, target, order_lines in DEMO_ORDERS:
        order = api.ok("POST", "/api/v1/orders", {
            "customerId": customers[customer_code]["id"],
            "warehouseId": warehouses["DEMO-MAIN"]["id"],
            "lines": [{"productId": products[code]["id"],
                       "quantity": quantity, "unit": None,
                       "unitPrice": None, "discountPercent": 0}
                      for code, quantity in order_lines],
            "orderDiscountPercent": 0, "orderDiscountAmount": 0,
            "notes": f"سفارش نمونه {order_key} (وضعیت هدف: {target})",
        }, what=f"سفارش {order_key}",
            extra_headers={"Idempotency-Key": order_key})
        status = order.get("status")
        if target == "Cancelled" and status in ("Draft", "Confirmed",
                                                 "Reserved"):
            order = api.ok("POST", f"/api/v1/orders/{order['id']}/cancel",
                           {"reason": "لغو نمونه برای بازبینی"},
                           what=f"لغو سفارش {order_key}",
                           extra_headers={
                               "Idempotency-Key": f"{order_key}-cancel"})
            status = order.get("status")
        if target != "Draft" and status == "Draft":
            order = api.ok("POST", f"/api/v1/orders/{order['id']}/confirm",
                           {}, what=f"تأیید سفارش {order_key}",
                           extra_headers={
                               "Idempotency-Key": f"{order_key}-confirm"})
            status = order.get("status")
        if target in ("Loaded", "Delivered", "PartiallyDelivered") \
                and status == "Reserved":
            load_lines = [{"orderLineId": line["id"],
                           "quantity": line["baseQuantity"]}
                          for line in order.get("lines", [])]
            result = api.ok("POST", f"/api/v1/orders/{order['id']}/load",
                            {"lines": load_lines},
                            what=f"بارگیری سفارش {order_key}",
                            extra_headers={
                                "Idempotency-Key": f"{order_key}-load"})
            order = result.get("order", result)
            status = order.get("status")
        if target in ("Delivered", "PartiallyDelivered") \
                and status in ("Loaded", "PartiallyDelivered"):
            deliver_lines = []
            for position, line in enumerate(order.get("lines", [])):
                remaining = line.get("loadedUndeliveredQuantity")
                if remaining is None:
                    remaining = line["baseQuantity"]
                if remaining <= 0:
                    continue
                quantity = remaining
                if target == "PartiallyDelivered" and position == 0:
                    quantity = max(1, remaining // 2)
                deliver_lines.append({"orderLineId": line["id"],
                                      "quantity": quantity})
            if deliver_lines:
                result = api.ok(
                    "POST", f"/api/v1/orders/{order['id']}/deliver",
                    {"lines": deliver_lines,
                     "receiverName": "تحویل‌گیرنده نمونه"},
                    what=f"تحویل سفارش {order_key}",
                    extra_headers={
                        "Idempotency-Key": f"{order_key}-deliver"})
                order = result.get("order", result)
                status = order.get("status")
        orders[order_key] = order
        note(f"سفارش {order.get('orderNumber', order_key)} ({status})", False)

    # ---- سفارش خرید نمونه (پیش‌نویس و تأییدشده) ----
    purchase_orders = []
    for po_key, supplier_code, target, po_lines in [
            ("demo-po-1", "DEMO-SUP-1", "Draft",
             [("DEMO-P01", 120), ("DEMO-P06", 200)]),
            ("demo-po-2", "DEMO-SUP-3", "Confirmed",
             [("DEMO-P05", 240), ("DEMO-P27", 120)])]:
        purchase_order = api.ok("POST", "/api/v1/purchase-orders", {
            "supplierId": suppliers[supplier_code]["id"],
            "warehouseId": warehouses["DEMO-MAIN"]["id"],
            "expectedDeliveryDate":
                (today + datetime.timedelta(days=7)).isoformat(),
            "orderDiscountPercent": 0, "orderDiscountAmount": 0,
            "notes": f"سفارش خرید نمونه {po_key}",
            "lines": [{"productId": products[code]["id"],
                       "quantity": quantity, "unit": None,
                       "unitCost": round(price_of[code] * 0.72),
                       "discountPercent": 0}
                      for code, quantity in po_lines],
            "idempotencyKey": po_key,
        }, what=f"سفارش خرید {po_key}")
        if target == "Confirmed" \
                and purchase_order.get("status") == "Draft":
            purchase_order = api.ok(
                "POST",
                f"/api/v1/purchase-orders/{purchase_order['id']}/confirm",
                {"reason": None, "idempotencyKey": f"{po_key}-confirm"},
                what=f"تأیید سفارش خرید {po_key}")
        purchase_orders.append(purchase_order)
        note(f"سفارش خرید {purchase_order.get('orderNumber', po_key)} "
             f"({purchase_order.get('status')})", False)

    # ---- سفر توزیع با دو سفارش رزروشده + سفر برنامه‌ریزی‌شده‌ی خالی ----
    existing_trips = items_of(api.ok("GET", "/api/v1/distribution/trips",
                                     what="فهرست سفرها"))
    trip_notes = {trip.get("notes") for trip in existing_trips}
    reserved_ids = [orders[key]["id"] for key in ("demo-order-2",
                                                   "demo-order-3")
                    if orders[key].get("status") == "Reserved"]
    if "سفر نمونه DEMO-TRIP-1" not in trip_notes and reserved_ids:
        api.ok("POST", "/api/v1/distribution/trips", {
            "tripDate": (today + datetime.timedelta(days=1)).isoformat(),
            "vehicleId": vehicle["id"], "driverId": driver["id"],
            "routeId": route["id"], "notes": "سفر نمونه DEMO-TRIP-1",
            "orderIds": reserved_ids, "allowOverCapacity": False,
            "idempotencyKey": "demo-trip-1",
        }, what="سفر توزیع نمونه")
        note("سفر DEMO-TRIP-1", True)
    if "سفر نمونه DEMO-TRIP-2" not in trip_notes:
        api.ok("POST", "/api/v1/distribution/trips", {
            "tripDate": (today + datetime.timedelta(days=2)).isoformat(),
            "vehicleId": vehicle2["id"], "driverId": driver["id"],
            "routeId": routes["DEMO-R2"]["id"],
            "notes": "سفر نمونه DEMO-TRIP-2",
            "orderIds": [], "allowOverCapacity": False,
            "idempotencyKey": "demo-trip-2",
        }, what="سفر دوم نمونه")
        note("سفر DEMO-TRIP-2", True)

    # ---- دریافت نقد و چک از مشتری روی فاکتور سفارش تحویل‌شده ----
    documents = api.ok(
        "GET", f"/api/v1/orders/{orders['demo-order-4']['id']}/documents",
        what="اسناد سفارش تحویل‌شده")
    invoices = documents.get("invoices") or []
    existing_payments = items_of(api.ok(
        "GET", "/api/v1/payments?includeReversed=true",
        what="فهرست دریافت‌ها"))
    payment_refs = {payment.get("reference")
                    for payment in existing_payments}
    if invoices:
        invoice = invoices[0]
        grand_total = invoice.get("grandTotal") or 0
        cheque_amount = round(grand_total * 0.4 / 1000) * 1000
        cash_amount = round(grand_total * 0.3 / 1000) * 1000
        if "DEMO-PAY-CHQ-1" not in payment_refs and cheque_amount > 0:
            api.ok("POST", "/api/v1/payments", {
                "customerId": customers["DEMO-C01"]["id"],
                "amount": cheque_amount, "method": "Cheque",
                "paymentDate": None, "reference": "DEMO-PAY-CHQ-1",
                "allocations": [{"invoiceId": invoice["id"],
                                 "amount": cheque_amount}],
                "treasuryAccountId": None,
                "cheque": {"chequeNumber": "DEMO-CHQ-1001",
                           "bankName": "بانک نمونه",
                           "dueDate": (today + datetime.timedelta(
                               days=20)).isoformat()},
            }, what="چک دریافتی نمونه",
                extra_headers={"Idempotency-Key": "demo-pay-cheque-1"})
            note("چک دریافتی DEMO-CHQ-1001", True)
        if "DEMO-PAY-CASH-1" not in payment_refs and cash_amount > 0:
            api.ok("POST", "/api/v1/payments", {
                "customerId": customers["DEMO-C01"]["id"],
                "amount": cash_amount, "method": "Cash",
                "paymentDate": None, "reference": "DEMO-PAY-CASH-1",
                "allocations": [{"invoiceId": invoice["id"],
                                 "amount": cash_amount}],
                "treasuryAccountId": None, "cheque": None,
            }, what="دریافت نقد نمونه",
                extra_headers={"Idempotency-Key": "demo-pay-cash-1"})
            note("دریافت نقد نمونه", True)

    # چک پرداختی به تأمین‌کننده (پیش‌پرداخت؛ تخصیص روی فاکتور خرید ندارد)
    supplier_payments = items_of(api.ok(
        "GET", "/api/v1/supplier-payments?pageSize=200",
        what="پرداخت‌های تأمین‌کننده"))
    if "DEMO-SUP-PAY-CHQ-1" not in {p.get("reference")
                                    for p in supplier_payments}:
        api.ok("POST", "/api/v1/supplier-payments", {
            "supplierId": suppliers["DEMO-SUP-1"]["id"],
            "amount": 250_000_000, "method": "Cheque",
            "paymentDate": datetime.datetime.now(
                datetime.timezone.utc).isoformat(),
            "reference": "DEMO-SUP-PAY-CHQ-1",
            "notes": "چک پرداختی نمونه برای بازبینی",
            "allocations": [], "varianceApprovalReason": None,
            "treasuryAccountId": None,
            "cheque": {"chequeNumber": "DEMO-CHQ-2001",
                       "bankName": "بانک نمونه",
                       "dueDate": (today + datetime.timedelta(
                           days=30)).isoformat()},
            "idempotencyKey": "demo-supplier-cheque-1",
        }, what="چک پرداختی نمونه")
        note("چک پرداختی DEMO-CHQ-2001", True)

    # ---- صندوق: شیفت باز و چند فروش (نقد، کارت، تخفیف و یک برگشت) ----
    orders_page = api.ok("GET", "/api/v1/orders?pageSize=1",
                         what="نرخ مالیات فروش")
    tax_rate = orders_page.get("taxRatePercent", 10) \
        if isinstance(orders_page, dict) else 10
    current = api.ok("GET", "/api/v1/pos/shifts/current",
                     what="شیفت جاری صندوق")
    shift = current.get("shift") if isinstance(current, dict) else None
    pos_skipped = False
    if shift is None:
        shift = api.ok("POST", "/api/v1/pos/shifts/open", {
            "warehouseId": retail_warehouse["id"],
            "openingCash": 5_000_000,
        }, what="باز کردن شیفت صندوق نمونه")
        note(f"شیفت صندوق {shift.get('number')}", True)
    elif shift.get("warehouseId") != retail_warehouse["id"]:
        # شیفت بازِ دیگری را دست نمی‌زنیم؛ فروش نمونه روی انبار اشتباه
        # ثبت نمی‌شود و در گزارش گفته می‌شود.
        pos_skipped = True
    pos_sales = []
    if not pos_skipped:
        sale_specs = [
            ("demo-pos-sale-1", [("DEMO-P13", 6)], 0, "cash"),
            ("demo-pos-sale-2", [("DEMO-P05", 2), ("DEMO-P16", 3)], 0,
             "card"),
            ("demo-pos-sale-3", [("DEMO-P15", 4)], 8000, "mixed"),
        ]
        for sale_key, sale_lines, discount, pay_kind in sale_specs:
            subtotal = sum(price_of[code] * quantity
                           for code, quantity in sale_lines)
            tax = sum(round(price_of[code] * quantity * tax_rate / 100, 2)
                      for code, quantity in sale_lines)
            total = subtotal + tax - discount
            cash_paid = total if pay_kind == "cash" else \
                round(total * 0.5) if pay_kind == "mixed" else 0
            card_paid = total - cash_paid
            sale = api.ok("POST", "/api/v1/pos/sales", {
                "shiftId": shift["id"],
                "lines": [{"productId": products[code]["id"],
                           "quantity": quantity}
                          for code, quantity in sale_lines],
                "cashAmount": cash_paid, "cardAmount": card_paid,
                "discountAmount": discount, "idempotencyKey": sale_key,
            }, what=f"فروش صندوق {sale_key}")
            pos_sales.append(sale)
            note(f"فروش صندوق {sale.get('number')}", False)
        # برگشت فروش سوم؛ تکرار آن 409 می‌گیرد و یعنی قبلاً برگشت خورده.
        status, _payload = api.call(
            "POST", f"/api/v1/pos/sales/{pos_sales[-1]['id']}/return",
            {"shiftId": shift["id"],
             "reason": "برگشت نمونه برای بازبینی صندوق"})
        if status < 400:
            note("برگشت فروش صندوق نمونه", True)
        elif status != 409:
            raise ApiError(f"برگشت فروش صندوق ناموفق بود (HTTP {status})")

    # ---- قفسه‌های پلانوگرام و یک مشاهده‌ی تصویری با مغایرت ----
    existing_slots = items_of(api.ok(
        "GET", f"/api/v1/visual/slots?warehouseId={retail_warehouse['id']}",
        what="قفسه‌های پلانوگرام"))
    slot_codes = {slot.get("code") for slot in existing_slots}
    for slot_code, location, kind, product_code, capacity, low, _qty in \
            SHELF_SLOTS:
        if slot_code in slot_codes:
            continue
        api.ok("POST", "/api/v1/visual/slots", {
            "warehouseId": retail_warehouse["id"], "code": slot_code,
            "locationName": location, "locationType": kind,
            "productId": products[product_code]["id"],
            "capacity": capacity, "lowThreshold": low,
            "baselineMediaReference": f"demo://baseline/{slot_code.lower()}",
        }, what=f"قفسه {slot_code}")
        note(f"قفسه {slot_code}", True)
    slots_now = items_of(api.ok(
        "GET", f"/api/v1/visual/slots?warehouseId={retail_warehouse['id']}",
        what="قفسه‌های پلانوگرام"))
    sessions = items_of(api.ok("GET", "/api/v1/visual/sessions",
                               what="جلسه‌های انبارگردانی تصویری"))
    if "مشاهده نمونه DEMO-VIS-1" not in {s.get("note") for s in sessions}:
        counts = []
        for slot in slots_now:
            if slot.get("code") not in ("DEMO-S01", "DEMO-S03",
                                        "DEMO-S04", "DEMO-S06"):
                continue
            expected = slot.get("expectedQuantity") or 0
            observed = max(0, min(slot.get("capacity") or 0, expected - 4))
            counts.append({"slotId": slot["id"],
                           "observedQuantity": observed,
                           "countMethod": "Manual",
                           "confidencePercent": None,
                           "note": "شمارش نمونه؛ مغایرت عمدی برای بررسی مدیر"})
        if counts:
            api.ok("POST", "/api/v1/visual/sessions", {
                "warehouseId": retail_warehouse["id"],
                "mediaReference": "demo://shelf-photo-1",
                "note": "مشاهده نمونه DEMO-VIS-1",
                "counts": counts,
            }, what="مشاهده‌ی تصویری نمونه")
            note("مشاهده‌ی تصویری DEMO-VIS-1", True)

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
    print(f"  کالا: {len(PRODUCTS)} با بارکد | مشتری: {len(CUSTOMERS)} | "
          f"تأمین‌کننده: {len(SUPPLIERS)} | قفسه: {len(SHELF_SLOTS)}")
    print("  سفارش‌ها: " + "، ".join(
        f"{orders[key].get('orderNumber', key)}="
        f"{orders[key].get('status')}" for key in orders))
    if pos_skipped:
        print("  هشدار: شیفت باز صندوق روی انبار دیگری بود؛ فروش نمونه‌ی "
              "صندوق ثبت نشد. شیفت را ببندید و دوباره اجرا کنید.")
    else:
        print(f"  شیفت صندوق {shift.get('number')} باز ماند تا بستن روز "
              "را خودتان تست کنید.")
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
