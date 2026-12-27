using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api;

public record AccountInput(string Code, string Name, string Type, int? ParentId);
public record PeriodInput(string Name, DateOnly From, DateOnly To);
public record JournalLineInput(
    int ChartAccountId, decimal Debit, decimal Credit, string? Description);
// سند دستی همیشه Manual است و منبعش را کاربر تعیین نمی‌کند؛ کلید
// ضدتکرار الزامی است تا ارسال دوباره سند دوم نسازد.
public record JournalInput(
    DateOnly Date, string Description, string? IdempotencyKey,
    List<JournalLineInput> Lines);
// سند خودکار فقط نوع و شناسه‌ی سند واقعی را می‌گیرد؛ مبلغ و مالیات از
// خود سند دیتابیس خوانده می‌شود و هر مبلغ ارسالی کلاینت نادیده است.
public record AutoPostInput(string SourceType, string SourceId);
public record EmployeeInput(
    string Code, string FullName, string? NationalId, string? Phone,
    decimal BaseSalary);
public record AttendanceInput(
    int EmployeeId, DateOnly Date, bool Present, decimal Hours,
    decimal OvertimeHours);
public record EmployeeDeductionInput(int EmployeeId, decimal Amount);
public record PayrollInput(
    string PeriodName, DateOnly PeriodFrom, DateOnly PeriodTo,
    decimal? OtherDeductions, List<EmployeeDeductionInput>? Deductions);
// صورتحساب مودیان فقط از فاکتور فروش واقعی؛ خریدار و مبلغ از فاکتور
// و مشتری آن می‌آید. شناسه‌ی مالیاتی فقط برای تکمیل پرونده قابل دادن است.
public record EInvoiceInput(int SalesInvoiceId, string? BuyerTaxId);
public record LocationInput(
    int DistributionTripId, decimal Latitude, decimal Longitude);
public record AiCountInput(
    int ShelfSlotId, string ImageRef, int SuggestedCount, decimal? Confidence);
public record GpsPurgeInput(int? OlderThanDays, bool? DryRun);
public record ConfirmCountInput(int ConfirmedCount);

public static class NextFeaturesEndpoints
{
    private static ActorContext Actor(HttpContext c) =>
        ActorContext.FromPrincipal(
            c.User, c.Connection.RemoteIpAddress?.ToString(),
            c.TraceIdentifier) ?? new(0, "", "", [], []);

    private static IResult Error(string? error, int status) =>
        Results.Json(new { error }, statusCode: status);

    private static object RunBody(PayrollRun r) => new
    {
        r.Id, r.PeriodName, r.PeriodFrom, r.PeriodTo, r.Status,
        r.TotalGross, r.TotalDeductions, r.TotalNet,
        r.TotalEmployerInsurance, r.JournalEntryId,
        r.CreatedByUserId, r.ApprovedByUserId, r.PaidByUserId,
        r.ApprovedAt, r.PaidAt,
        rates = new
        {
            r.InsuranceRatePercent, r.EmployerInsuranceRatePercent,
            r.TaxExemptThreshold, r.TaxRatePercent, r.OvertimeMultiplier,
            r.StandardMonthlyHours
        },
        payslips = r.Payslips.Select(p => new
        {
            p.EmployeeId, p.Gross, p.Insurance, p.EmployerInsurance,
            p.Tax, p.OtherDeductions, p.Net
        })
    };

    private static object EntryBody(JournalEntry e) => new
    {
        e.Id, e.Number, e.Date, e.Description, e.SourceType, e.SourceId,
        e.Status, e.ReversalOfId,
        totalDebit = e.Lines.Sum(l => l.Debit),
        totalCredit = e.Lines.Sum(l => l.Credit),
        lines = e.Lines.Select(l => new
        {
            l.ChartAccountId,
            code = l.ChartAccount?.Code,
            name = l.ChartAccount?.Name,
            l.Debit, l.Credit, l.Description
        })
    };

