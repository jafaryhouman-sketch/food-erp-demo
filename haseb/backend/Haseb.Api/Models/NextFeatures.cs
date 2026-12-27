namespace Haseb.Api.Models;
// حسابداری دوطرفه، حقوق، مودیان، GPS و شمارش تصویری آزمایشی.
// اصلاح ممیزی B: سند خودکار فقط از سند واقعی دیتابیس ساخته می‌شود،
// حقوق دوره و نرخ‌های عکس‌برداری‌شده و سازنده/تأییدکننده/پرداخت‌کننده
// جدا دارد و صورتحساب مودیان فقط از فاکتور فروش واقعی خوانده می‌شود.
public class ChartAccount{public int Id{get;set;}public string Code{get;set;}="";public string Name{get;set;}="";public string Type{get;set;}="Asset";public int? ParentId{get;set;}public bool IsActive{get;set;}=true;}
public class AccountingPeriod{public int Id{get;set;}public string Name{get;set;}="";public DateOnly From{get;set;}public DateOnly To{get;set;}public bool IsLocked{get;set;}}
public class JournalEntry{public int Id{get;set;}public string Number{get;set;}="";public DateOnly Date{get;set;}public string Description{get;set;}="";public string SourceType{get;set;}="Manual";public string? SourceId{get;set;}public string? IdempotencyKey{get;set;}public string Status{get;set;}="Posted";public int? ReversalOfId{get;set;}public int CreatedByUserId{get;set;}public DateTime CreatedAt{get;set;}=DateTime.UtcNow;public List<JournalLine> Lines{get;set;}=new();}
public class JournalLine{public int Id{get;set;}public int JournalEntryId{get;set;}public int ChartAccountId{get;set;}public decimal Debit{get;set;}public decimal Credit{get;set;}public string? Description{get;set;}public JournalEntry? JournalEntry{get;set;}public ChartAccount? ChartAccount{get;set;}}
public class Employee{public int Id{get;set;}public string Code{get;set;}="";public string FullName{get;set;}="";public string? NationalId{get;set;}public string? Phone{get;set;}public decimal BaseSalary{get;set;}public bool IsActive{get;set;}=true;}
public class Attendance{public int Id{get;set;}public int EmployeeId{get;set;}public DateOnly Date{get;set;}public bool Present{get;set;}=true;public decimal Hours{get;set;}=8;public decimal OvertimeHours{get;set;}}
public class PayrollRun{
 public int Id{get;set;}public string PeriodName{get;set;}="";
 // بازه‌ی واقعی دوره؛ حضور فقط داخل همین بازه در محاسبه می‌آید و
 // اجرای دوم برای دوره‌ی هم‌پوشان رد می‌شود (یکتایی در دیتابیس هم هست).
 public DateOnly PeriodFrom{get;set;}public DateOnly PeriodTo{get;set;}
 public string Status{get;set;}="Draft";
 public decimal TotalGross{get;set;}public decimal TotalDeductions{get;set;}public decimal TotalNet{get;set;}
 public decimal TotalEmployerInsurance{get;set;}
 public int? JournalEntryId{get;set;}
 // نرخ‌های تنظیمات در لحظه‌ی محاسبه عکس‌برداری می‌شوند تا تغییر بعدی
 // تنظیمات، فیش دوره‌ی قبل را عوض نکند.
 public decimal InsuranceRatePercent{get;set;}public decimal EmployerInsuranceRatePercent{get;set;}
 public decimal TaxExemptThreshold{get;set;}public decimal TaxRatePercent{get;set;}
 public decimal OvertimeMultiplier{get;set;}public decimal StandardMonthlyHours{get;set;}
 // تفکیک وظایف: سازنده، تأییدکننده و پرداخت‌کننده سه نفر جدا هستند
 // (مگر Payroll:RequireSeparationOfDuties خاموش شده باشد).
 public int? CreatedByUserId{get;set;}public int? ApprovedByUserId{get;set;}public int? PaidByUserId{get;set;}
 public DateTime? ApprovedAt{get;set;}public DateTime? PaidAt{get;set;}
 public DateTime CreatedAt{get;set;}=DateTime.UtcNow;public List<Payslip> Payslips{get;set;}=new();}
public class Payslip{public int Id{get;set;}public int PayrollRunId{get;set;}public int EmployeeId{get;set;}public decimal Gross{get;set;}public decimal Insurance{get;set;}public decimal EmployerInsurance{get;set;}public decimal Tax{get;set;}public decimal OtherDeductions{get;set;}public decimal Net{get;set;}public string ComponentsJson{get;set;}="{}";public PayrollRun? PayrollRun{get;set;}}
public class EInvoice{public int Id{get;set;}public int? SalesInvoiceId{get;set;}public string BuyerName{get;set;}="";public string? BuyerTaxId{get;set;}public decimal Subtotal{get;set;}public decimal TaxAmount{get;set;}public decimal Total{get;set;}public string PayloadJson{get;set;}="{}";public string Status{get;set;}="Draft";public string? ValidationErrors{get;set;}public int? CreatedByUserId{get;set;}public DateTime CreatedAt{get;set;}=DateTime.UtcNow;}
public class DriverLocation{public int Id{get;set;}public int DistributionTripId{get;set;}public int DriverUserId{get;set;}public decimal Latitude{get;set;}public decimal Longitude{get;set;}public DateTime RecordedAt{get;set;}=DateTime.UtcNow;}
public class AiCountSuggestion{public int Id{get;set;}public int ShelfSlotId{get;set;}public string ImageRef{get;set;}="";public int SuggestedCount{get;set;}public decimal Confidence{get;set;}public string Status{get;set;}="Pending";public int? ConfirmedCount{get;set;}public DateTime CreatedAt{get;set;}=DateTime.UtcNow;}
