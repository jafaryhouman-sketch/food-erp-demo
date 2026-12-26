import { useEffect, useState } from 'react'
import { apiFetch } from './api'
import {
  formatJalali, jalaliInputOf, parseJalaliInput, todayJalaliInput,
} from './jalali'

// گزارش‌های مالی و عملیاتی فاز B (سند طراحی finance-reports-fa بخش ۵).
// همه‌ی جمع‌ها سمت سرور محاسبه می‌شوند؛ این صفحه فقط پالایه‌ی جلالی،
// جدول، خروجی CSV فارسی و چاپ را نشان می‌دهد. خلاصه‌ی مالیات فقط
// اطلاع‌رسانی است و ارزش انبار با بهای واحد بچ گزارش می‌شود (روش
// ارزش‌گذاری هنوز تصمیم باز است).

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 })
    .format(value ?? 0)

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Any = any

type ReportKind =
  | 'customer-aging' | 'supplier-aging' | 'customer-due' | 'supplier-due'
  | 'sales' | 'purchases' | 'cash-flow' | 'inventory-valuation'
  | 'stock-movements' | 'tax-summary'

const reportLabels: Record<ReportKind, string> = {
  'customer-aging': 'سن طلب مشتریان',
  'supplier-aging': 'سن بدهی تأمین‌کنندگان',
  'customer-due': 'فاکتورهای فروش سررسیدگذشته/نزدیک سررسید',
  'supplier-due': 'فاکتورهای خرید سررسیدگذشته/نزدیک سررسید',
  sales: 'فروش و سود ناخالص',
  purchases: 'خرید و هزینه',
  'cash-flow': 'گردش نقدی',
  'inventory-valuation': 'موجودی و ارزش انبار',
  'stock-movements': 'خلاصه‌ی گردش انبار',
  'tax-summary': 'خلاصه‌ی مالیات (اطلاع‌رسانی)',
}

const rangeReports: ReportKind[] = [
  'sales', 'purchases', 'cash-flow', 'stock-movements', 'tax-summary',
]

