using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Haseb.Api;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// سخت‌سازی تولید (فاز A): هدر Server افشا نمی‌شود و در Production لاگ
// کنسول ساخت‌یافته (JSON) است تا جمع‌آوری و جست‌وجوی لاگ ساده شود.
// هیچ رمز، توکن یا بدنه‌ی درخواستی لاگ نمی‌شود (لاگ درخواست پایین‌تر).
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
if (builder.Environment.IsProduction())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
        options.UseUtcTimestamp = true;
    });
    // لاگ SQL و لاگ داخلی میزبان در تولید فقط هشدار به بالا؛ لاگ درخواست
    // خودمان (روش، مسیر بدون query، وضعیت، زمان، شناسه‌ی پیگیری) کافی است.
    builder.Logging.AddFilter(
        "Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
    builder.Logging.AddFilter(
        "Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
}

// Swagger فقط در Development ثبت می‌شود؛ در Production نه endpoint دارد
// نه سند OpenAPI تولید می‌کند.
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
}

// CORS: حالت پیش‌فرض هم‌مبدأ است (وب تولیدی از nginx و پروکسی /api
// استفاده می‌کند و CORS لازم ندارد). فقط اگر کلاینت جداگانه‌ای روی مبدأ
// دیگری لازم شد، HASEB_CORS_ORIGINS را با فهرست دقیق مبدأها (جدا با
// ویرگول، مثل https://app.example.com) تنظیم کنید؛ «*» و مبدأ نامعتبر
// برنامه را متوقف می‌کند تا اشتباه پیکربندی بی‌صدا رد نشود.
var corsOrigins = (builder.Configuration["HASEB_CORS_ORIGINS"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries
        | StringSplitOptions.TrimEntries)
    .Select(origin =>
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp
                && uri.Scheme != Uri.UriSchemeHttps)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
            throw new InvalidOperationException(
                $"مبدأ CORS نامعتبر است: «{origin}». HASEB_CORS_ORIGINS باید فهرست دقیق " +
                "مبدأها باشد (مثل https://app.example.com)؛ «*» مجاز نیست.");
        return uri.GetLeftPart(UriPartial.Authority);
    })
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .ToArray();
if (corsOrigins.Length > 0)
    builder.Services.AddCors(options => options.AddPolicy("haseb-web",
        policy => policy.WithOrigins(corsOrigins)
            .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

// پشت پروکسی معکوس (nginx تولیدی یا پروکسی TLS بیرونی): فقط وقتی
// HASEB_TRUST_PROXY=true است هدرهای X-Forwarded-For/Proto پذیرفته
// می‌شوند تا IP واقعی برای محدودیت نرخ و https بودن برای کوکی و HSTS
// درست تشخیص داده شود. این را فقط وقتی فعال کنید که API مستقیم از
// اینترنت در دسترس نیست (در compose تولیدی پورت API فقط روی localhost
// باز است و دسترسی بیرونی از nginx می‌گذرد).
var trustProxy = builder.Configuration.GetValue("HASEB_TRUST_PROXY", false);
if (trustProxy)
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor
            | ForwardedHeaders.XForwardedProto;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });

// HSTS فقط روی پاسخ https فرستاده می‌شود (رفتار پیش‌فرض ASP.NET Core)؛
// پس پشت پروکسی TLS با HASEB_TRUST_PROXY فعال می‌شود و روی http ساده
// اثری ندارد. includeSubDomains عمداً خاموش است تا زیردامنه‌های بدون
// TLS قفل نشوند؛ بعد از اطمینان از TLS همه‌ی زیردامنه‌ها می‌توان روشنش کرد.
builder.Services.AddHsts(options =>
    options.MaxAge = TimeSpan.FromDays(365));

// فشرده‌سازی پاسخ (فاز D کارایی): فهرست‌ها و گزارش‌های JSON بزرگ‌اند و
// Brotli/Gzip حجم انتقال را کم می‌کند. روی HTTPS عمداً فعال نیست
// (EnableForHttps=false، پیش‌فرض امن ASP.NET Core در برابر حمله‌ی
// BREACH روی پاسخ‌های حاوی راز)؛ در تولید، nginx جلوی API پاسخ‌های
// پروکسی‌شده را gzip می‌کند (gzip_proxied در nginx.conf) و دارایی‌های
// وب هم همان‌جا فشرده و کش می‌شوند.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = false;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes
        .Concat(["application/json", "text/csv"]);
});

// رمز دیتابیس هیچ مقدار پیش‌فرضی ندارد؛ بدون تنظیمات، برنامه با خطای روشن متوقف می‌شود.
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "رشته اتصال دیتابیس تنظیم نشده است. متغیر ConnectionStrings__Default را تنظیم کنید " +
        "(در Docker Compose از فایل haseb/.env و متغیر POSTGRES_PASSWORD خوانده می‌شود).");

builder.Services.AddDbContext<HasebDbContext>(options =>
    options.UseNpgsql(connectionString));

// مهلت پیش‌فرض رزرو موجودی (ساعت) و کار پس‌زمینه‌ی آزادسازی رزرو منقضی.
var reservationLifetimeHours = builder.Configuration
    .GetValue("Inventory:ReservationLifetimeHours", 48.0);
if (reservationLifetimeHours <= 0)
    throw new InvalidOperationException(
        "مهلت رزرو موجودی (Inventory:ReservationLifetimeHours) باید مثبت باشد.");
builder.Services.AddHostedService<ReservationExpiryService>();

// آستانه‌های هشدار انبار (فاز ۵)؛ در هر درخواست هشدارها قابل بازنویسی‌اند:
//   Inventory:NearExpiryAlertDays            نزدیک انقضا، پیش‌فرض ۳۰ روز
//   Inventory:ReservationExpiringAlertHours  رزرو در آستانه انقضا، پیش‌فرض ۱۲ ساعت
//   Inventory:StaleTransferAlertDays         انتقال در راه طولانی، پیش‌فرض ۳ روز
var alertThresholds = new AlertThresholds(
    builder.Configuration.GetValue("Inventory:NearExpiryAlertDays", 30),
    builder.Configuration.GetValue("Inventory:ReservationExpiringAlertHours", 12.0),
    builder.Configuration.GetValue("Inventory:StaleTransferAlertDays", 3.0));
if (alertThresholds.NearExpiryDays is < 0 or > 3650
    || alertThresholds.ReservationExpiringWithinHours is <= 0 or > 720
    || alertThresholds.TransferStaleDays is <= 0 or > 365)
    throw new InvalidOperationException(
        "آستانه‌های هشدار انبار معتبر نیستند؛ Inventory:NearExpiryAlertDays باید بین ۰ تا ۳۶۵۰ روز، " +
        "Inventory:ReservationExpiringAlertHours بین ۰ تا ۷۲۰ ساعت و " +
        "Inventory:StaleTransferAlertDays بین ۰ تا ۳۶۵ روز باشد.");


// آستانه‌های هشدار مالی فاز C (سند طراحی finance-reports-fa بخش ۶)؛ در
// هر درخواست هشدارها قابل بازنویسی‌اند:
//   Finance:ChequeDueSoonDays             چک نزدیک سررسید، پیش‌فرض ۷ روز
//   Finance:LowTreasuryBalanceThreshold   آستانه‌ی مانده‌ی پایین حساب، پیش‌فرض ۰
var financeAlertSettings = new FinanceAlertSettings(
    builder.Configuration.GetValue("Finance:ChequeDueSoonDays", 7),
    builder.Configuration.GetValue(
        "Finance:LowTreasuryBalanceThreshold", 0m));
if (financeAlertSettings.ChequeDueSoonDays is < 0 or > 365)
    throw new InvalidOperationException(
        "آستانه‌ی هشدار چک (Finance:ChequeDueSoonDays) باید بین ۰ تا ۳۶۵ روز باشد.");

// تنظیمات فروش (چرخه‌ی مشتری و سفارش، سند طراحی customer-order-cycle-fa):
//   Sales:DefaultPaymentTermsDays  مهلت پرداخت پیش‌فرض مشتری تازه، پیش‌فرض ۳۰ روز
//   Sales:MaxDiscountPercent       سقف تخفیف بدون تأیید مدیر، پیش‌فرض ۱۰٪ (فاز B)
//   Sales:TaxRatePercent           نرخ مالیات بر ارزش افزوده، پیش‌فرض ۱۰٪ (فاز B)
var defaultPaymentTermsDays = builder.Configuration
    .GetValue("Sales:DefaultPaymentTermsDays", 30);
if (defaultPaymentTermsDays is < 0 or > CustomerService.MaxPaymentTermsDays)
    throw new InvalidOperationException(
        "مهلت پرداخت پیش‌فرض (Sales:DefaultPaymentTermsDays) باید بین ۰ تا ۳۶۵ روز باشد.");
var salesSettings = new SalesSettings(
    builder.Configuration.GetValue("Sales:MaxDiscountPercent", 10m),
    builder.Configuration.GetValue("Sales:TaxRatePercent", 10m),
    reservationLifetimeHours);
if (salesSettings.MaxDiscountPercent is < 0 or > 100
    || salesSettings.TaxRatePercent is < 0 or > 100)
    throw new InvalidOperationException(
        "تنظیمات فروش معتبر نیست؛ Sales:MaxDiscountPercent و Sales:TaxRatePercent باید بین ۰ تا ۱۰۰ باشند.");

// تنظیمات خرید (فاز A خرید و تأمین‌کنندگان، سند طراحی
// purchasing-suppliers-fa بخش ۶):
//   Purchasing:TaxRatePercent           نرخ مالیات خرید، پیش‌فرض ۱۰٪
//   Purchasing:DefaultPaymentTermsDays  مهلت پرداخت پیش‌فرض تأمین‌کننده، پیش‌فرض ۳۰ روز
//   Purchasing:InvoicePriceTolerancePercent  تلرانس مغایرت بهای فاکتور خرید، پیش‌فرض ۲٪
var purchasingSettings = new PurchasingSettings(
    builder.Configuration.GetValue("Purchasing:TaxRatePercent", 10m),
    builder.Configuration.GetValue("Purchasing:DefaultPaymentTermsDays", 30),
    builder.Configuration.GetValue(
        "Purchasing:InvoicePriceTolerancePercent", 2m));
if (purchasingSettings.TaxRatePercent is < 0 or > 100
    || purchasingSettings.DefaultPaymentTermsDays is < 0
        or > PurchasingService.MaxPaymentTermsDays
    || purchasingSettings.InvoicePriceTolerancePercent is < 0 or > 100)
    throw new InvalidOperationException(
        "تنظیمات خرید معتبر نیست؛ Purchasing:TaxRatePercent و " +
        "Purchasing:InvoicePriceTolerancePercent باید بین ۰ تا ۱۰۰ و " +
        "Purchasing:DefaultPaymentTermsDays بین ۰ تا ۳۶۵ باشد.");

// تنظیمات توزیع (فاز B سفر؛ سند طراحی distribution-fleet-fa بخش ۴):
//   Distribution:CapacityEnforcement  Warn (پیش‌فرض، فقط هشدار) یا
//   Block (عبور از ظرفیت/زنجیره‌ی سرد بدون تأیید مدیر توزیع ممنوع)
var distributionSettings = new DistributionSettings(
    builder.Configuration.GetValue(
        "Distribution:CapacityEnforcement", "Warn") ?? "Warn");
if (!string.Equals(distributionSettings.CapacityEnforcement, "Warn",
        StringComparison.OrdinalIgnoreCase)
    && !distributionSettings.BlockCapacity)
    throw new InvalidOperationException(
        "تنظیم Distribution:CapacityEnforcement باید Warn یا Block باشد.");

// آستانه‌های هشدار بستن سفر (فاز C توزیع):
//   Distribution:UnclosedTripAlertHours        سفر تکمیل‌شده‌ی بسته‌نشده، پیش‌فرض ۱۲ ساعت
//   Distribution:PendingCollectionAlertHours   وصول تحویل‌نشده‌ی راننده، پیش‌فرض ۲۴ ساعت
var closingSettings = new ClosingSettings(
    builder.Configuration.GetValue(
        "Distribution:UnclosedTripAlertHours", 12.0),
    builder.Configuration.GetValue(
        "Distribution:PendingCollectionAlertHours", 24.0));
if (closingSettings.UnclosedTripAlertHours is <= 0 or > 720
    || closingSettings.PendingCollectionAlertHours is <= 0 or > 720)
    throw new InvalidOperationException(
        "آستانه‌های هشدار بستن سفر معتبر نیستند؛ Distribution:UnclosedTripAlertHours و Distribution:PendingCollectionAlertHours باید بین ۰ تا ۷۲۰ ساعت باشند.");

// احراز هویت فاز A (سند طراحی docs/design/auth-roles-audit-fa.md):
// توکن دسترسی JWT کوتاه‌عمر + refresh token چرخان. کلید امضا فقط از محیط
// می‌آید و هیچ مقدار پیش‌فرضی در کد ندارد؛ بیرون از Development نبودنش
// برنامه را متوقف می‌کند. در Development برای نشکستن گردش کار Codespaces
// کلید موقت همان اجرا ساخته و هشدار لاگ می‌شود.
var jwtSigningKey = builder.Configuration["HASEB_JWT_SIGNING_KEY"];
if (string.IsNullOrWhiteSpace(jwtSigningKey))
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException(
            "کلید امضای JWT تنظیم نشده است. متغیر HASEB_JWT_SIGNING_KEY را با یک مقدار تصادفی " +
            "دست‌کم ۳۲ نویسه‌ای تنظیم کنید (راهنمای ساخت در haseb/README.md).");
    jwtSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
    Console.WriteLine(
        "[haseb] هشدار: HASEB_JWT_SIGNING_KEY تنظیم نشده است؛ کلید موقت توسعه ساخته شد " +
        "و توکن‌ها بعد از ری‌استارت باطل می‌شوند.");
}
else if (jwtSigningKey.Length < 32)
{
    throw new InvalidOperationException(
        "کلید امضای JWT (HASEB_JWT_SIGNING_KEY) باید دست‌کم ۳۲ نویسه باشد.");
}

var authSettings = new AuthSettings(
    SigningKey: jwtSigningKey,
    Issuer: builder.Configuration.GetValue("Auth:Issuer", "haseb-api")!,
    Audience: builder.Configuration.GetValue("Auth:Audience", "haseb-clients")!,
    AccessTokenMinutes: builder.Configuration.GetValue("Auth:AccessTokenMinutes", 15),
    RefreshTokenDays: builder.Configuration.GetValue("Auth:RefreshTokenDays", 14),
    MaxFailedLogins: builder.Configuration.GetValue("Auth:MaxFailedLogins", 5),
    LockoutMinutes: builder.Configuration.GetValue("Auth:LockoutMinutes", 15),
    MinPasswordLength: builder.Configuration.GetValue("Auth:MinPasswordLength", 10));
if (authSettings.AccessTokenMinutes is < 5 or > 120
    || authSettings.RefreshTokenDays is < 1 or > 90
    || authSettings.MaxFailedLogins is < 3 or > 20
    || authSettings.LockoutMinutes is < 1 or > 1440
    || authSettings.MinPasswordLength is < 8 or > 64)
    throw new InvalidOperationException(
        "تنظیمات احراز هویت معتبر نیست؛ Auth:AccessTokenMinutes باید بین ۵ تا ۱۲۰، " +
        "Auth:RefreshTokenDays بین ۱ تا ۹۰، Auth:MaxFailedLogins بین ۳ تا ۲۰، " +
        "Auth:LockoutMinutes بین ۱ تا ۱۴۴۰ و Auth:MinPasswordLength بین ۸ تا ۶۴ باشد.");
// خالی یعنی خودکار (امن فقط روی https)؛ compose تولیدی وقتی تنظیم نشده
// رشته‌ی خالی می‌فرستد، پس دستی خوانده می‌شود تا خطای تبدیل ندهد.
var refreshCookieSecure = bool.TryParse(
    builder.Configuration["Auth:RefreshCookieSecure"], out var cookieSecure)
    ? cookieSecure
    : (bool?)null;
// refresh token در بدنه‌ی پاسخ فقط برای اپ موبایل و فقط با فعال‌سازی
// صریح مدیر سامانه (Auth:AllowMobileRefreshTokenInBody=true) و هدر
// X-Haseb-Client: mobile داده می‌شود؛ وب هرگز آن را در بدنه نمی‌گیرد و
// ادعای clientType در بدنه به‌تنهایی هیچ اعتباری ندارد (ممیزی امنیتی).
var allowMobileRefreshTokenInBody = builder.Configuration.GetValue(
    "Auth:AllowMobileRefreshTokenInBody", false);

builder.Services.AddSingleton(authSettings);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<HeavyOperationLimiter>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<UserAdminService>();
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = authSettings.Issuer,
            ValidateAudience = true,
            ValidAudience = authSettings.Audience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(authSettings.SigningKey)),
            NameClaimType = "name",
            RoleClaimType = "role",
        };
        options.Events = new JwtBearerEvents
        {
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "برای این عملیات باید وارد شوید.",
                    code = "unauthorized"
                });
            },
            OnForbidden = async context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "دسترسی لازم برای این عملیات را ندارید.",
                    code = "forbidden"
                });
            },
        };
    });
// فاز B: اجبار دسترسی سمت سرور. سیاست پیش‌فرض (fallback) یعنی هر
// endpointی که صریحاً عمومی اعلام نشده، کاربر واردشده می‌خواهد؛ روی هر
// endpoint کسب‌وکار هم دسترسی عملیاتی خودش با RequirePermission اجبار
// می‌شود (نگاشت سند طراحی بخش ۷). دسترسی‌ها از ادعای perm توکن خوانده
// می‌شوند؛ تغییر نقش حداکثر با تازه‌سازی نشست اثر می‌کند.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
    foreach (var code in AuthSeed.PermissionCodes)
        options.AddPolicy($"perm:{code}", policy =>
            policy.RequireAuthenticatedUser().RequireClaim("perm", code));
});

// محدودیت نرخ ورود per-IP در کنار قفل حساب: ۱۰ تلاش در دقیقه.
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("auth-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    // تازه‌سازی نشست هم per-IP محدود است (۶۰ در دقیقه) تا حدس‌زدن
    // refresh token و سوءاستفاده از endpoint عمومی سخت شود؛ سقف بالاتر
    // از ورود است چون برنامه‌ی وب هنگام بارگذاری نشست را تازه می‌کند و
    // چند کاربر ممکن است پشت یک IP (NAT دفتر) باشند.
    options.AddPolicy("auth-refresh", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode =
            StatusCodes.Status429TooManyRequests;
        if (context.Lease.TryGetMetadata(
                MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter =
                ((int)retryAfter.TotalSeconds).ToString();
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            error = "درخواست‌های شما بیش از حد مجاز است؛ کمی صبر کنید و دوباره تلاش کنید.",
            code = "too_many_requests"
        }, cancellationToken);
    };
});

var app = builder.Build();

if (trustProxy)
    app.UseForwardedHeaders();

app.UseResponseCompression();

// هدر کش امن (فاز D): پاسخ API و سلامت هرگز در کش مشترک/مرورگر
// نمی‌ماند — داده‌ی شرکت و وضعیت لحظه‌ای است و کش‌شدنش هم امنیت را
// خراب می‌کند هم عدد کهنه نشان می‌دهد. کش دارایی‌های وب (نام هش‌دار
// Vite، یک‌ساله و immutable) در nginx تولیدی است، نه اینجا.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api")
        || context.Request.Path.StartsWithSegments("/health"))
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }
    await next();
});

// شناسه‌ی پیگیری هر درخواست: از هدر X-Correlation-Id ورودی (اگر سالم
// باشد) یا تازه ساخته می‌شود، در پاسخ برمی‌گردد و در لاگ درخواست می‌آید
// تا خطای کاربر با لاگ سرور قابل تطبیق باشد. لاگ درخواست فقط روش، مسیر
// (بدون query string که ممکن است داده‌ی حساس داشته باشد)، کد وضعیت و
// زمان پاسخ را دارد؛ هدرها و بدنه هرگز لاگ نمی‌شوند.
app.Use(async (context, next) =>
{
    var correlationId =
        context.Request.Headers["X-Correlation-Id"].ToString();
    if (string.IsNullOrWhiteSpace(correlationId)
        || correlationId.Length > 64
        || correlationId.Any(c =>
            !(char.IsLetterOrDigit(c) || c is '-' or '_' or '.')))
        correlationId = Guid.NewGuid().ToString("N");
    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers["X-Correlation-Id"] = correlationId;
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    using (app.Logger.BeginScope(new Dictionary<string, object>
    {
        ["CorrelationId"] = correlationId,
    }))
    {
        await next();
        var elapsedMs = System.Diagnostics.Stopwatch
            .GetElapsedTime(started).TotalMilliseconds;
        var isHealth = context.Request.Path
            .StartsWithSegments("/health");
        app.Logger.Log(
            isHealth ? LogLevel.Debug : LogLevel.Information,
            "HTTP {Method} {Path} -> {StatusCode} in {ElapsedMs:F1} ms " +
            "(correlation {CorrelationId})",
            context.Request.Method,
            context.Request.Path.Value,
            context.Response.StatusCode,
            elapsedMs,
            correlationId);
    }
});

// هدرهای امنیتی روی همه‌ی پاسخ‌ها. CSP سخت‌گیرانه برای API (فقط JSON
// برمی‌گرداند)؛ مسیر Swagger در Development از آن معاف است تا UI آن کار کند.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Cross-Origin-Resource-Policy"] = "same-origin";
    headers["Permissions-Policy"] =
        "camera=(), microphone=(), geolocation=()";
    if (!context.Request.Path.StartsWithSegments("/swagger"))
        headers["Content-Security-Policy"] =
            "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    await next();
});

if (!app.Environment.IsDevelopment())
    app.UseHsts();

if (corsOrigins.Length > 0)
    app.UseCors("haseb-web");

app.UseAuthentication();
app.UseRateLimiter();

// سقف نرخ عملیات گران به‌ازای کاربر واردشده (نه IP): واردات اکسل
// ۵/دقیقه، گزارش و CSV ‏۳۰/دقیقه، GPS ‏۶۰/دقیقه، شمارش تصویری
// ۳۰/دقیقه، ارسال مودیان و پاک‌سازی GPS ‏۱۰/دقیقه؛ واردات و CSV
// سقف هم‌زمانی ۲ هم دارند. بعد از احراز هویت اجرا می‌شود تا شناسه‌ی
// کاربر از توکن خوانده شود.
app.Use(async (context, next) =>
{
    var rule = HeavyOperationLimiter.Classify(
        context.Request.Method, context.Request.Path.Value ?? "");
    var userId = context.User.FindFirstValue("sub");
    if (rule is null || string.IsNullOrEmpty(userId))
    {
        await next();
        return;
    }
    var limiter = context.RequestServices
        .GetRequiredService<HeavyOperationLimiter>();
    if (!limiter.TryAcquire(userId, rule, DateTimeOffset.UtcNow,
            out var lease, out var retryAfter))
    {
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = retryAfter.ToString();
        await context.Response.WriteAsJsonAsync(new
        {
            error = "درخواست‌های شما بیش از حد مجاز است؛ کمی صبر کنید و دوباره تلاش کنید.",
            code = "too_many_requests",
            retryAfterSeconds = retryAfter
        });
        return;
    }
    using (lease)
        await next();
});

// ایزولاسیون شعبه‌ای: محدوده‌ی شعبه از claim توکن روی DbContext
// درخواست تنظیم می‌شود تا فیلترهای سراسری، داده‌ی شعبه‌ی دیگر را در
// لایه‌ی داده پنهان کنند. مدیر سیستم همیشه همه‌ی شعبه‌ها را می‌بیند.
app.Use(async (context, next) =>
{
    var actor = ActorContext.FromPrincipal(context.User);
    if (actor is { BranchId: not null, IsSystemAdmin: false })
    {
        var db = context.RequestServices
            .GetRequiredService<HasebDbContext>();
        db.BranchScopeId = actor.BranchId;
    }
    await next();
});

// Swagger فقط در محیط توسعه و فقط برای کاربر واردشده باز است؛ در
// Production اصلاً ثبت نمی‌شود.
if (app.Environment.IsDevelopment())
{
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/swagger")
            && context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "برای مشاهده‌ی مستندات API باید وارد شوید.",
                code = "unauthorized"
            });
            return;
        }
        await next();
    });
    app.UseSwagger();
    app.UseSwaggerUI();
}

// اجبار تغییر رمز (فاز B): تا وقتی رمز موقت عوض نشده، فقط پروفایل،
// تغییر رمز و خروج مجاز است؛ بقیه‌ی عملیات 403 فارسی می‌گیرند.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var allowedWhileMustChange =
        path.StartsWithSegments("/api/v1/auth/me")
        || path.StartsWithSegments("/api/v1/auth/change-password")
        || path.StartsWithSegments("/api/v1/auth/logout")
        || path.StartsWithSegments("/health");
    if (!allowedWhileMustChange
        && context.User.FindFirstValue("pwd_change_required") == "true")
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            error = "رمز موقت شما باید عوض شود؛ اول رمز عبور را تغییر دهید.",
            code = "password_change_required"
        });
        return;
    }
    await next();
});

app.UseAuthorization();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HasebDbContext>();
    // ساختار دیتابیس فقط با Migrationهای EF Core مدیریت می‌شود.
    // Migration اولیه به‌صورت idempotent نوشته شده تا روی دیتابیس قبلی
    // (ساخته‌شده با EnsureCreated و بدون جدول تاریخچه Migration) هم بدون حذف داده اجرا شود.
    await db.Database.MigrateAsync();

    // مدیر اولیه فقط وقتی هیچ کاربری نیست و متغیرهای محیطی تنظیم‌اند ساخته
    // می‌شود؛ هیچ رمز پیش‌فرضی در کد نیست (سند طراحی، بخش ۱۰).
    var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
    var adminMustChangePassword = !bool.TryParse(
        app.Configuration["HASEB_ADMIN_MUST_CHANGE_PASSWORD"], out var parsedMustChange)
        || parsedMustChange;
    var (bootstrapStatus, bootstrapDetail) = await auth.BootstrapAdminAsync(
        app.Configuration["HASEB_ADMIN_USERNAME"],
        app.Configuration["HASEB_ADMIN_PASSWORD"],
        app.Configuration["HASEB_ADMIN_DISPLAY_NAME"],
        adminMustChangePassword);
    switch (bootstrapStatus)
    {
        case BootstrapStatus.Created:
            app.Logger.LogInformation(
                "مدیر اولیه «{Username}» از متغیرهای محیطی ساخته شد.",
                bootstrapDetail);
            break;
        case BootstrapStatus.NotConfigured:
            // در Production نبودن مدیر اولیه یعنی سیستم بی‌استفاده است؛
            // به‌جای بالا آمدن بی‌صدا، با خطای روشن متوقف می‌شود تا
            // متغیرها تنظیم شوند. (وقتی کاربر وجود دارد این مسیر اصلاً
            // اجرا نمی‌شود و متغیرهای مدیر اثری ندارند.)
            if (app.Environment.IsProduction())
                throw new InvalidOperationException(
                    "هیچ کاربری در سیستم نیست و HASEB_ADMIN_USERNAME/HASEB_ADMIN_PASSWORD " +
                    "تنظیم نشده‌اند؛ در Production مدیر اولیه باید از متغیر محیطی ساخته شود " +
                    "(راهنما در haseb/.env.production.example).");
            app.Logger.LogWarning(
                "هیچ کاربری در سیستم نیست و HASEB_ADMIN_USERNAME/HASEB_ADMIN_PASSWORD تنظیم نشده‌اند؛ " +
                "ورود ممکن نیست تا وقتی مدیر اولیه با متغیر محیطی ساخته شود.");
            break;
        case BootstrapStatus.Invalid:
            if (app.Environment.IsProduction())
                throw new InvalidOperationException(
                    $"مدیر اولیه ساخته نشد: {bootstrapDetail} متغیرهای HASEB_ADMIN_USERNAME و " +
                    "HASEB_ADMIN_PASSWORD را اصلاح و برنامه را دوباره اجرا کنید.");
            app.Logger.LogError(
                "مدیر اولیه ساخته نشد: {Detail} متغیرهای HASEB_ADMIN_USERNAME و " +
                "HASEB_ADMIN_PASSWORD را اصلاح و برنامه را دوباره اجرا کنید.",
                bootstrapDetail);
            break;
    }
}