    public static void MapNextFeaturesEndpoints(this WebApplication app)
    {
        // ---------- حسابداری ----------
        app.MapGet("/api/v1/accounting/accounts",
            async (HasebDbContext db, CancellationToken ct) =>
            {
                await AccountingPayrollTaxService.EnsureAccountsAsync(db, ct);
                return Results.Ok(await db.ChartAccounts
                    .OrderBy(a => a.Code).ToListAsync(ct));
            }).RequireAuthorization("perm:accounting.view");

        app.MapPost("/api/v1/accounting/accounts",
            async (AccountInput i, HasebDbContext db, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(i.Code)
                    || string.IsNullOrWhiteSpace(i.Name))
                    return Error("کد و نام حساب لازم است.", 400);
                if (await db.ChartAccounts.AnyAsync(a => a.Code == i.Code, ct))
                    return Error("کد حساب تکراری است.", 409);
                var account = new ChartAccount
                {
                    Code = i.Code.Trim(), Name = i.Name.Trim(),
                    Type = i.Type, ParentId = i.ParentId
                };
                db.ChartAccounts.Add(account);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException)
                {
                    return Error("کد حساب تکراری است.", 409);
                }
                return Results.Ok(account);
            }).RequireAuthorization("perm:accounting.manage");

        app.MapPost("/api/v1/accounting/periods",
            async (PeriodInput i, HasebDbContext db, CancellationToken ct) =>
            {
                if (i.To < i.From)
                    return Error("پایان دوره قبل از شروع آن است.", 400);
                if (await db.AccountingPeriods.AnyAsync(
                        p => p.Name == i.Name, ct))
                    return Error("دوره مالی با این نام هست.", 409);
                var period = new AccountingPeriod
                {
                    Name = i.Name.Trim(), From = i.From, To = i.To
                };
                db.AccountingPeriods.Add(period);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException)
                {
                    return Error("دوره مالی با این نام هست.", 409);
                }
                return Results.Ok(period);
            }).RequireAuthorization("perm:accounting.manage");

        app.MapPost("/api/v1/accounting/periods/{id:int}/lock",
            async (int id, HasebDbContext db, CancellationToken ct) =>
            {
                var period = await db.AccountingPeriods.FindAsync([id], ct);
                if (period is null) return Results.NotFound();
                period.IsLocked = true;
                await db.SaveChangesAsync(ct);
                return Results.Ok(period);
            }).RequireAuthorization("perm:accounting.manage");

        app.MapGet("/api/v1/accounting/journal",
            async (HasebDbContext db, CancellationToken ct) =>
                Results.Ok((await db.JournalEntries
                    .Include(e => e.Lines).ThenInclude(l => l.ChartAccount)
                    .OrderByDescending(e => e.Id).Take(200)
                    .ToListAsync(ct)).Select(EntryBody)))
            .RequireAuthorization("perm:accounting.view");

        app.MapPost("/api/v1/accounting/journal",
            async (JournalInput i, HasebDbContext db, HttpContext h,
                CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(i.IdempotencyKey))
                    return Error(
                        "کلید ضدتکرار سند دستی لازم است تا ارسال دوباره " +
                        "سند دوم نسازد.", 400);
                var result = await AccountingPayrollTaxService.PostJournalAsync(
                    db, i.Date, i.Description, "Manual", null,
                    i.IdempotencyKey,
                    i.Lines.Select(l => new JournalLineRequest(
                        l.ChartAccountId, l.Debit, l.Credit,
                        l.Description)).ToList(),
                    Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(EntryBody(result.Value));
            }).RequireAuthorization("perm:accounting.post");

        app.MapPost("/api/v1/accounting/journal/{id:int}/reverse",
            async (int id, HasebDbContext db, HttpContext h,
                CancellationToken ct) =>
            {
                var entry = await db.JournalEntries.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == id, ct);
                if (entry is null) return Results.NotFound();
                if (entry.Status == "Reversed")
                    return Error("سند قبلاً برگشت خورده است.", 409);
                var result = await AccountingPayrollTaxService.PostJournalAsync(
                    db, DateOnly.FromDateTime(DateTime.UtcNow),
                    "برگشت سند " + entry.Number, "Reversal",
                    entry.Id.ToString(), "reverse-" + entry.Id,
                    entry.Lines.Select(l => new JournalLineRequest(
                        l.ChartAccountId, l.Credit, l.Debit,
                        l.Description)).ToList(),
                    Actor(h), ct);
                if (result.Value is null)
                    return Error(result.Error, result.Status);
                result.Value.ReversalOfId = entry.Id;
                entry.Status = "Reversed";
                await db.SaveChangesAsync(ct);
                return Results.Ok(EntryBody(result.Value));
            }).RequireAuthorization("perm:accounting.post");

        // فقط شناسه‌ی سند واقعی؛ مبلغ از دیتابیس خوانده می‌شود.
        app.MapPost("/api/v1/accounting/auto-post",
            async (AutoPostInput i, HasebDbContext db, HttpContext h,
                CancellationToken ct) =>
            {
                if (!int.TryParse(i.SourceId, out var sourceId)
                    || sourceId <= 0)
                    return Error("شناسه‌ی سند واقعی نامعتبر است.", 400);
                var result = await AccountingPayrollTaxService.AutoPostAsync(
                    db, i.SourceType, sourceId, Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(EntryBody(result.Value));
            }).RequireAuthorization("perm:accounting.post");

        // آشتی: کدام سند واقعی هنوز سند حسابداری ندارد یا مبلغش نمی‌خواند.
        app.MapGet("/api/v1/accounting/reconciliation",
            async (DateOnly? from, DateOnly? to, HasebDbContext db,
                CancellationToken ct) =>
                Results.Ok(await AccountingPayrollTaxService.ReconcileAsync(
                    db, from, to, ct)))
            .RequireAuthorization("perm:accounting.view");

        app.MapPost("/api/v1/accounting/reconciliation/post-missing",
            async (DateOnly? from, DateOnly? to, HasebDbContext db,
                HttpContext h, CancellationToken ct) =>
            {
                var (posted, errors) =
                    await AccountingPayrollTaxService.PostMissingAsync(
                        db, Actor(h), from, to, ct);
                return Results.Ok(new { posted, errors });
            }).RequireAuthorization("perm:accounting.post");

        app.MapGet("/api/v1/accounting/reports",
            async (HasebDbContext db, CancellationToken ct) =>
            {
                await AccountingPayrollTaxService.EnsureAccountsAsync(db, ct);
                var rows = await db.JournalLines.Include(l => l.ChartAccount)
                    .GroupBy(l => new
                    {
                        l.ChartAccountId, l.ChartAccount!.Code,
                        l.ChartAccount.Name, l.ChartAccount.Type
                    })
                    .Select(g => new
                    {
                        g.Key.ChartAccountId, g.Key.Code, g.Key.Name,
                        g.Key.Type,
                        debit = g.Sum(x => x.Debit),
                        credit = g.Sum(x => x.Credit)
                    }).ToListAsync(ct);
                var trialBalance = rows.Select(r => new
                {
                    r.Code, r.Name, r.Type, r.debit, r.credit,
                    balance = r.debit - r.credit
                }).OrderBy(r => r.Code);
                decimal CreditBalance(string type) => rows
                    .Where(r => r.Type == type).Sum(r => r.credit - r.debit);
                decimal DebitBalance(string type) => rows
                    .Where(r => r.Type == type).Sum(r => r.debit - r.credit);
                var revenue = CreditBalance("Revenue");
                var expense = DebitBalance("Expense");
                return Results.Ok(new
                {
                    trialBalance,
                    totalDebit = rows.Sum(r => r.debit),
                    totalCredit = rows.Sum(r => r.credit),
                    profitLoss = new
                    {
                        revenue, expense, net = revenue - expense
                    },
                    balanceSheet = new
                    {
                        assets = DebitBalance("Asset"),
                        liabilities = CreditBalance("Liability"),
                        equity = CreditBalance("Equity"),
                        retained = revenue - expense
                    }
                });
            }).RequireAuthorization("perm:accounting.view");

        // ---------- حقوق و دستمزد ----------
        app.MapGet("/api/v1/payroll/employees",
            async (HasebDbContext db, CancellationToken ct) =>
                Results.Ok(await db.Employees.OrderBy(e => e.Code)
                    .ToListAsync(ct)))
            .RequireAuthorization("perm:payroll.view");

        app.MapPost("/api/v1/payroll/employees",
            async (EmployeeInput i, HasebDbContext db, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(i.Code)
                    || string.IsNullOrWhiteSpace(i.FullName))
                    return Error("کد و نام کارکن لازم است.", 400);
                if (i.BaseSalary < 0)
                    return Error("حقوق پایه منفی نمی‌شود.", 400);
                if (await db.Employees.AnyAsync(e => e.Code == i.Code, ct))
                    return Error("کد کارکن تکراری است.", 409);
                var employee = new Employee
                {
                    Code = i.Code.Trim(), FullName = i.FullName.Trim(),
                    NationalId = i.NationalId, Phone = i.Phone,
                    BaseSalary = i.BaseSalary
                };
                db.Employees.Add(employee);
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException)
                {
                    return Error("کد کارکن تکراری است.", 409);
                }
                return Results.Ok(employee);
            }).RequireAuthorization("perm:payroll.manage");

        // حضور هر کارکن در هر روز یک ردیف است؛ ثبت دوباره همان روز را
        // اصلاح می‌کند، نه ردیف دوم می‌سازد.
        app.MapPost("/api/v1/payroll/attendance",
            async (AttendanceInput i, HasebDbContext db, CancellationToken ct) =>
            {
                var result =
                    await AccountingPayrollTaxService.UpsertAttendanceAsync(
                        db, i.EmployeeId, i.Date, i.Present, i.Hours,
                        i.OvertimeHours, ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(result.Value);
            }).RequireAuthorization("perm:payroll.manage");

        app.MapGet("/api/v1/payroll/runs",
            async (HasebDbContext db, CancellationToken ct) =>
                Results.Ok((await db.PayrollRuns.Include(r => r.Payslips)
                    .OrderByDescending(r => r.Id).Take(100)
                    .ToListAsync(ct)).Select(RunBody)))
            .RequireAuthorization("perm:payroll.view");

        app.MapPost("/api/v1/payroll/runs",
            async (PayrollInput i, HasebDbContext db, HttpContext h,
                IConfiguration config, CancellationToken ct) =>
            {
                var result =
                    await AccountingPayrollTaxService.CreatePayrollRunAsync(
                        db, i.PeriodName, i.PeriodFrom, i.PeriodTo,
                        i.OtherDeductions,
                        i.Deductions?.Select(d =>
                            new EmployeeDeductionRequest(
                                d.EmployeeId, d.Amount)).ToList(),
                        PayrollConfig.From(config), Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(RunBody(result.Value));
            }).RequireAuthorization("perm:payroll.manage");

        app.MapPost("/api/v1/payroll/runs/{id:int}/approve",
            async (int id, HasebDbContext db, HttpContext h,
                IConfiguration config, CancellationToken ct) =>
            {
                var result =
                    await AccountingPayrollTaxService.ApprovePayrollAsync(
                        db, id, PayrollConfig.From(config), Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(RunBody(result.Value));
            }).RequireAuthorization("perm:payroll.approve");

        // پرداخت دسترسی جدا از تأیید دارد و پرداخت‌کننده نفر سوم است.
        app.MapPost("/api/v1/payroll/runs/{id:int}/pay",
            async (int id, HasebDbContext db, HttpContext h,
                IConfiguration config, CancellationToken ct) =>
            {
                var result =
                    await AccountingPayrollTaxService.PayPayrollAsync(
                        db, id, PayrollConfig.From(config), Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(RunBody(result.Value));
            }).RequireAuthorization("perm:payroll.pay");

        // ---------- سامانه مودیان ----------
        // آماده‌سازی فقط از فاکتور فروش واقعی؛ ارسال رسمی هرگز جعلی نیست.
        app.MapPost("/api/v1/tax/einvoices",
            async (EInvoiceInput i, HasebDbContext db, HttpContext h,
                CancellationToken ct) =>
            {
                var result =
                    await AccountingPayrollTaxService.CreateEInvoiceAsync(
                        db, i.SalesInvoiceId, i.BuyerTaxId, Actor(h), ct);
                return result.Value is null
                    ? Error(result.Error, result.Status)
                    : Results.Ok(result.Value);
            }).RequireAuthorization("perm:tax.manage");

        app.MapGet("/api/v1/tax/einvoices",
            async (HasebDbContext db, CancellationToken ct) =>
                Results.Ok(await db.EInvoices
                    .OrderByDescending(e => e.Id).Take(100).ToListAsync(ct)))
            .RequireAuthorization("perm:tax.view");

        app.MapPost("/api/v1/tax/einvoices/{id:int}/submit",
            async (int id, HasebDbContext db, CancellationToken ct) =>
            {
                var eInvoice = await db.EInvoices.FindAsync([id], ct);
                if (eInvoice is null) return Results.NotFound();
                if (eInvoice.Status != "Ready")
                    return Error(
                        "صورتحساب آماده ارسال نیست؛ خطاهای اعتبارسنجی را رفع کنید.",
                        409);
                if (string.IsNullOrWhiteSpace(
                        Environment.GetEnvironmentVariable("HASEB_TAX_API_KEY")))
                    return Error(
                        "کلید رسمی سامانه مودیان تنظیم نشده است؛ ارسال رسمی " +
                        "انجام نشد و وضعیت Ready ماند.", 409);
                return Error(
                    "اتصال رسمی مودیان نیازمند قرارداد و کلید خصوصی شرکت است؛ " +
                    "ارسال جعلی انجام نمی‌شود.", 501);
            }).RequireAuthorization("perm:tax.manage");

  // GPS: فقط راننده‌ی همان سفرِ باز، فقط شعبه‌ی مجاز پیکربندی‌شده؛
  // سفر تکمیل/بسته/لغوشده موقعیت نمی‌پذیرد. نگهداری پیش‌فرض ۹۰ روز
  // (HASEB_GPS_RETENTION_DAYS) و پاک‌سازی با دسترسی تنظیمات + ممیزی.
  static string? GpsBranches(IConfiguration cfg)=>cfg["HASEB_GPS_ALLOWED_BRANCH_IDS"]??cfg["Gps:AllowedBranchIds"];
  static int GpsRetention(IConfiguration cfg)=>GpsPolicy.RetentionDays(cfg["HASEB_GPS_RETENTION_DAYS"]??cfg["Gps:RetentionDays"]);
  static object SuggestionBody(AiCountSuggestion s)=>new{s.Id,s.ShelfSlotId,s.ImageRef,s.SuggestedCount,confidence=s.Confidence>0?(decimal?)s.Confidence:null,confidenceCalibrated=false,confidenceLabelFa="اطمینان کالیبره‌نشده و تأییدنشده؛ فقط پیشنهاد آزمایشی است",experimental=true,requiresHumanConfirmation=true,imageStored=!MediaReference.IsLocalFile(s.ImageRef),stockAdjustmentApplied=false,s.Status,s.ConfirmedCount,s.CreatedAt};
  app.MapPost("/api/v1/distribution/locations",async(LocationInput i,HasebDbContext db,HttpContext h,IConfiguration cfg,CancellationToken ct)=>{var actor=Actor(h);var trip=await db.DistributionTrips.Include(t=>t.Driver).FirstOrDefaultAsync(t=>t.Id==i.DistributionTripId,ct);if(trip==null)return Results.NotFound();if(!GpsPolicy.BranchAllowed(trip.BranchId,GpsBranches(cfg)))return Results.Json(new{error="این سفر بیرون از محدوده‌ی شعبه‌ی مجاز GPS است."},statusCode:403);if(!actor.IsSystemAdmin&&trip.Driver?.UserId!=actor.UserId)return Results.Json(new{error="فقط راننده همین سفر می‌تواند موقعیت ثبت کند."},statusCode:403);if(trip.Driver!=null&&trip.Driver.BranchId!=trip.BranchId)return Results.Json(new{error="شعبه‌ی راننده با شعبه‌ی سفر یکی نیست؛ موقعیت ثبت نشد."},statusCode:403);if(GpsPolicy.IsClosedTrip(trip.Status))return Results.Json(new{error="سفر تکمیل/بسته/لغو شده است و موقعیت تازه نمی‌پذیرد."},statusCode:409);if(i.Latitude<-90||i.Latitude>90||i.Longitude<-180||i.Longitude>180||(i.Latitude==0&&i.Longitude==0))return Results.Json(new{error="مختصات نامعتبر است."},statusCode:400);var loc=new DriverLocation{DistributionTripId=i.DistributionTripId,DriverUserId=actor.UserId,Latitude=i.Latitude,Longitude=i.Longitude};db.DriverLocations.Add(loc);await db.SaveChangesAsync(ct);return Results.Ok(new{loc.Id,loc.DistributionTripId,loc.DriverUserId,loc.Latitude,loc.Longitude,loc.RecordedAt,retentionDays=GpsRetention(cfg)});}).RequireAuthorization("perm:gps.ping");
  app.MapGet("/api/v1/distribution/trips/{id:int}/locations",async(int id,int? page,int? pageSize,HasebDbContext db,IConfiguration cfg,CancellationToken ct)=>{var trip=await db.DistributionTrips.AsNoTracking().FirstOrDefaultAsync(t=>t.Id==id,ct);if(trip==null)return Results.NotFound();if(!GpsPolicy.BranchAllowed(trip.BranchId,GpsBranches(cfg)))return Results.Json(new{error="این سفر بیرون از محدوده‌ی شعبه‌ی مجاز GPS است."},statusCode:403);var q=db.DriverLocations.AsNoTracking().Where(l=>l.DistributionTripId==id).OrderBy(l=>l.RecordedAt).ThenBy(l=>l.Id);if(!Pagination.Requested(page,pageSize))return Results.Ok(await q.Take(5000).ToListAsync(ct));var (pg,ps)=Pagination.Normalize(page,pageSize,500,5000);var total=await q.CountAsync(ct);return Results.Ok(new{items=await q.Skip((pg-1)*ps).Take(ps).ToListAsync(ct),total,page=pg,pageSize=ps});}).RequireAuthorization("perm:gps.view");
  app.MapGet("/api/v1/distribution/trips/{id:int}/route-suggestion",async(int id,decimal? lat,decimal? lng,HasebDbContext db,IConfiguration cfg,CancellationToken ct)=>{var trip=await db.DistributionTrips.AsNoTracking().FirstOrDefaultAsync(t=>t.Id==id,ct);if(trip==null)return Results.NotFound();if(!GpsPolicy.BranchAllowed(trip.BranchId,GpsBranches(cfg)))return Results.Json(new{error="این سفر بیرون از محدوده‌ی شعبه‌ی مجاز GPS است."},statusCode:403);var stops=await db.TripStops.Include(s=>s.Customer).Where(s=>s.DistributionTripId==id&&s.Customer!.Latitude!=null).ToListAsync(ct);var remaining=stops.ToList();var result=new List<object>();double clat=(double)(lat??stops.FirstOrDefault()?.Customer?.Latitude??0),clng=(double)(lng??stops.FirstOrDefault()?.Customer?.Longitude??0);while(remaining.Count>0){var next=remaining.OrderBy(s=>Math.Pow((double)s.Customer!.Latitude!-clat,2)+Math.Pow((double)s.Customer.Longitude!-clng,2)).First();remaining.Remove(next);clat=(double)next.Customer!.Latitude!;clng=(double)next.Customer.Longitude!;result.Add(new{stopId=next.Id,customerId=next.CustomerId,customerName=next.Customer.Name,latitude=next.Customer.Latitude,longitude=next.Customer.Longitude,mapUrl=$"https://www.openstreetmap.org/?mlat={next.Customer.Latitude}&mlon={next.Customer.Longitude}"});}return Results.Ok(new{method="nearest-neighbor",experimental=true,noteFa="پیشنهاد ترتیب ساده است؛ ترافیک و محدودیت زمانی در آن نیست.",stops=result});}).RequireAuthorization("perm:gps.view");
  app.MapGet("/api/v1/distribution/locations/privacy-config",async(IConfiguration cfg)=>Results.Ok(new{retentionDays=GpsRetention(cfg),branchScopeConfigured=GpsPolicy.AllowedBranchIds(GpsBranches(cfg)).Count>0,closedTripPingRejected=true,noteFa="موقعیت فقط برای سفر باز و راننده‌ی همان سفر ثبت می‌شود؛ پاک‌سازی دوره‌ای را زمان‌بندی کنید."})).RequireAuthorization("perm:settings.manage");
  app.MapPost("/api/v1/distribution/locations/purge",async(GpsPurgeInput? i,HasebDbContext db,HttpContext h,IConfiguration cfg,CancellationToken ct)=>{var days=Math.Clamp(i?.OlderThanDays??GpsRetention(cfg),1,3650);var cutoff=DateTime.UtcNow.AddDays(-days);var allowed=GpsPolicy.AllowedBranchIds(GpsBranches(cfg));var q=db.DriverLocations.Where(l=>l.RecordedAt<cutoff&&(allowed.Count==0||db.DistributionTrips.Any(t=>t.Id==l.DistributionTripId&&allowed.Contains(t.BranchId))));var count=await q.CountAsync(ct);if(i?.DryRun==true)return Results.Ok(new{dryRun=true,wouldDelete=count,cutoffUtc=cutoff,olderThanDays=days});var deleted=await q.ExecuteDeleteAsync(ct);await AuditService.AppendAsync(db,Actor(h),"gps.locations.purge","DriverLocation","bulk",afterJson:AuditService.Json(new{deleted,cutoffUtc=cutoff,olderThanDays=days}),ct:ct);await db.SaveChangesAsync(ct);return Results.Ok(new{dryRun=false,deleted,cutoffUtc=cutoff,olderThanDays=days});}).RequireAuthorization("perm:settings.manage");
  // شمارش تصویری آزمایشی: پیشنهاد خارجی/مرورگری، بدون ادعای دقت و
  // بدون اثر روی موجودی؛ تأیید انسانی فقط عدد مشاهده را ثبت می‌کند.
  app.MapPost("/api/v1/visual/ai-suggestions",async(AiCountInput i,HasebDbContext db,CancellationToken ct)=>{var slot=await db.ShelfSlots.AsNoTracking().FirstOrDefaultAsync(s=>s.Id==i.ShelfSlotId&&s.IsActive,ct);if(slot==null)return Results.Json(new{error="قفسه پیدا نشد یا غیرفعال است."},statusCode:404);var mediaError=MediaReference.Validate(i.ImageRef,true);if(mediaError!=null)return Results.Json(new{error=mediaError},statusCode:400);if(i.SuggestedCount<0||i.SuggestedCount>slot.Capacity)return Results.Json(new{error="عدد پیشنهادی باید بین صفر و ظرفیت قفسه باشد."},statusCode:400);if(i.Confidence is <=0 or >1)return Results.Json(new{error="اطمینان، اگر فرستاده شود، باید بین صفر و یک باشد؛ اطمینان نامشخص را خالی بفرستید، عدد ساختگی نفرستید."},statusCode:400);var s=new AiCountSuggestion{ShelfSlotId=i.ShelfSlotId,ImageRef=i.ImageRef.Trim(),SuggestedCount=i.SuggestedCount,Confidence=i.Confidence??0};db.AiCountSuggestions.Add(s);await db.SaveChangesAsync(ct);return Results.Ok(SuggestionBody(s));}).RequireAuthorization("perm:visual.count");
  app.MapPost("/api/v1/visual/ai-suggestions/{id:int}/confirm",async(int id,ConfirmCountInput i,HasebDbContext db,HttpContext h,CancellationToken ct)=>{var s=await db.AiCountSuggestions.FirstOrDefaultAsync(x=>x.Id==id,ct);if(s==null)return Results.NotFound();if(s.Status!="Pending")return Results.Json(new{error="این پیشنهاد قبلاً تعیین تکلیف شده است."},statusCode:409);var slot=await db.ShelfSlots.AsNoTracking().FirstOrDefaultAsync(x=>x.Id==s.ShelfSlotId,ct);if(i.ConfirmedCount<0||(slot!=null&&i.ConfirmedCount>slot.Capacity))return Results.Json(new{error="عدد تأییدشده باید بین صفر و ظرفیت قفسه باشد."},statusCode:400);s.ConfirmedCount=i.ConfirmedCount;s.Status="Confirmed";await AuditService.AppendAsync(db,Actor(h),"visual.ai-suggestion.confirm","AiCountSuggestion",s.Id.ToString(),afterJson:AuditService.Json(new{s.SuggestedCount,s.ConfirmedCount,stockAdjustmentApplied=false}),ct:ct);await db.SaveChangesAsync(ct);return Results.Ok(SuggestionBody(s));}).RequireAuthorization("perm:visual.approve");
  app.MapGet("/api/v1/visual/ai-suggestions",async(int? page,int? pageSize,HasebDbContext db,CancellationToken ct)=>{var q=db.AiCountSuggestions.AsNoTracking().OrderByDescending(s=>s.Id);if(!Pagination.Requested(page,pageSize))return Results.Ok((await q.Take(100).ToListAsync(ct)).Select(SuggestionBody));var (pg,ps)=Pagination.Normalize(page,pageSize);var total=await q.CountAsync(ct);return Results.Ok(new{items=(await q.Skip((pg-1)*ps).Take(ps).ToListAsync(ct)).Select(SuggestionBody),total,page=pg,pageSize=ps,experimental=true});}).RequireAuthorization("perm:visual.view");
    }
}