export default function ReportsPage() {
  const [kind, setKind] = useState<ReportKind>('customer-aging')
  const [fromJalali, setFromJalali] = useState(
    () => jalaliInputOf(new Date(Date.now() - 29 * 86400000)))
  const [toJalali, setToJalali] = useState(todayJalaliInput)
  const [groupBy, setGroupBy] = useState('day')
  const [withinDays, setWithinDays] = useState('7')
  const [data, setData] = useState<Any>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  function queryString() {
    const params = new URLSearchParams()
    if (rangeReports.includes(kind)) {
      const from = parseJalaliInput(fromJalali)
      const to = parseJalaliInput(toJalali)
      if (!from || !to)
        throw new Error('تاریخ جلالی معتبر نیست؛ به شکل ۱۴۰۵/۰۱/۱۵ وارد کنید.')
      params.set('from', from)
      params.set('to', to)
      if (kind === 'sales' || kind === 'purchases')
        params.set('groupBy', groupBy)
    }
    if (kind === 'customer-due' || kind === 'supplier-due')
      params.set('withinDays', withinDays || '7')
    const query = params.toString()
    return query ? `?${query}` : ''
  }

  async function load(reportKind = kind) {
    setLoading(true); setError('')
    try {
      const response = await apiFetch(
        `/api/v1/finance/reports/${reportKind}${queryString()}`)
      const body = await response.json().catch(() => null)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت گزارش ناموفق بود.')
      setData(body)
    } catch (err) {
      setError((err as Error).message)
      setData(null)
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    load('customer-aging')
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  function selectKind(next: ReportKind) {
    setKind(next)
    setGroupBy(next === 'purchases' ? 'supplier' : 'day')
    setData(null)
  }

  async function downloadCsv() {
    setError('')
    try {
      const response = await apiFetch(
        `/api/v1/finance/reports/${kind}.csv${queryString()}`)
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'خروجی CSV ناموفق بود.')
      }
      const blob = await response.blob()
      const url = URL.createObjectURL(blob)
      const link = document.createElement('a')
      link.href = url
      link.download = `${kind}.csv`
      link.click()
      URL.revokeObjectURL(url)
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <section className="page-content reports-page">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت مالی</div>
          <h1>گزارش‌های مالی و عملیاتی</h1>
          <p>
            سن طلب/بدهی، فروش و سود ناخالص، خرید، گردش نقدی، ارزش انبار
            و خلاصه‌ی مالیات؛ همه‌ی جمع‌ها سمت سرور از روی اسناد محاسبه
            می‌شوند.
          </p>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}

      <section className="table-card no-print">
        <div className="table-heading"><h2>انتخاب گزارش و پالایه</h2></div>
        <div className="report-filters">
          <label>گزارش
            <select value={kind}
              onChange={e => selectKind(e.target.value as ReportKind)}>
              {Object.entries(reportLabels).map(([value, label]) => (
                <option key={value} value={value}>{label}</option>
              ))}
            </select>
          </label>
          {rangeReports.includes(kind) && (
            <>
              <label>از تاریخ (جلالی)
                <input value={fromJalali} inputMode="numeric"
                  placeholder="۱۴۰۵/۰۱/۰۱"
                  onChange={e => setFromJalali(e.target.value)} />
              </label>
              <label>تا تاریخ (جلالی)
                <input value={toJalali} inputMode="numeric"
                  placeholder="۱۴۰۵/۰۱/۳۱"
                  onChange={e => setToJalali(e.target.value)} />
              </label>
            </>
          )}
          {(kind === 'sales' || kind === 'purchases') && (
            <label>گروه‌بندی
              <select value={groupBy}
                onChange={e => setGroupBy(e.target.value)}>
                <option value="day">روزانه</option>
                <option value="product">کالا</option>
                {kind === 'sales'
                  ? <option value="customer">مشتری</option>
                  : <option value="supplier">تأمین‌کننده</option>}
              </select>
            </label>
          )}
          {(kind === 'customer-due' || kind === 'supplier-due') && (
            <label>سررسید تا چند روز آینده
              <input type="number" min="0" max="365" value={withinDays}
                onChange={e => setWithinDays(e.target.value)} />
            </label>
          )}
          <div className="report-actions">
            <button className="primary-button" disabled={loading}
              onClick={() => load()}>
              {loading ? 'در حال دریافت…' : 'نمایش گزارش'}
            </button>
            <button className="secondary-button" onClick={downloadCsv}>
              خروجی CSV
            </button>
            <button className="secondary-button"
              onClick={() => window.print()}>
              چاپ
            </button>
          </div>
        </div>
      </section>

      {data && (
        <section className="table-card">
          <div className="table-heading">
            <h2>{reportLabels[kind]}</h2>
            <span>
              {data.from && data.to
                ? `${formatJalali(data.from)} تا ${formatJalali(data.to)}`
                : data.asOf
                  ? `تا تاریخ ${formatJalali(data.asOf)}` : ''}
            </span>
          </div>
          <ReportBody kind={kind} data={data} />
        </section>
      )}
    </section>
  )
}

function Table({ headers, rows, totals }: {
  headers: string[]
  rows: (string | number)[][]
  totals?: (string | number)[]
}) {
  return (
    <div className="table-wrap"><table>
      <thead><tr>{headers.map(h => <th key={h}>{h}</th>)}</tr></thead>
      <tbody>
        {rows.length === 0
          ? <tr><td colSpan={headers.length} className="empty-state">
              داده‌ای برای این گزارش وجود ندارد.
            </td></tr>
          : rows.map((row, index) => (
            <tr key={index}>
              {row.map((cell, cellIndex) => (
                <td key={cellIndex}>
                  {typeof cell === 'number' ? money(cell) : cell}
                </td>
              ))}
            </tr>
          ))}
        {totals && (
          <tr className="totals-row">
            {totals.map((cell, index) => (
              <td key={index}>
                <strong>
                  {typeof cell === 'number' ? money(cell) : cell}
                </strong>
              </td>
            ))}
          </tr>
        )}
      </tbody>
    </table></div>
  )
}