// زنده‌بودن (liveness): فقط خود فرایند؛ برای healthcheck کانتینر.
// آمادگی (readiness): اتصال واقعی به دیتابیس را با مهلت کوتاه می‌سنجد؛
// پاسخ هیچ جزئیات داخلی (رشته اتصال، خطای دیتابیس) افشا نمی‌کند.
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "haseb-api" })).AllowAnonymous();
app.MapGet("/health/live", () => Results.Ok(new { status = "ok", service = "haseb-api" })).AllowAnonymous();
app.MapGet("/health/ready", async (HasebDbContext db, CancellationToken cancellationToken) =>
{
    try
    {
        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        return await db.Database.CanConnectAsync(timeout.Token)
            ? Results.Ok(new { status = "ready", service = "haseb-api", checks = new { database = "ok" } })
            : Results.Json(new { status = "not_ready", service = "haseb-api" },
                statusCode: StatusCodes.Status503ServiceUnavailable);
    }
    catch
    {
        return Results.Json(new { status = "not_ready", service = "haseb-api" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();

// سلامت تفصیلی برای پایش (فقط مدیر تنظیمات): اتصال و مهاجرهای معلق
// دیتابیس، زمان بالا بودن فرایند و سیاست نگهداری GPS. هیچ راز یا
// رشته اتصالی برنمی‌گردد. راهنمای هشدار: docs/operations-fa.md بخش پایش.
var processStartedAt = DateTime.UtcNow;
app.MapGet("/api/v1/system/health-detail", async (
    HasebDbContext db, IConfiguration cfg, CancellationToken ct) =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var canConnect = false;
    var pendingMigrations = -1;
    try
    {
        using var timeout = CancellationTokenSource
            .CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        canConnect = await db.Database.CanConnectAsync(timeout.Token);
        if (canConnect)
            pendingMigrations = (await db.Database
                .GetPendingMigrationsAsync(timeout.Token)).Count();
    }
    catch { canConnect = false; }
    sw.Stop();
    var body = new
    {
        status = canConnect && pendingMigrations == 0 ? "ready" : "degraded",
        service = "haseb-api",
        environment = app.Environment.EnvironmentName,
        uptimeSeconds = (long)(DateTime.UtcNow - processStartedAt).TotalSeconds,
        checks = new
        {
            database = canConnect ? "ok" : "unreachable",
            databaseLatencyMs = sw.ElapsedMilliseconds,
            pendingMigrations
        },
        gpsRetentionDays = GpsPolicy.RetentionDays(
            cfg["HASEB_GPS_RETENTION_DAYS"] ?? cfg["Gps:RetentionDays"]),
        checkedAtUtc = DateTime.UtcNow
    };
    return canConnect
        ? Results.Ok(body)
        : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
}).RequirePermission("settings.manage");

// بیرون از Development مسیر Swagger صریحاً 404 است (وگرنه سیاست پیش‌فرض
// احراز هویت روی مسیر ناشناخته 401 می‌دهد و وجود/نبود آن مبهم می‌ماند).
if (!app.Environment.IsDevelopment())
    app.Map("/swagger/{**path}", () => Results.NotFound()).AllowAnonymous();
app.MapGet("/api/v1", () => Results.Ok(new { name = "حاسب", version = "0.2", modules = new[] { "auth", "products", "inventory", "customers", "price-lists", "orders", "invoices", "returns", "payments", "suppliers", "purchase-orders", "purchase-receipts", "purchase-invoices", "supplier-payments", "purchase-returns", "treasury", "finance-documents", "cheques", "finance-reports", "management-dashboard", "finance-alerts", "fleet-vehicles", "fleet-drivers", "distribution-routes", "distribution-trips", "driver-collections", "trip-closing", "driver-handover", "customer-portal" } })).AllowAnonymous();

const string RefreshCookieName = "haseb_refresh";

// احراز هویت (فاز A): ورود، تازه‌سازی نشست، خروج، تغییر رمز و پروفایل.
// وب refresh token را فقط در کوکی HttpOnly می‌گیرد؛ موبایل فقط با
// کانفیگ صریح Auth:AllowMobileRefreshTokenInBody و هدر
// X-Haseb-Client: mobile آن را در بدنه می‌گیرد.
app.MapPost("/api/v1/auth/login", async (LoginInput input, AuthService auth, HttpContext context) =>
{
    var result = await auth.LoginAsync(input.Username, input.Password,
        context.Connection.RemoteIpAddress?.ToString(),
        context.Request.Headers.UserAgent.ToString());
    if (result.Status != AuthStatus.Ok) return AuthError(result);
    return TokenResponse(context, result.Value!, input.ClientType,
        refreshCookieSecure, allowMobileRefreshTokenInBody);
}).AllowAnonymous().RequireRateLimiting("auth-login");

app.MapPost("/api/v1/auth/refresh", async (RefreshInput input, AuthService auth, HttpContext context) =>
{
    // توکن بدنه فقط از موبایلِ مجاز پذیرفته می‌شود؛ وب فقط کوکی.
    var presented = IsMobileClient(context, allowMobileRefreshTokenInBody)
            && !string.IsNullOrWhiteSpace(input.RefreshToken)
        ? input.RefreshToken
        : context.Request.Cookies[RefreshCookieName];
    var result = await auth.RefreshAsync(presented,
        context.Connection.RemoteIpAddress?.ToString(),
        context.Request.Headers.UserAgent.ToString());
    if (result.Status != AuthStatus.Ok)
    {
        ClearRefreshCookie(context, refreshCookieSecure);
        return AuthError(result);
    }
    return TokenResponse(context, result.Value!, input.ClientType,
        refreshCookieSecure, allowMobileRefreshTokenInBody);
}).AllowAnonymous().RequireRateLimiting("auth-refresh");

app.MapPost("/api/v1/auth/logout", async (RefreshInput input, AuthService auth, HttpContext context) =>
{
    var presented = IsMobileClient(context, allowMobileRefreshTokenInBody)
            && !string.IsNullOrWhiteSpace(input.RefreshToken)
        ? input.RefreshToken
        : context.Request.Cookies[RefreshCookieName];
    await auth.LogoutAsync(presented);
    ClearRefreshCookie(context, refreshCookieSecure);
    return Results.NoContent();
}).AllowAnonymous();

app.MapGet("/api/v1/auth/me", async (AuthService auth, ClaimsPrincipal principal) =>
{
    var profile = await auth.GetProfileAsync(CurrentUserId(principal));
    return profile is null
        ? Results.Json(new { error = "نشست معتبر نیست؛ دوباره وارد شوید.", code = "unauthorized" },
            statusCode: StatusCodes.Status401Unauthorized)
        : Results.Ok(UserProfileBody(profile));
}).RequireAuthorization();

app.MapPost("/api/v1/auth/change-password", async (
    ChangePasswordInput input, AuthService auth, HttpContext context,
    ClaimsPrincipal principal) =>
{
    var result = await auth.ChangePasswordAsync(CurrentUserId(principal),
        input.CurrentPassword, input.NewPassword,
        context.Connection.RemoteIpAddress?.ToString(),
        context.Request.Headers.UserAgent.ToString());
    if (result.Status != AuthStatus.Ok) return AuthError(result);
    return TokenResponse(context, result.Value!, input.ClientType,
        refreshCookieSecure, allowMobileRefreshTokenInBody);
}).RequireAuthorization();

static int CurrentUserId(ClaimsPrincipal principal) =>
    int.TryParse(principal.FindFirstValue("sub"), out var id) ? id : 0;

// هویت اقدام‌کننده از توکن برای تأییدها و ممیزی (فاز B).
static ActorContext? Actor(HttpContext context) =>
    ActorContext.FromPrincipal(context.User,
        context.Connection.RemoteIpAddress?.ToString(),
        context.TraceIdentifier);

static object UserProfileBody(UserProfile profile) => new
{
    id = profile.Id,
    username = profile.Username,
    displayName = profile.DisplayName,
    mustChangePassword = profile.MustChangePassword,
    roles = profile.Roles.Select(r => new { code = r.Code, name = r.NameFa }),
    permissions = profile.Permissions,
    customerId = profile.CustomerId,
    branchId = profile.BranchId,
};

static IResult AuthError<T>(AuthResult<T> result) => result.Status switch
{
    AuthStatus.Locked => Results.Json(
        new { error = result.Error, code = result.Code },
        statusCode: StatusCodes.Status423Locked),
    AuthStatus.Unauthorized => Results.Json(
        new { error = result.Error, code = result.Code },
        statusCode: StatusCodes.Status401Unauthorized),
    _ => Results.BadRequest(new { error = result.Error, code = result.Code }),
};

static bool IsMobileClient(HttpContext context, bool allowMobileInBody) =>
    allowMobileInBody && string.Equals(
        context.Request.Headers["X-Haseb-Client"].FirstOrDefault(),
        "mobile", StringComparison.OrdinalIgnoreCase);

// وب: refresh token فقط در کوکی HttpOnly و هرگز در بدنه نمی‌آید.
// موبایلِ مجاز (کانفیگ صریح + هدر): در بدنه برمی‌گردد تا در انبار امن
// نگه دارد. clientType بدنه برای سازگاری پذیرفته ولی نادیده گرفته می‌شود.
static IResult TokenResponse(HttpContext context, TokenPair pair,
    string? clientType, bool? cookieSecure, bool allowMobileInBody)
{
    _ = clientType;
    context.Response.Headers.CacheControl = "no-store";
    var isMobile = IsMobileClient(context, allowMobileInBody);
    if (!isMobile)
    {
        context.Response.Cookies.Append(RefreshCookieName, pair.RefreshToken,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Path = "/api/v1/auth",
                Expires = pair.RefreshTokenExpiresAtUtc,
                Secure = cookieSecure ?? context.Request.IsHttps,
            });
    }
    var body = new Dictionary<string, object?>
    {
        ["tokenType"] = "Bearer",
        ["accessToken"] = pair.AccessToken,
        ["accessTokenExpiresAtUtc"] = pair.AccessTokenExpiresAtUtc,
        ["refreshTokenExpiresAtUtc"] = pair.RefreshTokenExpiresAtUtc,
        ["user"] = UserProfileBody(pair.User),
    };
    if (isMobile) body["refreshToken"] = pair.RefreshToken;
    return Results.Ok(body);
}

static void ClearRefreshCookie(HttpContext context, bool? cookieSecure) =>
    context.Response.Cookies.Delete(RefreshCookieName, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Path = "/api/v1/auth",
        Secure = cookieSecure ?? context.Request.IsHttps,
    });

// کالاها
app.MapGet("/api/v1/products", async (
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.Products.AsNoTracking().OrderBy(p => p.Id);
    if (!Pagination.Requested(page, pageSize))
    {
        var all = await query.ToListAsync();
        var allConversions = await db.ProductUnitConversions.AsNoTracking()
            .OrderBy(c => c.Id).ToListAsync();
        return Results.Ok(all.Select(p => ProductBody(p,
            allConversions.Where(c => c.ProductId == p.Id).ToList())));
    }
    var (pg, ps) = Pagination.Normalize(page, pageSize);
    var total = await query.CountAsync();
    var products = await query.Skip((pg - 1) * ps).Take(ps).ToListAsync();
    var ids = products.Select(p => p.Id).ToList();
    var conversions = await db.ProductUnitConversions.AsNoTracking()
        .Where(c => ids.Contains(c.ProductId)).OrderBy(c => c.Id).ToListAsync();
    return Results.Ok(new
    {
        items = products.Select(p => ProductBody(p,
            conversions.Where(c => c.ProductId == p.Id).ToList())),
        total, page = pg, pageSize = ps
    });
}).RequirePermission("products.view");

app.MapGet("/api/v1/products/{id:int}", async (int id, HasebDbContext db) =>
{
    var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id);
    if (product is null) return Results.NotFound();
    var conversions = await db.ProductUnitConversions.AsNoTracking()
        .Where(c => c.ProductId == id).OrderBy(c => c.Id).ToListAsync();
    return Results.Ok(ProductBody(product, conversions));
}).RequirePermission("products.view");

static object ProductBody(Product p, List<ProductUnitConversion> conversions) => new
{
    p.Id, p.Code, p.Barcode, p.Name, p.Category, p.Unit, baseUnit = p.Unit, p.Price, p.IsActive,
    p.TrackBatch, p.TrackExpiry, p.ShelfLifeDays, p.TaxRatePercent,
    p.WeightKgPerUnit, p.VolumeM3PerUnit, p.RequiresRefrigeration,
    unitConversions = conversions.Select(c => new
    {
        c.Id, c.UnitName, c.FactorToBase, c.IsDefaultForPurchase, c.IsDefaultForSale
    })
};

static string? ValidateProductInput(ProductInput input)
{
    if (string.IsNullOrWhiteSpace(input.Code) || string.IsNullOrWhiteSpace(input.Name) || input.Price < 0
        || input.Code.Trim().Length > 50 || input.Name.Trim().Length > 200
        || (input.Category?.Length ?? 0) > 100 || (input.Unit?.Length ?? 0) > 30)
        return "کد، نام، گروه، واحد یا قیمت کالا معتبر نیست؛ طول فیلدها را بررسی کنید.";
    if (input.ShelfLifeDays is < 0)
        return "عمر مفید کالا نمی‌تواند منفی باشد.";
    if (input.TaxRatePercent is < 0 or > 100)
        return "نرخ مالیات اختصاصی کالا باید بین ۰ تا ۱۰۰ درصد باشد.";
    if (input.WeightKgPerUnit is < 0 || input.VolumeM3PerUnit is < 0)
        return "وزن و حجم واحد کالا نمی‌تواند منفی باشد.";
    if (input.UnitConversions is not null)
    {
        var baseUnit = string.IsNullOrWhiteSpace(input.Unit) ? "عدد" : input.Unit.Trim();
        var names = new HashSet<string>();
        foreach (var conversion in input.UnitConversions)
        {
            var unitName = conversion.UnitName?.Trim() ?? "";
            if (unitName.Length is 0 or > 30 || conversion.FactorToBase <= 0)
                return "تبدیل واحد معتبر نیست؛ نام واحد و ضریب مثبت را بررسی کنید.";
            if (unitName == baseUnit)
                return "واحد تبدیل نمی‌تواند همان واحد پایه کالا باشد.";
            if (!names.Add(unitName))
                return "تبدیل واحد تکراری برای یک واحد ثبت شده است.";
        }
    }
    return null;
}

static async Task ReplaceUnitConversionsAsync(
    HasebDbContext db, Product product, List<UnitConversionInput>? conversions)
{
    if (conversions is null)
        return;
    db.ProductUnitConversions.RemoveRange(
        await db.ProductUnitConversions.Where(c => c.ProductId == product.Id).ToListAsync());
    foreach (var conversion in conversions)
    {
        db.ProductUnitConversions.Add(new ProductUnitConversion
        {
            ProductId = product.Id,
            UnitName = conversion.UnitName.Trim(),
            FactorToBase = conversion.FactorToBase,
            IsDefaultForPurchase = conversion.IsDefaultForPurchase,
            IsDefaultForSale = conversion.IsDefaultForSale
        });
    }
}

app.MapPost("/api/v1/products", async (ProductInput input, HasebDbContext db) =>
{
    var validationError = ValidateProductInput(input);
    if (validationError is not null)
        return Results.BadRequest(new { error = validationError });

    var normalizedCode = input.Code.Trim();
    if (await db.Products.AnyAsync(p => p.Code == normalizedCode))
        return Results.Conflict(new { error = "کد کالا تکراری است." });
    var normalizedBarcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim();
    if (normalizedBarcode is not null && await db.Products.AnyAsync(p => p.Barcode == normalizedBarcode))
        return Results.Conflict(new { error = "بارکد کالا تکراری است." });

    var product = new Product
    {
        Code = input.Code.Trim(),
        Name = input.Name.Trim(),
        Barcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim(),
        Category = input.Category ?? "",
        Unit = input.Unit ?? "عدد",
        Price = input.Price,
        IsActive = input.IsActive,
        TrackBatch = input.TrackBatch,
        TrackExpiry = input.TrackBatch && input.TrackExpiry,
        ShelfLifeDays = input.ShelfLifeDays,
        TaxRatePercent = input.TaxRatePercent,
        WeightKgPerUnit = input.WeightKgPerUnit,
        VolumeM3PerUnit = input.VolumeM3PerUnit,
        RequiresRefrigeration = input.RequiresRefrigeration
    };

    db.Products.Add(product);
    await db.SaveChangesAsync();
    await ReplaceUnitConversionsAsync(db, product, input.UnitConversions);
    await db.SaveChangesAsync();
    var conversions = await db.ProductUnitConversions.AsNoTracking()
        .Where(c => c.ProductId == product.Id).OrderBy(c => c.Id).ToListAsync();
    return Results.Created($"/api/v1/products/{product.Id}", ProductBody(product, conversions));
}).RequirePermission("products.create");

app.MapPut("/api/v1/products/{id:int}", async (int id, ProductInput input, HasebDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    if (product is null) return Results.NotFound();
    var validationError = ValidateProductInput(input);
    if (validationError is not null)
        return Results.BadRequest(new { error = validationError });

    var normalizedCode = input.Code.Trim();
    if (await db.Products.AnyAsync(p => p.Code == normalizedCode && p.Id != id))
        return Results.Conflict(new { error = "کد کالا تکراری است." });
    var normalizedBarcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim();
    if (normalizedBarcode is not null && await db.Products.AnyAsync(p => p.Barcode == normalizedBarcode && p.Id != id))
        return Results.Conflict(new { error = "بارکد کالا تکراری است." });

    product.Code = input.Code.Trim();
    product.Name = input.Name.Trim();
    product.Barcode = string.IsNullOrWhiteSpace(input.Barcode) ? null : input.Barcode.Trim();
    product.Category = input.Category ?? "";
    product.Unit = input.Unit ?? "عدد";
    product.Price = input.Price;
    product.IsActive = input.IsActive;
    product.TrackBatch = input.TrackBatch;
    product.TrackExpiry = input.TrackBatch && input.TrackExpiry;
    product.ShelfLifeDays = input.ShelfLifeDays;
    product.TaxRatePercent = input.TaxRatePercent;
    product.WeightKgPerUnit = input.WeightKgPerUnit;
    product.VolumeM3PerUnit = input.VolumeM3PerUnit;
    product.RequiresRefrigeration = input.RequiresRefrigeration;
    await ReplaceUnitConversionsAsync(db, product, input.UnitConversions);
    await db.SaveChangesAsync();
    var conversions = await db.ProductUnitConversions.AsNoTracking()
        .Where(c => c.ProductId == product.Id).OrderBy(c => c.Id).ToListAsync();
    return Results.Ok(ProductBody(product, conversions));
}).RequirePermission("products.update");

app.MapDelete("/api/v1/products/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var status = await InventoryService.DeleteProductAsync(db, id);
    if (status == DeleteProductStatus.Deleted)
        await AuditService.AppendAsync(db, Actor(context),
            "products.delete", "Product", id.ToString());
    return status switch
    {
        DeleteProductStatus.Deleted => Results.NoContent(),
        DeleteProductStatus.NotFound => Results.NotFound(),
        _ => Results.Conflict(new
        {
            error = "این کالا سابقه گردش انبار یا ردیف لیست قیمت دارد و قابل حذف نیست؛ به‌جای حذف، آن را غیرفعال کنید."
        })
    };
}).RequirePermission("products.delete");

// نمای موجودی تمام کالاها؛ موجودی فیزیکی، رزروشده و قابل فروش انبار اصلی.
// هشدار کمبود بر اساس موجودی قابل فروش است (سند طراحی، بخش ۳).
app.MapGet("/api/v1/inventory", async (int? page, int? pageSize, HasebDbContext db) =>
{
    await ReservationService.ExpireOverdueAsync(db);
    var main = await InventoryService.EnsureDefaultWarehouseAsync(db);
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var products = await db.Products.AsNoTracking()
        .Where(p => p.IsActive).OrderBy(p => p.Id).ToListAsync();
    var balances = await db.InventoryBalances.AsNoTracking()
        .Include(b => b.StockBatch)
        .Where(b => b.WarehouseId == main.Id).ToListAsync();
    var minimums = await db.Inventories.AsNoTracking()
        .ToDictionaryAsync(i => i.ProductId, i => i.MinimumQuantity);

    var inventoryItems = products.Select(p =>
    {
        var own = balances.Where(b => b.ProductId == p.Id).ToList();
        var quantity = own.Sum(b => b.Quantity);
        var reserved = own.Sum(b => b.ReservedQuantity);
        var available = own
            .Where(b => b.StockBatch!.ExpiryDate is null
                || b.StockBatch.ExpiryDate >= today)
            .Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
        var minimum = minimums.GetValueOrDefault(p.Id);
        return new
        {
            productId = p.Id, code = p.Code, name = p.Name, category = p.Category,
            unit = p.Unit, quantity, reservedQuantity = reserved,
            availableQuantity = available, minimumQuantity = minimum,
            isLowStock = available <= minimum
        };
    }).ToList();
    if (!Pagination.Requested(page, pageSize))
        return Results.Ok(inventoryItems);
    var (invPage, invPageSize) = Pagination.Normalize(page, pageSize);
    return Results.Ok(new
    {
        items = Pagination.Slice(inventoryItems, invPage, invPageSize),
        total = inventoryItems.Count, page = invPage, pageSize = invPageSize
    });
}).RequirePermission("inventory.view");

// تنظیم حداقل موجودی
app.MapPut("/api/v1/inventory/{productId:int}/minimum", async (
    int productId, MinimumStockInput input, HasebDbContext db) =>
{
    if (input.MinimumQuantity < 0)
        return Results.BadRequest(new { error = "حداقل موجودی نمی‌تواند منفی باشد." });

    if (!await db.Products.AnyAsync(p => p.Id == productId))
        return Results.NotFound(new { error = "کالا پیدا نشد." });

    var inventory = await db.Inventories.SingleOrDefaultAsync(i => i.ProductId == productId);
    if (inventory is null)
    {
        inventory = new Inventory { ProductId = productId, Quantity = 0 };
        db.Inventories.Add(inventory);
    }

    inventory.MinimumQuantity = input.MinimumQuantity;
    inventory.UpdatedAt = DateTime.UtcNow;

    // حداقل موجودی در مدل جدید به تفکیک انبار است؛ دوره گذار هر دو را همگام نگه می‌دارد.
    var warehouse = await InventoryService.EnsureDefaultWarehouseAsync(db);
    var setting = await db.WarehouseProductSettings.SingleOrDefaultAsync(
        x => x.WarehouseId == warehouse.Id && x.ProductId == productId);
    if (setting is null)
    {
        setting = new WarehouseProductSetting { WarehouseId = warehouse.Id, ProductId = productId };
        db.WarehouseProductSettings.Add(setting);
    }
    setting.MinimumQuantity = input.MinimumQuantity;
    await db.SaveChangesAsync();

    return Results.Ok(new { inventory.ProductId, inventory.Quantity, inventory.MinimumQuantity });
}).RequirePermission("inventory.minimum.update");

// ثبت ورود یا خروج کالا
// کلید Idempotency از هدر Idempotency-Key یا فیلد idempotencyKey بدنه خوانده می‌شود؛
// تکرار درخواست با همان کلید، گردش قبلی را برمی‌گرداند و موجودی را دوباره تغییر نمی‌دهد.
app.MapPost("/api/v1/inventory/movements", async (
    MovementInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;

    var result = await InventoryService.CreateMovementAsync(
        db, input.ProductId, input.Type, input.Quantity, input.Description, idempotencyKey,
        input.WarehouseId, input.StockBatchId, input.Unit);

    if (result.Status == MovementStatus.NotFound)
        return Results.NotFound(new { error = result.Error });
    if (result.Status == MovementStatus.BadRequest)
        return result.Available is null
            ? Results.BadRequest(new { error = result.Error })
            : Results.BadRequest(new { error = result.Error, available = result.Available });

    var movement = result.Movement!;
    var body = new
    {
        movement.Id, movement.ProductId, movement.Type, movement.MovementType,
        movement.WarehouseId, movement.StockBatchId,
        warehouseName = movement.Warehouse?.Name,
        batchCode = movement.StockBatch?.BatchCode,
        expiryDate = movement.StockBatch?.ExpiryDate,
        movement.Quantity, movement.BalanceAfter,
        movement.OriginalQuantity, movement.OriginalUnit,
        movement.Description, movement.CreatedAt, movement.IdempotencyKey,
        productName = result.Product?.Name,
        unit = result.Product?.Unit,
        // خط‌های سند؛ خروج FEFO ممکن است از چند بچ باشد.
        lines = (result.Movements ?? new[] { movement }).Select(m => new
        {
            m.Id, m.WarehouseId, warehouseName = m.Warehouse?.Name,
            m.StockBatchId, batchCode = m.StockBatch?.BatchCode,
            expiryDate = m.StockBatch?.ExpiryDate,
            m.Quantity, m.BalanceAfter
        })
    };

    return result.Status == MovementStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/inventory/movements/{movement.Id}", body);
}).RequirePermission("inventory.adjust");


// رسید بچ‌محور (فاز ۲): ورود با کد بچ و تاریخ انقضا، تبدیل واحد و هزینه واحد.
// تکرار با همان کلید Idempotency، رسید قبلی را برمی‌گرداند.
app.MapPost("/api/v1/inventory/receipts", async (
    ReceiptInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;

    var result = await InventoryService.CreateReceiptAsync(db, new ReceiptRequest(
        input.ProductId, input.WarehouseId, input.Quantity, input.Unit,
        input.BatchCode, input.ProductionDate, input.ExpiryDate, input.UnitCost,
        input.SupplierId, input.Description, idempotencyKey));

    if (result.Status == MovementStatus.NotFound)
        return Results.NotFound(new { error = result.Error });
    if (result.Status == MovementStatus.BadRequest)
        return Results.BadRequest(new { error = result.Error });

    var movement = result.Movement!;
    var body = new
    {
        movement.Id, movement.ProductId, movement.Type, movement.MovementType,
        movement.WarehouseId, warehouseName = movement.Warehouse?.Name,
        movement.StockBatchId, batchCode = movement.StockBatch?.BatchCode,
        productionDate = movement.StockBatch?.ProductionDate,
        expiryDate = movement.StockBatch?.ExpiryDate,
        unitCost = movement.StockBatch?.UnitCost,
        movement.Quantity, movement.BalanceAfter,
        movement.OriginalQuantity, movement.OriginalUnit,
        movement.Description, movement.CreatedAt, movement.IdempotencyKey,
        productName = result.Product?.Name,
        unit = result.Product?.Unit
    };

    return result.Status == MovementStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/inventory/receipts/{movement.Id}", body);
}).RequirePermission("inventory.receive");

// تاریخچه سراسری گردش انبار؛ جدیدترین ۲۰۰ رویداد
app.MapGet("/api/v1/inventory/movements", async (
    int? page, int? pageSize, HasebDbContext db) =>
{
    var movementQuery = db.StockMovements.AsNoTracking()
        .OrderByDescending(m => m.CreatedAt)
        .ThenByDescending(m => m.Id);
    var (movPage, movPageSize) = Pagination.Normalize(page, pageSize, 200, 500);
    var movementTotal = Pagination.Requested(page, pageSize)
        ? await movementQuery.CountAsync() : 0;
    var movements = await (Pagination.Requested(page, pageSize)
            ? movementQuery.Skip((movPage - 1) * movPageSize).Take(movPageSize)
            : movementQuery.Take(200))
        .Select(m => new
        {
            m.Id, m.ProductId, productName = m.Product!.Name, productCode = m.Product.Code,
            m.Type, m.MovementType, m.WarehouseId, warehouseName = m.Warehouse!.Name,
            m.StockBatchId, batchCode = m.StockBatch!.BatchCode,
            expiryDate = m.StockBatch.ExpiryDate,
            m.Quantity, m.BalanceAfter, m.OriginalQuantity, m.OriginalUnit,
            m.Description, m.CreatedAt,
            unit = m.Product.Unit
        })
        .ToListAsync();

    return Pagination.Requested(page, pageSize)
        ? Results.Ok(new
        {
            items = movements, total = movementTotal,
            page = movPage, pageSize = movPageSize
        })
        : Results.Ok(movements);
}).RequirePermission("inventory.view");

// تاریخچه گردش یک کالا
app.MapGet("/api/v1/inventory/{productId:int}/movements", async (
    int productId, HasebDbContext db) =>
{
    if (!await db.Products.AnyAsync(p => p.Id == productId))
        return Results.NotFound();

    var movements = await db.StockMovements.AsNoTracking()
        .Where(m => m.ProductId == productId)
        .OrderByDescending(m => m.CreatedAt)
        .Take(200)
        .Select(m => new
        {
            m.Id, m.ProductId, m.Type, m.Quantity,
            m.BalanceAfter, m.Description, m.CreatedAt
        })
        .ToListAsync();

    return Results.Ok(movements);
}).RequirePermission("inventory.view");

// هشدار کالاهای زیر حداقل موجودی؛ بر اساس موجودی قابل فروش انبار اصلی.
app.MapGet("/api/v1/inventory/low-stock", async (HasebDbContext db) =>
{
    await ReservationService.ExpireOverdueAsync(db);
    var main = await InventoryService.EnsureDefaultWarehouseAsync(db);
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var products = await db.Products.AsNoTracking()
        .Where(p => p.IsActive).ToListAsync();
    var balances = await db.InventoryBalances.AsNoTracking()
        .Include(b => b.StockBatch)
        .Where(b => b.WarehouseId == main.Id).ToListAsync();
    var minimums = await db.Inventories.AsNoTracking()
        .ToDictionaryAsync(i => i.ProductId, i => i.MinimumQuantity);

    var result = products
        .Select(p =>
        {
            var own = balances.Where(b => b.ProductId == p.Id).ToList();
            var available = own
                .Where(b => b.StockBatch!.ExpiryDate is null
                    || b.StockBatch.ExpiryDate >= today)
                .Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
            return new
            {
                productId = p.Id, productName = p.Name, code = p.Code,
                quantity = own.Sum(b => b.Quantity),
                reservedQuantity = own.Sum(b => b.ReservedQuantity),
                availableQuantity = available,
                minimumQuantity = minimums.GetValueOrDefault(p.Id),
                unit = p.Unit
            };
        })
        .Where(i => i.availableQuantity <= i.minimumQuantity)
        .OrderBy(i => i.availableQuantity)
        .ToList();

    return Results.Ok(result);
}).RequirePermission("inventory.alerts.view");

// انبارها (فاز ۱: خواندن؛ مدیریت انبار در فازهای بعد)
// فهرست شعبه‌ها برای انتخاب‌گرهای رابط (حساب خزانه، کاربر)؛
// کاربر شعبه‌دار فقط شعبه‌ی خودش را می‌بیند.
app.MapGet("/api/v1/branches", async (HasebDbContext db, HttpContext context) =>
{
    var actor = Actor(context);
    var query = db.Branches.AsNoTracking().OrderBy(b => b.Id).AsQueryable();
    if (actor is { BranchId: not null, IsSystemAdmin: false })
        query = query.Where(b => b.Id == actor.BranchId.Value);
    var items = await query
        .Select(b => new { b.Id, b.CompanyId, b.Name })
        .ToListAsync();
    return Results.Ok(new { items, total = items.Count });
}).RequirePermission("finance.accounts.view");

