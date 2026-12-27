using Haseb.Api.Models;

namespace Haseb.Api.Data;

/// <summary>
/// کاتالوگ ثابت دسترسی‌ها، نقش‌های سیستمی و ماتریس پیش‌فرض نقش↔دسترسی
/// (سند طراحی docs/design/auth-roles-audit-fa.md بخش‌های ۶ و ۷).
/// شناسه‌ها ثابت و ترتیبی‌اند تا seed در Migration قطعی باشد؛ دسترسی تازه
/// فقط به انتهای فهرست اضافه می‌شود و کد موجود هرگز تغییر نمی‌کند.
/// </summary>
public static class AuthSeed
{
    // (کد، نام فارسی، دسته)
    private static readonly (string Code, string NameFa, string CategoryFa)[] PermissionCatalog =
    [
        ("products.view", "مشاهده کالاها", "کالاها"),
        ("products.create", "ایجاد کالا", "کالاها"),
        ("products.update", "ویرایش کالا", "کالاها"),
        ("products.delete", "حذف کالا", "کالاها"),
        ("inventory.view", "مشاهده موجودی و گردش انبار", "انبار"),
        ("inventory.adjust", "ثبت گردش دستی انبار", "انبار"),
        ("inventory.receive", "ثبت رسید ورود کالا", "انبار"),
        ("inventory.minimum.update", "تنظیم حداقل موجودی", "انبار"),
        ("inventory.alerts.view", "مشاهده هشدارهای انبار", "انبار"),
        ("reservations.view", "مشاهده رزروها", "رزرو موجودی"),
        ("reservations.create", "ایجاد رزرو", "رزرو موجودی"),
        ("reservations.release", "آزادسازی رزرو", "رزرو موجودی"),
        ("reservations.consume", "مصرف رزرو", "رزرو موجودی"),
        ("warehouses.view", "مشاهده انبارها", "انبارها"),
        ("warehouses.manage", "مدیریت انبارها", "انبارها"),
        ("transfers.view", "مشاهده انتقال‌ها", "انتقال بین انبارها"),
        ("transfers.create", "ایجاد انتقال", "انتقال بین انبارها"),
        ("transfers.ship", "ارسال انتقال", "انتقال بین انبارها"),
        ("transfers.receive", "دریافت انتقال", "انتقال بین انبارها"),
        ("transfers.cancel", "لغو انتقال", "انتقال بین انبارها"),
        ("quarantine.return", "ثبت برگشت به قرنطینه", "قرنطینه و ضایعات"),
        ("quarantine.release", "آزادسازی از قرنطینه", "قرنطینه و ضایعات"),
        ("inventory.writeoff", "ثبت ضایعات و کسری", "قرنطینه و ضایعات"),
        ("customers.view", "مشاهده مشتریان", "مشتریان"),
        ("customers.create", "ایجاد مشتری", "مشتریان"),
        ("customers.update", "ویرایش مشتری", "مشتریان"),
        ("customers.activate", "فعال/غیرفعال‌سازی مشتری", "مشتریان"),
        ("customers.delete", "حذف مشتری", "مشتریان"),
        ("customers.balance.view", "مانده و صورت‌حساب مشتری", "مشتریان"),
        ("price-lists.view", "مشاهده لیست‌های قیمت", "لیست‌های قیمت"),
        ("price-lists.manage", "مدیریت لیست‌های قیمت", "لیست‌های قیمت"),
        ("orders.view", "مشاهده سفارش‌ها", "سفارش‌ها"),
        ("orders.create", "ایجاد سفارش", "سفارش‌ها"),
        ("orders.update", "ویرایش سفارش", "سفارش‌ها"),
        ("orders.confirm", "تأیید سفارش", "سفارش‌ها"),
        ("orders.cancel", "لغو سفارش", "سفارش‌ها"),
        ("orders.re-reserve", "رزرو مجدد سفارش", "سفارش‌ها"),
        ("orders.load", "بارگیری سفارش", "سفارش‌ها"),
        ("orders.deliver", "تحویل سفارش", "سفارش‌ها"),
        ("orders.complete", "تکمیل سفارش", "سفارش‌ها"),
        ("orders.returns.create", "ثبت برگشت سفارش", "سفارش‌ها"),
        ("orders.credit.approve", "تأیید عبور از سقف اعتبار", "تأییدها"),
        ("orders.discount.approve", "تأیید تخفیف بالاتر از سقف", "تأییدها"),
        ("invoices.view", "مشاهده فاکتورها", "فاکتورها"),
        ("returns.view", "مشاهده برگشت‌ها", "برگشت‌ها"),
        ("returns.approve", "تأیید و بازرسی برگشت", "برگشت‌ها"),
        ("payments.view", "مشاهده پرداخت‌ها", "پرداخت‌ها"),
        ("payments.create", "ثبت پرداخت", "پرداخت‌ها"),
        ("payments.reverse", "برگشت پرداخت", "پرداخت‌ها"),
        ("customers.credit.apply", "اعمال اعتبار مشتری روی فاکتور", "پرداخت‌ها"),
        ("reports.overdue.view", "گزارش فاکتورهای سررسیدگذشته", "گزارش‌ها"),
        ("users.manage", "مدیریت کاربران", "مدیریت سیستم"),
        ("roles.manage", "مدیریت نقش‌ها و دسترسی‌ها", "مدیریت سیستم"),
        ("audit.view", "مشاهده گزارش ممیزی", "مدیریت سیستم"),
        ("settings.manage", "مدیریت تنظیمات سیستم", "مدیریت سیستم"),
        // خرید و تأمین‌کنندگان فاز A (سند طراحی purchasing-suppliers-fa بخش ۵).
        ("suppliers.view", "مشاهده تأمین‌کنندگان", "تأمین‌کنندگان"),
        ("suppliers.create", "ایجاد تأمین‌کننده", "تأمین‌کنندگان"),
        ("suppliers.update", "ویرایش تأمین‌کننده", "تأمین‌کنندگان"),
        ("suppliers.activate", "فعال/غیرفعال‌سازی تأمین‌کننده", "تأمین‌کنندگان"),
        ("suppliers.delete", "حذف تأمین‌کننده", "تأمین‌کنندگان"),
        ("purchase-orders.view", "مشاهده سفارش‌های خرید", "سفارش‌های خرید"),
        ("purchase-orders.create", "ایجاد سفارش خرید", "سفارش‌های خرید"),
        ("purchase-orders.update", "ویرایش سفارش خرید", "سفارش‌های خرید"),
        ("purchase-orders.confirm", "تأیید سفارش خرید", "سفارش‌های خرید"),
        ("purchase-orders.cancel", "لغو سفارش خرید", "سفارش‌های خرید"),
        ("purchase-orders.complete", "تکمیل و بستن باقی‌مانده سفارش خرید", "سفارش‌های خرید"),
        // رسید خرید و فاکتور خرید فاز B (سند طراحی purchasing-suppliers-fa
        // بخش‌های ۲٫۳، ۲٫۴، ۴ و ۵٫۲)؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        ("purchase-receipts.view", "مشاهده رسیدهای خرید", "رسیدهای خرید"),
        ("purchase-receipts.create", "ثبت رسید خرید", "رسیدهای خرید"),
        ("purchase-orders.over-receive", "تأیید بیش‌دریافت سفارش خرید", "رسیدهای خرید"),
        ("purchase-receipts.without-order", "ثبت رسید خرید بدون سفارش", "رسیدهای خرید"),
        ("purchase-invoices.view", "مشاهده فاکتورهای خرید", "فاکتورهای خرید"),
        ("purchase-invoices.create", "ثبت و نهایی‌کردن فاکتور خرید", "فاکتورهای خرید"),
        ("purchase-invoices.reverse", "ثبت سند برگشتی فاکتور خرید", "فاکتورهای خرید"),
        ("purchase-invoices.match.approve", "تأیید استثنای تطبیق سه‌جانبه فاکتور خرید", "فاکتورهای خرید"),
        ("suppliers.balance.view", "مانده و بدهی تأمین‌کننده", "تأمین‌کنندگان"),
        // پرداخت به تأمین‌کننده و برگشت کالا (فاز C خرید؛ سند طراحی
        // purchasing-suppliers-fa بخش‌های ۲٫۵، ۲٫۶ و ۵)؛ فقط به انتهای
        // کاتالوگ اضافه شده‌اند.
        ("purchase-returns.view", "مشاهده برگشت‌های خرید", "برگشت به تأمین‌کننده"),
        ("purchase-returns.create", "ثبت برگشت کالا به تأمین‌کننده", "برگشت به تأمین‌کننده"),
        ("purchase-returns.approve", "تأیید بستانکاری برگشت خرید", "برگشت به تأمین‌کننده"),
        ("supplier-payments.view", "مشاهده پرداخت‌های تأمین‌کننده", "پرداخت تأمین‌کننده"),
        ("supplier-payments.create", "ثبت پرداخت به تأمین‌کننده", "پرداخت تأمین‌کننده"),
        ("supplier-payments.reverse", "برگشت پرداخت تأمین‌کننده", "پرداخت تأمین‌کننده"),
        // خزانه‌داری و اسناد مالی فاز A (سند طراحی finance-reports-fa
        // بخش ۳)؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        ("finance.accounts.view", "مشاهده حساب‌های خزانه و مانده‌ها", "خزانه‌داری"),
        ("finance.accounts.manage", "مدیریت حساب‌های خزانه و دسته‌بندی مالی", "خزانه‌داری"),
        ("finance.entries.view", "مشاهده دفتر اسناد مالی", "خزانه‌داری"),
        ("finance.documents.view", "مشاهده سندهای مالی", "خزانه‌داری"),
        ("finance.documents.create", "ثبت سند مالی (هزینه/درآمد/انتقال/افتتاحیه)", "خزانه‌داری"),
        ("finance.documents.reverse", "برگشت سند مالی", "خزانه‌داری"),
        // چک و گزارش‌های فاز B مالی (سند طراحی finance-reports-fa
        // بخش‌های ۴ و ۵)؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        ("finance.cheques.view", "مشاهده چک‌های دریافتی و پرداختی", "چک"),
        ("finance.cheques.manage", "واگذاری، وصول/پاس‌کردن و برگشت چک", "چک"),
        ("finance.reports.view", "مشاهده گزارش‌های مالی و عملیاتی", "گزارش‌های مالی"),
        // داشبورد مدیریتی و هشدارهای مالی فاز C (سند طراحی
        // finance-reports-fa بخش ۶)؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        ("finance.dashboard.view", "مشاهده داشبورد مدیریتی و مغایرت‌گیری مالی", "داشبورد مدیریتی"),
        ("finance.alerts.view", "مشاهده هشدارهای مالی", "داشبورد مدیریتی"),
        // توزیع و ناوگان فاز A (سند طراحی distribution-fleet-fa بخش ۷)؛
        // فقط به انتهای کاتالوگ اضافه شده‌اند. راننده هیچ‌کدام را ندارد؛
        // دسترسی «سفرهای من» در فاز B با کد جدا و محدود به سفر خودش می‌آید.
        ("fleet.vehicles.view", "مشاهده خودروها", "ناوگان"),
        ("fleet.vehicles.manage", "ساخت و ویرایش خودرو و تغییر وضعیت آن", "ناوگان"),
        ("fleet.vehicles.delete", "حذف خودرو", "ناوگان"),
        ("fleet.drivers.view", "مشاهده راننده‌ها", "ناوگان"),
        ("fleet.drivers.manage", "ساخت و ویرایش راننده و فعال/غیرفعال‌سازی آن", "ناوگان"),
        ("fleet.drivers.delete", "حذف راننده", "ناوگان"),
        ("fleet.routes.view", "مشاهده مسیرهای توزیع", "مسیرهای توزیع"),
        ("fleet.routes.manage", "ساخت و ویرایش مسیر توزیع و فعال/غیرفعال‌سازی آن", "مسیرهای توزیع"),
        ("fleet.routes.delete", "حذف مسیر توزیع", "مسیرهای توزیع"),
        ("fleet.routes.assign", "انتساب مشتری به مسیر توزیع", "مسیرهای توزیع"),
        // سفر توزیع و وصول راننده فاز B (سند طراحی distribution-fleet-fa
        // بخش‌های ۴ تا ۷)؛ فقط به انتهای کاتالوگ اضافه شده‌اند. دسترسی
        // «سفرهای من» راننده جدا از مدیریت سفر است و مالکیت سفر هم
        // سمت سرور بررسی می‌شود؛ داشتن دسترسی به‌تنهایی کافی نیست.
        ("distribution.trips.view", "مشاهده سفرهای توزیع", "سفر توزیع"),
        ("distribution.trips.manage", "ساخت و برنامه‌ریزی سفر، انتساب سفارش و تغییر وضعیت سفر", "سفر توزیع"),
        ("distribution.trips.load", "بارگیری سفارش روی خودروی سفر", "سفر توزیع"),
        ("distribution.trips.override-capacity", "تأیید عبور از ظرفیت خودرو یا زنجیره‌ی سرد", "سفر توزیع"),
        ("distribution.my-trips.view", "مشاهده سفرهای خودم (راننده)", "سفر توزیع"),
        ("distribution.my-trips.deliver", "ثبت تحویل، تحویل ناموفق و مرجوعی در سفر خودم", "سفر توزیع"),
        ("distribution.my-trips.collect", "ثبت وصول وجه از مشتری در سفر خودم", "سفر توزیع"),
        ("distribution.collections.view", "مشاهده مانده‌ی وصول راننده‌ها", "سفر توزیع"),
        // بستن سفر و تسویه فاز C؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        // تأیید کسری موجودی خودرو و تحویل وجه از برنامه‌ریزی سفر جداست
        // تا سازنده و تأییدکننده‌ی مغایرت یکی نباشند.
        ("distribution.trips.close", "برگشت موجودی خودرو و بستن و تسویه‌ی سفر", "سفر توزیع"),
        ("distribution.shortages.approve", "ثبت و تأیید کسری موجودی خودرو", "سفر توزیع"),
        ("distribution.handovers.create", "تحویل وجه و چک راننده به خزانه", "سفر توزیع"),
        ("distribution.reports.view", "گزارش عملکرد راننده و خودرو و هشدارهای توزیع", "سفر توزیع"),
        // درگاه مشتری: فقط نقش «مشتری» این‌ها را دارد و مدیر سیستم هم
        // ندارد؛ درگاه فقط داده‌ی مشتریِ وصل به حساب را نشان می‌دهد و
        // هیچ endpoint داخلی با این دسترسی‌ها باز نمی‌شود.
        ("portal.me.view", "مشاهده حساب من در درگاه مشتری", "درگاه مشتری"),
        ("portal.orders.view", "مشاهده سفارش‌های من در درگاه مشتری", "درگاه مشتری"),
        ("portal.invoices.view", "مشاهده فاکتورهای من در درگاه مشتری", "درگاه مشتری"),
        ("portal.balance.view", "مشاهده مانده حساب من در درگاه مشتری", "درگاه مشتری"),
        // صندوق فروشگاهی و انبارگردانی تصویری؛ فقط به انتهای کاتالوگ اضافه شده‌اند.
        ("pos.view", "مشاهده صندوق فروشگاهی و فروش‌ها", "صندوق فروشگاهی"),
        ("pos.sell", "ثبت فروش صندوق", "صندوق فروشگاهی"),
        ("pos.return", "ثبت برگشت فروش صندوق", "صندوق فروشگاهی"),
        ("pos.shift.manage", "باز و بستن شیفت صندوق", "صندوق فروشگاهی"),
        ("pos.report.view", "گزارش فروش صندوق و بستن روز", "صندوق فروشگاهی"),
        ("visual.view", "مشاهده قفسه‌ها و انبارگردانی تصویری", "انبارگردانی تصویری"),
        ("visual.manage", "تعریف قفسه و ظرفیت پلانوگرام", "انبارگردانی تصویری"),
        ("visual.count", "ثبت مشاهده و شمارش روزانه", "انبارگردانی تصویری"),
        ("visual.approve", "تأیید مغایرت و سند اصلاحی انبارگردانی", "انبارگردانی تصویری"),
        // ورود دسته‌ای از CSV/Excel و انبارگردانی دوره‌ای؛ فقط به انتهای
        // کاتالوگ اضافه شده‌اند. شمارش و تأیید انبارگردانی جدا هستند تا
        // شمارنده و تأییدکننده‌ی مغایرت بتوانند دو نفر باشند.
        ("import.products", "ورود دسته‌ای کالاها از فایل", "ورود دسته‌ای"),
        ("import.customers", "ورود دسته‌ای مشتریان از فایل", "ورود دسته‌ای"),
        ("stocktake.view", "مشاهده جلسه‌های انبارگردانی دوره‌ای", "انبارگردانی دوره‌ای"),
        ("stocktake.create", "ساخت و لغو جلسه‌ی انبارگردانی دوره‌ای", "انبارگردانی دوره‌ای"),
        ("stocktake.count", "ثبت شمارش انبارگردانی دوره‌ای", "انبارگردانی دوره‌ای"),
        ("stocktake.approve", "تأیید انبارگردانی و سند اصلاحی موجودی", "انبارگردانی دوره‌ای"),
        ("accounting.view", "مشاهده حسابداری و گزارش‌ها", "حسابداری"),
        ("accounting.manage", "مدیریت کدینگ و دوره مالی", "حسابداری"),
        ("accounting.post", "ثبت و برگشت سند حسابداری", "حسابداری"),
        ("payroll.view", "مشاهده حقوق و دستمزد", "حقوق و دستمزد"),
        ("payroll.manage", "مدیریت کارکنان، حضور و محاسبه حقوق", "حقوق و دستمزد"),
        ("payroll.approve", "تأیید حقوق محاسبه‌شده", "حقوق و دستمزد"),
        ("tax.view", "مشاهده صورتحساب الکترونیکی", "سامانه مودیان"),
        ("tax.manage", "آماده‌سازی صورتحساب الکترونیکی", "سامانه مودیان"),
        ("gps.ping", "ثبت موقعیت سفر خودم", "GPS و مسیر"),
        ("gps.view", "مشاهده موقعیت و پیشنهاد مسیر", "GPS و مسیر"),
        ("visual.ai", "شمارش تصویری آزمایشی", "انبارگردانی تصویری"),
        // تأیید تخفیف صندوق بالاتر از سقف (ممیزی امنیتی): جدا از فروش تا
        // صندوق‌دار نتواند تخفیف بزرگ خودش را تأیید کند.
        ("pos.discount.approve", "تأیید تخفیف صندوق بالاتر از سقف", "صندوق فروشگاهی"),
        // پرداخت حقوق از تأیید آن جداست (تفکیک سازنده/تأییدکننده/
        // پرداخت‌کننده)؛ به انتهای کاتالوگ اضافه شده تا شناسه‌ی
        // دسترسی‌های قبلی جابه‌جا نشود.
        ("payroll.pay", "پرداخت حقوق تأییدشده", "حقوق و دستمزد"),
    ];

