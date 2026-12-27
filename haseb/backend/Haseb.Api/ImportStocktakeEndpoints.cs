using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api;

// ورود دسته‌ای کالا/مشتری از CSV و Excel (.xlsx) و انبارگردانی دوره‌ای.
// بدون وابستگی تازه: CSV با پارسر داخلی و XLSX با ZipArchive + XML
// (sharedStrings و inlineStr) خوانده می‌شود؛ فقط برگه‌ی اول فایل.
// پیش‌نمایش هیچ نمی‌نویسد؛ ثبت نهایی کد موجود را رد می‌کند (skip) تا
// اجرای دوباره‌ی همان فایل ضدتکرار باشد و کد تکراری داخل فایل خطاست.
public static class TabularFile
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxRows = 5000;
    // محافظ منابع (zip-bomb و فایل بدساخت): سقف ستون/سلول، تعداد
    // مدخل‌های zip، حجم بازشده‌ی کل و هر مدخل و نسبت فشرده‌سازی.
    public const int MaxColumns = 64;
    public const int MaxCellChars = 2000;
    public const int MaxZipEntries = 200;
    public const long MaxUncompressedBytes = 25L * 1024 * 1024;
    public const long MaxEntryUncompressedBytes = 25L * 1024 * 1024;
    public const int MaxSharedStrings = 200_000;

    public sealed record ParseResult(
        List<string[]>? Rows, string? Error)
    {
        public bool Ok => Rows is not null;
    }

    public static ParseResult Parse(byte[] bytes, string? fileName)
    {
        if (bytes.Length == 0)
            return new(null, "فایل خالی است.");
        if (bytes.Length > MaxBytes)
            return new(null, "حجم فایل بیشتر از ۵ مگابایت است.");
        var isXlsx = bytes.Length > 3 && bytes[0] == (byte)'P'
            && bytes[1] == (byte)'K'
            || (fileName?.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                ?? false);
        try
        {
            var rows = isXlsx ? ParseXlsx(bytes) : ParseCsv(bytes);
            rows = rows.Where(r => r.Any(c =>
                !string.IsNullOrWhiteSpace(c))).ToList();
            if (rows.Count == 0)
                return new(null, "فایل هیچ ردیفی ندارد.");
            if (rows.Count - 1 > MaxRows)
                return new(null,
                    $"تعداد ردیف‌ها بیشتر از {MaxRows} است؛ فایل را بخش‌بندی کنید.");
            if (rows.Any(r => r.Length > MaxColumns))
                return new(null,
                    $"تعداد ستون‌ها بیشتر از {MaxColumns} است.");
            if (rows.Any(r => r.Any(c => c.Length > MaxCellChars)))
                return new(null, "یکی از سلول‌ها بیش از حد طولانی است.");
            return new(rows, null);
        }
        catch (Exception ex) when (ex is InvalidDataException
            or System.Xml.XmlException or FormatException
            or KeyNotFoundException or OverflowException
            or InvalidOperationException)
        {
            return new(null,
                "فایل خوانده نشد؛ قالب CSV یا Excel (.xlsx) معتبر بفرستید.");
        }
    }

    // CSV با جداکننده‌ی , یا ; یا تب (از ردیف سرستون تشخیص داده می‌شود)،
    // نقل‌قول و BOM؛ خروجی اکسل فارسی معمولاً ; است.
    public static List<string[]> ParseCsv(byte[] bytes)
    {
        var text = new UTF8Encoding(false, false).GetString(bytes)
            .TrimStart('\uFEFF');
        var firstLine = text.Split('\n')[0];
        var delimiter = new[] { ',', ';', '\t' }
            .OrderByDescending(d => firstLine.Count(c => c == d)).First();
        var rows = new List<string[]>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (ch == '"')
                    quoted = false;
                else
                {
                    if (cell.Length >= MaxCellChars)
                        throw new InvalidDataException("cell too long");
                    cell.Append(ch);
                }
            }
            else if (ch == '"' && cell.Length == 0)
                quoted = true;
            else if (ch == delimiter)
            {
                row.Add(cell.ToString());
                cell.Clear();
            }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                if (row.Count >= MaxColumns)
                    throw new InvalidDataException("too many columns");
                row.Add(cell.ToString());
                cell.Clear();
                if (rows.Count > MaxRows + 1)
                    throw new InvalidDataException("too many rows");
                rows.Add(row.ToArray());
                row = new List<string>();
            }
            else
            {
                if (cell.Length >= MaxCellChars)
                    throw new InvalidDataException("cell too long");
                cell.Append(ch);
            }
        }
        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row.ToArray());
        }
        return rows;
    }

    // XLSX ساده: برگه‌ی اول از workbook، رشته‌های مشترک و inline.
    // سلول تاریخی/فرمولی پشتیبانی نمی‌شود (ستون‌های ورود تاریخ ندارند).
    // محافظ zip-bomb: پیش از خواندن، تعداد مدخل و حجم بازشده‌ی اعلامی
    // و نسبت فشرده‌سازی بررسی می‌شود و هنگام خواندن هم سقف واقعی
    // اعمال می‌شود (حجم اعلامی zip قابل جعل است). XML بدون DTD و
    // بدون resolver خوانده می‌شود (XXE/billion-laughs).
    public static List<string[]> ParseXlsx(byte[] bytes)
    {
        using var archive = new ZipArchive(
            new MemoryStream(bytes), ZipArchiveMode.Read);
        if (archive.Entries.Count > MaxZipEntries)
            throw new InvalidDataException("too many zip entries");
        long totalUncompressed = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length > MaxEntryUncompressedBytes)
                throw new InvalidDataException("zip entry too large");
            totalUncompressed += entry.Length;
            if (totalUncompressed > MaxUncompressedBytes)
                throw new InvalidDataException("uncompressed too large");
            if (entry.Length > 1024 * 1024
                && entry.CompressedLength > 0
                && entry.Length > entry.CompressedLength * 100)
                throw new InvalidDataException("compression ratio too high");
        }

        string? ReadEntry(string name)
        {
            var entry = archive.GetEntry(name);
            if (entry is null) return null;
            using var stream = entry.Open();
            using var limited = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (limited.Length + read > MaxEntryUncompressedBytes)
                    throw new InvalidDataException("zip entry too large");
                limited.Write(buffer, 0, read);
            }
            // BOM ابتدای مدخل XML را حذف می‌کنیم (StreamReader قبلی خودکار حذفش می‌کرد).
            return Encoding.UTF8.GetString(limited.ToArray()).TrimStart('\uFEFF');
        }

        static XDocument ParseXml(string xml)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxUncompressedBytes,
            };
            using var reader = XmlReader.Create(
                new StringReader(xml), settings);
            return XDocument.Load(reader);
        }

        var shared = new List<string>();
        if (ReadEntry("xl/sharedStrings.xml") is { } sharedXml)
            foreach (var si in ParseXml(sharedXml).Root!.Elements())
            {
                if (shared.Count >= MaxSharedStrings)
                    throw new InvalidDataException("too many shared strings");
                var text = string.Concat(si.Descendants()
                    .Where(e => e.Name.LocalName == "t")
                    .Select(e => e.Value));
                if (text.Length > MaxCellChars)
                    throw new InvalidDataException("cell too long");
                shared.Add(text);
            }

        var sheetPath = "xl/worksheets/sheet1.xml";
        if (ReadEntry("xl/workbook.xml") is { } workbookXml
            && ReadEntry("xl/_rels/workbook.xml.rels") is { } relsXml)
        {
            var firstSheet = ParseXml(workbookXml).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "sheet");
            var relId = firstSheet?.Attributes()
                .FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
            var target = ParseXml(relsXml).Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "Relationship"
                    && (string?)e.Attribute("Id") == relId)
                ?.Attribute("Target")?.Value;
            if (!string.IsNullOrWhiteSpace(target))
            {
                // مسیر برگه نباید از داخل بسته بیرون بزند.
                if (target.Contains("..") || target.Contains('\\'))
                    throw new InvalidDataException("bad sheet path");
                sheetPath = target.StartsWith('/')
                    ? target.TrimStart('/')
                    : "xl/" + target.TrimStart('.', '/');
            }
        }

        var sheetXml = ReadEntry(sheetPath)
            ?? throw new InvalidDataException("sheet not found");
        var rows = new List<string[]>();
        foreach (var rowElement in ParseXml(sheetXml).Descendants()
            .Where(e => e.Name.LocalName == "row"))
        {
            if (rows.Count > MaxRows + 1)
                throw new InvalidDataException("too many rows");
            var cells = new List<string>();
            foreach (var cell in rowElement.Elements()
                .Where(e => e.Name.LocalName == "c"))
            {
                var index = ColumnIndex(
                    (string?)cell.Attribute("r") ?? "");
                if (index >= MaxColumns)
                    throw new InvalidDataException("too many columns");
                while (cells.Count < index) cells.Add("");
                var type = (string?)cell.Attribute("t");
                var value = cell.Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                var text = type switch
                {
                    "s" when int.TryParse(value, out var sharedIndex)
                        && sharedIndex >= 0 && sharedIndex < shared.Count
                        => shared[sharedIndex],
                    "inlineStr" => string.Concat(cell.Descendants()
                        .Where(e => e.Name.LocalName == "t")
                        .Select(e => e.Value)),
                    "b" => value == "1" ? "true" : "false",
                    _ => value ?? ""
                };
                if (text.Length > MaxCellChars)
                    throw new InvalidDataException("cell too long");
                if (cells.Count == index) cells.Add(text);
                else cells[index] = text;
            }
            rows.Add(cells.ToArray());
        }
        return rows;
    }

    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var ch in reference)
        {
            if (!char.IsLetter(ch)) break;
            index = index * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
            if (index > MaxColumns)
                throw new InvalidDataException("too many columns");
        }
        return Math.Max(0, index - 1);
    }

    // عدد فارسی/عربی، جداکننده‌ی هزارگان و ممیز فارسی هم پذیرفته می‌شود.
    public static bool TryParseDecimal(string? raw, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var normalized = new string(raw.Trim().Select(ch => ch switch
        {
            >= '\u06F0' and <= '\u06F9' => (char)('0' + ch - '\u06F0'),
            >= '\u0660' and <= '\u0669' => (char)('0' + ch - '\u0660'),
            '\u066B' => '.',
            _ => ch
        }).ToArray()).Replace(",", "").Replace("\u066C", "")
            .Replace(" ", "").Replace("\u00A0", "");
        return decimal.TryParse(normalized,
            NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}

// ستون‌های ورود؛ سرستون فارسی یا انگلیسی هر دو پذیرفته می‌شود و فهرست
// ستون‌ها در پاسخ پیش‌نمایش برمی‌گردد تا رابط کاربر راهنما نشان دهد.
public sealed record ImportColumn(
    string Key, string LabelFa, bool Required, string[] Aliases);

public sealed record ImportRowResult(
    int RowNumber,
    Dictionary<string, string> Values,
    List<string> Errors,
    // valid | error | existing (کد موجود؛ در ثبت نهایی رد می‌شود)
    string Status);

public sealed record ImportPreview(
    IReadOnlyList<ImportColumn> Columns,
    List<ImportRowResult> Rows,
    string? FatalError = null)
{
    public int ValidCount => Rows.Count(r => r.Status == "valid");
    public int ErrorCount => Rows.Count(r => r.Status == "error");
    public int ExistingCount => Rows.Count(r => r.Status == "existing");
}

public sealed record ImportCommitResult(
    int Created,
    int SkippedExisting,
    List<ImportRowResult> ErrorRows,
    List<string> CreatedCodes,
    string? FatalError = null);

public static class ImportService
{
    public static readonly ImportColumn[] ProductColumns =
    [
        new("code", "کد کالا", true, ["code", "کد", "کد کالا"]),
        new("name", "نام کالا", true, ["name", "نام", "نام کالا"]),
        new("barcode", "بارکد", false, ["barcode", "بارکد"]),
        new("category", "گروه کالا", false, ["category", "گروه", "گروه کالا", "دسته"]),
        new("unit", "واحد", false, ["unit", "واحد"]),
        new("price", "قیمت فروش (تومان)", false, ["price", "قیمت", "قیمت فروش"]),
    ];

    public static readonly ImportColumn[] CustomerColumns =
    [
        new("code", "کد مشتری", true, ["code", "کد", "کد مشتری"]),
        new("name", "نام مشتری", true, ["name", "نام", "نام مشتری"]),
        new("type", "نوع مشتری", false, ["type", "نوع", "نوع مشتری"]),
        new("contactName", "نام رابط", false, ["contactname", "contact", "رابط", "نام رابط"]),
        new("phone", "تلفن", false, ["phone", "تلفن", "موبایل"]),
        new("city", "شهر", false, ["city", "شهر"]),
        new("address", "نشانی", false, ["address", "نشانی", "آدرس"]),
        new("taxId", "شناسه اقتصادی/مالیاتی", false, ["taxid", "شناسه اقتصادی", "شناسه مالیاتی", "کد اقتصادی"]),
        new("creditLimit", "سقف اعتبار (تومان)", false, ["creditlimit", "سقف اعتبار", "اعتبار"]),
        new("paymentTermsDays", "مهلت پرداخت (روز)", false, ["paymenttermsdays", "مهلت پرداخت", "مهلت"]),
    ];

    private static string NormalizeHeader(string header) =>
        header.Trim().ToLowerInvariant()
            .Replace("\u200C", " ").Replace("_", "").Replace(" ", " ")
            .Trim();

    // نگاشت سرستون به ستون شناخته‌شده؛ ستون الزامیِ گمشده خطای کلی است.
    private static (Dictionary<string, int> Index, string? Error) MapHeader(
        string[] header, ImportColumn[] columns)
    {
        var index = new Dictionary<string, int>();
        for (var i = 0; i < header.Length; i++)
        {
            var normalized = NormalizeHeader(header[i]);
            var column = columns.FirstOrDefault(c =>
                c.Aliases.Any(a => NormalizeHeader(a) == normalized)
                || NormalizeHeader(c.Key) == normalized);
            if (column is not null && !index.ContainsKey(column.Key))
                index[column.Key] = i;
        }
        var missing = columns.Where(c => c.Required
            && !index.ContainsKey(c.Key)).Select(c => c.LabelFa).ToList();
        return missing.Count == 0
            ? (index, null)
            : (index, "ستون الزامی در فایل نیست: " + string.Join("، ", missing)
                + ". ردیف اول باید سرستون باشد.");
    }

    private static Dictionary<string, string> RowValues(
        string[] row, Dictionary<string, int> index, ImportColumn[] columns) =>
        columns.ToDictionary(c => c.Key, c =>
            index.TryGetValue(c.Key, out var i) && i < row.Length
                ? row[i].Trim() : "");

    private static void CheckLength(List<string> errors, string value,
        int max, string labelFa)
    {
        if (value.Length > max)
            errors.Add($"{labelFa} بیشتر از {max} نویسه است.");
    }

    public static async Task<ImportPreview> PreviewProductsAsync(
        HasebDbContext db, List<string[]> rows, CancellationToken ct = default)
    {
        var (index, error) = MapHeader(rows[0], ProductColumns);
        if (error is not null)
            return new(ProductColumns, [], error);
        var existingCodes = (await db.Products.AsNoTracking()
            .Select(p => p.Code).ToListAsync(ct)).ToHashSet();
        var existingBarcodes = (await db.Products.AsNoTracking()
            .Where(p => p.Barcode != null)
            .Select(p => new { p.Code, p.Barcode }).ToListAsync(ct))
            .ToDictionary(p => p.Barcode!, p => p.Code);
        var seenCodes = new HashSet<string>();
        var seenBarcodes = new HashSet<string>();
        var results = new List<ImportRowResult>();
        for (var r = 1; r < rows.Count; r++)
        {
            var values = RowValues(rows[r], index, ProductColumns);
            var errors = new List<string>();
            var code = values["code"];
            if (code.Length == 0) errors.Add("کد کالا خالی است.");
            if (values["name"].Length == 0) errors.Add("نام کالا خالی است.");
            CheckLength(errors, code, 50, "کد کالا");
            CheckLength(errors, values["name"], 200, "نام کالا");
            CheckLength(errors, values["barcode"], 64, "بارکد");
            CheckLength(errors, values["category"], 100, "گروه کالا");
            CheckLength(errors, values["unit"], 30, "واحد");
            if (values["price"].Length > 0
                && (!TabularFile.TryParseDecimal(values["price"], out var price)
                    || price < 0))
                errors.Add("قیمت فروش باید عدد نامنفی باشد.");
            if (code.Length > 0 && !seenCodes.Add(code))
                errors.Add("کد کالا در خود فایل تکراری است.");
            var barcode = values["barcode"];
            if (barcode.Length > 0)
            {
                if (!seenBarcodes.Add(barcode))
                    errors.Add("بارکد در خود فایل تکراری است.");
                else if (existingBarcodes.TryGetValue(barcode, out var owner)
                    && owner != code)
                    errors.Add($"این بارکد روی کالای دیگری ({owner}) ثبت شده است.");
            }
            var status = errors.Count > 0 ? "error"
                : existingCodes.Contains(code) ? "existing" : "valid";
            results.Add(new(r + 1, values, errors, status));
        }
        return new(ProductColumns, results);
    }

    public static async Task<ImportCommitResult> CommitProductsAsync(
        HasebDbContext db, List<string[]> rows, ActorContext? actor,
        CancellationToken ct = default)
    {
        var preview = await PreviewProductsAsync(db, rows, ct);
        if (preview.FatalError is not null)
            return new(0, 0, [], [], preview.FatalError);
        var createdCodes = new List<string>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var row in preview.Rows.Where(r => r.Status == "valid"))
        {
            var v = row.Values;
            db.Products.Add(new Product
            {
                Code = v["code"],
                Name = v["name"],
                Barcode = v["barcode"].Length == 0 ? null : v["barcode"],
                Category = v["category"],
                Unit = v["unit"].Length == 0 ? "عدد" : v["unit"],
                Price = TabularFile.TryParseDecimal(v["price"], out var price)
                    ? price : 0,
                IsActive = true,
            });
            createdCodes.Add(v["code"]);
        }
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "import.products",
            "Product", null, afterJson: AuditService.Json(new
            {
                created = createdCodes.Count,
                skippedExisting = preview.ExistingCount,
                errors = preview.ErrorCount,
                codes = createdCodes.Take(100)
            }), ct: ct);
        await tx.CommitAsync(ct);
        return new(createdCodes.Count, preview.ExistingCount,
            preview.Rows.Where(r => r.Status == "error").ToList(),
            createdCodes);
    }

    private static string? ParseCustomerType(string raw) =>
        raw.Trim() switch
        {
            "" => CustomerTypes.Retail,
            var t when CustomerTypes.IsValid(t) => t,
            "خرده‌فروش" or "خرده فروش" => CustomerTypes.Retail,
            "عمده‌فروش" or "عمده فروش" => CustomerTypes.Wholesale,
            "پخش‌کننده" or "پخش کننده" or "توزیع‌کننده" =>
                CustomerTypes.Distributor,
            "سایر" => CustomerTypes.Other,
            _ => null
        };

    public static async Task<ImportPreview> PreviewCustomersAsync(
        HasebDbContext db, List<string[]> rows, CancellationToken ct = default)
    {
        var (index, error) = MapHeader(rows[0], CustomerColumns);
        if (error is not null)
            return new(CustomerColumns, [], error);
        // پیش‌نمایش هیچ نمی‌نویسد؛ شعبه فقط خوانده می‌شود.
        var branchId = await db.Warehouses.AsNoTracking()
            .OrderByDescending(w => w.Code == "MAIN").ThenBy(w => w.Id)
            .Select(w => (int?)w.BranchId).FirstOrDefaultAsync(ct);
        var existingCodes = (await db.Customers.AsNoTracking()
            .Where(c => branchId != null && c.BranchId == branchId)
            .Select(c => c.Code).ToListAsync(ct)).ToHashSet();
        var seenCodes = new HashSet<string>();
        var results = new List<ImportRowResult>();
        for (var r = 1; r < rows.Count; r++)
        {
            var values = RowValues(rows[r], index, CustomerColumns);
            var errors = new List<string>();
            var code = values["code"];
            if (code.Length == 0) errors.Add("کد مشتری خالی است.");
            if (values["name"].Length == 0) errors.Add("نام مشتری خالی است.");
            CheckLength(errors, code, 50, "کد مشتری");
            CheckLength(errors, values["name"], 200, "نام مشتری");
            CheckLength(errors, values["contactName"], 200, "نام رابط");
            CheckLength(errors, values["phone"], 30, "تلفن");
            CheckLength(errors, values["city"], 100, "شهر");
            CheckLength(errors, values["address"], 500, "نشانی");
            CheckLength(errors, values["taxId"], 50, "شناسه اقتصادی");
            if (ParseCustomerType(values["type"]) is null)
                errors.Add("نوع مشتری معتبر نیست؛ خرده‌فروش، عمده‌فروش، پخش‌کننده یا سایر بنویسید.");
            if (values["creditLimit"].Length > 0
                && (!TabularFile.TryParseDecimal(
                        values["creditLimit"], out var credit) || credit < 0))
                errors.Add("سقف اعتبار باید عدد نامنفی باشد.");
            if (values["paymentTermsDays"].Length > 0
                && (!TabularFile.TryParseDecimal(
                        values["paymentTermsDays"], out var days)
                    || days < 0 || days > 3650 || days != Math.Truncate(days)))
                errors.Add("مهلت پرداخت باید عدد صحیح بین ۰ تا ۳۶۵۰ روز باشد.");
            if (code.Length > 0 && !seenCodes.Add(code))
                errors.Add("کد مشتری در خود فایل تکراری است.");
            var status = errors.Count > 0 ? "error"
                : existingCodes.Contains(code) ? "existing" : "valid";
            results.Add(new(r + 1, values, errors, status));
        }
        return new(CustomerColumns, results);
    }

    public static async Task<ImportCommitResult> CommitCustomersAsync(
        HasebDbContext db, List<string[]> rows, ActorContext? actor,
        CancellationToken ct = default)
    {
        var preview = await PreviewCustomersAsync(db, rows, ct);
        if (preview.FatalError is not null)
            return new(0, 0, [], [], preview.FatalError);
        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var createdCodes = new List<string>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var row in preview.Rows.Where(r => r.Status == "valid"))
        {
            var v = row.Values;
            db.Customers.Add(new Customer
            {
                BranchId = main.BranchId,
                Code = v["code"],
                Name = v["name"],
                Type = ParseCustomerType(v["type"]) ?? CustomerTypes.Retail,
                ContactName = NullIfEmpty(v["contactName"]),
                Phone = NullIfEmpty(v["phone"]),
                City = NullIfEmpty(v["city"]),
                Address = NullIfEmpty(v["address"]),
                TaxId = NullIfEmpty(v["taxId"]),
                CreditLimit = TabularFile.TryParseDecimal(
                    v["creditLimit"], out var credit) ? credit : 0,
                PaymentTermsDays = TabularFile.TryParseDecimal(
                    v["paymentTermsDays"], out var days) ? (int)days : 30,
                IsActive = true,
            });
            createdCodes.Add(v["code"]);
        }
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "import.customers",
            "Customer", null, afterJson: AuditService.Json(new
            {
                created = createdCodes.Count,
                skippedExisting = preview.ExistingCount,
                errors = preview.ErrorCount,
                codes = createdCodes.Take(100)
            }), ct: ct);
        await tx.CommitAsync(ct);
        return new(createdCodes.Count, preview.ExistingCount,
            preview.Rows.Where(r => r.Status == "error").ToList(),
            createdCodes);
    }

    private static string? NullIfEmpty(string value) =>
        value.Length == 0 ? null : value;
}