app.MapGet("/api/v1/warehouses", async (HasebDbContext db) =>
    Results.Ok(await db.Warehouses.AsNoTracking().OrderBy(w => w.Id)
        .Select(w => new { w.Id, w.BranchId, w.Code, w.Name, w.Type, w.IsActive })
        .ToListAsync())).RequirePermission("warehouses.view");

// مانده موجودی به تفکیک انبار و بچ (فاز ۱)
app.MapGet("/api/v1/inventory/balances", async (
    int? warehouseId, int? productId, HasebDbContext db) =>
{
    await ReservationService.ExpireOverdueAsync(db, warehouseId);
    var query = db.InventoryBalances.AsNoTracking().AsQueryable();
    if (warehouseId is not null)
        query = query.Where(b => b.WarehouseId == warehouseId);
    if (productId is not null)
        query = query.Where(b => b.ProductId == productId);

    var balances = await query
        .OrderBy(b => b.WarehouseId).ThenBy(b => b.ProductId).ThenBy(b => b.StockBatchId)
        .Select(b => new
        {
            b.Id,
            b.WarehouseId,
            warehouseCode = b.Warehouse!.Code,
            warehouseName = b.Warehouse.Name,
            warehouseType = b.Warehouse.Type,
            b.ProductId,
            productCode = b.Product!.Code,
            productName = b.Product.Name,
            unit = b.Product.Unit,
            b.StockBatchId,
            batchCode = b.StockBatch!.BatchCode,
            productionDate = b.StockBatch.ProductionDate,
            expiryDate = b.StockBatch.ExpiryDate,
            unitCost = b.StockBatch.UnitCost,
            isLegacyBatch = b.StockBatch.IsLegacy,
            isReturnBatch = b.StockBatch.IsReturnBatch,
            b.Quantity,
            b.ReservedQuantity,
            b.UpdatedAt
        })
        .ToListAsync();

    // موجودی قرنطینه و در راه و بچ منقضی قابل فروش نیست (سند طراحی، بخش ۳).
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    return Results.Ok(balances.Select(b => new
    {
        b.Id, b.WarehouseId, b.warehouseCode, b.warehouseName, b.warehouseType,
        b.ProductId, b.productCode, b.productName, b.unit, b.StockBatchId,
        b.batchCode, b.productionDate, b.expiryDate, b.unitCost, b.isLegacyBatch,
        b.isReturnBatch,
        b.Quantity, b.ReservedQuantity,
        availableQuantity = b.warehouseType == WarehouseTypes.Main
            && (b.expiryDate is null || b.expiryDate >= today)
            ? Math.Max(0, b.Quantity - b.ReservedQuantity)
            : 0,
        b.UpdatedAt
    }));
}).RequirePermission("inventory.view");


// بچ‌های نزدیک انقضا یا منقضی‌شده‌ی دارای موجودی (هشدار انقضا)
app.MapGet("/api/v1/inventory/batches", async (int? expiringWithinDays, HasebDbContext db) =>
{
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var horizon = today.AddDays(Math.Clamp(expiringWithinDays ?? 30, 0, 3650));
    var balances = await db.InventoryBalances.AsNoTracking()
        .Where(b => b.Quantity > 0 && b.StockBatch!.ExpiryDate != null
            && b.StockBatch.ExpiryDate <= horizon)
        .OrderBy(b => b.StockBatch!.ExpiryDate)
        .Select(b => new
        {
            b.WarehouseId, warehouseName = b.Warehouse!.Name,
            warehouseType = b.Warehouse.Type,
            b.ProductId, productCode = b.Product!.Code, productName = b.Product.Name,
            unit = b.Product.Unit,
            b.StockBatchId, batchCode = b.StockBatch!.BatchCode,
            expiryDate = b.StockBatch.ExpiryDate,
            b.Quantity, b.ReservedQuantity
        })
        .ToListAsync();

    return Results.Ok(balances.Select(b => new
    {
        b.WarehouseId, b.warehouseName, b.warehouseType, b.ProductId,
        b.productCode, b.productName,
        b.unit, b.StockBatchId, b.batchCode, b.expiryDate,
        b.Quantity, b.ReservedQuantity,
        availableQuantity = b.warehouseType == WarehouseTypes.Main
            && b.expiryDate >= today
            ? Math.Max(0, b.Quantity - b.ReservedQuantity)
            : 0,
        isExpired = b.expiryDate < today,
        daysToExpiry = b.expiryDate!.Value.DayNumber - today.DayNumber
    }));
}).RequirePermission("inventory.view");

// هشدارهای انبار (فاز ۵): نزدیک انقضا، منقضی تعیین‌تکلیف‌نشده، کمبود
// موجودی قابل فروش، رزرو در آستانه انقضا و انتقال در راه طولانی.
// آستانه‌ها از تنظیمات خوانده و با پارامترهای درخواست قابل بازنویسی‌اند.
app.MapGet("/api/v1/inventory/alerts", async (
    int? expiringWithinDays, double? reservationExpiringWithinHours,
    double? transferStaleDays, HasebDbContext db) =>
{
    var thresholds = new AlertThresholds(
        expiringWithinDays ?? alertThresholds.NearExpiryDays,
        reservationExpiringWithinHours ?? alertThresholds.ReservationExpiringWithinHours,
        transferStaleDays ?? alertThresholds.TransferStaleDays);
    if (thresholds.NearExpiryDays is < 0 or > 3650
        || thresholds.ReservationExpiringWithinHours is <= 0 or > 720
        || thresholds.TransferStaleDays is <= 0 or > 365)
        return Results.BadRequest(new
        {
            error = "آستانه هشدار معتبر نیست؛ expiringWithinDays باید بین ۰ تا ۳۶۵۰ روز، " +
                "reservationExpiringWithinHours بین ۰ تا ۷۲۰ ساعت و transferStaleDays بین ۰ تا ۳۶۵ روز باشد."
        });

    var report = await InventoryAlertService.GetAlertsAsync(db, thresholds);
    return Results.Ok(report);
}).RequirePermission("inventory.alerts.view");

// پیش‌نمایش تخصیص FEFO (فاز ۵) برای فرم رزرو/خروج دستی؛ فقط خواندنی است و
// بچ منقضی و مقدار رزروشده در آن شرکت نمی‌کنند.
app.MapGet("/api/v1/inventory/fefo-suggestion", async (
    int? warehouseId, int? productId, decimal? quantity, string? unit,
    HasebDbContext db) =>
{
    if (productId is null || quantity is null)
        return Results.BadRequest(new
        {
            error = "شناسه کالا (productId) و مقدار (quantity) برای پیشنهاد FEFO الزامی است."
        });

    var result = await InventoryAlertService.GetFefoSuggestionAsync(
        db, warehouseId, productId.Value, quantity.Value, unit);
    return result.Status switch
    {
        FefoSuggestionStatus.NotFound => Results.NotFound(new { error = result.Error }),
        FefoSuggestionStatus.BadRequest => Results.BadRequest(new { error = result.Error }),
        _ => Results.Ok(result.Suggestion)
    };
}).RequirePermission("inventory.view");

// رزرو موجودی (فاز ۳): تخصیص FEFO، آزادسازی و مصرف؛ مهلت پیش‌فرض از تنظیمات.
static object ReservationBody(StockReservation r) => new
{
    r.Id, r.WarehouseId, warehouseName = r.Warehouse?.Name,
    r.ReferenceType, r.ReferenceId, r.Status,
    statusLabel = ReservationService.StatusLabel(r.Status),
    r.ExpiresAt, r.CreatedAt, r.IdempotencyKey,
    allocations = r.Allocations.OrderBy(a => a.Id).Select(a => new
    {
        a.Id, a.ProductId, productCode = a.Product?.Code,
        productName = a.Product?.Name, unit = a.Product?.Unit,
        a.StockBatchId, batchCode = a.StockBatch?.BatchCode,
        expiryDate = a.StockBatch?.ExpiryDate,
        a.Quantity, a.ConsumedQuantity, a.ReleasedQuantity,
        remainingQuantity = a.Quantity - a.ConsumedQuantity - a.ReleasedQuantity
    })
};

static IResult ReservationError(ReservationResult result) => result.Status switch
{
    ReservationStatus.NotFound => Results.NotFound(new { error = result.Error }),
    ReservationStatus.Conflict => Results.Conflict(new { error = result.Error }),
    _ => result.Available is null
        ? Results.BadRequest(new { error = result.Error })
        : Results.BadRequest(new
        {
            error = result.Error, available = result.Available,
            productId = result.ProductId
        })
};

app.MapPost("/api/v1/inventory/reservations", async (
    ReservationInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var items = input.Items is { Count: > 0 }
        ? input.Items.Select(i => new ReservationItemRequest(i.ProductId, i.Quantity, i.Unit)).ToList()
        : input.ProductId is not null && input.Quantity is not null
            ? new List<ReservationItemRequest>
                { new(input.ProductId.Value, input.Quantity.Value, input.Unit) }
            : new List<ReservationItemRequest>();

    var result = await ReservationService.CreateAsync(db, new CreateReservationRequest(
        input.WarehouseId, input.ReferenceType, input.ReferenceId, items,
        idempotencyKey, reservationLifetimeHours));

    if (result.Reservation is null)
        return ReservationError(result);
    return result.Status == ReservationStatus.Replayed
        ? Results.Ok(ReservationBody(result.Reservation))
        : Results.Created(
            $"/api/v1/inventory/reservations/{result.Reservation.Id}",
            ReservationBody(result.Reservation));
}).RequirePermission("reservations.create");

app.MapGet("/api/v1/inventory/reservations", async (
    string? status, int? productId, int? warehouseId, HasebDbContext db) =>
{
    await ReservationService.ExpireOverdueAsync(db, warehouseId);
    var query = db.StockReservations.AsNoTracking()
        .Include(r => r.Warehouse)
        .Include(r => r.Allocations).ThenInclude(a => a.Product)
        .Include(r => r.Allocations).ThenInclude(a => a.StockBatch)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(r => r.Status == status);
    if (warehouseId is not null)
        query = query.Where(r => r.WarehouseId == warehouseId);
    if (productId is not null)
        query = query.Where(r => r.Allocations.Any(a => a.ProductId == productId));

    var reservations = await query
        .OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id)
        .Take(200).ToListAsync();
    return Results.Ok(reservations.Select(ReservationBody));
}).RequirePermission("reservations.view");

app.MapGet("/api/v1/inventory/reservations/{id:int}", async (int id, HasebDbContext db) =>
{
    await ReservationService.ExpireOverdueAsync(db);
    var reservation = await db.StockReservations.AsNoTracking()
        .Include(r => r.Warehouse)
        .Include(r => r.Allocations).ThenInclude(a => a.Product)
        .Include(r => r.Allocations).ThenInclude(a => a.StockBatch)
        .SingleOrDefaultAsync(r => r.Id == id);
    return reservation is null
        ? Results.NotFound(new { error = "رزرو پیدا نشد." })
        : Results.Ok(ReservationBody(reservation));
}).RequirePermission("reservations.view");

app.MapPost("/api/v1/inventory/reservations/{id:int}/release", async (
    int id, ReservationActionInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await ReservationService.ReleaseAsync(db, id,
        new ReservationActionRequest(input.ProductId, input.Quantity, input.Unit, idempotencyKey));
    return result.Reservation is null || result.Error is not null
        ? ReservationError(result)
        : Results.Ok(ReservationBody(result.Reservation));
}).RequirePermission("reservations.release");

app.MapPost("/api/v1/inventory/reservations/{id:int}/consume", async (
    int id, ReservationActionInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await ReservationService.ConsumeAsync(db, id,
        new ReservationActionRequest(input.ProductId, input.Quantity, input.Unit, idempotencyKey));
    if (result.Reservation is null || result.Error is not null)
        return ReservationError(result);
    return Results.Ok(new
    {
        reservation = ReservationBody(result.Reservation),
        lines = (result.Movements ?? Array.Empty<StockMovement>()).Select(m => new
        {
            m.Id, m.ProductId, m.WarehouseId, warehouseName = m.Warehouse?.Name,
            m.StockBatchId, batchCode = m.StockBatch?.BatchCode,
            expiryDate = m.StockBatch?.ExpiryDate, m.Quantity, m.BalanceAfter
        })
    });
}).RequirePermission("reservations.consume");


// مدیریت انبار (فاز ۴): ساخت انبار اصلی/قرنطینه تازه برای انتقال بین انبارها.
// انبار در راه را سامانه مدیریت می‌کند و انبار دارای سابقه حذف نمی‌شود، فقط
// غیرفعال می‌شود (سند طراحی، بخش ۲).
static object WarehouseBody(Warehouse w) => new
{
    w.Id, w.BranchId, w.Code, w.Name, w.Type, w.IsActive
};

app.MapPost("/api/v1/warehouses", async (WarehouseInput input, HasebDbContext db) =>
{
    var code = input.Code?.Trim() ?? "";
    var name = input.Name?.Trim() ?? "";
    var type = input.Type?.Trim() ?? WarehouseTypes.Main;
    if (code.Length is 0 or > 30 || name.Length is 0 or > 200)
        return Results.BadRequest(new { error = "کد و نام انبار باید معتبر باشند؛ طول فیلدها را بررسی کنید." });
    if (type is not (WarehouseTypes.Main or WarehouseTypes.Quarantine))
        return Results.BadRequest(new { error = "نوع انبار باید Main (اصلی) یا Quarantine (قرنطینه) باشد؛ انبار در راه را سامانه مدیریت می‌کند." });

    var main = await InventoryService.EnsureDefaultWarehouseAsync(db);
    if (await db.Warehouses.AnyAsync(w => w.BranchId == main.BranchId && w.Code == code))
        return Results.Conflict(new { error = "کد انبار در این شعبه تکراری است." });

    var warehouse = new Warehouse
    {
        BranchId = main.BranchId, Code = code, Name = name, Type = type,
        IsActive = input.IsActive
    };
    db.Warehouses.Add(warehouse);
    await db.SaveChangesAsync();
    return Results.Created($"/api/v1/warehouses/{warehouse.Id}", WarehouseBody(warehouse));
}).RequirePermission("warehouses.manage");

app.MapPut("/api/v1/warehouses/{id:int}", async (
    int id, WarehouseInput input, HasebDbContext db) =>
{
    var warehouse = await db.Warehouses.FindAsync(id);
    if (warehouse is null)
        return Results.NotFound(new { error = "انبار پیدا نشد." });
    var code = input.Code?.Trim() ?? "";
    var name = input.Name?.Trim() ?? "";
    if (code.Length is 0 or > 30 || name.Length is 0 or > 200)
        return Results.BadRequest(new { error = "کد و نام انبار باید معتبر باشند؛ طول فیلدها را بررسی کنید." });
    if (await db.Warehouses.AnyAsync(
            w => w.BranchId == warehouse.BranchId && w.Code == code && w.Id != id))
        return Results.Conflict(new { error = "کد انبار در این شعبه تکراری است." });

    // نوع انبار عوض نمی‌شود تا سابقه‌ی گردش‌ها بی‌معنا نشود.
    warehouse.Code = code;
    warehouse.Name = name;
    warehouse.IsActive = input.IsActive;
    await db.SaveChangesAsync();
    return Results.Ok(WarehouseBody(warehouse));
}).RequirePermission("warehouses.manage");

// انتقال بین انبارها (فاز ۴): پیش‌نویس با تخصیص FEFO، ارسال به انبار در راه،
// رسید جزئی/کامل در مقصد، کسری با سند جدا و لغو فقط پیش از رسید.
static object TransferBody(StockTransfer t) => new
{
    t.Id, t.FromWarehouseId, fromWarehouseName = t.FromWarehouse?.Name,
    t.ToWarehouseId, toWarehouseName = t.ToWarehouse?.Name,
    toWarehouseType = t.ToWarehouse?.Type,
    t.TransitWarehouseId, transitWarehouseName = t.TransitWarehouse?.Name,
    t.Status, statusLabel = TransferService.StatusLabel(t.Status),
    t.Reason, t.CreatedAt, t.ShippedAt, t.ReceivedAt, t.CancelledAt,
    t.IdempotencyKey,
    lines = t.Lines.OrderBy(l => l.Id).Select(l => new
    {
        l.Id, l.ProductId, productCode = l.Product?.Code,
        productName = l.Product?.Name, unit = l.Product?.Unit,
        l.StockBatchId, batchCode = l.StockBatch?.BatchCode,
        expiryDate = l.StockBatch?.ExpiryDate,
        l.Quantity, l.ReceivedQuantity, l.ShortageQuantity,
        remainingQuantity = l.Quantity - l.ReceivedQuantity - l.ShortageQuantity
    })
};

static IResult TransferError(TransferResult result) => result.Status switch
{
    TransferResultStatus.NotFound => Results.NotFound(new { error = result.Error }),
    TransferResultStatus.Conflict => Results.Conflict(new { error = result.Error }),
    _ => result.Available is null
        ? Results.BadRequest(new { error = result.Error })
        : Results.BadRequest(new
        {
            error = result.Error, available = result.Available,
            productId = result.ProductId
        })
};

static object TransferActionBody(TransferResult result) => new
{
    transfer = TransferBody(result.Transfer!),
    lines = (result.Movements ?? Array.Empty<StockMovement>()).Select(m => new
    {
        m.Id, m.ProductId, m.Type, m.MovementType, m.WarehouseId,
        warehouseName = m.Warehouse?.Name, m.StockBatchId,
        batchCode = m.StockBatch?.BatchCode,
        expiryDate = m.StockBatch?.ExpiryDate, m.Quantity, m.BalanceAfter,
        m.Description
    })
};

app.MapPost("/api/v1/inventory/transfers", async (
    TransferInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var items = (input.Items ?? new List<TransferItemInput>())
        .Select(i => new TransferItemRequest(
            i.ProductId, i.Quantity, i.Unit, i.StockBatchId)).ToList();
    var result = await TransferService.CreateAsync(db, new CreateTransferRequest(
        input.FromWarehouseId, input.ToWarehouseId, input.Reason, items,
        idempotencyKey));
    if (result.Transfer is null)
        return TransferError(result);
    return result.Status == TransferResultStatus.Replayed
        ? Results.Ok(TransferBody(result.Transfer))
        : Results.Created(
            $"/api/v1/inventory/transfers/{result.Transfer.Id}",
            TransferBody(result.Transfer));
}).RequirePermission("transfers.create");

app.MapGet("/api/v1/inventory/transfers", async (
    string? status, int? fromWarehouseId, int? toWarehouseId, HasebDbContext db) =>
{
    var query = db.StockTransfers.AsNoTracking()
        .Include(t => t.FromWarehouse)
        .Include(t => t.ToWarehouse)
        .Include(t => t.TransitWarehouse)
        .Include(t => t.Lines).ThenInclude(l => l.Product)
        .Include(t => t.Lines).ThenInclude(l => l.StockBatch)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(t => t.Status == status);
    if (fromWarehouseId is not null)
        query = query.Where(t => t.FromWarehouseId == fromWarehouseId);
    if (toWarehouseId is not null)
        query = query.Where(t => t.ToWarehouseId == toWarehouseId);
    var transfers = await query
        .OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
        .Take(200).ToListAsync();
    return Results.Ok(transfers.Select(TransferBody));
}).RequirePermission("transfers.view");

app.MapGet("/api/v1/inventory/transfers/{id:int}", async (int id, HasebDbContext db) =>
{
    var transfer = await db.StockTransfers.AsNoTracking()
        .Include(t => t.FromWarehouse)
        .Include(t => t.ToWarehouse)
        .Include(t => t.TransitWarehouse)
        .Include(t => t.Lines).ThenInclude(l => l.Product)
        .Include(t => t.Lines).ThenInclude(l => l.StockBatch)
        .SingleOrDefaultAsync(t => t.Id == id);
    return transfer is null
        ? Results.NotFound(new { error = "انتقال پیدا نشد." })
        : Results.Ok(TransferBody(transfer));
}).RequirePermission("transfers.view");

app.MapPost("/api/v1/inventory/transfers/{id:int}/ship", async (
    int id, TransferActionInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await TransferService.ShipAsync(
        db, id, new TransferActionRequest(idempotencyKey, input.Reason));
    return result.Transfer is null || result.Error is not null
        ? TransferError(result)
        : Results.Ok(TransferActionBody(result));
}).RequirePermission("transfers.ship");

app.MapPost("/api/v1/inventory/transfers/{id:int}/receive", async (
    int id, ReceiveTransferInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var lines = input.Lines?
        .Select(l => new ReceiveTransferLineRequest(
            l.LineId, l.Quantity, l.ShortageQuantity)).ToList();
    var result = await TransferService.ReceiveAsync(
        db, id, new ReceiveTransferRequest(lines, input.Reason, idempotencyKey));
    return result.Transfer is null || result.Error is not null
        ? TransferError(result)
        : Results.Ok(TransferActionBody(result));
}).RequirePermission("transfers.receive");

app.MapPost("/api/v1/inventory/transfers/{id:int}/cancel", async (
    int id, TransferActionInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await TransferService.CancelAsync(
        db, id, new TransferActionRequest(idempotencyKey, input.Reason));
    return result.Transfer is null || result.Error is not null
        ? TransferError(result)
        : Results.Ok(TransferActionBody(result));
}).RequirePermission("transfers.cancel");

// قرنطینه و سند حذف (فاز ۴): ورود مرجوعی، برگشت به انبار اصلی، حذف آسیب/انقضا.
static IResult QuarantineMovementResult(
    MovementResult result, string createdPath)
{
    if (result.Status == MovementStatus.NotFound)
        return Results.NotFound(new { error = result.Error });
    if (result.Status == MovementStatus.BadRequest)
        return result.Available is null
            ? Results.BadRequest(new { error = result.Error })
            : Results.BadRequest(new { error = result.Error, available = result.Available });

    var movement = result.Movement!;
    var body = new
    {
        movement.Id, movement.ProductId, movement.Type, movement.MovementType,
        movement.WarehouseId, warehouseName = movement.Warehouse?.Name,
        movement.StockBatchId, batchCode = movement.StockBatch?.BatchCode,
        expiryDate = movement.StockBatch?.ExpiryDate,
        isReturnBatch = movement.StockBatch?.IsReturnBatch ?? false,
        movement.Quantity, movement.BalanceAfter,
        movement.OriginalQuantity, movement.OriginalUnit,
        movement.Description, movement.ReferenceType, movement.ReferenceId,
        movement.CreatedAt, movement.IdempotencyKey,
        productName = result.Product?.Name, unit = result.Product?.Unit,
        lines = (result.Movements ?? new[] { movement }).Select(m => new
        {
            m.Id, m.Type, m.MovementType, m.WarehouseId,
            warehouseName = m.Warehouse?.Name, m.StockBatchId,
            batchCode = m.StockBatch?.BatchCode,
            expiryDate = m.StockBatch?.ExpiryDate, m.Quantity, m.BalanceAfter
        })
    };
    return result.Status == MovementStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"{createdPath}/{movement.Id}", body);
}

app.MapPost("/api/v1/inventory/quarantine/returns", async (
    QuarantineReturnInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await QuarantineService.ReceiveReturnAsync(
        db, new ReturnToQuarantineRequest(
            input.ProductId, input.WarehouseId, input.Quantity, input.Unit,
            input.StockBatchId, input.BatchCode, input.ExpiryDate, input.Reason,
            input.ReferenceType, input.ReferenceId, idempotencyKey));
    return QuarantineMovementResult(result, "/api/v1/inventory/quarantine/returns");
}).RequirePermission("quarantine.return");

app.MapPost("/api/v1/inventory/quarantine/release", async (
    QuarantineReleaseInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await QuarantineService.ReleaseAsync(
        db, new ReleaseFromQuarantineRequest(
            input.ProductId, input.WarehouseId, input.ToWarehouseId,
            input.StockBatchId, input.Quantity, input.Unit, input.Reason,
            idempotencyKey));
    if (result.Status == MovementStatus.Created)
        await AuditService.AppendAsync(db, Actor(context),
            "quarantine.release", "StockMovement",
            result.Movement!.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                productId = input.ProductId,
                stockBatchId = input.StockBatchId,
                quantity = input.Quantity,
                toWarehouseId = input.ToWarehouseId
            }),
            reason: input.Reason);
    return QuarantineMovementResult(result, "/api/v1/inventory/quarantine/release");
}).RequirePermission("quarantine.release");

app.MapPost("/api/v1/inventory/write-offs", async (
    WriteOffInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await QuarantineService.WriteOffAsync(
        db, new WriteOffRequest(
            input.ProductId, input.WarehouseId, input.StockBatchId,
            input.Quantity, input.Unit, input.Kind, input.Reason, idempotencyKey));
    if (result.Status == MovementStatus.Created)
        await AuditService.AppendAsync(db, Actor(context),
            "inventory.writeoff", "StockMovement",
            result.Movement!.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                productId = input.ProductId,
                warehouseId = input.WarehouseId,
                stockBatchId = input.StockBatchId,
                quantity = input.Quantity,
                kind = input.Kind
            }),
            reason: input.Reason);
    return QuarantineMovementResult(result, "/api/v1/inventory/write-offs");
}).RequirePermission("inventory.writeoff");


// مشتری و لیست قیمت (فاز A چرخه‌ی مشتری و سفارش): CRUD با اعتبارسنجی فارسی،
// کد یکتا، غیرفعال‌سازی به‌جای حذفِ دارای سابقه، Idempotency ساخت، تعیین
// قیمت سه‌لایه و مانده‌ی محاسبه‌ای مشتری (فعلاً واقعاً صفر؛ فاز C اسناد را
// وصل می‌کند). سند طراحی: docs/design/customer-order-cycle-fa.md
static object CustomerBody(Customer c, CustomerBalance? balance = null) => new
{
    c.Id, c.BranchId, c.Code, c.Name, c.Type, typeLabel = CustomerTypes.Label(c.Type),
    c.ContactName, c.Phone, c.City, c.Address, c.TaxId,
    c.CreditLimit, c.PaymentTermsDays, c.PriceListId,
    priceListName = c.PriceList?.Name, c.IsActive,
    c.RouteId, routeName = c.Route?.Name, routeCode = c.Route?.Code,
    c.RouteSequence, c.Latitude, c.Longitude,
    c.CreatedAt, c.UpdatedAt,
    receivables = balance?.Receivables ?? 0m,
    confirmedOrderExposure = balance?.ConfirmedOrderExposure ?? 0m,
    creditExposure = balance?.CreditExposure ?? 0m,
    balance = balance?.Balance ?? 0m,
    availableCredit = balance?.AvailableCredit ?? c.CreditLimit
};

static IResult CustomerError(CustomerStatus status, string? error) => status switch
{
    CustomerStatus.NotFound => Results.NotFound(new { error }),
    CustomerStatus.Conflict => Results.Conflict(new { error }),
    _ => Results.BadRequest(new { error })
};

static CustomerRequest ToCustomerRequest(CustomerInput input, string? idempotencyKey) => new(
    input.Code, input.Name, input.Type, input.ContactName, input.Phone,
    input.City, input.Address, input.TaxId, input.CreditLimit,
    input.PaymentTermsDays, input.PriceListId, input.IsActive, idempotencyKey,
    input.Latitude, input.Longitude);

app.MapGet("/api/v1/customers", async (
    string? search, bool? isActive, int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.Customers.AsNoTracking().Include(c => c.PriceList)
        .Include(c => c.Route).AsQueryable();
    if (isActive is not null)
        query = query.Where(c => c.IsActive == isActive);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(c => c.Code.Contains(term) || c.Name.Contains(term)
            || (c.Phone != null && c.Phone.Contains(term))
            || (c.City != null && c.City.Contains(term)));
    }
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var customers = await query.OrderBy(c => c.Code).ThenBy(c => c.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    var items = new List<object>();
    foreach (var customer in customers)
        items.Add(CustomerBody(customer,
            await CustomerService.GetBalanceAsync(db, customer.Id)));
    return Results.Ok(new { items, total, page = safePage, pageSize = safePageSize });
}).RequirePermission("customers.view");

app.MapGet("/api/v1/customers/{id:int}", async (int id, HasebDbContext db) =>
{
    var customer = await db.Customers.AsNoTracking().Include(c => c.PriceList)
        .Include(c => c.Route)
        .SingleOrDefaultAsync(c => c.Id == id);
    return customer is null
        ? Results.NotFound(new { error = "مشتری پیدا نشد." })
        : Results.Ok(CustomerBody(customer,
            await CustomerService.GetBalanceAsync(db, id)));
}).RequirePermission("customers.view");

app.MapPost("/api/v1/customers", async (
    CustomerInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await CustomerService.CreateAsync(
        db, ToCustomerRequest(input, idempotencyKey), defaultPaymentTermsDays);
    if (result.Customer is null)
        return CustomerError(result.Status, result.Error);
    var body = CustomerBody(result.Customer,
        await CustomerService.GetBalanceAsync(db, result.Customer.Id));
    return result.Status == CustomerStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/customers/{result.Customer.Id}", body);
}).RequirePermission("customers.create");