    // (کد، نام فارسی، شرح)
    private static readonly (string Code, string NameFa, string DescriptionFa)[] RoleCatalog =
    [
        ("system-admin", "مدیر سیستم", "همه‌ی دسترسی‌ها؛ مدیریت کاربران و نقش‌ها"),
        ("sales-manager", "مدیر فروش", "مشتری، قیمت، سفارش و تأیید اعتبار/تخفیف"),
        ("sales-rep", "کارشناس فروش / ویزیتور", "ثبت مشتری و سفارش، بدون تأیید استثنا"),
        ("warehouse-manager", "مدیر انبار", "همه‌ی عملیات انبار، ضایعات و بازرسی برگشت"),
        ("storekeeper", "انباردار", "رسید، گردش، رزرو، انتقال و بارگیری"),
        ("distribution-manager", "مدیر توزیع", "بارگیری، تحویل، تکمیل و برگشت سفارش"),
        ("driver", "راننده", "مشاهده و تحویل سفارش، ثبت برگشت"),
        ("finance-manager", "مدیر مالی", "فاکتور، پرداخت، اعمال اعتبار و گزارش سررسید"),
        ("operator", "اپراتور", "مشاهده و ثبت پایه‌ی سفارش"),
        // خرید فاز A: سازنده و تأییدکننده‌ی تعهد خرید یکی نیستند.
        ("purchasing-manager", "مدیر خرید", "تأمین‌کننده، سفارش خرید و تأیید/لغو/تکمیل آن"),
        ("purchasing-specialist", "کارشناس خرید", "ثبت تأمین‌کننده و پیش‌نویس سفارش خرید، بدون تأیید تعهد"),
        // خزانه‌داری فاز A: کارشناس مالی سند ثبت می‌کند ولی حساب مدیریت
        // نمی‌کند و سند برگشت نمی‌زند؛ مشاهده‌گر مالی فقط می‌بیند.
        ("finance-operator", "کارشناس مالی", "مشاهده خزانه و دفتر و ثبت سند مالی، بدون مدیریت حساب و برگشت سند"),
        ("finance-viewer", "مشاهده‌گر مالی", "فقط مشاهده حساب‌های خزانه، دفتر و سندهای مالی"),
        // حساب خودِ مشتری در درگاه؛ فقط داده‌ی همان مشتری، فقط خواندنی،
        // و با هیچ نقش داخلی ترکیب نمی‌شود (در UserAdminService اجبار می‌شود).
        ("customer-portal", "مشتری", "مشاهده سفارش، فاکتور و مانده‌ی حساب خود در درگاه مشتری"),
        ("pos-cashier", "صندوق‌دار", "فروش سریع، برگشت با دلیل و بستن شیفت صندوق"),
        ("shop-manager", "مدیر مغازه", "صندوق، گزارش روز و تأیید انبارگردانی تصویری"),
    ];

