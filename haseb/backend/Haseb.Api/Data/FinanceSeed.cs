using Haseb.Api.Models;

namespace Haseb.Api.Data;

/// <summary>
/// داده‌ی پایه‌ی خزانه‌داری (فاز A مالی؛ سند طراحی finance-reports-fa
/// بخش‌های ۲٫۱ و ۲٫۲): حساب پیش‌فرض «صندوق اصلی» و دسته‌های پایه‌ی
/// هزینه/درآمد. شناسه‌ها ثابت‌اند تا seed در Migration قطعی باشد.
/// صندوق اصلی با اجازه‌ی مانده‌ی منفی ساخته می‌شود تا پرداخت‌های جاری
/// پیش از ثبت افتتاحیه‌ی واقعی گیر نکنند؛ مدیر مالی پس از ثبت افتتاحیه
/// باید آن را خاموش کند.
/// </summary>
public static class FinanceSeed
{
    // زمان ثابت seed تا Migration قطعی و بدون تغییر کاذب باشد.
    private static readonly DateTime SeedTime =
        new(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);

    public static TreasuryAccount[] TreasuryAccounts =>
    [
        new TreasuryAccount
        {
            Id = 1,
            BranchId = 1,
            Code = "CASH-MAIN",
            Name = "صندوق اصلی",
            Type = TreasuryAccountTypes.Cash,
            IsActive = true,
            IsDefault = true,
            AllowNegativeBalance = true,
            Notes = "حساب پیش‌فرض ساخته‌شده با فاز A خزانه‌داری؛ پس از ثبت سند افتتاحیه‌ی واقعی، اجازه‌ی مانده‌ی منفی آن را خاموش کنید.",
            CreatedAt = SeedTime,
            UpdatedAt = SeedTime
        }
    ];

    public static FinanceCategory[] Categories =>
    [
        Expense(1, "اجاره", 1),
        Expense(2, "حقوق و دستمزد", 2),
        Expense(3, "سوخت و حمل", 3),
        Expense(4, "تعمیر و نگهداری", 4),
        Expense(5, "قبوض و خدمات", 5),
        Expense(6, "کارمزد بانکی", 6),
        Expense(7, "سایر هزینه‌ها", 7),
        Income(8, "درآمد متفرقه", 1),
        Income(9, "فروش ضایعات و اقلام مازاد", 2),
        Income(10, "سایر درآمدها", 3),
        // فاز C توزیع: کسری تحویل وجه راننده به خزانه با این دسته سند
        // هزینه می‌شود تا مانده‌ی خزانه با وجه واقعی آشتی کند.
        Expense(11, "کسری تحویل وجه راننده", 8)
    ];

    private static FinanceCategory Expense(int id, string name, int sort) =>
        new()
        {
            Id = id, Kind = FinanceCategoryKinds.Expense, Name = name,
            IsActive = true, IsSystem = true, SortOrder = sort,
            CreatedAt = SeedTime
        };

    private static FinanceCategory Income(int id, string name, int sort) =>
        new()
        {
            Id = id, Kind = FinanceCategoryKinds.Income, Name = name,
            IsActive = true, IsSystem = true, SortOrder = sort,
            CreatedAt = SeedTime
        };
}