app.MapPut("/api/v1/customers/{id:int}", async (
    int id, CustomerInput input, HasebDbContext db, HttpContext context) =>
{
    var before = await db.Customers.AsNoTracking()
        .Where(c => c.Id == id)
        .Select(c => new { c.CreditLimit, c.PriceListId, c.IsActive })
        .SingleOrDefaultAsync();
    var result = await CustomerService.UpdateAsync(
        db, id, ToCustomerRequest(input, null), defaultPaymentTermsDays);
    if (result.Customer is not null && before is not null
        && (before.CreditLimit != result.Customer.CreditLimit
            || before.PriceListId != result.Customer.PriceListId))
        await AuditService.AppendAsync(db, Actor(context),
            before.CreditLimit != result.Customer.CreditLimit
                ? "customers.credit-limit.update"
                : "customers.price-list.update",
            "Customer", id.ToString(),
            beforeJson: AuditService.Json(new
            {
                creditLimit = before.CreditLimit,
                priceListId = before.PriceListId
            }),
            afterJson: AuditService.Json(new
            {
                creditLimit = result.Customer.CreditLimit,
                priceListId = result.Customer.PriceListId
            }));
    return result.Customer is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(CustomerBody(result.Customer,
            await CustomerService.GetBalanceAsync(db, id)));
}).RequirePermission("customers.update");

app.MapPost("/api/v1/customers/{id:int}/activate", async (int id, HasebDbContext db) =>
{
    var result = await CustomerService.SetActiveAsync(db, id, isActive: true);
    return result.Customer is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(CustomerBody(result.Customer,
            await CustomerService.GetBalanceAsync(db, id)));
}).RequirePermission("customers.activate");

app.MapPost("/api/v1/customers/{id:int}/deactivate", async (int id, HasebDbContext db) =>
{
    var result = await CustomerService.SetActiveAsync(db, id, isActive: false);
    return result.Customer is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(CustomerBody(result.Customer,
            await CustomerService.GetBalanceAsync(db, id)));
}).RequirePermission("customers.activate");

app.MapDelete("/api/v1/customers/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await CustomerService.DeleteAsync(db, id);
    if (result.Status == CustomerStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "customers.delete", "Customer", id.ToString());
    return result.Status == CustomerStatus.Ok
        ? Results.NoContent()
        : CustomerError(result.Status, result.Error);
}).RequirePermission("customers.delete");

// مانده و اعتبار قابل استفاده‌ی مشتری؛ محاسبه‌ای و بدون عدد ساختگی.
app.MapGet("/api/v1/customers/{id:int}/balance", async (int id, HasebDbContext db) =>
{
    var balance = await CustomerService.GetBalanceAsync(db, id);
    return balance is null
        ? Results.NotFound(new { error = "مشتری پیدا نشد." })
        : Results.Ok(balance);
}).RequirePermission("customers.balance.view");

// قیمت فروش یک کالا برای یک مشتری در تاریخ داده‌شده (پیش‌فرض امروز):
// لیست مشتری، بعد لیست پیش‌فرض، بعد قیمت پایه‌ی کالا.
app.MapGet("/api/v1/customers/{id:int}/prices/{productId:int}", async (
    int id, int productId, DateOnly? date, HasebDbContext db) =>
{
    var result = await CustomerService.ResolvePriceAsync(db, id, productId, date);
    return result.Price is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(result.Price);
}).RequirePermission("price-lists.view");

static object PriceListBody(PriceList l, int itemCount, int customerCount) => new
{
    l.Id, l.BranchId, l.Code, l.Name, l.Description, l.IsActive, l.IsDefault,
    l.CreatedAt, l.UpdatedAt, itemCount, customerCount
};

static async Task<object> PriceListBodyAsync(HasebDbContext db, PriceList list) =>
    PriceListBody(list,
        await db.PriceListItems.CountAsync(i => i.PriceListId == list.Id),
        await db.Customers.CountAsync(c => c.PriceListId == list.Id));

app.MapGet("/api/v1/price-lists", async (bool? isActive, HasebDbContext db) =>
{
    var query = db.PriceLists.AsNoTracking().AsQueryable();
    if (isActive is not null)
        query = query.Where(l => l.IsActive == isActive);
    var lists = await query.OrderByDescending(l => l.IsDefault)
        .ThenBy(l => l.Code).ToListAsync();
    var items = new List<object>();
    foreach (var list in lists)
        items.Add(await PriceListBodyAsync(db, list));
    return Results.Ok(new { items, total = lists.Count });
}).RequirePermission("price-lists.view");

app.MapGet("/api/v1/price-lists/{id:int}", async (int id, HasebDbContext db) =>
{
    var list = await db.PriceLists.AsNoTracking()
        .SingleOrDefaultAsync(l => l.Id == id);
    return list is null
        ? Results.NotFound(new { error = "لیست قیمت پیدا نشد." })
        : Results.Ok(await PriceListBodyAsync(db, list));
}).RequirePermission("price-lists.view");

app.MapPost("/api/v1/price-lists", async (
    PriceListInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await CustomerService.CreatePriceListAsync(db, new PriceListRequest(
        input.Code, input.Name, input.Description, input.IsActive, input.IsDefault,
        idempotencyKey));
    if (result.PriceList is null)
        return CustomerError(result.Status, result.Error);
    var body = await PriceListBodyAsync(db, result.PriceList);
    return result.Status == CustomerStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/price-lists/{result.PriceList.Id}", body);
}).RequirePermission("price-lists.manage");

app.MapPut("/api/v1/price-lists/{id:int}", async (
    int id, PriceListInput input, HasebDbContext db) =>
{
    var result = await CustomerService.UpdatePriceListAsync(db, id, new PriceListRequest(
        input.Code, input.Name, input.Description, input.IsActive, input.IsDefault));
    return result.PriceList is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(await PriceListBodyAsync(db, result.PriceList));
}).RequirePermission("price-lists.manage");

app.MapDelete("/api/v1/price-lists/{id:int}", async (int id, HasebDbContext db) =>
{
    var result = await CustomerService.DeletePriceListAsync(db, id);
    return result.Status == CustomerStatus.Ok
        ? Results.NoContent()
        : CustomerError(result.Status, result.Error);
}).RequirePermission("price-lists.manage");

static object PriceListItemBody(PriceListItem i) => new
{
    i.Id, i.PriceListId, i.ProductId,
    productCode = i.Product?.Code, productName = i.Product?.Name,
    unit = i.Product?.Unit, basePrice = i.Product?.Price,
    i.UnitPrice, i.EffectiveFrom, i.EffectiveTo, i.CreatedAt, i.UpdatedAt
};

app.MapGet("/api/v1/price-lists/{id:int}/items", async (int id, HasebDbContext db) =>
{
    if (!await db.PriceLists.AnyAsync(l => l.Id == id))
        return Results.NotFound(new { error = "لیست قیمت پیدا نشد." });
    var items = await db.PriceListItems.AsNoTracking().Include(i => i.Product)
        .Where(i => i.PriceListId == id)
        .OrderBy(i => i.Product!.Code).ThenBy(i => i.EffectiveFrom)
        .ToListAsync();
    return Results.Ok(items.Select(PriceListItemBody));
}).RequirePermission("price-lists.view");

app.MapPost("/api/v1/price-lists/{id:int}/items", async (
    int id, PriceListItemInput input, HasebDbContext db, HttpContext context) =>
{
    var result = await CustomerService.CreateItemAsync(db, id, new PriceListItemRequest(
        input.ProductId, input.UnitPrice, input.EffectiveFrom, input.EffectiveTo));
    if (result.Item is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "price-lists.item.create", "PriceListItem",
            result.Item.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                priceListId = id, productId = input.ProductId,
                unitPrice = input.UnitPrice
            }));
    return result.Item is null
        ? CustomerError(result.Status, result.Error)
        : Results.Created($"/api/v1/price-lists/{id}/items/{result.Item.Id}",
            PriceListItemBody(result.Item));
}).RequirePermission("price-lists.manage");

app.MapPut("/api/v1/price-lists/{id:int}/items/{itemId:int}", async (
    int id, int itemId, PriceListItemInput input, HasebDbContext db,
    HttpContext context) =>
{
    var beforePrice = await db.PriceListItems.AsNoTracking()
        .Where(i => i.Id == itemId)
        .Select(i => (decimal?)i.UnitPrice)
        .SingleOrDefaultAsync();
    var result = await CustomerService.UpdateItemAsync(db, id, itemId,
        new PriceListItemRequest(
            input.ProductId, input.UnitPrice, input.EffectiveFrom, input.EffectiveTo));
    if (result.Item is not null && beforePrice != result.Item.UnitPrice)
        await AuditService.AppendAsync(db, Actor(context),
            "price-lists.item.price.update", "PriceListItem",
            itemId.ToString(),
            beforeJson: AuditService.Json(new { unitPrice = beforePrice }),
            afterJson: AuditService.Json(new
            {
                priceListId = id, productId = input.ProductId,
                unitPrice = result.Item.UnitPrice
            }));
    return result.Item is null
        ? CustomerError(result.Status, result.Error)
        : Results.Ok(PriceListItemBody(result.Item));
}).RequirePermission("price-lists.manage");

app.MapDelete("/api/v1/price-lists/{id:int}/items/{itemId:int}", async (
    int id, int itemId, HasebDbContext db, HttpContext context) =>
{
    var result = await CustomerService.DeleteItemAsync(db, id, itemId);
    if (result.Status == CustomerStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "price-lists.item.delete", "PriceListItem", itemId.ToString(),
            afterJson: AuditService.Json(new { priceListId = id }));
    return result.Status == CustomerStatus.Ok
        ? Results.NoContent()
        : CustomerError(result.Status, result.Error);
}).RequirePermission("price-lists.manage");


// سفارش فروش (فاز B چرخه‌ی مشتری و سفارش): پیش‌نویس با عکس‌برداری قیمت،
// تأیید با کنترل اعتبار و سقف تخفیف و رزرو FEFO وصل به سفارش، لغو با
// آزادسازی رزرو و رزرو مجدد پس از انقضا/کمبود. سند طراحی بخش‌های ۳ تا ۶.
static object OrderBody(SalesOrder o) => new
{
    o.Id, o.OrderNumber, o.CustomerId,
    customerCode = o.Customer?.Code, customerName = o.Customer?.Name,
    o.WarehouseId, warehouseName = o.Warehouse?.Name,
    o.Status, statusLabel = SalesOrderStatuses.Label(o.Status),
    allowedTransitions = SalesOrderStatuses.AllowedTransitions(o.Status),
    o.Notes, o.OrderDiscountPercent, o.OrderDiscountAmount, o.TaxRatePercent,
    o.Subtotal, o.LineDiscountTotal, o.OrderDiscountTotal,
    discountTotal = o.LineDiscountTotal + o.OrderDiscountTotal,
    o.TaxTotal, o.GrandTotal,
    o.CreditApproved, o.CreditApprovalReason, o.CreditApprovedByUserId,
    o.DiscountApproved, o.DiscountApprovalReason, o.DiscountApprovedByUserId,
    o.ApprovedBy, o.ApprovedByUserId, o.ApprovedAtUtc,
    o.CreatedByUserId, o.ConfirmedByUserId,
    o.ReservationId, o.NeedsReReservation,
    reservationStatus = o.Reservation?.Status,
    reservationStatusLabel = o.Reservation is null
        ? null : ReservationService.StatusLabel(o.Reservation.Status),
    reservationExpiresAt = o.Reservation?.ExpiresAt,
    o.CreatedAt, o.UpdatedAt, o.ConfirmedAt, o.CancelledAt, o.CancelReason,
    o.CompletedAt, o.CompletionReason,
    lines = o.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id).Select(l => new
    {
        l.Id, l.ProductId,
        productCode = l.Product?.Code, productName = l.Product?.Name,
        baseUnit = l.Product?.Unit,
        l.Quantity, l.Unit, l.BaseQuantity, l.UnitPrice,
        l.ApprovedUnitPrice,
        l.PriceSource,
        priceSourceLabel = l.PriceSource == "ManualOverride"
            ? "قیمت دستی" : PriceSources.Label(l.PriceSource),
        l.PriceListId, l.IsPriceOverridden,
        l.DiscountPercent, l.TaxRatePercent,
        l.LineSubtotal, l.LineDiscountAmount, l.OrderDiscountAllocated,
        l.LineTaxAmount, l.LineTotal,
        l.LoadedQuantity, l.DeliveredQuantity, l.ReturnedQuantity,
        l.RemainingCancelledQuantity,
        remainingToLoadQuantity = l.BaseQuantity - l.LoadedQuantity
            - l.RemainingCancelledQuantity,
        loadedUndeliveredQuantity = l.LoadedQuantity - l.DeliveredQuantity,
        returnableQuantity = l.DeliveredQuantity - l.ReturnedQuantity
    })
};

static IResult OrderError(OrderResult result)
{
    var body = new
    {
        error = result.Error,
        requiresCreditApproval = result.RequiresCreditApproval,
        requiresDiscountApproval = result.RequiresDiscountApproval,
        creditLimit = result.CreditLimit,
        creditExposure = result.CreditExposure,
        maxDiscountPercent = result.MaxDiscountPercent,
        shortages = result.Shortages,
        order = result.Order is null ? null : OrderBody(result.Order)
    };
    return result.Status switch
    {
        OrderResultStatus.NotFound => Results.NotFound(body),
        OrderResultStatus.Conflict => Results.Conflict(body),
        OrderResultStatus.Forbidden => Results.Json(body,
            statusCode: StatusCodes.Status403Forbidden),
        _ => Results.BadRequest(body)
    };
}

static OrderRequest ToOrderRequest(OrderInput input, string? idempotencyKey) => new(
    input.CustomerId, input.WarehouseId,
    input.Lines?.Select(l => new OrderLineRequest(
        l.ProductId, l.Quantity, l.Unit, l.UnitPrice, l.DiscountPercent)).ToList(),
    input.OrderDiscountPercent, input.OrderDiscountAmount, input.Notes,
    idempotencyKey);

app.MapGet("/api/v1/orders", async (
    string? status, int? customerId, int? warehouseId, string? search,
    bool? needsReReservation, int? page, int? pageSize, HasebDbContext db) =>
{
    if (!string.IsNullOrWhiteSpace(status) && !SalesOrderStatuses.IsValid(status.Trim()))
        return Results.BadRequest(new { error = "وضعیت سفارش معتبر نیست." });
    // خواندن تنبل: رزرو منقضی سفارش را به تأییدشده (بدون رزرو) برمی‌گرداند.
    await OrderService.SyncExpiredOrderReservationsAsync(db);
    var query = db.SalesOrders.AsNoTracking()
        .Include(o => o.Customer).Include(o => o.Warehouse)
        .Include(o => o.Reservation)
        .Include(o => o.Lines).ThenInclude(l => l.Product)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(o => o.Status == status.Trim());
    if (customerId is not null)
        query = query.Where(o => o.CustomerId == customerId);
    if (warehouseId is not null)
        query = query.Where(o => o.WarehouseId == warehouseId);
    if (needsReReservation is not null)
        query = query.Where(o => o.NeedsReReservation == needsReReservation
            && o.Status == SalesOrderStatuses.Confirmed);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(o => o.OrderNumber.Contains(term)
            || o.Customer!.Code.Contains(term) || o.Customer.Name.Contains(term));
    }
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var orders = await query.OrderByDescending(o => o.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    return Results.Ok(new
    {
        items = orders.Select(OrderBody), total,
        page = safePage, pageSize = safePageSize,
        maxDiscountPercent = salesSettings.MaxDiscountPercent,
        taxRatePercent = salesSettings.TaxRatePercent
    });
}).RequirePermission("orders.view");

app.MapGet("/api/v1/orders/{id:int}", async (int id, HasebDbContext db) =>
{
    await OrderService.SyncExpiredOrderReservationsAsync(db);
    var order = await OrderService.LoadOrderAsync(db, id);
    return order is null
        ? Results.NotFound(new { error = "سفارش پیدا نشد." })
        : Results.Ok(OrderBody(order));
}).RequirePermission("orders.view");

app.MapPost("/api/v1/orders", async (
    OrderInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await OrderService.CreateDraftAsync(
        db, ToOrderRequest(input, idempotencyKey), salesSettings,
        actor: Actor(context));
    if (result.Order is null || result.Status is OrderResultStatus.BadRequest
            or OrderResultStatus.NotFound or OrderResultStatus.Conflict)
        return OrderError(result);
    return result.Status == OrderResultStatus.Replayed
        ? Results.Ok(OrderBody(result.Order))
        : Results.Created($"/api/v1/orders/{result.Order.Id}", OrderBody(result.Order));
}).RequirePermission("orders.create");

app.MapPut("/api/v1/orders/{id:int}", async (
    int id, OrderInput input, HasebDbContext db, HttpContext context) =>
{
    var result = await OrderService.UpdateDraftAsync(
        db, id, ToOrderRequest(input, null), salesSettings,
        actor: Actor(context));
    return result.Order is null || result.Status is OrderResultStatus.BadRequest
            or OrderResultStatus.NotFound or OrderResultStatus.Conflict
        ? OrderError(result)
        : Results.Ok(OrderBody(result.Order));
}).RequirePermission("orders.update");

app.MapPost("/api/v1/orders/{id:int}/confirm", async (
    int id, ConfirmOrderInput? input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    input ??= new ConfirmOrderInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    // نام آزاد ApprovedBy برای سازگاری پذیرفته ولی نادیده گرفته می‌شود؛
    // تأییدکننده از توکن گرفته می‌شود (فاز B).
    var result = await OrderService.ConfirmAsync(db, id, new ConfirmOrderRequest(
        input.CreditApproved, input.CreditApprovalReason,
        input.DiscountApproved, input.DiscountApprovalReason,
        input.ApprovedBy, idempotencyKey), salesSettings,
        actor: Actor(context));
    return result.Status is OrderResultStatus.Ok or OrderResultStatus.Replayed
        ? Results.Ok(OrderBody(result.Order!))
        : OrderError(result);
}).RequirePermission("orders.confirm");

app.MapPost("/api/v1/orders/{id:int}/cancel", async (
    int id, CancelOrderInput? input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    input ??= new CancelOrderInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await OrderService.CancelAsync(db, id,
        new CancelOrderRequest(input.Reason, idempotencyKey));
    if (result.Status == OrderResultStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "orders.cancel", "SalesOrder", id.ToString(),
            afterJson: AuditService.Json(new
            {
                orderNumber = result.Order!.OrderNumber,
                grandTotal = result.Order.GrandTotal
            }),
            reason: input.Reason);
    return result.Status is OrderResultStatus.Ok or OrderResultStatus.Replayed
        ? Results.Ok(OrderBody(result.Order!))
        : OrderError(result);
}).RequirePermission("orders.cancel");

app.MapPost("/api/v1/orders/{id:int}/re-reserve", async (
    int id, ReReserveOrderInput? input, HttpRequest request, HasebDbContext db) =>
{
    input ??= new ReReserveOrderInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await OrderService.ReReserveAsync(db, id,
        new ReReserveOrderRequest(idempotencyKey), salesSettings);
    return result.Status is OrderResultStatus.Ok or OrderResultStatus.Replayed
        ? Results.Ok(OrderBody(result.Order!))
        : OrderError(result);
}).RequirePermission("orders.re-reserve");

// بارگیری، تحویل، فاکتور، مرجوعی و وصول (فاز C چرخه‌ی مشتری و سفارش):
// سند طراحی docs/design/customer-order-cycle-fa.md بخش‌های ۳، ۶ و ۷.
// سند نهایی حذف نمی‌شود؛ برای فاکتور و دریافت endpoint حذف وجود ندارد.
static object LoadingBody(SalesLoading l) => new
{
    l.Id, l.LoadingNumber, l.SalesOrderId,
    orderNumber = l.SalesOrder?.OrderNumber,
    l.FromWarehouseId, fromWarehouseName = l.FromWarehouse?.Name,
    l.TransitWarehouseId, transitWarehouseName = l.TransitWarehouse?.Name,
    l.Notes, l.CreatedAt,
    lines = l.Lines.OrderBy(x => x.Id).Select(x => new
    {
        x.Id, x.SalesOrderLineId, x.ProductId,
        productCode = x.Product?.Code, productName = x.Product?.Name,
        baseUnit = x.Product?.Unit,
        x.StockBatchId, batchCode = x.StockBatch?.BatchCode,
        expiryDate = x.StockBatch?.ExpiryDate,
        x.Quantity, x.DeliveredQuantity, x.ReturnedToWarehouseQuantity,
        onVehicleQuantity = x.Quantity - x.DeliveredQuantity
            - x.ReturnedToWarehouseQuantity
    })
};

static object DeliveryBody(SalesDelivery d) => new
{
    d.Id, d.DeliveryNumber, d.SalesOrderId,
    orderNumber = d.SalesOrder?.OrderNumber,
    d.CustomerId, customerCode = d.Customer?.Code,
    customerName = d.Customer?.Name,
    d.ReceiverName, d.Notes, d.DeliveredAt,
    invoiceId = d.Invoice?.Id, invoiceNumber = d.Invoice?.InvoiceNumber,
    lines = d.Lines.OrderBy(x => x.Id).Select(x => new
    {
        x.Id, x.SalesOrderLineId, x.SalesLoadingLineId, x.ProductId,
        productCode = x.Product?.Code, productName = x.Product?.Name,
        baseUnit = x.Product?.Unit,
        x.StockBatchId, batchCode = x.StockBatch?.BatchCode,
        expiryDate = x.StockBatch?.ExpiryDate, x.Quantity
    })
};

static object InvoiceBody(InvoiceSummary s) => new
{
    s.Invoice.Id, s.Invoice.InvoiceNumber,
    s.Invoice.CustomerId, customerCode = s.Invoice.Customer?.Code,
    customerName = s.Invoice.Customer?.Name,
    s.Invoice.SalesOrderId, orderNumber = s.Invoice.SalesOrder?.OrderNumber,
    s.Invoice.SalesDeliveryId,
    deliveryNumber = s.Invoice.SalesDelivery?.DeliveryNumber,
    s.Invoice.IssuedAt, s.Invoice.DueDate, s.Invoice.PaymentTermsDays,
    s.Invoice.Subtotal, s.Invoice.LineDiscountTotal,
    s.Invoice.OrderDiscountTotal,
    discountTotal = s.Invoice.LineDiscountTotal + s.Invoice.OrderDiscountTotal,
    s.Invoice.TaxTotal, s.Invoice.GrandTotal,
    amountPaid = s.AmountPaid, amountRemaining = s.AmountRemaining,
    status = s.Status, statusLabel = s.StatusLabel,
    lines = s.Invoice.Lines.OrderBy(x => x.Id).Select(x => new
    {
        x.Id, x.SalesOrderLineId, x.ProductId,
        productCode = x.Product?.Code, productName = x.Product?.Name,
        baseUnit = x.Product?.Unit,
        x.Quantity, x.UnitPrice, x.DiscountPercent, x.TaxRatePercent,
        x.LineSubtotal, x.LineDiscountAmount, x.OrderDiscountAllocated,
        x.LineTaxAmount, x.LineTotal
    })
};

static object ReturnBody(SalesReturn r) => new
{
    r.Id, r.ReturnNumber, r.CustomerId,
    customerCode = r.Customer?.Code, customerName = r.Customer?.Name,
    r.SalesOrderId, orderNumber = r.SalesOrder?.OrderNumber,
    r.SalesInvoiceId, invoiceNumber = r.SalesInvoice?.InvoiceNumber,
    r.QuarantineWarehouseId,
    quarantineWarehouseName = r.QuarantineWarehouse?.Name,
    r.Status, statusLabel = SalesReturnStatuses.Label(r.Status),
    r.Reason, r.Notes, r.CreatedAt,
    r.CreditNoteNumber, r.CreditAmount,
    r.InspectedAt, r.InspectedBy, r.InspectedByUserId, r.CreatedByUserId,
    r.InspectionNotes,
    lines = r.Lines.OrderBy(x => x.Id).Select(x => new
    {
        x.Id, x.SalesOrderLineId, x.ProductId,
        productCode = x.Product?.Code, productName = x.Product?.Name,
        baseUnit = x.Product?.Unit,
        x.StockBatchId, batchCode = x.StockBatch?.BatchCode,
        expiryDate = x.StockBatch?.ExpiryDate,
        x.Quantity, x.AcceptedQuantity, x.UnitPrice, x.CreditAmount
    })
};

static object PaymentBody(CustomerPayment p) => new
{
    p.Id, p.PaymentNumber, p.CustomerId,
    customerCode = p.Customer?.Code, customerName = p.Customer?.Name,
    p.Amount, p.Method, methodLabel = PaymentMethods.Label(p.Method),
    p.PaymentDate, p.Reference, p.Notes, p.CreatedAt,
    p.TreasuryAccountId, treasuryAccountName = p.TreasuryAccount?.Name,
    treasuryAccountCode = p.TreasuryAccount?.Code,
    p.IsReversed, p.ReversedAt, p.ReversalReason,
    allocatedAmount = p.Allocations.Sum(a => a.Amount),
    unallocatedAmount = p.IsReversed
        ? 0m : p.Amount - p.Allocations.Sum(a => a.Amount),
    allocations = p.Allocations.OrderBy(a => a.Id).Select(a => new
    {
        a.Id, a.SalesInvoiceId,
        invoiceNumber = a.SalesInvoice?.InvoiceNumber, a.Amount
    })
};

static IResult FulfillmentError(FulfillmentResult result)
{
    var body = new
    {
        error = result.Error,
        order = result.Order is null ? null : OrderBody(result.Order)
    };
    return result.Status switch
    {
        FulfillmentStatus.NotFound => Results.NotFound(body),
        FulfillmentStatus.Conflict => Results.Conflict(body),
        FulfillmentStatus.Forbidden => Results.Json(body,
            statusCode: StatusCodes.Status403Forbidden),
        _ => Results.BadRequest(body)
    };
}

static bool IsFulfillmentError(FulfillmentResult result) =>
    result.Status is FulfillmentStatus.BadRequest
        or FulfillmentStatus.NotFound or FulfillmentStatus.Conflict
        or FulfillmentStatus.Forbidden;

app.MapPost("/api/v1/orders/{id:int}/load", async (
    int id, LoadOrderInput? input, HttpRequest request, HasebDbContext db) =>
{
    input ??= new LoadOrderInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.LoadOrderAsync(db, id,
        new LoadOrderRequest(
            input.Lines?.Select(l => new FulfillmentLineRequest(
                l.OrderLineId, l.Quantity)).ToList(),
            input.Notes, key));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    return Results.Ok(new
    {
        order = OrderBody(result.Order!),
        loading = LoadingBody(result.Loading!)
    });
}).RequirePermission("orders.load");

app.MapPost("/api/v1/orders/{id:int}/deliver", async (
    int id, DeliverOrderInput? input, HttpRequest request, HasebDbContext db) =>
{
    input ??= new DeliverOrderInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.DeliverOrderAsync(db, id,
        new DeliverOrderRequest(
            input.Lines?.Select(l => new FulfillmentLineRequest(
                l.OrderLineId, l.Quantity)).ToList(),
            input.ReceiverName, input.Notes, key));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    var summary = await FulfillmentService.SummarizeInvoiceAsync(
        db, result.Invoice!);
    return Results.Ok(new
    {
        order = OrderBody(result.Order!),
        delivery = DeliveryBody(result.Delivery!),
        invoice = InvoiceBody(summary)
    });
}).RequirePermission("orders.deliver");

app.MapPost("/api/v1/orders/{id:int}/complete", async (
    int id, CompleteOrderInput? input, HttpRequest request, HasebDbContext db) =>
{
    input ??= new CompleteOrderInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.CompleteOrderAsync(db, id,
        new CompleteOrderRequest(input.Reason, key));
    return IsFulfillmentError(result)
        ? FulfillmentError(result)
        : Results.Ok(OrderBody(result.Order!));
}).RequirePermission("orders.complete");

app.MapPost("/api/v1/orders/{id:int}/returns", async (
    int id, CreateReturnInput? input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    input ??= new CreateReturnInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.CreateReturnAsync(db, id,
        new CreateReturnRequest(
            input.Lines?.Select(l => new FulfillmentLineRequest(
                l.OrderLineId, l.Quantity)).ToList(),
            input.InvoiceId, input.Reason, input.Notes, key),
        actor: Actor(context));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    return Results.Ok(new
    {
        order = OrderBody(result.Order!),
        salesReturn = ReturnBody(result.Return!)
    });
}).RequirePermission("orders.returns.create");

app.MapGet("/api/v1/orders/{id:int}/timeline", async (int id, HasebDbContext db) =>
{
    await OrderService.SyncExpiredOrderReservationsAsync(db);
    var order = await OrderService.LoadOrderAsync(db, id);
    if (order is null)
        return Results.NotFound(new { error = "سفارش پیدا نشد." });
    var events = await FulfillmentService.TimelineAsync(db, order);
    return Results.Ok(new { orderId = id, orderNumber = order.OrderNumber, events });
}).RequirePermission("orders.view");