    // ماتریس پیش‌فرض؛ مدیر سیستم همه‌ی دسترسی‌ها را دارد.
    private static readonly Dictionary<string, string[]> RoleMatrix = new()
    {
        ["sales-manager"] =
        [
            "products.view", "inventory.view", "inventory.alerts.view",
            "customers.view", "customers.create", "customers.update",
            "customers.activate", "customers.balance.view",
            // ورود دسته‌ای مشتری با مدیر فروش است، نه کارشناس.
            "import.customers",
            "price-lists.view", "price-lists.manage",
            "orders.view", "orders.create", "orders.update", "orders.confirm",
            "orders.cancel", "orders.re-reserve", "orders.complete",
            "orders.returns.create", "orders.credit.approve",
            "orders.discount.approve",
            "invoices.view", "returns.view", "payments.view",
            "reports.overdue.view",
            // مسیر توزیع با فروش هم هست: مشاهده و انتساب مشتری.
            "fleet.vehicles.view",
            "fleet.routes.view", "fleet.routes.assign",
            "distribution.trips.view",
        ],
        ["sales-rep"] =
        [
            "products.view", "inventory.view",
            "customers.view", "customers.create", "customers.update",
            "customers.balance.view",
            "price-lists.view",
            "orders.view", "orders.create", "orders.update", "orders.confirm",
            "orders.cancel", "orders.re-reserve",
            "invoices.view",
            "fleet.routes.view",
        ],
        ["warehouse-manager"] =
        [
            "products.view", "products.create", "products.update",
            "inventory.view", "inventory.adjust", "inventory.receive",
            "inventory.minimum.update", "inventory.alerts.view",
            "reservations.view", "reservations.create", "reservations.release",
            "reservations.consume",
            "warehouses.view", "warehouses.manage",
            "transfers.view", "transfers.create", "transfers.ship",
            "transfers.receive", "transfers.cancel",
            "quarantine.return", "quarantine.release", "inventory.writeoff",
            "orders.view", "returns.view", "returns.approve",
            // مشاهده‌ی خرید برای آمادگی رسید (فاز B خرید).
            "suppliers.view", "purchase-orders.view",
            // رسید خرید با انبار است؛ بیش‌دریافت و رسید بدون سفارش با مدیر
            // خرید می‌ماند تا تعهد خرید را انبار نسازد.
            "purchase-receipts.view", "purchase-receipts.create",
            "purchase-invoices.view",
            // برگشت کالا خروج انبار است؛ تأیید بستانکاری با خرید/مالی است.
            "purchase-returns.view", "purchase-returns.create",
            // مشاهده‌ی ناوگان برای هماهنگی بارگیری؛ مدیریت با توزیع است.
            "fleet.vehicles.view", "fleet.drivers.view", "fleet.routes.view",
            // مشاهده و بارگیری سفر با انبار هم هست؛ برنامه‌ریزی با توزیع است.
            "distribution.trips.view", "distribution.trips.load",
            // برگشت موجودی خودرو به انبار و تأیید کسری آن با مدیر انبار
            // هم هست (عملیات موجودی)؛ بستن مالی سفر با مدیر توزیع است.
            "distribution.trips.close",
            "distribution.shortages.approve",
            // ورود دسته‌ای کالا و انبارگردانی دوره‌ای با مدیر انبار است.
            "import.products",
            "stocktake.view", "stocktake.create",
            "stocktake.count", "stocktake.approve",
        ],
        ["storekeeper"] =
        [
            "products.view",
            "inventory.view", "inventory.adjust", "inventory.receive",
            "inventory.alerts.view",
            "reservations.view", "reservations.release", "reservations.consume",
            "warehouses.view",
            "transfers.view", "transfers.ship", "transfers.receive",
            "quarantine.return",
            "orders.view", "orders.load",
            "suppliers.view", "purchase-orders.view",
            "purchase-receipts.view", "purchase-receipts.create",
            "purchase-returns.view", "purchase-returns.create",
            "fleet.vehicles.view",
            "distribution.trips.view", "distribution.trips.load",
            // انباردار می‌شمارد؛ تأیید مغایرت با مدیر انبار است.
            "stocktake.view", "stocktake.count",
        ],
        ["distribution-manager"] =
        [
            "products.view", "inventory.view", "warehouses.view",
            "transfers.view", "transfers.ship", "transfers.receive",
            "customers.view",
            "orders.view", "orders.load", "orders.deliver", "orders.complete",
            "orders.returns.create",
            "invoices.view", "returns.view",
            // مدیریت کامل ناوگان و مسیرها با مدیر توزیع است (فاز A).
            "fleet.vehicles.view", "fleet.vehicles.manage",
            "fleet.vehicles.delete",
            "fleet.drivers.view", "fleet.drivers.manage",
            "fleet.drivers.delete",
            "fleet.routes.view", "fleet.routes.manage",
            "fleet.routes.delete", "fleet.routes.assign",
            // سفر توزیع فاز B: برنامه‌ریزی، بارگیری، تأیید عبور از
            // ظرفیت و مشاهده‌ی مانده‌ی وصول راننده‌ها.
            "distribution.trips.view", "distribution.trips.manage",
            "distribution.trips.load",
            "distribution.trips.override-capacity",
            "distribution.collections.view",
            // بستن سفر، تأیید کسری و گزارش عملکرد با مدیر توزیع است؛
            // تحویل وجه را مالی می‌گیرد ولی مدیر توزیع هم می‌تواند ثبت کند.
            "distribution.trips.close",
            "distribution.shortages.approve",
            "distribution.handovers.create",
            "distribution.reports.view",
        ],
        ["driver"] =
        [
            // فاز B توزیع: راننده فقط سفرهای خودش را می‌بیند و روی
            // همان‌ها تحویل/مرجوعی/وصول ثبت می‌کند؛ دسترسی عمومی
            // سفارش‌ها برداشته شد تا تحویل سفارش دیگران ممکن نباشد.
            "distribution.my-trips.view",
            "distribution.my-trips.deliver",
            "distribution.my-trips.collect", "gps.ping",
        ],
        ["finance-manager"] =
        [
            "products.view", "price-lists.view",
            "customers.view", "customers.balance.view", "customers.credit.apply",
            "orders.view",
            "invoices.view", "returns.view",
            "payments.view", "payments.create", "payments.reverse",
            "reports.overdue.view",
            // مشاهده‌ی خرید برای آمادگی فاکتور و پرداخت (فاز C خرید).
            "suppliers.view", "purchase-orders.view",
            // فاکتور خرید و مانده‌ی تأمین‌کننده با مالی است؛ استثنای تطبیق
            // سه‌جانبه را مدیر خرید یا مالی تأیید می‌کند (سند طراحی بخش ۴).
            "purchase-receipts.view",
            "purchase-invoices.view", "purchase-invoices.create",
            "purchase-invoices.reverse", "purchase-invoices.match.approve",
            "suppliers.balance.view",
            // پرداخت به تأمین‌کننده و برگشت آن با مالی است؛ تأیید
            // بستانکاری برگشت هم مدیر خرید یا مالی انجام می‌دهد.
            "purchase-returns.view", "purchase-returns.approve",
            "supplier-payments.view", "supplier-payments.create",
            "supplier-payments.reverse",
            // خزانه‌داری فاز A با مدیر مالی است: حساب، دفتر، سند و برگشت.
            "finance.accounts.view", "finance.accounts.manage",
            "finance.entries.view", "finance.documents.view",
            "finance.documents.create", "finance.documents.reverse",
            // چک و گزارش‌های فاز B با مدیر مالی است.
            "finance.cheques.view", "finance.cheques.manage",
            "finance.reports.view",
            // داشبورد مدیریتی و هشدارهای مالی فاز C با مدیر مالی است.
            "finance.dashboard.view", "finance.alerts.view", "accounting.view", "accounting.manage", "accounting.post", "payroll.view", "payroll.manage", "payroll.approve", "payroll.pay", "tax.view", "tax.manage", "gps.view",
            // مانده‌ی وصول راننده‌ها برای تحویل وجه به خزانه (فاز C).
            "distribution.trips.view", "distribution.collections.view",
            // تحویل وجه/چک راننده به خزانه و گزارش توزیع با مدیر مالی.
            "distribution.handovers.create",
            "distribution.reports.view",
        ],
        ["finance-operator"] =
        [
            "customers.view", "customers.balance.view",
            "invoices.view", "payments.view", "payments.create",
            "suppliers.view", "suppliers.balance.view",
            "purchase-invoices.view",
            "supplier-payments.view", "supplier-payments.create",
            "finance.accounts.view", "finance.entries.view",
            "finance.documents.view", "finance.documents.create",
            // کارشناس مالی چرخه‌ی چک را اجرا می‌کند؛ گزارش‌های فاز B
            // (سود، سن بدهی/طلب) با مدیر و مشاهده‌گر مالی است و
            // گردش نقدی از دفتر اسناد برای او قابل مشاهده است.
            "finance.cheques.view", "finance.cheques.manage",
            // کارشناس مالی هشدارهای مالی را می‌بیند تا سررسیدها را پیگیری
            // کند؛ داشبورد مدیریتی (سود و شاخص‌ها) با مدیر و مشاهده‌گر است.
            "finance.alerts.view",
            // کارشناس مالی تحویل وجه راننده به خزانه را ثبت می‌کند.
            "distribution.handovers.create",
        ],
        // مشاهده‌گر مالی strictly فقط‌خواندنی است: هیچ دسترسی نوشتنی
        // (حسابداری/حقوق/مودیان و مانند آن) ندارد؛ فقط مشاهده.
        ["finance-viewer"] =
        [
            "invoices.view", "payments.view",
            "supplier-payments.view",
            "finance.accounts.view", "finance.entries.view",
            "finance.documents.view",
            "finance.cheques.view", "finance.reports.view",
            "finance.dashboard.view", "finance.alerts.view",
            // مشاهده‌گر مالی در حسابداری، حقوق و مودیان فقط خواندنی است:
            // نه کدینگ و دوره، نه ثبت سند، نه محاسبه/تأیید/پرداخت حقوق
            // و نه آماده‌سازی صورتحساب الکترونیکی.
            "accounting.view", "payroll.view", "tax.view", "gps.view",
        ],
        ["purchasing-manager"] =
        [
            "products.view", "inventory.view", "inventory.alerts.view",
            "warehouses.view",
            "suppliers.view", "suppliers.create", "suppliers.update",
            "suppliers.activate", "suppliers.delete",
            "purchase-orders.view", "purchase-orders.create",
            "purchase-orders.update", "purchase-orders.confirm",
            "purchase-orders.cancel", "purchase-orders.complete",
            "purchase-receipts.view", "purchase-receipts.create",
            "purchase-orders.over-receive", "purchase-receipts.without-order",
            "purchase-invoices.view", "purchase-invoices.create",
            "purchase-invoices.reverse", "purchase-invoices.match.approve",
            "suppliers.balance.view",
            "purchase-returns.view", "purchase-returns.create",
            "purchase-returns.approve",
            // پرداخت با مالی است؛ مدیر خرید مشاهده و تأیید مغایرت دارد.
            "supplier-payments.view",
        ],
        ["purchasing-specialist"] =
        [
            "products.view", "inventory.view", "warehouses.view",
            "suppliers.view", "suppliers.create", "suppliers.update",
            "purchase-orders.view", "purchase-orders.create",
            "purchase-orders.update",
            // کارشناس فاکتور را ثبت می‌کند ولی برگشت و استثنای تطبیق با
            // مدیر خرید/مالی است؛ رسید و بیش‌دریافت هم کار او نیست.
            "purchase-receipts.view",
            "purchase-invoices.view", "purchase-invoices.create",
            "suppliers.balance.view",
            // کارشناس برگشت را ثبت می‌کند؛ تأیید بستانکاری و پرداخت با
            // مدیر خرید/مالی است.
            "purchase-returns.view", "purchase-returns.create",
        ],
        ["operator"] =
        [
            "products.view", "inventory.view",
            "customers.view",
            "orders.view", "orders.create",
            "invoices.view",
        ],
        ["customer-portal"] =
        [
            "portal.me.view", "portal.orders.view",
            "portal.invoices.view", "portal.balance.view",
        ],
        ["pos-cashier"] =
        [
            "products.view", "inventory.view",
            "pos.view", "pos.sell", "pos.return", "pos.shift.manage",
            "visual.view", "visual.count",
        ],
        ["shop-manager"] =
        [
            "products.view", "inventory.view", "inventory.alerts.view",
            "warehouses.view", "customers.view", "invoices.view",
            "pos.view", "pos.sell", "pos.return", "pos.shift.manage",
            "pos.report.view", "pos.discount.approve",
            "visual.view", "visual.manage", "visual.count", "visual.approve",
            "import.products",
            "stocktake.view", "stocktake.create",
            "stocktake.count", "stocktake.approve",
            "finance.reports.view", "finance.dashboard.view",
        ],
    };