public sealed record StocktakeResult(
    StocktakeSession? Session, string? Error = null, int Status = 200);

public sealed record StocktakeCountInput(
    int? LineId, int? ProductId, int? StockBatchId,
    decimal CountedQuantity, string? Note = null);

public static class StocktakeService
{
    private static StocktakeResult Fail(string error, int status = 400) =>
        new(null, error, status);

    public static async Task<StocktakeSession?> LoadAsync(
        HasebDbContext db, int id, CancellationToken ct = default) =>
        await db.StocktakeSessions
            .Include(s => s.Warehouse)
            .Include(s => s.Lines.OrderBy(l => l.ProductCode)
                .ThenBy(l => l.StockBatchId))
            .SingleOrDefaultAsync(s => s.Id == id, ct);

    public static async Task<StocktakeResult> CreateAsync(
        HasebDbContext db, int? warehouseId, string? note,
        ActorContext? actor, CancellationToken ct = default)
    {
        if ((note?.Trim().Length ?? 0) > 1000)
            return Fail("توضیح جلسه بیشتر از ۱۰۰۰ نویسه است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, warehouseId, ct);
        if (warehouse is null)
            return Fail("انبار پیدا نشد.", 404);
        if (!warehouse.IsActive)
            return Fail("این انبار غیرفعال است و انبارگردانی روی آن ممکن نیست.");
        if (warehouse.Type == WarehouseTypes.Transit)
            return Fail("انبار در راه انبارگردانی ندارد؛ موجودی آن با سند انتقال کنترل می‌شود.");
        if (await db.StocktakeSessions.AnyAsync(s =>
                s.WarehouseId == warehouse.Id
                && (s.Status == StocktakeStatuses.Draft
                    || s.Status == StocktakeStatuses.Counting), ct))
            return Fail(
                "برای این انبار یک جلسه‌ی انبارگردانی باز وجود دارد؛ اول آن را تأیید یا لغو کنید.",
                409);

        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.Product).Include(b => b.StockBatch)
            .Where(b => b.WarehouseId == warehouse.Id
                && (b.Quantity != 0 || b.ReservedQuantity != 0))
            .OrderBy(b => b.Product!.Code).ThenBy(b => b.StockBatchId)
            .ToListAsync(ct);
        var session = new StocktakeSession
        {
            WarehouseId = warehouse.Id,
            Status = StocktakeStatuses.Draft,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            CreatedByUserId = actor?.UserId ?? 0,
            Lines = balances.Select(b => new StocktakeLine
            {
                ProductId = b.ProductId,
                StockBatchId = b.StockBatchId,
                ProductCode = b.Product!.Code,
                ProductName = b.Product.Name,
                BatchCode = b.StockBatch!.BatchCode,
                ExpectedQuantity = b.Quantity,
            }).ToList()
        };
        db.StocktakeSessions.Add(session);
        await db.SaveChangesAsync(ct);
        session.Number = $"STK-{session.Id:D6}";
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "stocktake.create",
            "StocktakeSession", session.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                session.Number, session.WarehouseId,
                lines = session.Lines.Count
            }), ct: ct);
        await tx.CommitAsync(ct);
        return new(await LoadAsync(db, session.Id, ct));
    }

    // ثبت شمارش؛ خط تازه برای کالای پیداشده‌ای که در عکس اولیه نبود هم
    // با productId (و بچ اختیاری) ساخته می‌شود و موجودی مورد انتظارش
    // مانده‌ی فعلی همان بچ است.
    public static async Task<StocktakeResult> SetCountsAsync(
        HasebDbContext db, int sessionId,
        IReadOnlyList<StocktakeCountInput> counts,
        ActorContext? actor, CancellationToken ct = default)
    {
        if (counts.Count == 0)
            return Fail("هیچ شمارشی فرستاده نشده است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await LoadAsync(db, sessionId, ct);
        if (session is null)
            return Fail("جلسه‌ی انبارگردانی پیدا نشد.", 404);
        if (!StocktakeStatuses.IsOpen(session.Status))
            return Fail("این جلسه بسته شده و شمارش آن قابل تغییر نیست.", 409);

        foreach (var count in counts)
        {
            if (count.CountedQuantity < 0)
                return Fail("مقدار شمرده‌شده نمی‌تواند منفی باشد.");
            if ((count.Note?.Trim().Length ?? 0) > 500)
                return Fail("توضیح خط شمارش بیشتر از ۵۰۰ نویسه است.");
            StocktakeLine? line = null;
            if (count.LineId is not null)
            {
                line = session.Lines.SingleOrDefault(
                    l => l.Id == count.LineId);
                if (line is null)
                    return Fail("خط شمارش در این جلسه پیدا نشد.", 404);
            }
            else if (count.ProductId is not null)
            {
                var product = await db.Products.SingleOrDefaultAsync(
                    p => p.Id == count.ProductId, ct);
                if (product is null)
                    return Fail("کالا پیدا نشد.", 404);
                StockBatch? batch = null;
                if (count.StockBatchId is not null)
                {
                    batch = await db.StockBatches.SingleOrDefaultAsync(
                        b => b.Id == count.StockBatchId
                            && b.ProductId == product.Id, ct);
                    if (batch is null)
                        return Fail("بچ انتخابی برای این کالا پیدا نشد.", 404);
                }
                else
                {
                    var ownLines = session.Lines
                        .Where(l => l.ProductId == product.Id).ToList();
                    if (ownLines.Count == 1)
                        line = ownLines[0];
                    else if (ownLines.Count > 1)
                        return Fail(
                            $"کالای {product.Code} چند بچ دارد؛ بچ را هم مشخص کنید.");
                    else
                    {
                        // کالای پیداشده بدون بچ: بچ جلسه ساخته می‌شود تا
                        // گردش اصلاحی روی بچ مشخص بنشیند.
                        batch = new StockBatch
                        {
                            ProductId = product.Id,
                            BatchCode = $"STK-{session.Id}",
                            IsActive = true,
                        };
                        db.StockBatches.Add(batch);
                        await db.SaveChangesAsync(ct);
                    }
                }
                if (line is null && batch is not null)
                {
                    line = session.Lines.SingleOrDefault(l =>
                        l.ProductId == product.Id
                        && l.StockBatchId == batch.Id);
                    if (line is null)
                    {
                        var balance = await db.InventoryBalances
                            .AsNoTracking().SingleOrDefaultAsync(b =>
                                b.WarehouseId == session.WarehouseId
                                && b.ProductId == product.Id
                                && b.StockBatchId == batch.Id, ct);
                        line = new StocktakeLine
                        {
                            StocktakeSessionId = session.Id,
                            ProductId = product.Id,
                            StockBatchId = batch.Id,
                            ProductCode = product.Code,
                            ProductName = product.Name,
                            BatchCode = batch.BatchCode,
                            ExpectedQuantity = balance?.Quantity ?? 0,
                        };
                        session.Lines.Add(line);
                        db.StocktakeLines.Add(line);
                    }
                }
            }
            else
                return Fail("برای هر شمارش، شناسه‌ی خط یا کالا لازم است.");
            line!.CountedQuantity = count.CountedQuantity;
            if (count.Note is not null)
                line.Note = string.IsNullOrWhiteSpace(count.Note)
                    ? null : count.Note.Trim();
        }
        session.Status = StocktakeStatuses.Counting;
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "stocktake.count",
            "StocktakeSession", session.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                counted = session.Lines.Count(l => l.CountedQuantity != null),
                total = session.Lines.Count
            }), ct: ct);
        await tx.CommitAsync(ct);
        return new(await LoadAsync(db, session.Id, ct));
    }

    // تأیید: مغایرت هر خط نسبت به مانده‌ی فعلی (نه عکس اولیه) اصلاح
    // می‌شود تا موجودی نهایی دقیقاً مقدار شمرده‌شده باشد. تأیید دوباره
    // همان نتیجه را برمی‌گرداند و گردش تازه نمی‌سازد (ضدتکرار).
    public static async Task<StocktakeResult> ApproveAsync(
        HasebDbContext db, int sessionId, string? reason,
        ActorContext? actor, CancellationToken ct = default)
    {
        if ((reason?.Trim().Length ?? 0) > 1000)
            return Fail("دلیل تأیید بیشتر از ۱۰۰۰ نویسه است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await LoadAsync(db, sessionId, ct);
        if (session is null)
            return Fail("جلسه‌ی انبارگردانی پیدا نشد.", 404);
        if (session.Status == StocktakeStatuses.Approved)
        {
            await tx.CommitAsync(ct);
            return new(session);
        }
        if (session.Status == StocktakeStatuses.Cancelled)
            return Fail("جلسه‌ی لغوشده قابل تأیید نیست.", 409);
        var uncounted = session.Lines.Count(l => l.CountedQuantity is null);
        if (uncounted > 0)
            return Fail(
                $"{uncounted} خط هنوز شمرده نشده است؛ اول همه‌ی خط‌ها را بشمارید.");

        await InventoryService.LockWarehouseProductsAsync(db,
            session.Lines.Select(l => (session.WarehouseId, l.ProductId)),
            ct);
        var warehouse = await db.Warehouses.SingleAsync(
            w => w.Id == session.WarehouseId, ct);
        var description = string.IsNullOrWhiteSpace(reason)
            ? $"انبارگردانی دوره‌ای {session.Number}"
            : $"انبارگردانی دوره‌ای {session.Number}: {reason.Trim()}";
        var movements = 0;
        foreach (var line in session.Lines.OrderBy(l => l.Id))
        {
            var counted = line.CountedQuantity!.Value;
            var balance = await InventoryService.EnsureBalanceAsync(
                db, session.WarehouseId, line.ProductId, line.StockBatchId,
                ct);
            if (counted < balance.ReservedQuantity)
                return Fail(
                    $"مقدار شمرده‌شده‌ی کالای {line.ProductCode} از مقدار رزروشده کمتر است؛ اول رزرو را تعیین‌تکلیف کنید.");
            var delta = counted - balance.Quantity;
            if (delta == 0)
                continue;
            var product = await db.Products.SingleAsync(
                p => p.Id == line.ProductId, ct);
            var batch = await db.StockBatches.SingleAsync(
                b => b.Id == line.StockBatchId, ct);
            balance.Quantity = counted;
            balance.UpdatedAt = DateTime.UtcNow;
            var movement = InventoryService.NewMovement(
                product, warehouse, batch,
                delta > 0 ? "in" : "out",
                delta > 0 ? MovementTypes.AdjustmentIn
                    : MovementTypes.AdjustmentOut,
                Math.Abs(delta), balance.Quantity,
                description, Math.Abs(delta), product.Unit,
                $"stocktake-{session.Id}-line-{line.Id}");
            movement.ReferenceType = "Stocktake";
            movement.ReferenceId = session.Id;
            movement.CreatedByUserId = actor?.UserId;
            db.StockMovements.Add(movement);
            await db.SaveChangesAsync(ct);
            line.AdjustmentMovementId = movement.Id;
            movements++;
        }
        foreach (var productId in session.Lines
            .Select(l => l.ProductId).Distinct())
            await InventoryService.SyncLegacyInventoryAsync(db, productId, ct);
        session.Status = StocktakeStatuses.Approved;
        session.ApprovedByUserId = actor?.UserId;
        session.ApprovedAt = DateTime.UtcNow;
        session.DecisionReason = string.IsNullOrWhiteSpace(reason)
            ? null : reason.Trim();
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "stocktake.approve",
            "StocktakeSession", session.Id.ToString(),
            afterJson: AuditService.Json(new
            {
                session.Number, movements,
                varianceLines = session.Lines.Count(
                    l => l.Variance is not null and not 0)
            }),
            reason: session.DecisionReason, ct: ct);
        await tx.CommitAsync(ct);
        return new(await LoadAsync(db, session.Id, ct));
    }

    public static async Task<StocktakeResult> CancelAsync(
        HasebDbContext db, int sessionId, string? reason,
        ActorContext? actor, CancellationToken ct = default)
    {
        if ((reason?.Trim().Length ?? 0) > 1000)
            return Fail("دلیل لغو بیشتر از ۱۰۰۰ نویسه است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await LoadAsync(db, sessionId, ct);
        if (session is null)
            return Fail("جلسه‌ی انبارگردانی پیدا نشد.", 404);
        if (session.Status == StocktakeStatuses.Cancelled)
        {
            await tx.CommitAsync(ct);
            return new(session);
        }
        if (session.Status == StocktakeStatuses.Approved)
            return Fail(
                "جلسه‌ی تأییدشده لغو نمی‌شود؛ اصلاح آن با جلسه‌ی تازه یا گردش اصلاحی است.",
                409);
        session.Status = StocktakeStatuses.Cancelled;
        session.CancelledAt = DateTime.UtcNow;
        session.DecisionReason = string.IsNullOrWhiteSpace(reason)
            ? null : reason.Trim();
        await db.SaveChangesAsync(ct);
        await AuditService.AppendAsync(db, actor, "stocktake.cancel",
            "StocktakeSession", session.Id.ToString(),
            reason: session.DecisionReason, ct: ct);
        await tx.CommitAsync(ct);
        return new(await LoadAsync(db, session.Id, ct));
    }
}