app.MapGet("/api/v1/orders/{id:int}/documents", async (int id, HasebDbContext db) =>
{
    var order = await OrderService.LoadOrderAsync(db, id);
    if (order is null)
        return Results.NotFound(new { error = "سفارش پیدا نشد." });
    var loadings = await db.SalesLoadings.AsNoTracking()
        .Include(l => l.SalesOrder).Include(l => l.FromWarehouse)
        .Include(l => l.TransitWarehouse)
        .Include(l => l.Lines).ThenInclude(x => x.Product)
        .Include(l => l.Lines).ThenInclude(x => x.StockBatch)
        .Where(l => l.SalesOrderId == id).OrderBy(l => l.Id).ToListAsync();
    var deliveries = await db.SalesDeliveries.AsNoTracking()
        .Include(d => d.SalesOrder).Include(d => d.Customer).Include(d => d.Invoice)
        .Include(d => d.Lines).ThenInclude(x => x.Product)
        .Include(d => d.Lines).ThenInclude(x => x.StockBatch)
        .Where(d => d.SalesOrderId == id).OrderBy(d => d.Id).ToListAsync();
    var invoices = await db.SalesInvoices.AsNoTracking()
        .Include(i => i.Customer).Include(i => i.SalesOrder)
        .Include(i => i.SalesDelivery)
        .Include(i => i.Lines).ThenInclude(x => x.Product)
        .Where(i => i.SalesOrderId == id).OrderBy(i => i.Id).ToListAsync();
    var summaries = await FulfillmentService.SummarizeInvoicesAsync(db, invoices);
    var returns = await db.SalesReturns.AsNoTracking()
        .Include(r => r.Customer).Include(r => r.SalesOrder)
        .Include(r => r.SalesInvoice).Include(r => r.QuarantineWarehouse)
        .Include(r => r.Lines).ThenInclude(x => x.Product)
        .Include(r => r.Lines).ThenInclude(x => x.StockBatch)
        .Where(r => r.SalesOrderId == id).OrderBy(r => r.Id).ToListAsync();
    return Results.Ok(new
    {
        order = OrderBody(order),
        loadings = loadings.Select(LoadingBody),
        deliveries = deliveries.Select(DeliveryBody),
        invoices = summaries.Select(InvoiceBody),
        returns = returns.Select(ReturnBody)
    });
}).RequirePermission("orders.view");

app.MapGet("/api/v1/invoices", async (
    int? customerId, int? orderId, string? status, string? search,
    bool? overdueOnly, int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.SalesInvoices.AsNoTracking()
        .Include(i => i.Customer).Include(i => i.SalesOrder)
        .Include(i => i.SalesDelivery)
        .Include(i => i.Lines).ThenInclude(x => x.Product)
        .AsQueryable();
    if (customerId is not null)
        query = query.Where(i => i.CustomerId == customerId);
    if (orderId is not null)
        query = query.Where(i => i.SalesOrderId == orderId);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(i => i.InvoiceNumber.Contains(term)
            || i.Customer!.Code.Contains(term) || i.Customer.Name.Contains(term)
            || i.SalesOrder!.OrderNumber.Contains(term));
    }
    var invoices = await query.OrderByDescending(i => i.Id).ToListAsync();
    var summaries = await FulfillmentService.SummarizeInvoicesAsync(db, invoices);
    if (overdueOnly == true)
        summaries = summaries
            .Where(s => s.Status == InvoiceStatuses.Overdue).ToList();
    if (!string.IsNullOrWhiteSpace(status))
        summaries = summaries
            .Where(s => s.Status == status.Trim()).ToList();
    var total = summaries.Count;
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    return Results.Ok(new
    {
        items = summaries.Skip((safePage - 1) * safePageSize)
            .Take(safePageSize).Select(InvoiceBody),
        total, page = safePage, pageSize = safePageSize,
        overdueTotal = summaries
            .Where(s => s.Status == InvoiceStatuses.Overdue)
            .Sum(s => s.AmountRemaining),
        overdueCount = summaries.Count(s => s.Status == InvoiceStatuses.Overdue),
        openTotal = summaries.Sum(s => s.AmountRemaining)
    });
}).RequirePermission("invoices.view");

app.MapGet("/api/v1/invoices/{id:int}", async (int id, HasebDbContext db) =>
{
    var invoice = await FulfillmentService.LoadInvoiceAsync(db, id);
    if (invoice is null)
        return Results.NotFound(new { error = "فاکتور پیدا نشد." });
    var summary = await FulfillmentService.SummarizeInvoiceAsync(db, invoice);
    var allocations = await db.PaymentAllocations.AsNoTracking()
        .Include(a => a.CustomerPayment)
        .Where(a => a.SalesInvoiceId == id).OrderBy(a => a.Id).ToListAsync();
    var creditApplications = await db.CustomerCreditApplications.AsNoTracking()
        .Where(a => a.SalesInvoiceId == id).OrderBy(a => a.Id).ToListAsync();
    return Results.Ok(new
    {
        invoice = InvoiceBody(summary),
        paymentAllocations = allocations.Select(a => new
        {
            a.Id, a.CustomerPaymentId,
            paymentNumber = a.CustomerPayment?.PaymentNumber,
            a.Amount, isReversed = a.CustomerPayment?.IsReversed ?? false,
            paymentDate = a.CustomerPayment?.PaymentDate
        }),
        creditApplications = creditApplications.Select(a => new
        {
            a.Id, a.SourceType, a.SourceId, a.Amount, a.CreatedAt
        })
    });
}).RequirePermission("invoices.view");

app.MapGet("/api/v1/returns", async (
    int? customerId, int? orderId, string? status,
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.SalesReturns.AsNoTracking()
        .Include(r => r.Customer).Include(r => r.SalesOrder)
        .Include(r => r.SalesInvoice).Include(r => r.QuarantineWarehouse)
        .Include(r => r.Lines).ThenInclude(x => x.Product)
        .Include(r => r.Lines).ThenInclude(x => x.StockBatch)
        .AsQueryable();
    if (customerId is not null)
        query = query.Where(r => r.CustomerId == customerId);
    if (orderId is not null)
        query = query.Where(r => r.SalesOrderId == orderId);
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(r => r.Status == status.Trim());
    var returnTotal = await query.CountAsync();
    var (retPage, retPageSize) = Pagination.Normalize(page, pageSize);
    var returns = Pagination.Requested(page, pageSize)
        ? await query.OrderByDescending(r => r.Id)
            .Skip((retPage - 1) * retPageSize).Take(retPageSize).ToListAsync()
        : await query.OrderByDescending(r => r.Id).ToListAsync();
    return Results.Ok(new
    {
        items = returns.Select(ReturnBody), total = returnTotal,
        page = retPage, pageSize = retPageSize
    });
}).RequirePermission("returns.view");

app.MapGet("/api/v1/returns/{id:int}", async (int id, HasebDbContext db) =>
{
    var salesReturn = await FulfillmentService.LoadReturnAsync(db, id);
    return salesReturn is null
        ? Results.NotFound(new { error = "سند مرجوعی پیدا نشد." })
        : Results.Ok(ReturnBody(salesReturn));
}).RequirePermission("returns.view");

app.MapPost("/api/v1/returns/{id:int}/approve", async (
    int id, ApproveReturnInput? input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    input ??= new ApproveReturnInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    // نام آزاد InspectedBy نادیده گرفته می‌شود؛ بازرس از توکن است.
    var result = await FulfillmentService.ApproveReturnAsync(db, id,
        new ApproveReturnRequest(
            input.Lines?.Select(l => new ApproveReturnLineRequest(
                l.ReturnLineId, l.AcceptedQuantity)).ToList(),
            input.InspectedBy, input.Notes, key),
        actor: Actor(context));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    return Results.Ok(new
    {
        order = OrderBody(result.Order!),
        salesReturn = ReturnBody(result.Return!)
    });
}).RequirePermission("returns.approve");

app.MapGet("/api/v1/payments", async (
    int? customerId, bool? includeReversed,
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.CustomerPayments.AsNoTracking()
        .Include(p => p.Customer)
        .Include(p => p.TreasuryAccount)
        .Include(p => p.Allocations).ThenInclude(a => a.SalesInvoice)
        .AsQueryable();
    if (customerId is not null)
        query = query.Where(p => p.CustomerId == customerId);
    if (includeReversed != true)
        query = query.Where(p => !p.IsReversed);
    var paymentTotal = await query.CountAsync();
    var (payPage, payPageSize) = Pagination.Normalize(page, pageSize);
    var payments = Pagination.Requested(page, pageSize)
        ? await query.OrderByDescending(p => p.Id)
            .Skip((payPage - 1) * payPageSize).Take(payPageSize).ToListAsync()
        : await query.OrderByDescending(p => p.Id).ToListAsync();
    return Results.Ok(new
    {
        items = payments.Select(PaymentBody), total = paymentTotal,
        page = payPage, pageSize = payPageSize
    });
}).RequirePermission("payments.view");

app.MapGet("/api/v1/payments/{id:int}", async (int id, HasebDbContext db) =>
{
    var payment = await FulfillmentService.LoadPaymentAsync(db, id);
    return payment is null
        ? Results.NotFound(new { error = "سند دریافت پیدا نشد." })
        : Results.Ok(PaymentBody(payment));
}).RequirePermission("payments.view");

app.MapPost("/api/v1/payments", async (
    CreatePaymentInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.CreatePaymentAsync(db,
        new CreatePaymentRequest(input.CustomerId, input.Amount, input.Method,
            input.PaymentDate, input.Reference, input.Notes,
            input.Allocations?.Select(a => new PaymentAllocationRequest(
                a.InvoiceId, a.Amount)).ToList(), key,
            input.TreasuryAccountId,
            input.Cheque is null ? null : new ChequeDetails(
                input.Cheque.ChequeNumber, input.Cheque.BankName,
                input.Cheque.DueDate)),
        actor: Actor(context));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    return result.Status == FulfillmentStatus.Replayed
        ? Results.Ok(PaymentBody(result.Payment!))
        : Results.Created($"/api/v1/payments/{result.Payment!.Id}",
            PaymentBody(result.Payment));
}).RequirePermission("payments.create");

app.MapPost("/api/v1/payments/{id:int}/reverse", async (
    int id, ReversePaymentInput? input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    input ??= new ReversePaymentInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FulfillmentService.ReversePaymentAsync(db, id,
        new ReversePaymentRequest(input.Reason, key),
        actor: Actor(context));
    return IsFulfillmentError(result)
        ? FulfillmentError(result)
        : Results.Ok(PaymentBody(result.Payment!));
}).RequirePermission("payments.reverse");

app.MapPost("/api/v1/customers/{id:int}/apply-credit", async (
    int id, ApplyCreditInput input, HasebDbContext db, HttpContext context) =>
{
    var result = await FulfillmentService.ApplyCreditAsync(db, id,
        new ApplyCreditRequest(input.InvoiceId, input.Amount,
            input.IdempotencyKey),
        actor: Actor(context));
    if (IsFulfillmentError(result))
        return FulfillmentError(result);
    var summary = await FulfillmentService.SummarizeInvoiceAsync(
        db, result.Invoice!);
    return Results.Ok(InvoiceBody(summary));
}).RequirePermission("customers.credit.apply");

app.MapGet("/api/v1/customers/{id:int}/statement", async (
    int id, HasebDbContext db) =>
{
    var balance = await CustomerService.GetBalanceAsync(db, id);
    if (balance is null)
        return Results.NotFound(new { error = "مشتری پیدا نشد." });
    var entries = await FulfillmentService.StatementAsync(db, id);
    var invoices = await db.SalesInvoices.AsNoTracking()
        .Include(i => i.Customer).Include(i => i.SalesOrder)
        .Include(i => i.SalesDelivery)
        .Include(i => i.Lines).ThenInclude(x => x.Product)
        .Where(i => i.CustomerId == id).OrderBy(i => i.Id).ToListAsync();
    var summaries = await FulfillmentService.SummarizeInvoicesAsync(db, invoices);
    var payments = await db.CustomerPayments.AsNoTracking()
        .Include(p => p.Customer)
        .Include(p => p.TreasuryAccount)
        .Include(p => p.Allocations).ThenInclude(a => a.SalesInvoice)
        .Where(p => p.CustomerId == id).OrderBy(p => p.Id).ToListAsync();
    var returns = await db.SalesReturns.AsNoTracking()
        .Include(r => r.Customer).Include(r => r.SalesOrder)
        .Include(r => r.SalesInvoice).Include(r => r.QuarantineWarehouse)
        .Include(r => r.Lines).ThenInclude(x => x.Product)
        .Include(r => r.Lines).ThenInclude(x => x.StockBatch)
        .Where(r => r.CustomerId == id).OrderBy(r => r.Id).ToListAsync();
    return Results.Ok(new
    {
        balance,
        entries,
        invoices = summaries.Select(InvoiceBody),
        payments = payments.Select(PaymentBody),
        returns = returns.Select(ReturnBody)
    });
}).RequirePermission("customers.balance.view");

app.MapGet("/api/v1/reports/overdue-invoices", async (HasebDbContext db) =>
{
    var invoices = await db.SalesInvoices.AsNoTracking()
        .Include(i => i.Customer).Include(i => i.SalesOrder)
        .Include(i => i.SalesDelivery)
        .Include(i => i.Lines).ThenInclude(x => x.Product)
        .Where(i => i.DueDate < DateTime.UtcNow)
        .OrderBy(i => i.DueDate).ToListAsync();
    var summaries = await FulfillmentService.SummarizeInvoicesAsync(db, invoices);
    var overdue = summaries
        .Where(s => s.Status == InvoiceStatuses.Overdue).ToList();
    return Results.Ok(new
    {
        items = overdue.Select(InvoiceBody),
        total = overdue.Count,
        overdueTotal = overdue.Sum(s => s.AmountRemaining)
    });
}).RequirePermission("reports.overdue.view");



// تأمین‌کننده و سفارش خرید (فاز A خرید و تأمین‌کنندگان؛ سند طراحی
// purchasing-suppliers-fa). سفارش خرید به‌تنهایی موجودی را تغییر نمی‌دهد؛
// رسید خرید فاز B تنها راه ورود موجودی است.
static object SupplierBody(Supplier s, int purchaseOrderCount) => new
{
    s.Id, s.BranchId, s.Code, s.Name, s.ContactName, s.Phone, s.Email,
    s.City, s.Address, s.TaxId, s.EconomicCode, s.PaymentTermsDays,
    s.Notes, s.IsActive, s.CreatedAt, s.UpdatedAt, purchaseOrderCount
};

static async Task<object> SupplierBodyAsync(HasebDbContext db, Supplier supplier) =>
    SupplierBody(supplier,
        await db.PurchaseOrders.CountAsync(o => o.SupplierId == supplier.Id));

static IResult PurchasingError(PurchasingStatus status, string? error) => status switch
{
    PurchasingStatus.NotFound => Results.NotFound(new { error }),
    PurchasingStatus.Conflict => Results.Conflict(new { error }),
    // استثناهای خرید (بیش‌دریافت، رسید بدون سفارش، مقدار فاکتور بیشتر از
    // دریافتی) بدون دسترسی ویژه ۴۰۳ فارسی می‌گیرند.
    PurchasingStatus.Forbidden => Results.Json(
        new { error, code = "forbidden" }, statusCode: 403),
    _ => Results.BadRequest(new { error })
};

static SupplierRequest ToSupplierRequest(SupplierInput input, string? idempotencyKey) => new(
    input.Code, input.Name, input.ContactName, input.Phone, input.Email,
    input.City, input.Address, input.TaxId, input.EconomicCode,
    input.PaymentTermsDays, input.Notes, input.IsActive, idempotencyKey);

app.MapGet("/api/v1/suppliers", async (
    string? search, bool? isActive, int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.Suppliers.AsNoTracking().AsQueryable();
    if (isActive is not null)
        query = query.Where(s => s.IsActive == isActive);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(s => s.Code.Contains(term) || s.Name.Contains(term)
            || (s.Phone != null && s.Phone.Contains(term))
            || (s.City != null && s.City.Contains(term)));
    }
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var suppliers = await query.OrderBy(s => s.Code).ThenBy(s => s.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    var counts = await db.PurchaseOrders.AsNoTracking()
        .GroupBy(o => o.SupplierId)
        .Select(g => new { SupplierId = g.Key, Count = g.Count() })
        .ToDictionaryAsync(g => g.SupplierId, g => g.Count);
    return Results.Ok(new
    {
        items = suppliers.Select(s =>
            SupplierBody(s, counts.GetValueOrDefault(s.Id))),
        total, page = safePage, pageSize = safePageSize,
        defaultPaymentTermsDays = purchasingSettings.DefaultPaymentTermsDays
    });
}).RequirePermission("suppliers.view");

app.MapGet("/api/v1/suppliers/{id:int}", async (int id, HasebDbContext db) =>
{
    var supplier = await db.Suppliers.AsNoTracking()
        .SingleOrDefaultAsync(s => s.Id == id);
    return supplier is null
        ? Results.NotFound(new { error = "تأمین‌کننده پیدا نشد." })
        : Results.Ok(await SupplierBodyAsync(db, supplier));
}).RequirePermission("suppliers.view");

app.MapPost("/api/v1/suppliers", async (
    SupplierInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchasingService.CreateSupplierAsync(
        db, ToSupplierRequest(input, idempotencyKey),
        purchasingSettings.DefaultPaymentTermsDays);
    if (result.Supplier is null)
        return PurchasingError(result.Status, result.Error);
    var body = await SupplierBodyAsync(db, result.Supplier);
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/suppliers/{result.Supplier.Id}", body);
}).RequirePermission("suppliers.create");

app.MapPut("/api/v1/suppliers/{id:int}", async (
    int id, SupplierInput input, HasebDbContext db, HttpContext context) =>
{
    var beforeTerms = await db.Suppliers.AsNoTracking()
        .Where(s => s.Id == id)
        .Select(s => (int?)s.PaymentTermsDays)
        .SingleOrDefaultAsync();
    var result = await PurchasingService.UpdateSupplierAsync(
        db, id, ToSupplierRequest(input, null),
        purchasingSettings.DefaultPaymentTermsDays);
    if (result.Supplier is not null && beforeTerms is not null
        && beforeTerms != result.Supplier.PaymentTermsDays)
        await AuditService.AppendAsync(db, Actor(context),
            "suppliers.terms.update", "Supplier", id.ToString(),
            beforeJson: AuditService.Json(new { paymentTermsDays = beforeTerms }),
            afterJson: AuditService.Json(new
            {
                paymentTermsDays = result.Supplier.PaymentTermsDays
            }));
    return result.Supplier is null
        ? PurchasingError(result.Status, result.Error)
        : Results.Ok(await SupplierBodyAsync(db, result.Supplier));
}).RequirePermission("suppliers.update");

app.MapPost("/api/v1/suppliers/{id:int}/activate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await PurchasingService.SetSupplierActiveAsync(db, id, isActive: true);
    if (result.Supplier is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "suppliers.activate", "Supplier", id.ToString());
    return result.Supplier is null
        ? PurchasingError(result.Status, result.Error)
        : Results.Ok(await SupplierBodyAsync(db, result.Supplier));
}).RequirePermission("suppliers.activate");

app.MapPost("/api/v1/suppliers/{id:int}/deactivate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await PurchasingService.SetSupplierActiveAsync(db, id, isActive: false);
    if (result.Supplier is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "suppliers.deactivate", "Supplier", id.ToString());
    return result.Supplier is null
        ? PurchasingError(result.Status, result.Error)
        : Results.Ok(await SupplierBodyAsync(db, result.Supplier));
}).RequirePermission("suppliers.activate");

app.MapDelete("/api/v1/suppliers/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await PurchasingService.DeleteSupplierAsync(db, id);
    if (result.Status == PurchasingStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "suppliers.delete", "Supplier", id.ToString());
    return result.Status == PurchasingStatus.Ok
        ? Results.NoContent()
        : PurchasingError(result.Status, result.Error);
}).RequirePermission("suppliers.delete");

static object PurchaseOrderBody(PurchaseOrder o) => new
{
    o.Id, o.OrderNumber, o.SupplierId,
    supplierCode = o.Supplier?.Code, supplierName = o.Supplier?.Name,
    o.WarehouseId, warehouseName = o.Warehouse?.Name,
    o.Status, statusLabel = PurchaseOrderStatuses.Label(o.Status),
    allowedTransitions = PurchaseOrderStatuses.AllowedTransitions(o.Status),
    o.ExpectedDeliveryDate, o.Notes,
    o.OrderDiscountPercent, o.OrderDiscountAmount, o.TaxRatePercent,
    o.PaymentTermsDays,
    o.Subtotal, o.LineDiscountTotal, o.OrderDiscountTotal,
    discountTotal = o.LineDiscountTotal + o.OrderDiscountTotal,
    o.TaxTotal, o.GrandTotal,
    o.CreatedByUserId, o.ConfirmedByUserId,
    o.CancelledByUserId, o.CompletedByUserId,
    o.CreatedAt, o.UpdatedAt, o.ConfirmedAt, o.CancelledAt, o.CancelReason,
    o.CompletedAt, o.CompletionReason,
    lines = o.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id).Select(l => new
    {
        l.Id, l.ProductId,
        productCode = l.Product?.Code, productName = l.Product?.Name,
        baseUnit = l.Product?.Unit,
        trackBatch = l.Product?.TrackBatch, trackExpiry = l.Product?.TrackExpiry,
        l.Quantity, l.Unit, l.ConversionFactorToBase, l.BaseQuantity,
        l.UnitCost, l.BaseUnitCost,
        l.DiscountPercent, l.TaxRatePercent,
        l.LineSubtotal, l.LineDiscountAmount, l.OrderDiscountAllocated,
        l.LineTaxAmount, l.LineTotal,
        l.ReceivedQuantity, l.RemainingCancelledQuantity,
        remainingQuantity = l.BaseQuantity - l.ReceivedQuantity
            - l.RemainingCancelledQuantity
    })
};

static PurchaseOrderRequest ToPurchaseOrderRequest(
    PurchaseOrderInput input, string? idempotencyKey) => new(
    input.SupplierId, input.WarehouseId,
    input.Lines?.Select(l => new PurchaseOrderLineRequest(
        l.ProductId, l.Quantity, l.Unit, l.UnitCost, l.DiscountPercent)).ToList(),
    input.ExpectedDeliveryDate,
    input.OrderDiscountPercent, input.OrderDiscountAmount, input.Notes,
    idempotencyKey);

app.MapGet("/api/v1/purchase-orders", async (
    string? status, int? supplierId, int? warehouseId, string? search,
    int? page, int? pageSize, HasebDbContext db) =>
{
    if (!string.IsNullOrWhiteSpace(status)
        && !PurchaseOrderStatuses.IsValid(status.Trim()))
        return Results.BadRequest(new { error = "وضعیت سفارش خرید معتبر نیست." });
    var query = db.PurchaseOrders.AsNoTracking()
        .Include(o => o.Supplier).Include(o => o.Warehouse)
        .Include(o => o.Lines).ThenInclude(l => l.Product)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(o => o.Status == status.Trim());
    if (supplierId is not null)
        query = query.Where(o => o.SupplierId == supplierId);
    if (warehouseId is not null)
        query = query.Where(o => o.WarehouseId == warehouseId);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(o => o.OrderNumber.Contains(term)
            || o.Supplier!.Code.Contains(term) || o.Supplier.Name.Contains(term));
    }
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var orders = await query.OrderByDescending(o => o.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    return Results.Ok(new
    {
        items = orders.Select(PurchaseOrderBody), total,
        page = safePage, pageSize = safePageSize,
        taxRatePercent = purchasingSettings.TaxRatePercent
    });
}).RequirePermission("purchase-orders.view");

app.MapGet("/api/v1/purchase-orders/{id:int}", async (int id, HasebDbContext db) =>
{
    var order = await PurchasingService.LoadOrderAsync(db, id);
    return order is null
        ? Results.NotFound(new { error = "سفارش خرید پیدا نشد." })
        : Results.Ok(PurchaseOrderBody(order));
}).RequirePermission("purchase-orders.view");

app.MapPost("/api/v1/purchase-orders", async (
    PurchaseOrderInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchasingService.CreateDraftAsync(
        db, ToPurchaseOrderRequest(input, idempotencyKey), purchasingSettings,
        actor: Actor(context));
    if (result.Order is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(PurchaseOrderBody(result.Order))
        : Results.Created($"/api/v1/purchase-orders/{result.Order.Id}",
            PurchaseOrderBody(result.Order));
}).RequirePermission("purchase-orders.create");

app.MapPut("/api/v1/purchase-orders/{id:int}", async (
    int id, PurchaseOrderInput input, HasebDbContext db, HttpContext context) =>
{
    var beforeTotal = await db.PurchaseOrders.AsNoTracking()
        .Where(o => o.Id == id)
        .Select(o => (decimal?)o.GrandTotal)
        .SingleOrDefaultAsync();
    var result = await PurchasingService.UpdateDraftAsync(
        db, id, ToPurchaseOrderRequest(input, null), purchasingSettings);
    if (result.Order is not null && beforeTotal is not null
        && beforeTotal != result.Order.GrandTotal)
        await AuditService.AppendAsync(db, Actor(context),
            "purchase-orders.price.update", "PurchaseOrder", id.ToString(),
            beforeJson: AuditService.Json(new { grandTotal = beforeTotal }),
            afterJson: AuditService.Json(new
            {
                orderNumber = result.Order.OrderNumber,
                grandTotal = result.Order.GrandTotal
            }));
    // نتیجه‌ی تعارض هم بدنه‌ی سفارش را دارد؛ وضعیت باید جداگانه بررسی شود
    // تا ویرایش سفارش تأییدشده ۴۰۹ بگیرد، نه ۲۰۰.
    return result.Order is null || result.Status != PurchasingStatus.Ok
        ? PurchasingError(result.Status, result.Error)
        : Results.Ok(PurchaseOrderBody(result.Order));
}).RequirePermission("purchase-orders.update");

app.MapPost("/api/v1/purchase-orders/{id:int}/confirm", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchasingService.ConfirmAsync(db, id,
        new PurchaseOrderActionRequest(input.Reason, idempotencyKey),
        actor: Actor(context));
    return result.Order is not null
        && result.Status is PurchasingStatus.Ok or PurchasingStatus.Replayed
        ? Results.Ok(PurchaseOrderBody(result.Order))
        : PurchasingError(result.Status, result.Error);
}).RequirePermission("purchase-orders.confirm");

app.MapPost("/api/v1/purchase-orders/{id:int}/cancel", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchasingService.CancelAsync(db, id,
        new PurchaseOrderActionRequest(input.Reason, idempotencyKey),
        actor: Actor(context));
    return result.Order is not null
        && result.Status is PurchasingStatus.Ok or PurchasingStatus.Replayed
        ? Results.Ok(PurchaseOrderBody(result.Order))
        : PurchasingError(result.Status, result.Error);
}).RequirePermission("purchase-orders.cancel");

app.MapPost("/api/v1/purchase-orders/{id:int}/complete", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchasingService.CompleteAsync(db, id,
        new PurchaseOrderActionRequest(input.Reason, idempotencyKey),
        actor: Actor(context));
    return result.Order is not null
        && result.Status is PurchasingStatus.Ok or PurchasingStatus.Replayed
        ? Results.Ok(PurchaseOrderBody(result.Order))
        : PurchasingError(result.Status, result.Error);
}).RequirePermission("purchase-orders.complete");


// رسید خرید و فاکتور خرید (فاز B خرید؛ سند طراحی بخش‌های ۲٫۳، ۲٫۴ و ۴).
// رسید تنها راه ورود موجودی خرید است و فاکتور هنگام ثبت نهایی می‌شود؛
// اصلاح فاکتور فقط با سند برگشتی است.
static async Task<object> PurchaseReceiptBodyAsync(
    HasebDbContext db, PurchaseReceipt r)
{
    var lineIds = r.Lines.Select(l => l.Id).ToList();
    var returned = await PurchaseReturnService.ReturnedByReceiptLineAsync(
        db, lineIds, default);
    var invoiced = await db.PurchaseInvoiceLines.AsNoTracking()
        .Where(l => l.PurchaseReceiptLineId != null
            && lineIds.Contains(l.PurchaseReceiptLineId.Value)
            && l.PurchaseInvoice!.DocumentType
                == PurchaseInvoiceDocumentTypes.Invoice
            && l.PurchaseInvoice.Status == PurchaseInvoiceStatuses.Finalized)
        .GroupBy(l => l.PurchaseReceiptLineId!.Value)
        .Select(g => new { Id = g.Key, Quantity = g.Sum(l => l.BaseQuantity) })
        .ToDictionaryAsync(g => g.Id, g => g.Quantity);
    return new
    {
        r.Id, r.ReceiptNumber, r.PurchaseOrderId,
        orderNumber = r.PurchaseOrder?.OrderNumber,
        r.SupplierId, supplierCode = r.Supplier?.Code,
        supplierName = r.Supplier?.Name,
        r.WarehouseId, warehouseName = r.Warehouse?.Name,
        r.ReceiptDate, r.Notes, r.IsOverReceipt, r.OverReceiptReason,
        r.WithoutOrderReason, r.CreatedByUserId, r.CreatedAt,
        acceptedBaseQuantity = r.Lines.Sum(l => l.BaseQuantity),
        rejectedBaseQuantity = r.Lines.Sum(l => l.RejectedBaseQuantity),
        lines = r.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id)
            .Select(l => new
            {
                l.Id, l.PurchaseOrderLineId, l.ProductId,
                productCode = l.Product?.Code, productName = l.Product?.Name,
                baseUnit = l.Product?.Unit,
                trackBatch = l.Product?.TrackBatch,
                trackExpiry = l.Product?.TrackExpiry,
                l.Quantity, l.Unit, l.ConversionFactorToBase, l.BaseQuantity,
                l.RejectedQuantity, l.RejectedBaseQuantity,
                l.RejectedDisposition,
                rejectedDispositionLabel =
                    RejectedDispositions.Label(l.RejectedDisposition),
                l.RejectionReason, l.QuarantineWarehouseId,
                l.WarehouseId, warehouseName = l.Warehouse?.Name,
                warehouseType = l.Warehouse?.Type,
                l.StockBatchId, l.BatchCode, l.ProductionDate, l.ExpiryDate,
                l.UnitCost, l.BaseUnitCost, l.OrderedBaseUnitCost,
                l.CostVarianceAmount, l.StockMovementId,
                l.RejectedStockMovementId,
                invoicedBaseQuantity = invoiced.GetValueOrDefault(l.Id),
                remainingToInvoiceBaseQuantity =
                    l.BaseQuantity - invoiced.GetValueOrDefault(l.Id),
                returnedBaseQuantity = returned.GetValueOrDefault(
                    (l.Id, PurchaseReturnSourceKinds.Accepted)),
                remainingReturnableBaseQuantity = l.BaseQuantity
                    - returned.GetValueOrDefault(
                        (l.Id, PurchaseReturnSourceKinds.Accepted)),
                returnedRejectedBaseQuantity = returned.GetValueOrDefault(
                    (l.Id, PurchaseReturnSourceKinds.RejectedQuarantine)),
                remainingReturnableRejectedBaseQuantity =
                    l.RejectedBaseQuantity - returned.GetValueOrDefault(
                        (l.Id,
                            PurchaseReturnSourceKinds.RejectedQuarantine))
            })
    };
}