function ReportBody({ kind, data }: { kind: ReportKind; data: Any }) {
  if (kind === 'customer-aging' || kind === 'supplier-aging') {
    const party = kind === 'customer-aging' ? 'مشتری' : 'تأمین‌کننده'
    const row = (r: Any) => [
      `${r.partyCode} — ${r.partyName}`, r.current, r.days1To30,
      r.days31To60, r.days61To90, r.over90, r.totalOpen,
      r.overdueTotal, r.openInvoiceCount, r.unappliedCredit, r.balance,
    ]
    return (
      <>
        <p className="report-note">
          سن بر اساس تاریخ سررسید فاکتور باز است و
          پیش‌دریافت/پیش‌پرداخت مصرف‌نشده جدا از سطل‌ها نشان داده
          می‌شود تا سن واقعی فاکتورها گم نشود.
        </p>
        <Table
          headers={[party, 'سررسیدنشده', '۱ تا ۳۰ روز', '۳۱ تا ۶۰ روز',
            '۶۱ تا ۹۰ روز', 'بیش از ۹۰ روز', 'جمع مانده‌ی باز',
            'سررسیدگذشته', 'فاکتور باز', 'پیش‌دریافت/پیش‌پرداخت',
            'مانده‌ی کل']}
          rows={data.rows.map(row)} totals={row(data.totals)} />
      </>
    )
  }
  if (kind === 'customer-due' || kind === 'supplier-due') {
    const party = kind === 'customer-due' ? 'مشتری' : 'تأمین‌کننده'
    return (
      <Table
        headers={[party, 'شماره فاکتور', 'سررسید', 'سن (روز)', 'سطل سن',
          'جمع فاکتور', 'پرداخت‌شده', 'مانده']}
        rows={data.items.map((r: Any) => [
          `${r.partyCode} — ${r.partyName}`, r.invoiceNumber,
          formatJalali(r.dueDate), r.ageDays, r.bucket, r.grandTotal,
          r.amountPaid, r.amountRemaining,
        ])}
        totals={['جمع مانده', '', '', '', '', '', '',
          data.totalRemaining]} />
    )
  }
  if (kind === 'sales') {
    const row = (r: Any) => [
      data.groupBy === 'day' ? formatJalali(r.label) : r.label,
      r.documentCount, r.quantity, r.gross, r.discount, r.tax,
      r.grandTotal, r.returns, r.net,
    ]
    return (
      <>
        <div className="report-summary">
          <span>فروش خالص بدون مالیات: <strong>
            {money(data.netSalesExcludingTax)} تومان</strong></span>
          <span>بهای تمام‌شده‌ی خالص: <strong>
            {money(data.netCostOfGoodsSold)} تومان</strong></span>
          <span>سود ناخالص{data.grossProfitIncomplete
            ? ' (ناقص؛ بخشی از کالا بهای بچ ندارد)' : ''}: <strong>
            {money(data.grossProfit)} تومان</strong></span>
          <span>حاشیه‌ی سود ناخالص: <strong>
            {data.grossMarginPercent === null
              ? '—' : `${money(data.grossMarginPercent)}٪`}</strong></span>
          {data.grossProfitIncomplete && (
            <span>مقدار بدون بهای تمام‌شده: <strong>
              {money(data.unknownCostQuantity)}</strong></span>
          )}
        </div>
        <Table
          headers={['گروه', 'تعداد فاکتور', 'مقدار', 'فروش ناخالص',
            'تخفیف', 'مالیات', 'جمع فاکتورها', 'بستانکاری مرجوعی',
            'فروش خالص']}
          rows={data.rows.map(row)} totals={row(data.totals)} />
      </>
    )
  }
  if (kind === 'purchases') {
    const row = (r: Any) => [
      data.groupBy === 'day' ? formatJalali(r.label) : r.label,
      r.documentCount, r.quantity, r.gross, r.discount, r.tax,
      r.grandTotal, r.creditNotes, r.returnCredits, r.net,
    ]
    return (
      <>
        <Table
          headers={['گروه', 'تعداد فاکتور', 'مقدار', 'خرید ناخالص',
            'تخفیف', 'مالیات', 'جمع فاکتورها', 'سندهای برگشتی',
            'بستانکاری برگشت کالا', 'خرید خالص']}
          rows={data.rows.map(row)} totals={row(data.totals)} />
        <h3 className="report-subtitle">هزینه‌ی دوره بر اساس دسته</h3>
        <Table headers={['دسته‌بندی', 'مبلغ', 'تعداد سند']}
          rows={data.expensesByCategory.map((r: Any) => [
            r.categoryName, r.amount, r.documentCount])} />
        <h3 className="report-subtitle">درآمد متفرقه‌ی دوره بر اساس دسته</h3>
        <Table headers={['دسته‌بندی', 'مبلغ', 'تعداد سند']}
          rows={data.incomeByCategory.map((r: Any) => [
            r.categoryName, r.amount, r.documentCount])} />
      </>
    )
  }
  if (kind === 'cash-flow') {
    return (
      <>
        <div className="report-summary">
          <span>مانده‌ی آغاز دوره: <strong>
            {money(data.openingBalance)} تومان</strong></span>
          <span>ورودی: <strong>{money(data.inflow)} تومان</strong></span>
          <span>خروجی: <strong>{money(data.outflow)} تومان</strong></span>
          <span>خالص گردش نقدی: <strong>
            {money(data.netCashFlow)} تومان</strong></span>
          <span>خالص انتقال بین حساب‌ها: <strong>
            {money(data.transfersNet)} تومان</strong></span>
          <span>افتتاحیه‌های دوره: <strong>
            {money(data.openingDocuments)} تومان</strong></span>
          <span>مانده‌ی پایان دوره: <strong>
            {money(data.closingBalance)} تومان</strong></span>
        </div>
        <p className="report-note">
          انتقال بین حساب‌های خود شرکت گردش نقدی نیست و در خالص گردش
          نمی‌آید.
        </p>
        <Table headers={['نوع ردیف دفتر', 'ورودی', 'خروجی', 'خالص',
            'تعداد ردیف']}
          rows={data.byType.map((r: Any) => [
            r.entryTypeLabel, r.inflow, r.outflow, r.net, r.entryCount])} />
        <h3 className="report-subtitle">هزینه بر اساس دسته (از دفتر)</h3>
        <Table headers={['دسته‌بندی', 'مبلغ', 'تعداد ردیف']}
          rows={data.expensesByCategory.map((r: Any) => [
            r.categoryName, r.amount, r.documentCount])} />
        <h3 className="report-subtitle">درآمد متفرقه بر اساس دسته (از دفتر)</h3>
        <Table headers={['دسته‌بندی', 'مبلغ', 'تعداد ردیف']}
          rows={data.incomeByCategory.map((r: Any) => [
            r.categoryName, r.amount, r.documentCount])} />
      </>
    )
  }
  if (kind === 'inventory-valuation') {
    return (
      <>
        <p className="report-note">
          ارزش موجودی با بهای واحد بچ محاسبه شده است؛ روش ارزش‌گذاری
          (FIFO/میانگین موزون) هنوز تصمیم نهایی نیست و این عدد برآورد
          مدیریتی است. بچ بدون بهای واحد در جمع نمی‌آید
          ({money(data.unknownCostQuantity)} واحد در
          {' '}{money(data.unknownCostRowCount)} ردیف).
        </p>
        <div className="report-summary">
          <span>ارزش کل انبار: <strong>
            {money(data.totalValue)} تومان</strong></span>
          {data.byWarehouse.map((r: Any) => (
            <span key={r.categoryId}>{r.categoryName}: <strong>
              {money(r.amount)} تومان</strong></span>
          ))}
        </div>
        <Table
          headers={['انبار', 'کالا', 'بچ', 'انقضا', 'موجودی فیزیکی',
            'رزروشده', 'بهای واحد بچ', 'ارزش']}
          rows={data.rows.map((r: Any) => [
            `${r.warehouseCode} — ${r.warehouseName}`,
            `${r.productCode} — ${r.productName}`, r.batchCode,
            formatJalali(r.expiryDate),
            `${money(r.quantity)} ${r.unit}`, r.reservedQuantity,
            r.unitCost === null ? 'ثبت نشده' : r.unitCost,
            r.value === null ? '—' : r.value,
          ])}
          totals={['جمع کل', '', '', '', '', '', '', data.totalValue]} />
      </>
    )
  }
  if (kind === 'stock-movements') {
    return (
      <>
        <Table headers={['نوع گردش', 'جهت', 'تعداد گردش', 'مقدار کل']}
          rows={data.byType.map((r: Any) => [
            r.movementTypeLabel, r.direction, r.movementCount,
            r.totalQuantity])} />
        <h3 className="report-subtitle">گردش به تفکیک کالا</h3>
        <Table headers={['کالا', 'واحد', 'ورود', 'خروج', 'خالص']}
          rows={data.byProduct.map((r: Any) => [
            `${r.productCode} — ${r.productName}`, r.unit,
            r.inQuantity, r.outQuantity, r.netQuantity])} />
      </>
    )
  }
  // tax-summary
  return (
    <>
      <p className="report-note">{data.note}</p>
      <Table headers={['شرح', 'مبلغ (تومان)']} rows={[
        ['مالیات فروش', data.salesTax],
        ['مالیات مرجوعی فروش', data.salesReturnTax],
        ['مالیات وصولی خالص', data.collectedNet],
        ['مالیات خرید', data.purchaseTax],
        ['مالیات سند برگشتی خرید', data.purchaseCreditNoteTax],
        ['مالیات برگشت کالا به تأمین‌کننده', data.purchaseReturnTax],
        ['مالیات پرداختی خالص', data.paidNet],
        ['برآورد خالص مالیات (اطلاع‌رسانی)', data.netTaxEstimate],
      ]} />
    </>
  )
}