    // کدهای کاتالوگ برای ساخت policy هر دسترسی در Program.cs (فاز B).
    public static IReadOnlyList<string> PermissionCodes =>
        PermissionCatalog.Select(p => p.Code).ToArray();

    public static Permission[] Permissions => PermissionCatalog
        .Select((p, i) => new Permission
        {
            Id = i + 1, Code = p.Code, NameFa = p.NameFa, CategoryFa = p.CategoryFa
        })
        .ToArray();

    public static Role[] Roles => RoleCatalog
        .Select((r, i) => new Role
        {
            Id = i + 1, Code = r.Code, NameFa = r.NameFa,
            DescriptionFa = r.DescriptionFa, IsSystem = true
        })
        .ToArray();

    public static RolePermission[] RolePermissions
    {
        get
        {
            var permissionIdByCode = PermissionCatalog
                .Select((p, i) => (p.Code, Id: i + 1))
                .ToDictionary(x => x.Code, x => x.Id);
            var result = new List<RolePermission>();
            for (var i = 0; i < RoleCatalog.Length; i++)
            {
                var roleCode = RoleCatalog[i].Code;
                // مدیر سیستم همه‌ی دسترسی‌های داخلی را دارد؛ دسترسی‌های
                // درگاه مشتری عمداً بیرون‌اند چون درگاه هویت مشتری می‌خواهد،
                // نه قدرت مدیر، و حساب مدیر به هیچ مشتری‌ای وصل نیست.
                var codes = roleCode == "system-admin"
                    ? PermissionCatalog.Select(p => p.Code)
                        .Where(code => !code.StartsWith(
                            "portal.", StringComparison.Ordinal))
                    : RoleMatrix[roleCode];
                foreach (var code in codes.Distinct())
                    result.Add(new RolePermission
                    {
                        RoleId = i + 1,
                        PermissionId = permissionIdByCode[code]
                    });
            }
            return result.ToArray();
        }
    }
}