app.MapGet("/api/v1/purchase-receipts", async (
    int? purchaseOrderId, int? supplierId, int? page, int? pageSize,
    HasebDbContext db) =>
{
    var query = db.PurchaseReceipts.AsNoTracking()
        .Include(r => r.Supplier).Include(r => r.Warehouse)
        .Include(r => r.PurchaseOrder)
        .Include(r => r.Lines).ThenInclude(l => l.Product)
        .Include(r => r.Lines).ThenInclude(l => l.Warehouse)
        .AsQueryable();
    if (purchaseOrderId is not null)
        query = query.Where(r => r.PurchaseOrderId == purchaseOrderId);
    if (supplierId is not null)
        query = query.Where(r => r.SupplierId == supplierId);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var receipts = await query.OrderByDescending(r => r.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    var items = new List<object>();
    foreach (var receipt in receipts)
        items.Add(await PurchaseReceiptBodyAsync(db, receipt));
    return Results.Ok(new
    {
        items, total, page = safePage, pageSize = safePageSize
    });
}).RequirePermission("purchase-receipts.view");

app.MapGet("/api/v1/purchase-receipts/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var receipt = await PurchaseReceiptService.LoadReceiptAsync(db, id);
    return receipt is null
        ? Results.NotFound(new { error = "رسید خرید پیدا نشد." })
        : Results.Ok(await PurchaseReceiptBodyAsync(db, receipt));
}).RequirePermission("purchase-receipts.view");

app.MapPost("/api/v1/purchase-receipts", async (
    PurchaseReceiptInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseReceiptService.CreateAsync(db,
        new PurchaseReceiptRequest(
            input.PurchaseOrderId, input.SupplierId, input.WarehouseId,
            input.ReceiptDate,
            input.Lines?.Select(l => new PurchaseReceiptLineRequest(
                l.PurchaseOrderLineId, l.ProductId, l.Quantity, l.Unit,
                l.BatchCode, l.ProductionDate, l.ExpiryDate, l.UnitCost,
                l.WarehouseId, l.RejectedQuantity, l.RejectedDisposition,
                l.RejectionReason, l.QuarantineWarehouseId)).ToList(),
            input.Notes, input.OverReceiptReason, input.WithoutOrderReason,
            idempotencyKey),
        actor: Actor(context));
    if (result.Receipt is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    var body = new
    {
        receipt = await PurchaseReceiptBodyAsync(db, result.Receipt),
        order = result.Order is null ? null : PurchaseOrderBody(result.Order)
    };
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/purchase-receipts/{result.Receipt.Id}", body);
}).RequirePermission("purchase-receipts.create");

static object PurchaseInvoiceBody(
    PurchaseInvoice i, PurchaseInvoicePaymentSummary? summary = null) => new
{
    i.Id, i.InvoiceNumber, i.DocumentType,
    documentTypeLabel = PurchaseInvoiceDocumentTypes.Label(i.DocumentType),
    i.SupplierId, supplierCode = i.Supplier?.Code,
    supplierName = i.Supplier?.Name,
    i.PurchaseOrderId, orderNumber = i.PurchaseOrder?.OrderNumber,
    i.SupplierInvoiceNumber, i.IssueDate, i.DueDate, i.PaymentTermsDays,
    i.Status, statusLabel = PurchaseInvoiceStatuses.Label(i.Status),
    i.MatchStatus,
    matchStatusLabel = PurchaseInvoiceMatchStatuses.Label(i.MatchStatus),
    i.PriceTolerancePercent, i.MatchExceptionReason, i.Notes,
    i.Subtotal, i.DiscountTotal, i.TaxTotal, i.GrandTotal,
    i.ReversalOfInvoiceId, i.ReversalReason,
    i.CreatedByUserId, i.CreatedAt,
    amountPaid = summary?.AmountPaid ?? 0,
    amountRemaining = summary?.AmountRemaining ?? i.GrandTotal,
    paymentStatus = summary?.PaymentStatus
        ?? PurchaseInvoicePaymentStatuses.Unpaid,
    paymentStatusLabel = PurchaseInvoicePaymentStatuses.Label(
        summary?.PaymentStatus ?? PurchaseInvoicePaymentStatuses.Unpaid),
    isOverdue = summary?.IsOverdue ?? false,
    lines = i.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id).Select(l => new
    {
        l.Id, l.PurchaseReceiptLineId,
        receiptNumber = l.PurchaseReceiptLine?.PurchaseReceipt?.ReceiptNumber,
        l.PurchaseOrderLineId, l.ProductId,
        productCode = l.Product?.Code, productName = l.Product?.Name,
        baseUnit = l.Product?.Unit,
        l.Quantity, l.Unit, l.ConversionFactorToBase, l.BaseQuantity,
        l.UnitCost, l.BaseUnitCost, l.DiscountPercent, l.TaxRatePercent,
        l.LineSubtotal, l.LineDiscountAmount, l.LineTaxAmount, l.LineTotal,
        l.OrderedBaseQuantity, l.ReceivedBaseQuantity,
        l.InvoicedBaseQuantity, l.QuantityVariance,
        l.OrderedBaseUnitCost, l.UnitCostVariancePercent, l.HasVariance
    })
};

app.MapGet("/api/v1/purchase-invoices", async (
    int? supplierId, int? purchaseOrderId, string? status,
    string? matchStatus, string? search, int? page, int? pageSize,
    HasebDbContext db) =>
{
    var query = db.PurchaseInvoices.AsNoTracking()
        .Include(i => i.Supplier).Include(i => i.PurchaseOrder)
        .Include(i => i.Lines).ThenInclude(l => l.Product)
        .Include(i => i.Lines).ThenInclude(l => l.PurchaseReceiptLine)
            .ThenInclude(rl => rl!.PurchaseReceipt)
        .AsQueryable();
    if (supplierId is not null)
        query = query.Where(i => i.SupplierId == supplierId);
    if (purchaseOrderId is not null)
        query = query.Where(i => i.PurchaseOrderId == purchaseOrderId);
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(i => i.Status == status.Trim());
    if (!string.IsNullOrWhiteSpace(matchStatus))
        query = query.Where(i => i.MatchStatus == matchStatus.Trim());
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(i => i.InvoiceNumber.Contains(term)
            || i.SupplierInvoiceNumber.Contains(term)
            || i.Supplier!.Code.Contains(term) || i.Supplier.Name.Contains(term));
    }
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var invoices = await query.OrderByDescending(i => i.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    var summaries = await SupplierFinanceService.SummarizeInvoicesAsync(
        db, invoices);
    return Results.Ok(new
    {
        items = summaries.Select(x => PurchaseInvoiceBody(x.Invoice, x)),
        total,
        page = safePage, pageSize = safePageSize,
        priceTolerancePercent = purchasingSettings.InvoicePriceTolerancePercent
    });
}).RequirePermission("purchase-invoices.view");

app.MapGet("/api/v1/purchase-invoices/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var invoice = await PurchaseInvoiceService.LoadInvoiceAsync(db, id);
    if (invoice is null)
        return Results.NotFound(new { error = "فاکتور خرید پیدا نشد." });
    var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
        db, new[] { invoice }))[0];
    return Results.Ok(PurchaseInvoiceBody(invoice, summary));
}).RequirePermission("purchase-invoices.view");

app.MapPost("/api/v1/purchase-invoices", async (
    PurchaseInvoiceInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseInvoiceService.CreateAsync(db,
        new PurchaseInvoiceRequest(
            input.SupplierId, input.SupplierInvoiceNumber, input.IssueDate,
            input.Lines?.Select(l => new PurchaseInvoiceLineRequest(
                l.PurchaseReceiptLineId, l.Quantity, l.Unit, l.UnitCost,
                l.DiscountPercent, l.TaxRatePercent)).ToList(),
            input.Notes, input.MatchExceptionReason, idempotencyKey),
        purchasingSettings, actor: Actor(context));
    if (result.Invoice is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
        db, new[] { result.Invoice }))[0];
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(PurchaseInvoiceBody(result.Invoice, summary))
        : Results.Created($"/api/v1/purchase-invoices/{result.Invoice.Id}",
            PurchaseInvoiceBody(result.Invoice, summary));
}).RequirePermission("purchase-invoices.create");

app.MapPost("/api/v1/purchase-invoices/{id:int}/reverse", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseInvoiceService.ReverseAsync(
        db, id, input.Reason, idempotencyKey, actor: Actor(context));
    if (result.Invoice is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
        db, new[] { result.Invoice }))[0];
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(PurchaseInvoiceBody(result.Invoice, summary))
        : Results.Created($"/api/v1/purchase-invoices/{result.Invoice.Id}",
            PurchaseInvoiceBody(result.Invoice, summary));
}).RequirePermission("purchase-invoices.reverse");

// تطبیق سه‌جانبه‌ی زنده‌ی سفارش خرید: سفارش، رسید و فاکتور کنار هم.
app.MapGet("/api/v1/purchase-orders/{id:int}/three-way-match", async (
    int id, HasebDbContext db) =>
{
    var match = await PurchaseInvoiceService.ComputeOrderMatchAsync(
        db, id, purchasingSettings.InvoicePriceTolerancePercent);
    return match is null
        ? Results.NotFound(new { error = "سفارش خرید پیدا نشد." })
        : Results.Ok(new
        {
            match.PurchaseOrderId, match.OrderNumber, match.MatchStatus,
            matchStatusLabel =
                PurchaseInvoiceMatchStatuses.Label(match.MatchStatus),
            match.PriceTolerancePercent,
            lines = match.Lines.Select(l => new
            {
                l.PurchaseOrderLineId, l.ProductId, l.ProductCode,
                l.ProductName, l.BaseUnit, l.OrderedBaseQuantity,
                l.ReceivedBaseQuantity, l.InvoicedBaseQuantity,
                l.QuantityVariance, l.OrderedBaseUnitCost,
                l.LastInvoicedBaseUnitCost, l.UnitCostVariancePercent,
                l.HasQuantityVariance, l.HasPriceVariance, l.HasVariance
            })
        });
}).RequirePermission("purchase-invoices.view");

// مانده‌ی بدهی تأمین‌کننده محاسبه‌ای است؛ پرداخت و بستانکاری برگشت
// (فاز C) از آن کم می‌شود و پیش‌پرداخت مصرف‌نشده جدا دیده می‌شود.
static object PayableBody(SupplierPayableSummary payable) => new
{
    payable.SupplierId, payable.TotalInvoiced,
    payable.TotalCreditNotes, payable.PayableBalance,
    payable.OpenInvoiceCount, payable.OpenInvoiceAmount,
    payable.OverdueInvoiceCount, payable.OverdueAmount,
    payable.TotalPayments, payable.TotalReturnCredits,
    payable.PrepaymentBalance
};

app.MapGet("/api/v1/suppliers/{id:int}/payable", async (
    int id, HasebDbContext db) =>
{
    var payable = await PurchaseInvoiceService.ComputePayableAsync(db, id);
    return payable is null
        ? Results.NotFound(new { error = "تأمین‌کننده پیدا نشد." })
        : Results.Ok(PayableBody(payable));
}).RequirePermission("suppliers.balance.view");

// پرداخت به تأمین‌کننده، برگشت کالا، صورت‌حساب و پیشنهاد سفارش مجدد
// (فاز C خرید؛ سند طراحی بخش‌های ۲٫۵، ۲٫۶ و ۷). سند مالی حذف نمی‌شود؛
// پرداخت اشتباه برگشت می‌خورد و اثر مالی برگشت کالا فقط پس از تأیید
// روی مانده می‌نشیند.
static async Task<object> SupplierPaymentBodyAsync(
    HasebDbContext db, SupplierPayment p)
{
    var appliedFromPayment = p.IsReversed
        ? 0m
        : await db.SupplierCreditApplications.AsNoTracking()
            .Where(a => a.SourceType == SupplierCreditSourceTypes.Payment
                && a.SourceId == p.Id)
            .SumAsync(a => (decimal?)a.Amount) ?? 0m;
    var allocated = p.Allocations.Sum(a => a.Amount);
    return new
    {
        p.Id, p.PaymentNumber, p.SupplierId,
        supplierCode = p.Supplier?.Code, supplierName = p.Supplier?.Name,
        p.Amount, p.Method, methodLabel = PaymentMethods.Label(p.Method),
        p.PaymentDate, p.Reference, p.Notes, p.VarianceApprovalReason,
        p.TreasuryAccountId, treasuryAccountName = p.TreasuryAccount?.Name,
        treasuryAccountCode = p.TreasuryAccount?.Code,
        p.CreatedByUserId, p.CreatedAt,
        p.IsReversed, p.ReversedAt, p.ReversedByUserId, p.ReversalReason,
        allocatedAmount = allocated,
        appliedCreditAmount = appliedFromPayment,
        prepaymentAmount = p.IsReversed
            ? 0m : p.Amount - allocated - appliedFromPayment,
        allocations = p.Allocations.OrderBy(a => a.Id).Select(a => new
        {
            a.Id, a.PurchaseInvoiceId,
            invoiceNumber = a.PurchaseInvoice?.InvoiceNumber,
            supplierInvoiceNumber =
                a.PurchaseInvoice?.SupplierInvoiceNumber,
            a.Amount
        })
    };
}

app.MapGet("/api/v1/supplier-payments", async (
    int? supplierId, int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.SupplierPayments.AsNoTracking()
        .Include(p => p.Supplier)
        .Include(p => p.TreasuryAccount)
        .Include(p => p.Allocations).ThenInclude(a => a.PurchaseInvoice)
        .AsQueryable();
    if (supplierId is not null)
        query = query.Where(p => p.SupplierId == supplierId);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var payments = await query.OrderByDescending(p => p.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    var items = new List<object>();
    foreach (var payment in payments)
        items.Add(await SupplierPaymentBodyAsync(db, payment));
    return Results.Ok(new
    {
        items, total, page = safePage, pageSize = safePageSize
    });
}).RequirePermission("supplier-payments.view");

app.MapGet("/api/v1/supplier-payments/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var payment = await SupplierFinanceService.LoadPaymentAsync(db, id);
    return payment is null
        ? Results.NotFound(new { error = "سند پرداخت پیدا نشد." })
        : Results.Ok(await SupplierPaymentBodyAsync(db, payment));
}).RequirePermission("supplier-payments.view");

app.MapPost("/api/v1/supplier-payments", async (
    SupplierPaymentInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await SupplierFinanceService.CreatePaymentAsync(db,
        new SupplierPaymentRequest(
            input.SupplierId, input.Amount, input.Method, input.PaymentDate,
            input.Reference, input.Notes,
            input.Allocations?.Select(a =>
                new SupplierPaymentAllocationRequest(
                    a.PurchaseInvoiceId, a.Amount)).ToList(),
            input.VarianceApprovalReason, idempotencyKey,
            input.TreasuryAccountId,
            input.Cheque is null ? null : new ChequeDetails(
                input.Cheque.ChequeNumber, input.Cheque.BankName,
                input.Cheque.DueDate)),
        actor: Actor(context));
    if (result.Payment is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    var body = await SupplierPaymentBodyAsync(db, result.Payment);
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/supplier-payments/{result.Payment.Id}",
            body);
}).RequirePermission("supplier-payments.create");

app.MapPost("/api/v1/supplier-payments/{id:int}/reverse", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await SupplierFinanceService.ReversePaymentAsync(
        db, id, input.Reason, idempotencyKey, actor: Actor(context));
    if (result.Payment is null
        || result.Status is not (PurchasingStatus.Ok
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    return Results.Ok(await SupplierPaymentBodyAsync(db, result.Payment));
}).RequirePermission("supplier-payments.reverse");

// اعمال دستی پیش‌پرداخت/بستانکاری مصرف‌نشده روی یک فاکتور باز.
app.MapPost("/api/v1/suppliers/{id:int}/apply-credit", async (
    int id, ApplySupplierCreditInput input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await SupplierFinanceService.ApplyCreditAsync(
        db, id, input.PurchaseInvoiceId, input.Amount,
        input.VarianceApprovalReason, idempotencyKey,
        actor: Actor(context));
    if (result.Invoice is null
        || result.Status is not (PurchasingStatus.Ok
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    var summary = (await SupplierFinanceService.SummarizeInvoicesAsync(
        db, new[] { result.Invoice }))[0];
    return Results.Ok(PurchaseInvoiceBody(result.Invoice, summary));
}).RequirePermission("supplier-payments.create");

// صورت‌حساب تأمین‌کننده: فاکتورها، سندهای برگشتی، پرداخت‌ها و
// بستانکاری برگشت‌ها با مانده‌ی جاری و خلاصه‌ی آشتی‌پذیر.
app.MapGet("/api/v1/suppliers/{id:int}/statement", async (
    int id, HasebDbContext db) =>
{
    var statement = await SupplierFinanceService.StatementAsync(db, id);
    return statement is null
        ? Results.NotFound(new { error = "تأمین‌کننده پیدا نشد." })
        : Results.Ok(new
        {
            statement.SupplierId, statement.SupplierCode,
            statement.SupplierName,
            summary = PayableBody(statement.Summary),
            entries = statement.Entries.Select(e => new
            {
                e.Date, e.Type, e.TypeLabel, e.DocumentNumber,
                e.Description, e.Debit, e.Credit, e.RunningBalance,
                e.PurchaseInvoiceId, e.SupplierPaymentId,
                e.PurchaseReturnId
            })
        });
}).RequirePermission("suppliers.balance.view");

// ---- خزانه‌داری و دفتر اسناد مالی (فاز A مالی؛ سند طراحی
// finance-reports-fa بخش‌های ۲ و ۳). مانده‌ی هر حساب جمع ردیف‌های دفتر
// است و شناسه‌های بانکی ماسک‌شده برمی‌گردند.

static IResult FinanceError(FinanceResult result) => result.Status switch
{
    FinanceStatus.NotFound => Results.NotFound(new { error = result.Error }),
    FinanceStatus.Conflict => Results.Conflict(new { error = result.Error }),
    FinanceStatus.Forbidden => Results.Json(
        new { error = result.Error, code = "forbidden" }, statusCode: 403),
    _ => Results.BadRequest(new { error = result.Error })
};

static object TreasuryAccountBody(TreasuryAccountBalance item) => new
{
    item.Account.Id, item.Account.BranchId,
    item.Account.Code, item.Account.Name,
    item.Account.Type, typeLabel = TreasuryAccountTypes.Label(item.Account.Type),
    item.Account.BankName,
    accountNumberMasked = FinanceService.Mask(item.Account.AccountNumber),
    ibanMasked = FinanceService.Mask(item.Account.Iban),
    cardNumberMasked = FinanceService.Mask(item.Account.CardNumber),
    item.Account.IsActive, item.Account.IsDefault,
    item.Account.AllowNegativeBalance, item.Account.Notes,
    balance = item.Balance, entryCount = item.EntryCount,
    lastBalanceAfter = item.LastBalanceAfter, reconciled = item.Reconciled,
    item.Account.CreatedAt, item.Account.UpdatedAt
};

static async Task<object> TreasuryAccountBodyAsync(
    HasebDbContext db, TreasuryAccount account)
{
    var items = await FinanceService.AccountsWithBalancesAsync(db);
    return TreasuryAccountBody(items.Single(i => i.Account.Id == account.Id));
}

static object FinanceCategoryBody(FinanceCategory c) => new
{
    c.Id, c.Kind, kindLabel = FinanceCategoryKinds.Label(c.Kind),
    c.Name, c.IsActive, c.IsSystem, c.SortOrder, c.CreatedAt
};

static object FinancialEntryBody(FinancialEntry e) => new
{
    e.Id, e.TreasuryAccountId,
    treasuryAccountName = e.TreasuryAccount?.Name,
    treasuryAccountCode = e.TreasuryAccount?.Code,
    e.EntryType, entryTypeLabel = FinancialEntryTypes.Label(e.EntryType),
    e.SourceType, e.SourceId, e.SourceDocumentNumber,
    e.FinancialDocumentId, e.FinanceCategoryId,
    financeCategoryName = e.FinanceCategory?.Name,
    e.CustomerId, customerName = e.Customer?.Name,
    e.SupplierId, supplierName = e.Supplier?.Name,
    e.Amount, e.BalanceAfter, e.EntryDate, e.Description,
    e.ReversalOfEntryId, e.CreatedByUserId, e.CreatedAt
};

static object FinancialDocumentBody(FinancialDocument d) => new
{
    d.Id, d.DocumentNumber, d.Type,
    typeLabel = FinancialDocumentTypes.Label(d.Type),
    d.Status, statusLabel = FinancialDocumentStatuses.Label(d.Status),
    d.TreasuryAccountId, treasuryAccountName = d.TreasuryAccount?.Name,
    treasuryAccountCode = d.TreasuryAccount?.Code,
    d.CounterTreasuryAccountId,
    counterTreasuryAccountName = d.CounterTreasuryAccount?.Name,
    d.FinanceCategoryId, financeCategoryName = d.FinanceCategory?.Name,
    d.Amount, d.DocumentDate, d.Reference, d.Notes,
    d.ReversesDocumentId,
    reversesDocumentNumber = d.ReversesDocument?.DocumentNumber,
    d.ReversalReason, d.ReversedByDocumentId, d.ReversedAt,
    d.CreatedByUserId, d.CreatedAt,
    entries = d.Entries.OrderBy(e => e.Id).Select(FinancialEntryBody)
};

app.MapGet("/api/v1/finance/accounts", async (
    bool? includeInactive, HasebDbContext db) =>
{
    var items = await FinanceService.AccountsWithBalancesAsync(db);
    if (includeInactive != true)
        items = items.Where(i => i.Account.IsActive).ToList();
    return Results.Ok(new
    {
        items = items.Select(TreasuryAccountBody),
        total = items.Count,
        totalBalance = items.Where(i => i.Account.IsActive)
            .Sum(i => i.Balance),
        cashBalance = items.Where(i => i.Account.IsActive
                && i.Account.Type == TreasuryAccountTypes.Cash)
            .Sum(i => i.Balance),
        bankBalance = items.Where(i => i.Account.IsActive
                && i.Account.Type == TreasuryAccountTypes.Bank)
            .Sum(i => i.Balance)
    });
}).RequirePermission("finance.accounts.view");

app.MapGet("/api/v1/finance/accounts/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var items = await FinanceService.AccountsWithBalancesAsync(db);
    var item = items.SingleOrDefault(i => i.Account.Id == id);
    return item is null
        ? Results.NotFound(new { error = "حساب خزانه پیدا نشد." })
        : Results.Ok(TreasuryAccountBody(item));
}).RequirePermission("finance.accounts.view");

app.MapPost("/api/v1/finance/accounts", async (
    TreasuryAccountInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FinanceService.CreateAccountAsync(db,
        new TreasuryAccountRequest(input.Code, input.Name, input.Type,
            input.BankName, input.AccountNumber, input.Iban,
            input.CardNumber, input.AllowNegativeBalance, input.IsDefault,
            input.Notes, key, input.BranchId),
        actor: Actor(context));
    if (result.Account is null)
        return FinanceError(result);
    var body = await TreasuryAccountBodyAsync(db, result.Account);
    return result.Status == FinanceStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/finance/accounts/{result.Account.Id}",
            body);
}).RequirePermission("finance.accounts.manage");

app.MapPut("/api/v1/finance/accounts/{id:int}", async (
    int id, UpdateTreasuryAccountInput input, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FinanceService.UpdateAccountAsync(db, id,
        new UpdateTreasuryAccountRequest(input.Name, input.BankName,
            input.AccountNumber, input.Iban, input.CardNumber,
            input.AllowNegativeBalance, input.Notes),
        actor: Actor(context));
    return result.Account is null
        ? FinanceError(result)
        : Results.Ok(await TreasuryAccountBodyAsync(db, result.Account));
}).RequirePermission("finance.accounts.manage");

app.MapPost("/api/v1/finance/accounts/{id:int}/activate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FinanceService.SetAccountActiveAsync(
        db, id, true, actor: Actor(context));
    return result.Account is null
        ? FinanceError(result)
        : Results.Ok(await TreasuryAccountBodyAsync(db, result.Account));
}).RequirePermission("finance.accounts.manage");

app.MapPost("/api/v1/finance/accounts/{id:int}/deactivate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FinanceService.SetAccountActiveAsync(
        db, id, false, actor: Actor(context));
    return result.Account is null
        ? FinanceError(result)
        : Results.Ok(await TreasuryAccountBodyAsync(db, result.Account));
}).RequirePermission("finance.accounts.manage");

app.MapPost("/api/v1/finance/accounts/{id:int}/set-default", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FinanceService.SetDefaultAccountAsync(
        db, id, actor: Actor(context));
    return result.Account is null
        ? FinanceError(result)
        : Results.Ok(await TreasuryAccountBodyAsync(db, result.Account));
}).RequirePermission("finance.accounts.manage");

app.MapGet("/api/v1/finance/categories", async (
    string? kind, bool? includeInactive, HasebDbContext db) =>
{
    var query = db.FinanceCategories.AsNoTracking().AsQueryable();
    if (!string.IsNullOrWhiteSpace(kind))
        query = query.Where(c => c.Kind == kind);
    if (includeInactive != true)
        query = query.Where(c => c.IsActive);
    var items = await query
        .OrderBy(c => c.Kind).ThenBy(c => c.SortOrder).ThenBy(c => c.Id)
        .ToListAsync();
    return Results.Ok(new
    {
        items = items.Select(FinanceCategoryBody), total = items.Count
    });
}).RequirePermission("finance.accounts.view");

app.MapPost("/api/v1/finance/categories", async (
    FinanceCategoryInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FinanceService.CreateCategoryAsync(db,
        new FinanceCategoryRequest(input.Kind, input.Name, key),
        actor: Actor(context));
    if (result.Category is null)
        return FinanceError(result);
    return result.Status == FinanceStatus.Replayed
        ? Results.Ok(FinanceCategoryBody(result.Category))
        : Results.Created(
            $"/api/v1/finance/categories/{result.Category.Id}",
            FinanceCategoryBody(result.Category));
}).RequirePermission("finance.accounts.manage");

app.MapPut("/api/v1/finance/categories/{id:int}", async (
    int id, UpdateFinanceCategoryInput input, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FinanceService.UpdateCategoryAsync(db, id,
        new UpdateFinanceCategoryRequest(input.Name, input.IsActive),
        actor: Actor(context));
    return result.Category is null
        ? FinanceError(result)
        : Results.Ok(FinanceCategoryBody(result.Category));
}).RequirePermission("finance.accounts.manage");

app.MapGet("/api/v1/finance/documents", async (
    string? type, int? treasuryAccountId, string? status,
    DateTime? from, DateTime? to, int? page, int? pageSize,
    HasebDbContext db) =>
{
    var query = db.FinancialDocuments.AsNoTracking()
        .Include(d => d.TreasuryAccount)
        .Include(d => d.CounterTreasuryAccount)
        .Include(d => d.FinanceCategory)
        .Include(d => d.ReversesDocument)
        .Include(d => d.Entries).ThenInclude(e => e.TreasuryAccount)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(type))
        query = query.Where(d => d.Type == type);
    if (treasuryAccountId is not null)
        query = query.Where(d => d.TreasuryAccountId == treasuryAccountId
            || d.CounterTreasuryAccountId == treasuryAccountId);
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(d => d.Status == status);
    if (from is not null)
        query = query.Where(d => d.DocumentDate >= from);
    if (to is not null)
        query = query.Where(d => d.DocumentDate <= to);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var documents = await query.OrderByDescending(d => d.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    return Results.Ok(new
    {
        items = documents.Select(FinancialDocumentBody), total,
        page = safePage, pageSize = safePageSize
    });
}).RequirePermission("finance.documents.view");

app.MapGet("/api/v1/finance/documents/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var document = await FinanceService.LoadDocumentAsync(db, id);
    return document is null
        ? Results.NotFound(new { error = "سند مالی پیدا نشد." })
        : Results.Ok(FinancialDocumentBody(document));
}).RequirePermission("finance.documents.view");

app.MapPost("/api/v1/finance/documents", async (
    FinancialDocumentInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FinanceService.CreateDocumentAsync(db,
        new FinancialDocumentRequest(input.Type, input.TreasuryAccountId,
            input.Amount, input.CounterTreasuryAccountId,
            input.FinanceCategoryId, input.DocumentDate, input.Reference,
            input.Notes, key),
        actor: Actor(context));
    if (result.Document is null)
        return FinanceError(result);
    return result.Status == FinanceStatus.Replayed
        ? Results.Ok(FinancialDocumentBody(result.Document))
        : Results.Created(
            $"/api/v1/finance/documents/{result.Document.Id}",
            FinancialDocumentBody(result.Document));
}).RequirePermission("finance.documents.create");