public sealed record ImportInput(
    string? FileName = null, string? ContentBase64 = null,
    string? CsvText = null);
public sealed record StocktakeCreateInput(
    int? WarehouseId = null, string? Note = null);
public sealed record StocktakeCountsInput(
    List<StocktakeCountInput> Lines);
public sealed record StocktakeDecisionInput(string? Reason = null);

public static class ImportStocktakeEndpoints
{
    private static ActorContext Actor(HttpContext context) =>
        ActorContext.FromPrincipal(context.User,
            context.Connection.RemoteIpAddress?.ToString(),
            context.TraceIdentifier)
        ?? new ActorContext(0, "", "", [], []);

    // بدنه یا multipart با فایل «file» است یا JSON با contentBase64/csvText.
    private static async Task<(List<string[]>? Rows, IResult? Error)>
        ReadRowsAsync(HttpContext context, CancellationToken ct)
    {
        byte[] bytes;
        string? fileName = null;
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file is null)
                return (null, Results.BadRequest(new
                {
                    error = "فایلی فرستاده نشده است؛ فایل CSV یا Excel را با نام file بفرستید."
                }));
            fileName = file.FileName;
            if (file.Length > TabularFile.MaxBytes)
                return (null, Results.BadRequest(new
                {
                    error = "حجم فایل بیشتر از ۵ مگابایت است."
                }));
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, ct);
            bytes = stream.ToArray();
        }
        else
        {
            ImportInput? input;
            try
            {
                input = await context.Request
                    .ReadFromJsonAsync<ImportInput>(ct);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException
                or BadHttpRequestException)
            {
                input = null;
            }
            if (input is null
                || (input.ContentBase64 is null && input.CsvText is null))
                return (null, Results.BadRequest(new
                {
                    error = "بدنه باید فایل (multipart) یا JSON با contentBase64 یا csvText باشد."
                }));
            fileName = input.FileName;
            // پیش از decode سقف حجم: base64 حدود ۴/۳ حجم فایل است.
            if ((input.ContentBase64?.Length ?? 0)
                    > (TabularFile.MaxBytes / 3 + 1) * 4 + 1024
                || (input.CsvText?.Length ?? 0) > TabularFile.MaxBytes)
                return (null, Results.BadRequest(new
                {
                    error = "حجم فایل بیشتر از ۵ مگابایت است."
                }));
            try
            {
                bytes = input.ContentBase64 is not null
                    ? Convert.FromBase64String(input.ContentBase64)
                    : Encoding.UTF8.GetBytes(input.CsvText!);
            }
            catch (FormatException)
            {
                return (null, Results.BadRequest(new
                {
                    error = "محتوای فایل (contentBase64) معتبر نیست."
                }));
            }
        }
        var parsed = TabularFile.Parse(bytes, fileName);
        return parsed.Ok
            ? (parsed.Rows, null)
            : (null, Results.BadRequest(new { error = parsed.Error }));
    }

    private static object PreviewBody(ImportPreview preview) => new
    {
        columns = preview.Columns.Select(c => new
        {
            c.Key, c.LabelFa, c.Required,
            aliases = c.Aliases
        }),
        summary = new
        {
            total = preview.Rows.Count,
            valid = preview.ValidCount,
            errors = preview.ErrorCount,
            existing = preview.ExistingCount
        },
        rows = preview.Rows.Select(r => new
        {
            r.RowNumber, r.Values, r.Errors, r.Status
        })
    };

    private static object CommitBody(ImportCommitResult result) => new
    {
        result.Created,
        result.SkippedExisting,
        result.CreatedCodes,
        errorRows = result.ErrorRows.Select(r => new
        {
            r.RowNumber, r.Values, r.Errors, r.Status
        })
    };

    private static object SessionBody(StocktakeSession s) => new
    {
        s.Id, s.Number, s.WarehouseId,
        warehouseName = s.Warehouse?.Name,
        s.Status, s.Note, s.DecisionReason,
        s.CreatedByUserId, s.ApprovedByUserId,
        s.CreatedAt, s.ApprovedAt, s.CancelledAt,
        summary = new
        {
            totalLines = s.Lines.Count,
            countedLines = s.Lines.Count(l => l.CountedQuantity != null),
            varianceLines = s.Lines.Count(
                l => l.Variance is not null and not 0),
            totalExpected = s.Lines.Sum(l => l.ExpectedQuantity),
            totalCounted = s.Lines.Sum(l => l.CountedQuantity ?? 0),
            totalVariance = s.Lines.Sum(l => l.Variance ?? 0)
        },
        lines = s.Lines.Select(l => new
        {
            l.Id, l.ProductId, l.StockBatchId,
            l.ProductCode, l.ProductName, l.BatchCode,
            l.ExpectedQuantity, l.CountedQuantity,
            variance = l.Variance,
            l.Note, l.AdjustmentMovementId
        })
    };

    private static IResult StocktakeReply(StocktakeResult result) =>
        result.Session is null
            ? Results.Json(new { error = result.Error },
                statusCode: result.Status)
            : Results.Ok(SessionBody(result.Session));

    public static void MapImportStocktakeEndpoints(this WebApplication app)
    {
        // جستجوی کالا با بارکد (صندوق/انبار)؛ بارکد یکتا است.
        app.MapGet("/api/v1/products/by-barcode/{code}", async (
            string code, HasebDbContext db, CancellationToken ct) =>
        {
            var barcode = Uri.UnescapeDataString(code).Trim();
            var product = await db.Products.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Barcode == barcode, ct);
            return product is null
                ? Results.NotFound(new
                {
                    error = "کالایی با این بارکد پیدا نشد."
                })
                : Results.Ok(new
                {
                    product.Id, product.Code, product.Barcode,
                    product.Name, product.Category, product.Unit,
                    baseUnit = product.Unit, product.Price,
                    product.IsActive, product.TrackBatch,
                    product.TrackExpiry
                });
        }).RequireAuthorization("perm:products.view");

        app.MapPost("/api/v1/import/products/preview", async (
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var (rows, error) = await ReadRowsAsync(context, ct);
            if (error is not null) return error;
            var preview = await ImportService.PreviewProductsAsync(
                db, rows!, ct);
            return preview.FatalError is not null
                ? Results.BadRequest(new { error = preview.FatalError })
                : Results.Ok(PreviewBody(preview));
        }).RequireAuthorization("perm:import.products");

        app.MapPost("/api/v1/import/products/commit", async (
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var (rows, error) = await ReadRowsAsync(context, ct);
            if (error is not null) return error;
            var result = await ImportService.CommitProductsAsync(
                db, rows!, Actor(context), ct);
            return result.FatalError is not null
                ? Results.BadRequest(new { error = result.FatalError })
                : Results.Ok(CommitBody(result));
        }).RequireAuthorization("perm:import.products");

        app.MapPost("/api/v1/import/customers/preview", async (
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var (rows, error) = await ReadRowsAsync(context, ct);
            if (error is not null) return error;
            var preview = await ImportService.PreviewCustomersAsync(
                db, rows!, ct);
            return preview.FatalError is not null
                ? Results.BadRequest(new { error = preview.FatalError })
                : Results.Ok(PreviewBody(preview));
        }).RequireAuthorization("perm:import.customers");

        app.MapPost("/api/v1/import/customers/commit", async (
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var (rows, error) = await ReadRowsAsync(context, ct);
            if (error is not null) return error;
            var result = await ImportService.CommitCustomersAsync(
                db, rows!, Actor(context), ct);
            return result.FatalError is not null
                ? Results.BadRequest(new { error = result.FatalError })
                : Results.Ok(CommitBody(result));
        }).RequireAuthorization("perm:import.customers");

        app.MapPost("/api/v1/stocktakes", async (
            StocktakeCreateInput input, HasebDbContext db,
            HttpContext context, CancellationToken ct) =>
            StocktakeReply(await StocktakeService.CreateAsync(
                db, input.WarehouseId, input.Note, Actor(context), ct)))
            .RequireAuthorization("perm:stocktake.create");

        app.MapGet("/api/v1/stocktakes", async (
            int? warehouseId, string? status, int? page, int? pageSize,
            HasebDbContext db, CancellationToken ct) =>
        {
            var query = db.StocktakeSessions.AsNoTracking()
                .Include(s => s.Warehouse).Include(s => s.Lines)
                .AsQueryable();
            if (warehouseId is not null)
                query = query.Where(s => s.WarehouseId == warehouseId);
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(s => s.Status == status);
            var ordered = query.OrderByDescending(s => s.Id);
            if (!Pagination.Requested(page, pageSize))
            {
                var legacy = await ordered.Take(200).ToListAsync(ct);
                return Results.Ok(legacy.Select(SessionBody));
            }
            var (pg, ps) = Pagination.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var sessions = await ordered
                .Skip((pg - 1) * ps).Take(ps).ToListAsync(ct);
            return Results.Ok(new
            {
                items = sessions.Select(SessionBody),
                total, page = pg, pageSize = ps
            });
        }).RequireAuthorization("perm:stocktake.view");

        app.MapGet("/api/v1/stocktakes/{id:int}", async (
            int id, HasebDbContext db, CancellationToken ct) =>
        {
            var session = await StocktakeService.LoadAsync(db, id, ct);
            return session is null
                ? Results.NotFound(new
                {
                    error = "جلسه‌ی انبارگردانی پیدا نشد."
                })
                : Results.Ok(SessionBody(session));
        }).RequireAuthorization("perm:stocktake.view");

        // گزارش مغایرت: فقط خط‌های شمرده‌شده با مغایرت + جمع‌بندی.
        app.MapGet("/api/v1/stocktakes/{id:int}/variance", async (
            int id, HasebDbContext db, CancellationToken ct) =>
        {
            var session = await StocktakeService.LoadAsync(db, id, ct);
            if (session is null)
                return Results.NotFound(new
                {
                    error = "جلسه‌ی انبارگردانی پیدا نشد."
                });
            var body = SessionBody(session);
            return Results.Ok(new
            {
                session.Id, session.Number, session.WarehouseId,
                session.Status,
                varianceLines = session.Lines
                    .Where(l => l.Variance is not null and not 0)
                    .Select(l => new
                    {
                        l.Id, l.ProductId, l.StockBatchId,
                        l.ProductCode, l.ProductName, l.BatchCode,
                        l.ExpectedQuantity, l.CountedQuantity,
                        variance = l.Variance, l.Note,
                        l.AdjustmentMovementId
                    }),
                uncountedLines = session.Lines
                    .Count(l => l.CountedQuantity is null),
                totalVariance = session.Lines.Sum(l => l.Variance ?? 0),
                sessionDetail = body
            });
        }).RequireAuthorization("perm:stocktake.view");

        app.MapPut("/api/v1/stocktakes/{id:int}/counts", async (
            int id, StocktakeCountsInput input, HasebDbContext db,
            HttpContext context, CancellationToken ct) =>
            StocktakeReply(await StocktakeService.SetCountsAsync(
                db, id, input.Lines, Actor(context), ct)))
            .RequireAuthorization("perm:stocktake.count");

        app.MapPost("/api/v1/stocktakes/{id:int}/approve", async (
            int id, StocktakeDecisionInput? input, HasebDbContext db,
            HttpContext context, CancellationToken ct) =>
            StocktakeReply(await StocktakeService.ApproveAsync(
                db, id, input?.Reason, Actor(context), ct)))
            .RequireAuthorization("perm:stocktake.approve");

        app.MapPost("/api/v1/stocktakes/{id:int}/cancel", async (
            int id, StocktakeDecisionInput? input, HasebDbContext db,
            HttpContext context, CancellationToken ct) =>
            StocktakeReply(await StocktakeService.CancelAsync(
                db, id, input?.Reason, Actor(context), ct)))
            .RequireAuthorization("perm:stocktake.create");
    }
}