app.MapPost("/api/v1/finance/documents/{id:int}/reverse", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await FinanceService.ReverseDocumentAsync(
        db, id, input.Reason, key, actor: Actor(context));
    return result.Document is null
        ? FinanceError(result)
        : Results.Ok(FinancialDocumentBody(result.Document));
}).RequirePermission("finance.documents.reverse");

app.MapGet("/api/v1/finance/entries", async (
    int? treasuryAccountId, string? entryType, DateTime? from, DateTime? to,
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.FinancialEntries.AsNoTracking()
        .Include(e => e.TreasuryAccount)
        .Include(e => e.FinanceCategory)
        .Include(e => e.Customer)
        .Include(e => e.Supplier)
        .AsQueryable();
    if (treasuryAccountId is not null)
        query = query.Where(e => e.TreasuryAccountId == treasuryAccountId);
    if (!string.IsNullOrWhiteSpace(entryType))
        query = query.Where(e => e.EntryType == entryType);
    if (from is not null)
        query = query.Where(e => e.EntryDate >= from);
    if (to is not null)
        query = query.Where(e => e.EntryDate <= to);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var entries = await query.OrderByDescending(e => e.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    return Results.Ok(new
    {
        items = entries.Select(FinancialEntryBody), total,
        page = safePage, pageSize = safePageSize,
        // جمع ردیف‌های پالایش‌شده برای آشتی با مانده‌ی حساب.
        filteredAmountTotal = await query.SumAsync(
            e => (decimal?)e.Amount) ?? 0m
    });
}).RequirePermission("finance.entries.view");

// ---- چک دریافتی/پرداختی (فاز B مالی؛ سند طراحی finance-reports-fa
// بخش ۴). ردیف دفتر فقط هنگام وصول/پاس‌شدن ساخته می‌شود و برگشت چک
// طلب/بدهی طرف حساب را برمی‌گرداند.

static object ChequeBody(Cheque c) => new
{
    c.Id, c.Direction, directionLabel = ChequeDirections.Label(c.Direction),
    c.Status, statusLabel = ChequeStatuses.Label(c.Status),
    isOpen = ChequeStatuses.IsOpen(c.Status),
    c.ChequeNumber, c.BankName, c.DueDate, c.Amount, c.Notes,
    c.CustomerId, customerCode = c.Customer?.Code,
    customerName = c.Customer?.Name,
    c.SupplierId, supplierCode = c.Supplier?.Code,
    supplierName = c.Supplier?.Name,
    c.CustomerPaymentId,
    customerPaymentNumber = c.CustomerPayment?.PaymentNumber,
    c.SupplierPaymentId,
    supplierPaymentNumber = c.SupplierPayment?.PaymentNumber,
    c.TreasuryAccountId, treasuryAccountName = c.TreasuryAccount?.Name,
    treasuryAccountCode = c.TreasuryAccount?.Code,
    c.FinancialEntryId,
    c.DepositedAt, c.ClearedAt, c.BouncedAt, c.BounceReason,
    c.CreatedByUserId, c.CreatedAt, c.UpdatedAt
};

static IResult ChequeError(ChequeResult result) => result.Status switch
{
    FinanceStatus.NotFound => Results.NotFound(new { error = result.Error }),
    FinanceStatus.Conflict => Results.Conflict(new { error = result.Error }),
    FinanceStatus.Forbidden => Results.Json(
        new { error = result.Error, code = "forbidden" }, statusCode: 403),
    _ => Results.BadRequest(new { error = result.Error })
};

app.MapGet("/api/v1/finance/cheques", async (
    string? direction, string? status, bool? openOnly, int? customerId,
    int? supplierId, DateOnly? dueFrom, DateOnly? dueTo,
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.Cheques.AsNoTracking()
        .Include(c => c.Customer)
        .Include(c => c.Supplier)
        .Include(c => c.CustomerPayment)
        .Include(c => c.SupplierPayment)
        .Include(c => c.TreasuryAccount)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(direction))
        query = query.Where(c => c.Direction == direction);
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(c => c.Status == status);
    if (openOnly == true)
        query = query.Where(c => c.Status == ChequeStatuses.Received
            || c.Status == ChequeStatuses.Deposited
            || c.Status == ChequeStatuses.Issued);
    if (customerId is not null)
        query = query.Where(c => c.CustomerId == customerId);
    if (supplierId is not null)
        query = query.Where(c => c.SupplierId == supplierId);
    if (dueFrom is not null)
        query = query.Where(c => c.DueDate >= dueFrom);
    if (dueTo is not null)
        query = query.Where(c => c.DueDate <= dueTo);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 200, 1, 500);
    var cheques = await query.OrderBy(c => c.DueDate).ThenBy(c => c.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    // جمع چک‌های باز پالایش‌شده برای پیگیری سررسیدها.
    var openQuery = query.Where(c => c.Status == ChequeStatuses.Received
        || c.Status == ChequeStatuses.Deposited
        || c.Status == ChequeStatuses.Issued);
    return Results.Ok(new
    {
        items = cheques.Select(ChequeBody), total,
        page = safePage, pageSize = safePageSize,
        openReceivedTotal = await openQuery
            .Where(c => c.Direction == ChequeDirections.Received)
            .SumAsync(c => (decimal?)c.Amount) ?? 0m,
        openIssuedTotal = await openQuery
            .Where(c => c.Direction == ChequeDirections.Issued)
            .SumAsync(c => (decimal?)c.Amount) ?? 0m
    });
}).RequirePermission("finance.cheques.view");

app.MapGet("/api/v1/finance/cheques/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var cheque = await ChequeService.LoadAsync(db, id);
    return cheque is null
        ? Results.NotFound(new { error = "چک پیدا نشد." })
        : Results.Ok(ChequeBody(cheque));
}).RequirePermission("finance.cheques.view");

app.MapPost("/api/v1/finance/cheques/{id:int}/deposit", async (
    int id, ChequeTransitionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new ChequeTransitionInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await ChequeService.DepositAsync(db, id,
        new ChequeTransitionRequest(input.TreasuryAccountId, input.Reason,
            input.ActionDate, key), actor: Actor(context));
    return result.Cheque is null
        ? ChequeError(result) : Results.Ok(ChequeBody(result.Cheque));
}).RequirePermission("finance.cheques.manage");

app.MapPost("/api/v1/finance/cheques/{id:int}/clear", async (
    int id, ChequeTransitionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new ChequeTransitionInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await ChequeService.ClearAsync(db, id,
        new ChequeTransitionRequest(input.TreasuryAccountId, input.Reason,
            input.ActionDate, key), actor: Actor(context));
    return result.Cheque is null
        ? ChequeError(result) : Results.Ok(ChequeBody(result.Cheque));
}).RequirePermission("finance.cheques.manage");

app.MapPost("/api/v1/finance/cheques/{id:int}/bounce", async (
    int id, ChequeTransitionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new ChequeTransitionInput();
    var key = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await ChequeService.BounceAsync(db, id,
        new ChequeTransitionRequest(input.TreasuryAccountId, input.Reason,
            input.ActionDate, key), actor: Actor(context));
    return result.Cheque is null
        ? ChequeError(result) : Results.Ok(ChequeBody(result.Cheque));
}).RequirePermission("finance.cheques.manage");

// ---- گزارش‌های مالی و عملیاتی (فاز B مالی؛ سند طراحی بخش ۵). همه‌ی
// جمع‌ها سمت سرور محاسبه می‌شوند و خروجی CSV از همان محاسبه ساخته
// می‌شود. تاریخ ورودی API میلادی است؛ رابط کاربری جلالی نشان می‌دهد.

static (ReportRange? Range, IResult? Error) ReportRangeOrError(
    DateTime? from, DateTime? to)
{
    var (range, error) = ReportRanges.Normalize(from, to);
    return error is null
        ? (range, null)
        : (null, Results.BadRequest(new { error }));
}

app.MapGet("/api/v1/finance/reports/customer-aging", async (
    DateOnly? asOf, HasebDbContext db, HttpContext context) =>
    Results.Ok(await ReportService.CustomerAgingAsync(db,
        asOf ?? DateOnly.FromDateTime(DateTime.UtcNow),
        branchId: Actor(context)?.BranchId)))
    .RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/supplier-aging", async (
    DateOnly? asOf, HasebDbContext db) =>
    Results.Ok(await ReportService.SupplierAgingAsync(db,
        asOf ?? DateOnly.FromDateTime(DateTime.UtcNow))))
    .RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/customer-due", async (
    DateOnly? asOf, int? withinDays, HasebDbContext db,
    HttpContext context) =>
{
    var day = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
    var items = await ReportService.CustomerDueAsync(db, day,
        withinDays ?? 7, branchId: Actor(context)?.BranchId);
    return Results.Ok(new
    {
        asOf = day, withinDays = withinDays ?? 7, items,
        totalRemaining = items.Sum(i => i.AmountRemaining),
        overdueTotal = items.Where(i => i.AgeDays > 0)
            .Sum(i => i.AmountRemaining)
    });
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/supplier-due", async (
    DateOnly? asOf, int? withinDays, HasebDbContext db) =>
{
    var day = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
    var items = await ReportService.SupplierDueAsync(db, day,
        withinDays ?? 7);
    return Results.Ok(new
    {
        asOf = day, withinDays = withinDays ?? 7, items,
        totalRemaining = items.Sum(i => i.AmountRemaining),
        overdueTotal = items.Where(i => i.AgeDays > 0)
            .Sum(i => i.AmountRemaining)
    });
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/sales", async (
    DateTime? from, DateTime? to, string? groupBy, HasebDbContext db,
    HttpContext context) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    return Results.Ok(await ReportService.SalesAsync(db, range!,
        groupBy ?? "day", branchId: Actor(context)?.BranchId));
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/purchases", async (
    DateTime? from, DateTime? to, string? groupBy, HasebDbContext db) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    return Results.Ok(await ReportService.PurchasesAsync(db, range!,
        groupBy ?? "supplier"));
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/cash-flow", async (
    DateTime? from, DateTime? to, int? treasuryAccountId,
    HasebDbContext db) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    return Results.Ok(await ReportService.CashFlowAsync(db, range!,
        treasuryAccountId));
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/inventory-valuation", async (
    HasebDbContext db, HttpContext context) =>
    Results.Ok(await ReportService.InventoryValuationAsync(db,
        branchId: Actor(context)?.BranchId)))
    .RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/stock-movements", async (
    DateTime? from, DateTime? to, HasebDbContext db,
    HttpContext context) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    return Results.Ok(await ReportService.StockMovementsAsync(db, range!,
        branchId: Actor(context)?.BranchId));
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/tax-summary", async (
    DateTime? from, DateTime? to, HasebDbContext db) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    return Results.Ok(await ReportService.TaxSummaryAsync(db, range!));
}).RequirePermission("finance.reports.view");

app.MapGet("/api/v1/finance/reports/{report}.csv", async (
    string report, DateTime? from, DateTime? to, string? groupBy,
    DateOnly? asOf, int? withinDays, int? treasuryAccountId,
    HasebDbContext db, HttpContext context) =>
{
    var (range, error) = ReportRangeOrError(from, to);
    if (error is not null)
        return error;
    var csv = await ReportService.CsvAsync(db, report, range!,
        groupBy ?? (report == "purchases" ? "supplier" : "day"),
        asOf ?? DateOnly.FromDateTime(DateTime.UtcNow),
        withinDays ?? 7, treasuryAccountId,
        branchId: Actor(context)?.BranchId);
    return csv is null
        ? Results.NotFound(new { error = "گزارش پیدا نشد." })
        : Results.File(System.Text.Encoding.UTF8.GetBytes(csv.Value.Content),
            "text/csv; charset=utf-8", csv.Value.FileName);
}).RequirePermission("finance.reports.view");

// داشبورد مدیریتی فاز C (بخش ۶ سند طراحی): شاخص‌ها از همان تعریف‌های
// گزارش‌های فاز B می‌آیند و فقط خواندنی‌اند. دوره: today/week/month/custom.
app.MapGet("/api/v1/finance/dashboard", async (
    string? period, DateTime? from, DateTime? to, HasebDbContext db) =>
{
    var (range, resolvedPeriod, label, error) =
        DashboardService.ResolvePeriod(period, from, to, DateTime.UtcNow);
    if (error is not null)
        return Results.BadRequest(new { error });
    return Results.Ok(await DashboardService.GetDashboardAsync(
        db, range!, resolvedPeriod, label, alertThresholds,
        financeAlertSettings));
}).RequirePermission("finance.dashboard.view");

// هشدارهای مالی فاز C: فاکتور سررسیدگذشته، چک نزدیک/گذشته از سررسید و
// مانده‌ی پایین/منفی حساب خزانه با آستانه‌ی قابل تنظیم در هر درخواست.
app.MapGet("/api/v1/finance/alerts", async (
    int? chequeDueSoonDays, decimal? lowBalanceThreshold,
    HasebDbContext db) =>
{
    if (chequeDueSoonDays is < 0 or > 365)
        return Results.BadRequest(new
        {
            error = "بازه‌ی هشدار چک باید بین ۰ تا ۳۶۵ روز باشد."
        });
    var settings = new FinanceAlertSettings(
        chequeDueSoonDays ?? financeAlertSettings.ChequeDueSoonDays,
        lowBalanceThreshold
            ?? financeAlertSettings.LowTreasuryBalanceThreshold);
    return Results.Ok(await DashboardService.GetFinanceAlertsAsync(
        db, settings));
}).RequirePermission("finance.alerts.view");

// مغایرت‌گیری پایانی: آشتی دفتر خزانه، مانده‌ی مشتری/تأمین‌کننده و جمع
// گزارش‌ها با داشبورد؛ اختلاف غیرصفر یعنی باگ.
app.MapGet("/api/v1/finance/reconciliation", async (HasebDbContext db) =>
    Results.Ok(await DashboardService.ReconcileAsync(
        db, alertThresholds, financeAlertSettings)))
    .RequirePermission("finance.dashboard.view");


static object PurchaseReturnBody(PurchaseReturn r) => new
{
    r.Id, r.ReturnNumber, r.SupplierId,
    supplierCode = r.Supplier?.Code, supplierName = r.Supplier?.Name,
    r.Status, statusLabel = PurchaseReturnStatuses.Label(r.Status),
    r.Reason, r.Notes, r.TotalCreditAmount, r.CreditAmount,
    r.CreatedByUserId, r.CreatedAt,
    r.DecidedByUserId, r.DecidedAt, r.DecisionNotes,
    lines = r.Lines.OrderBy(l => l.SortOrder).ThenBy(l => l.Id)
        .Select(l => new
        {
            l.Id, l.PurchaseReceiptLineId,
            receiptNumber =
                l.PurchaseReceiptLine?.PurchaseReceipt?.ReceiptNumber,
            l.PurchaseOrderLineId, l.PurchaseInvoiceLineId, l.ProductId,
            productCode = l.Product?.Code, productName = l.Product?.Name,
            baseUnit = l.Product?.Unit,
            l.WarehouseId, warehouseName = l.Warehouse?.Name,
            warehouseType = l.Warehouse?.Type,
            l.StockBatchId, batchCode = l.StockBatch?.BatchCode,
            expiryDate = l.StockBatch?.ExpiryDate,
            l.SourceKind,
            sourceKindLabel = PurchaseReturnSourceKinds.Label(l.SourceKind),
            l.Quantity, l.Unit, l.ConversionFactorToBase, l.BaseQuantity,
            l.BaseUnitCost, l.TaxRatePercent, l.CreditAmount,
            l.StockMovementId
        })
};

app.MapGet("/api/v1/purchase-returns", async (
    int? supplierId, string? status, int? page, int? pageSize,
    HasebDbContext db) =>
{
    var query = db.PurchaseReturns.AsNoTracking()
        .Include(r => r.Supplier)
        .Include(r => r.Lines).ThenInclude(l => l.Product)
        .Include(r => r.Lines).ThenInclude(l => l.Warehouse)
        .Include(r => r.Lines).ThenInclude(l => l.StockBatch)
        .Include(r => r.Lines).ThenInclude(l => l.PurchaseReceiptLine)
            .ThenInclude(rl => rl!.PurchaseReceipt)
        .AsQueryable();
    if (supplierId is not null)
        query = query.Where(r => r.SupplierId == supplierId);
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(r => r.Status == status.Trim());
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 100, 1, 500);
    var returns = await query.OrderByDescending(r => r.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize).ToListAsync();
    return Results.Ok(new
    {
        items = returns.Select(PurchaseReturnBody), total,
        page = safePage, pageSize = safePageSize
    });
}).RequirePermission("purchase-returns.view");

app.MapGet("/api/v1/purchase-returns/{id:int}", async (
    int id, HasebDbContext db) =>
{
    var purchaseReturn = await PurchaseReturnService.LoadReturnAsync(db, id);
    return purchaseReturn is null
        ? Results.NotFound(new { error = "سند برگشت کالا پیدا نشد." })
        : Results.Ok(PurchaseReturnBody(purchaseReturn));
}).RequirePermission("purchase-returns.view");

app.MapPost("/api/v1/purchase-returns", async (
    PurchaseReturnInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseReturnService.CreateAsync(db,
        new PurchaseReturnRequest(
            input.SupplierId, input.Reason,
            input.Lines?.Select(l => new PurchaseReturnLineRequest(
                l.PurchaseReceiptLineId, l.Quantity, l.Unit, l.SourceKind,
                l.WarehouseId, l.PurchaseInvoiceLineId)).ToList(),
            input.Notes, idempotencyKey),
        purchasingSettings, actor: Actor(context));
    if (result.Return is null
        || result.Status is not (PurchasingStatus.Created
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    return result.Status == PurchasingStatus.Replayed
        ? Results.Ok(PurchaseReturnBody(result.Return))
        : Results.Created($"/api/v1/purchase-returns/{result.Return.Id}",
            PurchaseReturnBody(result.Return));
}).RequirePermission("purchase-returns.create");

app.MapPost("/api/v1/purchase-returns/{id:int}/approve", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseReturnService.DecideAsync(
        db, id, approve: true, input.Reason, idempotencyKey,
        actor: Actor(context));
    if (result.Return is null
        || result.Status is not (PurchasingStatus.Ok
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    return Results.Ok(PurchaseReturnBody(result.Return));
}).RequirePermission("purchase-returns.approve");

app.MapPost("/api/v1/purchase-returns/{id:int}/reject", async (
    int id, PurchaseOrderActionInput? input, HttpRequest request,
    HasebDbContext db, HttpContext context) =>
{
    input ??= new PurchaseOrderActionInput();
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;
    var result = await PurchaseReturnService.DecideAsync(
        db, id, approve: false, input.Reason, idempotencyKey,
        actor: Actor(context));
    if (result.Return is null
        || result.Status is not (PurchasingStatus.Ok
            or PurchasingStatus.Replayed))
        return PurchasingError(result.Status, result.Error);
    return Results.Ok(PurchaseReturnBody(result.Return));
}).RequirePermission("purchase-returns.approve");

// پیشنهاد سفارش مجدد فقط‌خواندنی؛ هیچ سفارش خریدی خودکار ساخته نمی‌شود.
app.MapGet("/api/v1/purchase-orders/reorder-suggestions", async (
    int? warehouseId, decimal? coverFactor, HasebDbContext db) =>
{
    var (items, error) = await ReorderSuggestionService.ListAsync(
        db, warehouseId, coverFactor ?? 2m);
    return error is not null
        ? Results.BadRequest(new { error })
        : Results.Ok(new
        {
            coverFactor = coverFactor ?? 2m,
            items = items!.Select(x => new
            {
                x.ProductId, x.ProductCode, x.ProductName, x.BaseUnit,
                x.WarehouseId, x.WarehouseName, x.PhysicalQuantity,
                x.ReservedQuantity, x.ExpiredQuantity, x.AvailableQuantity,
                x.MinimumQuantity, x.ShortageQuantity, x.SuggestedQuantity,
                x.LastSupplierId, x.LastSupplierCode, x.LastSupplierName,
                x.LastBaseUnitCost, x.LastSourceNumber, x.LastSourceDate,
                estimatedCost = x.LastBaseUnitCost is null
                    ? (decimal?)null
                    : Math.Round(x.SuggestedQuantity
                        * x.LastBaseUnitCost.Value, 2,
                        MidpointRounding.AwayFromZero)
            })
        });
}).RequirePermission("purchase-orders.view");


// مدیریت کاربران، نقش‌ها و گزارش ممیزی (فاز B؛ سند طراحی بخش‌های ۷ تا ۹).
// رابط کاربری این بخش در فاز C می‌آید؛ API از همین حالا با دسترسی جدا و
// ممیزی کامل محافظت می‌شود.
static object AdminUserBody(AdminUserView u) => new
{
    u.Id, u.Username, u.DisplayName, u.IsActive, u.MustChangePassword,
    u.LastLoginAtUtc, u.CreatedAtUtc, roles = u.RoleCodes,
    customerId = u.CustomerId, customerCode = u.CustomerCode,
    customerName = u.CustomerName,
    branchId = u.BranchId, branchName = u.BranchName
};

static object AdminRoleBody(AdminRoleView r) => new
{
    r.Id, r.Code, r.NameFa, r.DescriptionFa, r.IsSystem,
    permissions = r.PermissionCodes, r.UserCount
};

static IResult AdminError<T>(AdminResult<T> result) => result.Status switch
{
    AdminStatus.NotFound => Results.NotFound(
        new { error = result.Error, code = result.Code }),
    AdminStatus.Conflict => Results.Conflict(
        new { error = result.Error, code = result.Code }),
    _ => Results.BadRequest(new { error = result.Error, code = result.Code })
};

app.MapGet("/api/v1/users", async (UserAdminService admin) =>
    Results.Ok(new
    {
        items = (await admin.ListUsersAsync()).Select(AdminUserBody)
    })).RequirePermission("users.manage");

app.MapPost("/api/v1/users", async (
    CreateUserInput input, UserAdminService admin, HttpContext context) =>
{
    var result = await admin.CreateUserAsync(Actor(context)!,
        input.Username, input.DisplayName, input.TemporaryPassword,
        input.RoleCodes, input.CustomerId, input.BranchId);
    return result.Value is null
        ? AdminError(result)
        : Results.Created($"/api/v1/users/{result.Value.Id}",
            AdminUserBody(result.Value));
}).RequirePermission("users.manage");

app.MapPut("/api/v1/users/{id:int}", async (
    int id, UpdateUserInput input, UserAdminService admin,
    HttpContext context) =>
{
    var result = await admin.UpdateUserAsync(Actor(context)!, id,
        input.DisplayName, input.IsActive, input.RoleCodes,
        input.CustomerId, input.BranchId, input.ClearBranch);
    return result.Value is null
        ? AdminError(result)
        : Results.Ok(AdminUserBody(result.Value));
}).RequirePermission("users.manage");

app.MapPost("/api/v1/users/{id:int}/reset-password", async (
    int id, ResetPasswordInput input, UserAdminService admin,
    HttpContext context) =>
{
    var result = await admin.ResetPasswordAsync(Actor(context)!, id,
        input.TemporaryPassword);
    return result.Value is null
        ? AdminError(result)
        : Results.Ok(AdminUserBody(result.Value));
}).RequirePermission("users.manage");

app.MapGet("/api/v1/roles", async (UserAdminService admin) =>
    Results.Ok(new
    {
        items = (await admin.ListRolesAsync()).Select(AdminRoleBody)
    })).RequirePermission("roles.manage");

app.MapPost("/api/v1/roles", async (
    CreateRoleInput input, UserAdminService admin, HttpContext context) =>
{
    var result = await admin.CreateRoleAsync(Actor(context)!,
        input.Code, input.NameFa, input.DescriptionFa,
        input.PermissionCodes);
    return result.Value is null
        ? AdminError(result)
        : Results.Created($"/api/v1/roles/{result.Value.Code}",
            AdminRoleBody(result.Value));
}).RequirePermission("roles.manage");

app.MapPut("/api/v1/roles/{code}/permissions", async (
    string code, UpdateRolePermissionsInput input, UserAdminService admin,
    HttpContext context) =>
{
    var result = await admin.UpdateRolePermissionsAsync(Actor(context)!,
        code, input.PermissionCodes);
    return result.Value is null
        ? AdminError(result)
        : Results.Ok(AdminRoleBody(result.Value));
}).RequirePermission("roles.manage");

app.MapGet("/api/v1/permissions", async (HasebDbContext db) =>
    Results.Ok(new
    {
        items = await db.Permissions.AsNoTracking().OrderBy(p => p.Id)
            .Select(p => new { p.Id, p.Code, p.NameFa, p.CategoryFa })
            .ToListAsync()
    })).RequirePermission("roles.manage");

// گزارش ممیزی فقط خواندنی است؛ endpoint ویرایش/حذف وجود ندارد و در
// دیتابیس هم trigger جلوی UPDATE/DELETE را می‌گیرد.
app.MapGet("/api/v1/audit-logs", async (
    int? actorUserId, string? action, string? entityType,
    string? entityId, DateTime? fromUtc, DateTime? toUtc,
    int? page, int? pageSize, HasebDbContext db) =>
{
    var query = db.AuditLogs.AsNoTracking().AsQueryable();
    if (actorUserId is not null)
        query = query.Where(a => a.ActorUserId == actorUserId);
    if (!string.IsNullOrWhiteSpace(action))
        query = query.Where(a => a.Action == action.Trim());
    if (!string.IsNullOrWhiteSpace(entityType))
        query = query.Where(a => a.EntityType == entityType.Trim());
    if (!string.IsNullOrWhiteSpace(entityId))
        query = query.Where(a => a.EntityId == entityId.Trim());
    if (fromUtc is not null)
        query = query.Where(a => a.OccurredAtUtc >= fromUtc.Value);
    if (toUtc is not null)
        query = query.Where(a => a.OccurredAtUtc <= toUtc.Value);
    var total = await query.CountAsync();
    var safePage = Math.Max(1, page ?? 1);
    var safePageSize = Math.Clamp(pageSize ?? 50, 1, 200);
    var items = await query.OrderByDescending(a => a.Id)
        .Skip((safePage - 1) * safePageSize).Take(safePageSize)
        .Select(a => new
        {
            a.Id, a.OccurredAtUtc, a.ActorUserId, a.ActorUsername,
            a.ActorDisplayName, a.Action, a.EntityType, a.EntityId,
            a.Outcome, a.BeforeJson, a.AfterJson, a.Reason, a.IpAddress,
            a.CorrelationId, a.PrevHash, a.Hash
        })
        .ToListAsync();
    return Results.Ok(new
    {
        items, total, page = safePage, pageSize = safePageSize
    });
}).RequirePermission("audit.view");

app.MapGet("/api/v1/audit-logs/verify", async (HasebDbContext db) =>
{
    var (valid, count, brokenAtId) =
        await AuditService.VerifyChainAsync(db);
    return Results.Ok(new { valid, count, brokenAtId });
}).RequirePermission("audit.view");


// توزیع و ناوگان فاز A (سند طراحی distribution-fleet-fa): خودرو با
// انبار در راه اختصاصی، راننده با اتصال اختیاری به کاربر و مسیر توزیع
// با انتساب مشتری. سفر و بارگیری روی خودرو در فاز B می‌آید.
static object VehicleBody(Vehicle v, decimal stockQuantity = 0) => new
{
    v.Id, v.BranchId, v.PlateNumber, v.PlateNormalized, v.Type,
    typeLabel = VehicleTypes.Label(v.Type),
    v.CapacityWeightKg, v.CapacityVolumeM3, v.IsRefrigerated,
    v.Status, statusLabel = VehicleStatuses.Label(v.Status),
    v.WarehouseId, warehouseCode = v.Warehouse?.Code,
    warehouseName = v.Warehouse?.Name,
    warehouseType = v.Warehouse?.Type,
    warehouseIsActive = v.Warehouse?.IsActive,
    stockQuantity, v.Notes, v.CreatedAt, v.UpdatedAt
};

static object DriverBody(Driver d) => new
{
    d.Id, d.BranchId, d.FullName, d.Phone, d.LicenseNumber,
    d.LicenseType, d.LicenseExpiryDate,
    licenseExpired = d.LicenseExpiryDate is not null
        && d.LicenseExpiryDate < DateOnly.FromDateTime(DateTime.UtcNow),
    d.IsActive, d.UserId, username = d.User?.Username,
    userDisplayName = d.User?.DisplayName,
    d.Notes, d.CreatedAt, d.UpdatedAt
};

static object RouteBody(DistributionRoute r, int customerCount = 0) => new
{
    r.Id, r.BranchId, r.Code, r.Name, r.City, r.Area, r.Description,
    r.IsActive, r.CenterLatitude, r.CenterLongitude,
    customerCount, r.CreatedAt, r.UpdatedAt
};

static IResult FleetError(FleetStatus status, string? error) => status switch
{
    FleetStatus.NotFound => Results.NotFound(new { error }),
    FleetStatus.Conflict => Results.Conflict(new { error }),
    _ => Results.BadRequest(new { error })
};

app.MapGet("/api/v1/fleet/vehicles", async (
    string? search, string? status, HasebDbContext db) =>
{
    var query = db.Vehicles.AsNoTracking().Include(v => v.Warehouse)
        .AsQueryable();
    if (!string.IsNullOrWhiteSpace(status))
        query = query.Where(v => v.Status == status.Trim());
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        var normalized = FleetService.NormalizePlate(term);
        query = query.Where(v => v.PlateNumber.Contains(term)
            || v.PlateNormalized.Contains(normalized));
    }
    var vehicles = await query.OrderBy(v => v.PlateNumber).ThenBy(v => v.Id)
        .Take(500).ToListAsync();
    var items = new List<object>();
    foreach (var vehicle in vehicles)
        items.Add(VehicleBody(vehicle,
            await FleetService.VehicleStockQuantityAsync(db, vehicle.WarehouseId)));
    return Results.Ok(new { items, total = items.Count });
}).RequirePermission("fleet.vehicles.view");

app.MapGet("/api/v1/fleet/vehicles/{id:int}", async (int id, HasebDbContext db) =>
{
    var vehicle = await db.Vehicles.AsNoTracking().Include(v => v.Warehouse)
        .SingleOrDefaultAsync(v => v.Id == id);
    return vehicle is null
        ? Results.NotFound(new { error = "خودرو پیدا نشد." })
        : Results.Ok(VehicleBody(vehicle,
            await FleetService.VehicleStockQuantityAsync(db, vehicle.WarehouseId)));
}).RequirePermission("fleet.vehicles.view");

app.MapPost("/api/v1/fleet/vehicles", async (
    VehicleInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FleetService.CreateVehicleAsync(db, new VehicleRequest(
        input.PlateNumber, input.Type, input.CapacityWeightKg,
        input.CapacityVolumeM3, input.IsRefrigerated, input.Status,
        input.WarehouseId, input.Notes,
        request.Headers["Idempotency-Key"].FirstOrDefault()
            ?? input.IdempotencyKey));
    if (result.Vehicle is null)
        return FleetError(result.Status, result.Error);
    if (result.Status == FleetStatus.Created)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.vehicles.create", "Vehicle", result.Vehicle.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                plateNumber = result.Vehicle.PlateNumber,
                type = result.Vehicle.Type,
                status = result.Vehicle.Status,
                warehouseId = result.Vehicle.WarehouseId
            }));
    var body = VehicleBody(result.Vehicle);
    return result.Status == FleetStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/fleet/vehicles/{result.Vehicle.Id}", body);
}).RequirePermission("fleet.vehicles.manage");

app.MapPut("/api/v1/fleet/vehicles/{id:int}", async (
    int id, VehicleInput input, HasebDbContext db, HttpContext context) =>
{
    var before = await db.Vehicles.AsNoTracking().Where(v => v.Id == id)
        .Select(v => new { v.PlateNumber, v.Type, v.Status, v.IsRefrigerated })
        .SingleOrDefaultAsync();
    var result = await FleetService.UpdateVehicleAsync(db, id, new VehicleRequest(
        input.PlateNumber, input.Type, input.CapacityWeightKg,
        input.CapacityVolumeM3, input.IsRefrigerated, input.Status,
        null, input.Notes));
    if (result.Vehicle is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.vehicles.update", "Vehicle", id.ToString(),
            beforeJson: AuditService.Json(before),
            afterJson: AuditService.Json(new
            {
                plateNumber = result.Vehicle.PlateNumber,
                type = result.Vehicle.Type,
                status = result.Vehicle.Status,
                isRefrigerated = result.Vehicle.IsRefrigerated
            }));
    return result.Vehicle is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(VehicleBody(result.Vehicle,
            await FleetService.VehicleStockQuantityAsync(
                db, result.Vehicle.WarehouseId)));
}).RequirePermission("fleet.vehicles.manage");

app.MapPost("/api/v1/fleet/vehicles/{id:int}/status", async (
    int id, VehicleStatusInput input, HasebDbContext db, HttpContext context) =>
{
    var before = await db.Vehicles.AsNoTracking().Where(v => v.Id == id)
        .Select(v => v.Status).SingleOrDefaultAsync();
    var result = await FleetService.SetVehicleStatusAsync(db, id, input.Status);
    if (result.Vehicle is not null && before != result.Vehicle.Status)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.vehicles.status", "Vehicle", id.ToString(),
            beforeJson: AuditService.Json(new { status = before }),
            afterJson: AuditService.Json(new { status = result.Vehicle.Status }),
            reason: input.Reason);
    return result.Vehicle is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(VehicleBody(result.Vehicle));
}).RequirePermission("fleet.vehicles.manage");

app.MapDelete("/api/v1/fleet/vehicles/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.DeleteVehicleAsync(db, id);
    if (result.Status == FleetStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.vehicles.delete", "Vehicle", id.ToString());
    return result.Status == FleetStatus.Ok
        ? Results.NoContent()
        : FleetError(result.Status, result.Error);
}).RequirePermission("fleet.vehicles.delete");

app.MapGet("/api/v1/fleet/drivers", async (
    string? search, bool? isActive, HasebDbContext db) =>
{
    var query = db.Drivers.AsNoTracking().Include(d => d.User).AsQueryable();
    if (isActive is not null)
        query = query.Where(d => d.IsActive == isActive);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(d => d.FullName.Contains(term)
            || d.Phone.Contains(term)
            || (d.LicenseNumber != null && d.LicenseNumber.Contains(term)));
    }
    var drivers = await query.OrderBy(d => d.FullName).ThenBy(d => d.Id)
        .Take(500).ToListAsync();
    return Results.Ok(new
    {
        items = drivers.Select(DriverBody).ToList(), total = drivers.Count
    });
}).RequirePermission("fleet.drivers.view");

app.MapGet("/api/v1/fleet/drivers/{id:int}", async (int id, HasebDbContext db) =>
{
    var driver = await db.Drivers.AsNoTracking().Include(d => d.User)
        .SingleOrDefaultAsync(d => d.Id == id);
    return driver is null
        ? Results.NotFound(new { error = "راننده پیدا نشد." })
        : Results.Ok(DriverBody(driver));
}).RequirePermission("fleet.drivers.view");

// فهرست حساب‌ها برای اتصال راننده؛ مدیر توزیع به مدیریت کاربران دسترسی
// ندارد ولی برای این انتخاب به فهرست محدود نیاز دارد.
app.MapGet("/api/v1/fleet/driver-user-options", async (HasebDbContext db) =>
{
    var linked = await db.Drivers.AsNoTracking()
        .Where(d => d.UserId != null)
        .Select(d => new { d.Id, d.UserId, d.FullName }).ToListAsync();
    var users = await db.Users.AsNoTracking()
        .OrderBy(u => u.Username).Take(500).ToListAsync();
    return Results.Ok(new
    {
        items = users.Select(u => new
        {
            id = u.Id, username = u.Username, displayName = u.DisplayName,
            isActive = u.IsActive,
            linkedDriverId = linked.FirstOrDefault(l => l.UserId == u.Id)?.Id,
            linkedDriverName = linked.FirstOrDefault(l => l.UserId == u.Id)?.FullName
        }).ToList()
    });
}).RequirePermission("fleet.drivers.manage");

app.MapPost("/api/v1/fleet/drivers", async (
    DriverInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FleetService.CreateDriverAsync(db, new DriverRequest(
        input.FullName, input.Phone, input.LicenseNumber, input.LicenseType,
        input.LicenseExpiryDate, input.IsActive, input.UserId, input.Notes,
        request.Headers["Idempotency-Key"].FirstOrDefault()
            ?? input.IdempotencyKey));
    if (result.Driver is null)
        return FleetError(result.Status, result.Error);
    if (result.Status == FleetStatus.Created)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.drivers.create", "Driver", result.Driver.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                fullName = result.Driver.FullName,
                userId = result.Driver.UserId,
                isActive = result.Driver.IsActive
            }));
    var body = DriverBody(result.Driver);
    return result.Status == FleetStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/fleet/drivers/{result.Driver.Id}", body);
}).RequirePermission("fleet.drivers.manage");

app.MapPut("/api/v1/fleet/drivers/{id:int}", async (
    int id, DriverInput input, HasebDbContext db, HttpContext context) =>
{
    var before = await db.Drivers.AsNoTracking().Where(d => d.Id == id)
        .Select(d => new { d.FullName, d.UserId, d.IsActive })
        .SingleOrDefaultAsync();
    var result = await FleetService.UpdateDriverAsync(db, id, new DriverRequest(
        input.FullName, input.Phone, input.LicenseNumber, input.LicenseType,
        input.LicenseExpiryDate, input.IsActive, input.UserId, input.Notes));
    if (result.Driver is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.drivers.update", "Driver", id.ToString(),
            beforeJson: AuditService.Json(before),
            afterJson: AuditService.Json(new
            {
                fullName = result.Driver.FullName,
                userId = result.Driver.UserId,
                isActive = result.Driver.IsActive
            }));
    return result.Driver is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(DriverBody(result.Driver));
}).RequirePermission("fleet.drivers.manage");

app.MapPost("/api/v1/fleet/drivers/{id:int}/activate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.SetDriverActiveAsync(db, id, isActive: true);
    if (result.Driver is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.drivers.activate", "Driver", id.ToString());
    return result.Driver is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(DriverBody(result.Driver));
}).RequirePermission("fleet.drivers.manage");

app.MapPost("/api/v1/fleet/drivers/{id:int}/deactivate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.SetDriverActiveAsync(db, id, isActive: false);
    if (result.Driver is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.drivers.deactivate", "Driver", id.ToString());
    return result.Driver is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(DriverBody(result.Driver));
}).RequirePermission("fleet.drivers.manage");

app.MapDelete("/api/v1/fleet/drivers/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.DeleteDriverAsync(db, id);
    if (result.Status == FleetStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.drivers.delete", "Driver", id.ToString());
    return result.Status == FleetStatus.Ok
        ? Results.NoContent()
        : FleetError(result.Status, result.Error);
}).RequirePermission("fleet.drivers.delete");

app.MapGet("/api/v1/fleet/routes", async (
    string? search, bool? isActive, HasebDbContext db) =>
{
    var query = db.DistributionRoutes.AsNoTracking().AsQueryable();
    if (isActive is not null)
        query = query.Where(r => r.IsActive == isActive);
    if (!string.IsNullOrWhiteSpace(search))
    {
        var term = search.Trim();
        query = query.Where(r => r.Code.Contains(term) || r.Name.Contains(term)
            || (r.City != null && r.City.Contains(term))
            || (r.Area != null && r.Area.Contains(term)));
    }
    var routes = await query.OrderBy(r => r.Code).ThenBy(r => r.Id)
        .Take(500).ToListAsync();
    var counts = await db.Customers.AsNoTracking()
        .Where(c => c.RouteId != null)
        .GroupBy(c => c.RouteId!.Value)
        .Select(g => new { RouteId = g.Key, Count = g.Count() })
        .ToDictionaryAsync(x => x.RouteId, x => x.Count);
    return Results.Ok(new
    {
        items = routes.Select(r => RouteBody(r, counts.GetValueOrDefault(r.Id)))
            .ToList(),
        total = routes.Count
    });
}).RequirePermission("fleet.routes.view");

app.MapGet("/api/v1/fleet/routes/{id:int}", async (int id, HasebDbContext db) =>
{
    var route = await db.DistributionRoutes.AsNoTracking()
        .SingleOrDefaultAsync(r => r.Id == id);
    if (route is null)
        return Results.NotFound(new { error = "مسیر توزیع پیدا نشد." });
    var customers = await db.Customers.AsNoTracking()
        .Where(c => c.RouteId == id)
        .OrderBy(c => c.RouteSequence ?? int.MaxValue).ThenBy(c => c.Code)
        .Select(c => new
        {
            c.Id, c.Code, c.Name, c.City, c.Phone, c.IsActive,
            c.RouteSequence, c.Latitude, c.Longitude
        }).ToListAsync();
    return Results.Ok(new
    {
        route = RouteBody(route, customers.Count), customers
    });
}).RequirePermission("fleet.routes.view");

app.MapPost("/api/v1/fleet/routes", async (
    RouteInput input, HttpRequest request, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FleetService.CreateRouteAsync(db, new RouteRequest(
        input.Code, input.Name, input.City, input.Area, input.Description,
        input.IsActive, input.CenterLatitude, input.CenterLongitude,
        request.Headers["Idempotency-Key"].FirstOrDefault()
            ?? input.IdempotencyKey));
    if (result.Route is null)
        return FleetError(result.Status, result.Error);
    if (result.Status == FleetStatus.Created)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.routes.create", "DistributionRoute",
            result.Route.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                code = result.Route.Code, name = result.Route.Name,
                isActive = result.Route.IsActive
            }));
    var body = RouteBody(result.Route);
    return result.Status == FleetStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/fleet/routes/{result.Route.Id}", body);
}).RequirePermission("fleet.routes.manage");

app.MapPut("/api/v1/fleet/routes/{id:int}", async (
    int id, RouteInput input, HasebDbContext db, HttpContext context) =>
{
    var before = await db.DistributionRoutes.AsNoTracking()
        .Where(r => r.Id == id)
        .Select(r => new { r.Code, r.Name, r.IsActive })
        .SingleOrDefaultAsync();
    var result = await FleetService.UpdateRouteAsync(db, id, new RouteRequest(
        input.Code, input.Name, input.City, input.Area, input.Description,
        input.IsActive, input.CenterLatitude, input.CenterLongitude));
    if (result.Route is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.routes.update", "DistributionRoute", id.ToString(),
            beforeJson: AuditService.Json(before),
            afterJson: AuditService.Json(new
            {
                code = result.Route.Code, name = result.Route.Name,
                isActive = result.Route.IsActive
            }));
    if (result.Route is null)
        return FleetError(result.Status, result.Error);
    var count = await db.Customers.CountAsync(c => c.RouteId == id);
    return Results.Ok(RouteBody(result.Route, count));
}).RequirePermission("fleet.routes.manage");

app.MapPost("/api/v1/fleet/routes/{id:int}/activate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.SetRouteActiveAsync(db, id, isActive: true);
    if (result.Route is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.routes.activate", "DistributionRoute", id.ToString());
    return result.Route is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(RouteBody(result.Route,
            await db.Customers.CountAsync(c => c.RouteId == id)));
}).RequirePermission("fleet.routes.manage");

app.MapPost("/api/v1/fleet/routes/{id:int}/deactivate", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.SetRouteActiveAsync(db, id, isActive: false);
    if (result.Route is not null)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.routes.deactivate", "DistributionRoute", id.ToString());
    return result.Route is null
        ? FleetError(result.Status, result.Error)
        : Results.Ok(RouteBody(result.Route,
            await db.Customers.CountAsync(c => c.RouteId == id)));
}).RequirePermission("fleet.routes.manage");

app.MapDelete("/api/v1/fleet/routes/{id:int}", async (
    int id, HasebDbContext db, HttpContext context) =>
{
    var result = await FleetService.DeleteRouteAsync(db, id);
    if (result.Status == FleetStatus.Ok)
        await AuditService.AppendAsync(db, Actor(context),
            "fleet.routes.delete", "DistributionRoute", id.ToString());
    return result.Status == FleetStatus.Ok
        ? Results.NoContent()
        : FleetError(result.Status, result.Error);
}).RequirePermission("fleet.routes.delete");

app.MapPut("/api/v1/fleet/routes/{id:int}/customers", async (
    int id, RouteCustomersInput input, HasebDbContext db,
    HttpContext context) =>
{
    var result = await FleetService.AssignRouteCustomersAsync(
        db, id, input.CustomerIds);
    if (result.Route is null)
        return FleetError(result.Status, result.Error);
    await AuditService.AppendAsync(db, Actor(context),
        "fleet.routes.assign", "DistributionRoute", id.ToString(),
        afterJson: AuditService.Json(new
        {
            assignedCustomerIds = result.AssignedCustomerIds,
            removedCustomerIds = result.RemovedCustomerIds,
            movedCustomerIds = result.MovedCustomerIds
        }));
    return Results.Ok(new
    {
        route = RouteBody(result.Route, result.AssignedCustomerIds?.Count ?? 0),
        assignedCustomerIds = result.AssignedCustomerIds,
        removedCustomerIds = result.RemovedCustomerIds,
        movedCustomerIds = result.MovedCustomerIds
    });
}).RequirePermission("fleet.routes.assign");

// سفر توزیع، تحویل توقف و وصول راننده (فاز B؛ سند طراحی
// distribution-fleet-fa بخش‌های ۴ تا ۷) در DistributionEndpoints.cs.
app.MapDistributionEndpoints(distributionSettings, closingSettings);

// درگاه مشتری (حساب خودِ مشتری): فقط داده‌ی مشتریِ وصل به حساب.
app.MapPortalEndpoints();

// صندوق فروشگاهی و انبارگردانی تصویری روزانه.
app.MapRetailEndpoints(salesSettings.TaxRatePercent,
    salesSettings.MaxDiscountPercent);

// ورود دسته‌ای کالا/مشتری از CSV/Excel، انبارگردانی دوره‌ای و بارکد.
app.MapImportStocktakeEndpoints();
app.MapNextFeaturesEndpoints();

app.Run();

record ProductInput(string Code, string Name, string? Category, string? Unit, decimal Price, bool IsActive = true,
    bool TrackBatch = true, bool TrackExpiry = true, int? ShelfLifeDays = null,
    List<UnitConversionInput>? UnitConversions = null,
    decimal? TaxRatePercent = null,
    // وزن/حجم واحد پایه و زنجیره‌ی سرد برای کنترل ظرفیت سفر (فاز B توزیع).
    decimal? WeightKgPerUnit = null, decimal? VolumeM3PerUnit = null,
    bool RequiresRefrigeration = false, string? Barcode = null);
record UnitConversionInput(string UnitName, decimal FactorToBase,
    bool IsDefaultForPurchase = false, bool IsDefaultForSale = false);
record MinimumStockInput(decimal MinimumQuantity);
record MovementInput(int ProductId, string Type, decimal Quantity, string? Description, string? IdempotencyKey = null,
    int? WarehouseId = null, int? StockBatchId = null, string? Unit = null);
record ReservationInput(int? WarehouseId = null, string? ReferenceType = null,
    long? ReferenceId = null, List<ReservationItemInput>? Items = null,
    int? ProductId = null, decimal? Quantity = null, string? Unit = null,
    string? IdempotencyKey = null);
record ReservationItemInput(int ProductId, decimal Quantity, string? Unit = null);
record ReservationActionInput(int? ProductId = null, decimal? Quantity = null,
    string? Unit = null, string? IdempotencyKey = null);
record ReceiptInput(int ProductId, decimal Quantity, int? WarehouseId = null, string? Unit = null,
    string? BatchCode = null, DateOnly? ProductionDate = null, DateOnly? ExpiryDate = null,
    decimal? UnitCost = null, int? SupplierId = null, string? Description = null,
    string? IdempotencyKey = null);
record WarehouseInput(string Code, string Name, string? Type = null, bool IsActive = true);
record TransferInput(int ToWarehouseId, int? FromWarehouseId = null, string? Reason = null,
    List<TransferItemInput>? Items = null, string? IdempotencyKey = null);
record TransferItemInput(int ProductId, decimal Quantity, string? Unit = null,
    int? StockBatchId = null);
record TransferActionInput(string? IdempotencyKey = null, string? Reason = null);
record ReceiveTransferInput(List<ReceiveTransferLineInput>? Lines = null,
    string? Reason = null, string? IdempotencyKey = null);
record ReceiveTransferLineInput(int LineId, decimal Quantity,
    decimal ShortageQuantity = 0);
record QuarantineReturnInput(int ProductId, decimal Quantity, string? Reason,
    int? WarehouseId = null, string? Unit = null, int? StockBatchId = null,
    string? BatchCode = null, DateOnly? ExpiryDate = null,
    string? ReferenceType = null, long? ReferenceId = null,
    string? IdempotencyKey = null);
record QuarantineReleaseInput(int ProductId, int StockBatchId, decimal Quantity,
    string? Reason, int? WarehouseId = null, int? ToWarehouseId = null,
    string? Unit = null, string? IdempotencyKey = null);
record WriteOffInput(int ProductId, decimal Quantity, string? Kind, string? Reason,
    int? WarehouseId = null, int? StockBatchId = null, string? Unit = null,
    string? IdempotencyKey = null);

record CustomerInput(string? Code, string? Name, string? Type = null,
    string? ContactName = null, string? Phone = null, string? City = null,
    string? Address = null, string? TaxId = null, decimal CreditLimit = 0,
    int? PaymentTermsDays = null, int? PriceListId = null, bool IsActive = true,
    string? IdempotencyKey = null, decimal? Latitude = null,
    decimal? Longitude = null);
record PriceListInput(string? Code, string? Name, string? Description = null,
    bool IsActive = true, bool IsDefault = false, string? IdempotencyKey = null);
record PriceListItemInput(int ProductId, decimal UnitPrice,
    DateOnly? EffectiveFrom = null, DateOnly? EffectiveTo = null);

record OrderInput(int CustomerId, int? WarehouseId = null,
    List<OrderLineInput>? Lines = null, decimal OrderDiscountPercent = 0,
    decimal OrderDiscountAmount = 0, string? Notes = null,
    string? IdempotencyKey = null);
record OrderLineInput(int ProductId, decimal Quantity, string? Unit = null,
    decimal? UnitPrice = null, decimal DiscountPercent = 0);
record ConfirmOrderInput(bool CreditApproved = false,
    string? CreditApprovalReason = null, bool DiscountApproved = false,
    string? DiscountApprovalReason = null, string? ApprovedBy = null,
    string? IdempotencyKey = null);
record CancelOrderInput(string? Reason = null, string? IdempotencyKey = null);
record ReReserveOrderInput(string? IdempotencyKey = null);
record FulfillmentLineInput(int OrderLineId, decimal Quantity);
record LoadOrderInput(List<FulfillmentLineInput>? Lines = null,
    string? Notes = null, string? IdempotencyKey = null);
record DeliverOrderInput(List<FulfillmentLineInput>? Lines = null,
    string? ReceiverName = null, string? Notes = null,
    string? IdempotencyKey = null);
record CompleteOrderInput(string? Reason = null, string? IdempotencyKey = null);
record CreateReturnInput(List<FulfillmentLineInput>? Lines = null,
    int? InvoiceId = null, string? Reason = null, string? Notes = null,
    string? IdempotencyKey = null);
record ApproveReturnLineInput(int ReturnLineId, decimal AcceptedQuantity);
record ApproveReturnInput(List<ApproveReturnLineInput>? Lines = null,
    string? InspectedBy = null, string? Notes = null,
    string? IdempotencyKey = null);
record PaymentAllocationInput(int InvoiceId, decimal Amount);
record CreatePaymentInput(int CustomerId, decimal Amount,
    string? Method = null, DateTime? PaymentDate = null,
    string? Reference = null, string? Notes = null,
    List<PaymentAllocationInput>? Allocations = null,
    string? IdempotencyKey = null, int? TreasuryAccountId = null,
    ChequeDetailsInput? Cheque = null);
record ChequeDetailsInput(string? ChequeNumber = null,
    string? BankName = null, DateOnly? DueDate = null);
record ChequeTransitionInput(int? TreasuryAccountId = null,
    string? Reason = null, DateTime? ActionDate = null,
    string? IdempotencyKey = null);
record ReversePaymentInput(string? Reason = null, string? IdempotencyKey = null);
record ApplyCreditInput(int InvoiceId, decimal? Amount = null,
    string? IdempotencyKey = null);

record SupplierInput(string? Code, string? Name, string? ContactName = null,
    string? Phone = null, string? Email = null, string? City = null,
    string? Address = null, string? TaxId = null, string? EconomicCode = null,
    int? PaymentTermsDays = null, string? Notes = null, bool IsActive = true,
    string? IdempotencyKey = null);
record PurchaseOrderInput(int SupplierId, int? WarehouseId = null,
    List<PurchaseOrderLineInput>? Lines = null,
    DateOnly? ExpectedDeliveryDate = null,
    decimal OrderDiscountPercent = 0, decimal OrderDiscountAmount = 0,
    string? Notes = null, string? IdempotencyKey = null);
record PurchaseOrderLineInput(int ProductId, decimal Quantity,
    string? Unit = null, decimal UnitCost = 0, decimal DiscountPercent = 0);
record PurchaseOrderActionInput(string? Reason = null,
    string? IdempotencyKey = null);
record PurchaseReceiptInput(int? PurchaseOrderId = null,
    int? SupplierId = null, int? WarehouseId = null,
    DateOnly? ReceiptDate = null,
    List<PurchaseReceiptLineInput>? Lines = null, string? Notes = null,
    string? OverReceiptReason = null, string? WithoutOrderReason = null,
    string? IdempotencyKey = null);
record PurchaseReceiptLineInput(int? PurchaseOrderLineId = null,
    int? ProductId = null, decimal Quantity = 0, string? Unit = null,
    string? BatchCode = null, DateOnly? ProductionDate = null,
    DateOnly? ExpiryDate = null, decimal? UnitCost = null,
    int? WarehouseId = null, decimal RejectedQuantity = 0,
    string? RejectedDisposition = null, string? RejectionReason = null,
    int? QuarantineWarehouseId = null);
record PurchaseInvoiceInput(int? SupplierId = null,
    string? SupplierInvoiceNumber = null, DateOnly? IssueDate = null,
    List<PurchaseInvoiceLineInput>? Lines = null, string? Notes = null,
    string? MatchExceptionReason = null, string? IdempotencyKey = null);
record PurchaseInvoiceLineInput(int PurchaseReceiptLineId,
    decimal Quantity, string? Unit = null, decimal? UnitCost = null,
    decimal DiscountPercent = 0, decimal? TaxRatePercent = null);

record SupplierPaymentInput(int SupplierId, decimal Amount,
    string? Method = null, DateTime? PaymentDate = null,
    string? Reference = null, string? Notes = null,
    List<SupplierPaymentAllocationInput>? Allocations = null,
    string? VarianceApprovalReason = null, string? IdempotencyKey = null,
    int? TreasuryAccountId = null, ChequeDetailsInput? Cheque = null);
record SupplierPaymentAllocationInput(int PurchaseInvoiceId, decimal Amount);
record ApplySupplierCreditInput(int PurchaseInvoiceId,
    decimal? Amount = null, string? VarianceApprovalReason = null,
    string? IdempotencyKey = null);
record PurchaseReturnInput(int? SupplierId = null, string? Reason = null,
    List<PurchaseReturnLineInput>? Lines = null, string? Notes = null,
    string? IdempotencyKey = null);
record PurchaseReturnLineInput(int PurchaseReceiptLineId,
    decimal Quantity, string? Unit = null, string? SourceKind = null,
    int? WarehouseId = null, int? PurchaseInvoiceLineId = null);

record TreasuryAccountInput(string? Code, string? Name, string? Type,
    string? BankName = null, string? AccountNumber = null,
    string? Iban = null, string? CardNumber = null,
    bool AllowNegativeBalance = false, bool IsDefault = false,
    string? Notes = null, string? IdempotencyKey = null,
    int? BranchId = null);
record UpdateTreasuryAccountInput(string? Name, string? BankName = null,
    string? AccountNumber = null, string? Iban = null,
    string? CardNumber = null, bool? AllowNegativeBalance = null,
    string? Notes = null);
record FinanceCategoryInput(string? Kind, string? Name,
    string? IdempotencyKey = null);
record UpdateFinanceCategoryInput(string? Name = null,
    bool? IsActive = null);
record FinancialDocumentInput(string? Type, int TreasuryAccountId,
    decimal Amount, int? CounterTreasuryAccountId = null,
    int? FinanceCategoryId = null, DateTime? DocumentDate = null,
    string? Reference = null, string? Notes = null,
    string? IdempotencyKey = null);

record VehicleInput(string? PlateNumber, string? Type = null,
    decimal? CapacityWeightKg = null, decimal? CapacityVolumeM3 = null,
    bool IsRefrigerated = false, string? Status = null,
    int? WarehouseId = null, string? Notes = null,
    string? IdempotencyKey = null);
record VehicleStatusInput(string? Status, string? Reason = null);
record DriverInput(string? FullName, string? Phone,
    string? LicenseNumber = null, string? LicenseType = null,
    DateOnly? LicenseExpiryDate = null, bool IsActive = true,
    int? UserId = null, string? Notes = null,
    string? IdempotencyKey = null);
record RouteInput(string? Code, string? Name, string? City = null,
    string? Area = null, string? Description = null, bool IsActive = true,
    decimal? CenterLatitude = null, decimal? CenterLongitude = null,
    string? IdempotencyKey = null);
record RouteCustomersInput(List<int>? CustomerIds = null);

record LoginInput(string? Username = null, string? Password = null,
    string? ClientType = null);
record RefreshInput(string? RefreshToken = null, string? ClientType = null);
record ChangePasswordInput(string? CurrentPassword = null,
    string? NewPassword = null, string? ClientType = null);

record CreateUserInput(string? Username = null, string? DisplayName = null,
    string? TemporaryPassword = null, List<string>? RoleCodes = null,
    // فقط برای نقش «مشتری» (customer-portal)؛ مشتریِ وصل به حساب درگاه.
    int? CustomerId = null,
    // شعبه‌ی کاربر داخلی برای ایزولاسیون شعبه‌ای؛ خالی یعنی همه‌ی شعبه‌ها.
    int? BranchId = null);
record UpdateUserInput(string? DisplayName = null, bool? IsActive = null,
    List<string>? RoleCodes = null, int? CustomerId = null,
    int? BranchId = null, bool ClearBranch = false);
record ResetPasswordInput(string? TemporaryPassword = null);
record CreateRoleInput(string? Code = null, string? NameFa = null,
    string? DescriptionFa = null, List<string>? PermissionCodes = null);
record UpdateRolePermissionsInput(List<string>? PermissionCodes = null);

// دسترسی عملیاتی هر endpoint (فاز B): policy متناظر در AddAuthorization
// از کاتالوگ AuthSeed ساخته شده است.
static class PermissionEndpointExtensions
{
    public static RouteHandlerBuilder RequirePermission(
        this RouteHandlerBuilder builder, string permissionCode) =>
        builder.RequireAuthorization($"perm:{permissionCode}");
}
