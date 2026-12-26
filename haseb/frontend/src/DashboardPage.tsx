import { useEffect, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import {
  formatJalali, jalaliInputOf, parseJalaliInput, todayJalaliInput,
} from './jalali'

// داشبورد مدیریتی و هشدارهای مالی فاز C (سند طراحی finance-reports-fa
// بخش ۶). همه‌ی شاخص‌ها سمت سرور از همان تعریف‌های گزارش‌های فاز B
// محاسبه می‌شوند؛ این صفحه فقط کارت شاخص، نمودار روزانه‌ی سبک (SVG بدون
// وابستگی سنگین)، هشدارها و پیوند به گزارش/صفحه‌ی مربوط را نشان می‌دهد.

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 })
    .format(value ?? 0)

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Any = any

type Period = 'today' | 'week' | 'month' | 'custom'

const periodLabels: Record<Period, string> = {
  today: 'امروز',
  week: '۷ روز اخیر',
  month: 'ماه جلالی جاری',
  custom: 'بازه‌ی انتخابی',
}

export type DashboardTarget =
  | 'reports' | 'treasury' | 'inventory' | 'orders' | 'purchasing'
  | 'finance'

function KpiCard(props: {
  title: string; value: number; hint?: string; danger?: boolean
  onClick?: () => void
}) {
  return (
    <article className="stat-card"
      style={props.onClick ? { cursor: 'pointer' } : undefined}
      onClick={props.onClick}
      title={props.onClick ? 'مشاهده‌ی جزئیات' : undefined}>
      <div>
        <span>{props.title}</span>
        <strong style={props.danger && props.value > 0
          ? { color: '#c0392b' } : undefined}>
          {money(props.value)}
        </strong>
        {props.hint && <small style={{ display: 'block', color: '#9699aa' }}>
          {props.hint}
        </small>}
      </div>
    </article>
  )
}

// نمودار میله‌ای روزانه‌ی فروش و دریافت با SVG خالص؛ مقیاس از بیشینه‌ی
// همان سری سرور می‌آید و هیچ جمعی در مرورگر حساب نمی‌شود.
function DailyChart({ series }: { series: Any[] }) {
  if (!series || series.length === 0)
    return <div className="empty-state">داده‌ای برای نمودار این دوره نیست.</div>
  const max = Math.max(1, ...series.map(p =>
    Math.max(Math.abs(p.sales), Math.abs(p.receipts))))
  const width = 720
  const height = 220
  const pad = 28
  const slot = (width - pad * 2) / series.length
  const barWidth = Math.max(2, Math.min(14, slot / 2 - 2))
  const zeroY = height - pad
  const scale = (height - pad * 2) / max
  return (
    <div style={{ overflowX: 'auto' }}>
      <svg viewBox={`0 0 ${width} ${height}`} width="100%"
        role="img" aria-label="نمودار روزانه فروش و دریافت"
        style={{ minWidth: 480 }}>
        <line x1={pad} y1={zeroY} x2={width - pad} y2={zeroY}
          stroke="#d9dce8" />
        {series.map((point, index) => {
          const x = pad + index * slot + slot / 2
          const salesHeight = Math.abs(point.sales) * scale
          const receiptsHeight = Math.abs(point.receipts) * scale
          return (
            <g key={point.date}>
              <rect x={x - barWidth - 1}
                y={point.sales >= 0 ? zeroY - salesHeight : zeroY}
                width={barWidth} height={Math.max(1, salesHeight)}
                fill="#685bdd" rx={2}>
                <title>{`${formatJalali(point.date)} — فروش ${money(point.sales)}`}</title>
              </rect>
              <rect x={x + 1}
                y={point.receipts >= 0 ? zeroY - receiptsHeight : zeroY}
                width={barWidth} height={Math.max(1, receiptsHeight)}
                fill="#2ea36b" rx={2}>
                <title>{`${formatJalali(point.date)} — دریافت ${money(point.receipts)}`}</title>
              </rect>
              {(series.length <= 14 || index % Math.ceil(series.length / 14) === 0) && (
                <text x={x} y={height - 8} textAnchor="middle"
                  fontSize="10" fill="#9699aa">
                  {formatJalali(point.date).slice(5)}
                </text>
              )}
            </g>
          )
        })}
      </svg>
      <div className="alert-summary">
        <span className="alert-count-chip">
          <i style={{ display: 'inline-block', width: 10, height: 10,
            background: '#685bdd', borderRadius: 2, marginInlineEnd: 5 }} />
          فروش خالص روزانه
        </span>
        <span className="alert-count-chip">
          <i style={{ display: 'inline-block', width: 10, height: 10,
            background: '#2ea36b', borderRadius: 2, marginInlineEnd: 5 }} />
          دریافت از مشتری روزانه
        </span>
      </div>
    </div>
  )
}

// پنل هشدارهای مالی؛ هم در داشبورد و هم کنار پنل هشدارهای انبار نشان
// داده می‌شود تا هشدارها یکجا دیده شوند. آستانه‌ی مانده‌ی پایین و بازه‌ی
// چک نزدیک سررسید در همین پنل قابل تنظیم است.
export function FinanceAlertsPanel(props: {
  onNavigate?: (target: DashboardTarget) => void
}) {
  const [report, setReport] = useState<Any>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)
  const [chequeDays, setChequeDays] = useState('7')
  const [lowThreshold, setLowThreshold] = useState('0')
  const [typeFilter, setTypeFilter] = useState('')

  async function load() {
    setLoading(true); setError('')
    try {
      const params = new URLSearchParams()
      if (chequeDays !== '') params.set('chequeDueSoonDays', chequeDays)
      if (lowThreshold !== '')
        params.set('lowBalanceThreshold', lowThreshold)
      const response = await apiFetch(
        `/api/v1/finance/alerts?${params.toString()}`)
      const body = await response.json().catch(() => null)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت هشدارهای مالی ناموفق بود.')
      setReport(body)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    load()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const alerts: Any[] = (report?.alerts ?? [])
    .filter((a: Any) => !typeFilter || a.type === typeFilter)

  function targetOf(alert: Any): DashboardTarget {
    if (alert.type === 'OverdueCustomerInvoice') return 'reports'
    if (alert.type === 'OverdueSupplierInvoice') return 'reports'
    return 'treasury'
  }

  return (
    <section className="table-card" id="finance-alerts">
      <div className="table-heading">
        <div>
          <h2>هشدارهای مالی</h2>
          <span>
            فاکتور سررسیدگذشته، چک نزدیک/گذشته از سررسید و مانده‌ی
            پایین/منفی حساب خزانه.
          </span>
        </div>
        <div className="table-actions">
          <label>چک تا چند روز آینده
            <input type="number" min="0" max="365" value={chequeDays}
              style={{ width: 64, marginInlineStart: 6 }}
              onChange={e => setChequeDays(e.target.value)} />
          </label>
          <label>آستانه‌ی مانده‌ی پایین
            <input type="number" value={lowThreshold}
              style={{ width: 110, marginInlineStart: 6 }}
              onChange={e => setLowThreshold(e.target.value)} />
          </label>
          <select aria-label="فیلتر نوع هشدار مالی" value={typeFilter}
            onChange={e => setTypeFilter(e.target.value)}>
            <option value="">همه هشدارها</option>
            {report && Object.entries(report.countsByType as Record<string, number>)
              .map(([type, count]) => (
                <option key={type} value={type}>
                  {alertTypeLabel(type)} ({money(count)})
                </option>
              ))}
          </select>
          <button className="refresh-button" title="به‌روزرسانی هشدارهای مالی"
            onClick={() => load()}>↻</button>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {report && (
        <div className="alert-summary">
          <span className="severity-badge severity-critical">
            بحرانی: {money(report.countsBySeverity.critical ?? 0)}
          </span>
          <span className="severity-badge severity-warning">
            هشدار: {money(report.countsBySeverity.warning ?? 0)}
          </span>
          <span className="severity-badge severity-info">
            اطلاع: {money(report.countsBySeverity.info ?? 0)}
          </span>
          <span className="alert-count-chip">
            طلب سررسیدگذشته: {money(report.overdueReceivablesTotal)}
          </span>
          <span className="alert-count-chip">
            بدهی سررسیدگذشته: {money(report.overduePayablesTotal)}
          </span>
          <span className="alert-count-chip">
            چک‌های باز نزدیک سررسید: {money(report.openChequesDueSoonTotal)}
          </span>
        </div>
      )}
      {loading && !report
        ? <div className="empty-state">در حال دریافت هشدارهای مالی…</div>
        : !report || report.alerts.length === 0
          ? <div className="empty-state">
              <strong>هشدار مالی وجود ندارد</strong>
              <span>سررسید فاکتورها، چک‌ها و مانده‌ی حساب‌ها در وضعیت عادی‌اند.</span>
            </div>
          : alerts.length === 0
            ? <div className="empty-state">هشداری از این نوع وجود ندارد.</div>
            : (
              <div className="table-wrap"><table>
                <thead><tr>
                  <th>شدت</th><th>نوع هشدار</th><th>شرح</th>
                  <th>مبلغ / موعد</th><th>عملیات</th>
                </tr></thead>
                <tbody>{alerts.map((alert: Any, index: number) => (
                  <tr key={`${alert.type}-${alert.invoiceId ?? ''}-${alert.chequeId ?? ''}-${alert.treasuryAccountId ?? ''}-${index}`}>
                    <td><span className={`severity-badge severity-${alert.severity}`}>
                      {alert.severityLabel}
                    </span></td>
                    <td>{alert.typeLabel}</td>
                    <td><strong>{alert.title}</strong><br />
                      <span>{alert.message}</span></td>
                    <td>
                      {alert.amount !== null && alert.amount !== undefined
                        ? money(alert.amount) : '—'}
                      {alert.dueDate && <><br /><small>
                        سررسید {formatJalali(alert.dueDate)}
                        {alert.daysOverdue
                          ? `، ${money(alert.daysOverdue)} روز گذشته`
                          : alert.daysToDue !== null
                              && alert.daysToDue !== undefined
                            ? `، ${money(alert.daysToDue)} روز مانده` : ''}
                      </small></>}
                    </td>
                    <td>{props.onNavigate && (
                      <button className="text-button"
                        onClick={() => props.onNavigate!(targetOf(alert))}>
                        مشاهده
                      </button>
                    )}</td>
                  </tr>
                ))}</tbody>
              </table></div>
            )}
    </section>
  )
}

function alertTypeLabel(type: string): string {
  return {
    OverdueCustomerInvoice: 'فاکتور فروش سررسیدگذشته',
    OverdueSupplierInvoice: 'فاکتور خرید سررسیدگذشته',
    ChequeDueSoon: 'چک نزدیک سررسید',
    ChequeOverdue: 'چک سررسیدگذشته',
    LowTreasuryBalance: 'مانده‌ی پایین حساب خزانه',
    NegativeTreasuryBalance: 'مانده‌ی منفی حساب خزانه',
  }[type] ?? type
}

export default function DashboardPage(props: {
  onNavigate: (target: DashboardTarget) => void
}) {
  const [period, setPeriod] = useState<Period>('month')
  const [fromJalali, setFromJalali] = useState(
    () => jalaliInputOf(new Date(Date.now() - 29 * 86400000)))
  const [toJalali, setToJalali] = useState(todayJalaliInput)
  const [data, setData] = useState<Any>(null)
  const [reconciliation, setReconciliation] = useState<Any>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  async function load(nextPeriod = period) {
    setLoading(true); setError('')
    try {
      const params = new URLSearchParams({ period: nextPeriod })
      if (nextPeriod === 'custom') {
        const from = parseJalaliInput(fromJalali)
        const to = parseJalaliInput(toJalali)
        if (!from || !to)
          throw new Error('تاریخ جلالی معتبر نیست؛ به شکل ۱۴۰۵/۰۱/۱۵ وارد کنید.')
        params.set('from', from)
        params.set('to', to)
      }
      const response = await apiFetch(
        `/api/v1/finance/dashboard?${params.toString()}`)
      const body = await response.json().catch(() => null)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت داشبورد ناموفق بود.')
      setData(body)
    } catch (err) {
      setError((err as Error).message)
      setData(null)
    } finally {
      setLoading(false)
    }
  }

  async function loadReconciliation() {
    setError('')
    try {
      const response = await apiFetch('/api/v1/finance/reconciliation')
      const body = await response.json().catch(() => null)
      if (!response.ok)
        throw new Error(body?.error || 'مغایرت‌گیری ناموفق بود.')
      setReconciliation(body)
    } catch (err) {
      setError((err as Error).message)
    }
  }

  useEffect(() => {
    load('month')
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const go = props.onNavigate
  return (
    <section className="page-content dashboard-page">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت مالی</div>
          <h1>داشبورد مدیریتی</h1>
          <p>
            نقدینگی، طلب و بدهی، فروش و سود، هزینه و گردش نقدی؛ همه از
            همان تعریف‌های گزارش‌های مالی و سمت سرور محاسبه می‌شوند.
          </p>
        </div>
        <button className="refresh-button" title="به‌روزرسانی داشبورد"
          onClick={() => load()}>↻</button>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}

      <section className="table-card">
        <div className="table-heading"><h2>دوره‌ی شاخص‌ها</h2></div>
        <div className="report-filters">
          <label>دوره
            <select value={period}
              onChange={e => {
                const next = e.target.value as Period
                setPeriod(next)
                if (next !== 'custom') load(next)
              }}>
              {Object.entries(periodLabels).map(([value, label]) => (
                <option key={value} value={value}>{label}</option>
              ))}
            </select>
          </label>
          {period === 'custom' && (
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
              <button className="primary-button" disabled={loading}
                onClick={() => load('custom')}>
                {loading ? 'در حال دریافت…' : 'نمایش داشبورد'}
              </button>
            </>
          )}
          {data && <span>
            {data.periodLabel}: {formatJalali(data.from)} تا {formatJalali(data.to)}
          </span>}
        </div>
      </section>

      {loading && !data
        ? <div className="empty-state">در حال دریافت شاخص‌های داشبورد…</div>
        : !data
          ? <div className="empty-state">
              <strong>شاخصی برای نمایش نیست</strong>
              <span>دوره را عوض کنید یا دوباره تلاش کنید.</span>
            </div>
          : (
            <>
              <section className="stats-grid">
                <KpiCard title="نقدینگی کل (حساب‌های فعال)"
                  value={data.totalTreasuryBalance}
                  hint={`صندوق ${money(data.cashBalance)} — بانک ${money(data.bankBalance)}`}
                  onClick={() => go('treasury')} />
                <KpiCard title="طلب مشتریان (فاکتورهای باز)"
                  value={data.receivablesTotal}
                  hint={`${money(data.receivablesOpenInvoiceCount)} فاکتور باز — پیش‌دریافت مصرف‌نشده ${money(data.customerUnappliedCredit)}`}
                  onClick={() => go('reports')} />
                <KpiCard title="طلب سررسیدگذشته" danger
                  value={data.receivablesOverdue}
                  onClick={() => go('reports')} />
                <KpiCard title="بدهی تأمین‌کنندگان (فاکتورهای باز)"
                  value={data.payablesTotal}
                  hint={`${money(data.payablesOpenInvoiceCount)} فاکتور باز — پیش‌پرداخت ${money(data.supplierPrepayments)}`}
                  onClick={() => go('reports')} />
                <KpiCard title="بدهی سررسیدگذشته" danger
                  value={data.payablesOverdue}
                  onClick={() => go('reports')} />
                <KpiCard title="ارزش موجودی انبار"
                  value={data.inventoryValue}
                  hint={data.inventoryUnknownCostRowCount > 0
                    ? `${money(data.inventoryUnknownCostRowCount)} ردیف بدون بهای واحد در جمع نیامده است`
                    : 'با بهای واحد بچ'}
                  onClick={() => go('reports')} />
              </section>

              <section className="stats-grid">
                <KpiCard title={`فروش خالص ${data.periodLabel}`}
                  value={data.periodSales}
                  hint={`${money(data.periodSalesInvoiceCount)} فاکتور — بدون مالیات ${money(data.periodSalesExcludingTax)}`}
                  onClick={() => go('reports')} />
                <KpiCard title={`سود ناخالص ${data.periodLabel}`}
                  value={data.periodGrossProfit}
                  hint={`${data.periodGrossMarginPercent !== null
                    && data.periodGrossMarginPercent !== undefined
                    ? `حاشیه‌ی سود ${money(data.periodGrossMarginPercent)}٪` : 'حاشیه‌ی سود نامشخص'}${data.periodGrossProfitIncomplete ? ' — ناقص (ردیف بدون بهای تمام‌شده)' : ''}`}
                  onClick={() => go('reports')} />
                <KpiCard title={`خرید ${data.periodLabel}`}
                  value={data.periodPurchases}
                  onClick={() => go('reports')} />
                <KpiCard title={`دریافت از مشتری ${data.periodLabel}`}
                  value={data.periodReceipts}
                  onClick={() => go('treasury')} />
                <KpiCard title={`پرداخت به تأمین‌کننده ${data.periodLabel}`}
                  value={data.periodPayments}
                  onClick={() => go('treasury')} />
                <KpiCard title={`هزینه ${data.periodLabel}`}
                  value={data.periodExpenses}
                  hint={`درآمد متفرقه ${money(data.periodOtherIncome)}`}
                  onClick={() => go('reports')} />
                <KpiCard title={`گردش نقدی خالص ${data.periodLabel}`}
                  value={data.periodNetCashFlow}
                  onClick={() => go('reports')} />
                <KpiCard title="فروش امروز" value={data.salesToday}
                  hint={`فروش ماه جلالی جاری ${money(data.salesThisMonth)}`}
                  onClick={() => go('reports')} />
                <KpiCard title="سود ناخالص ماه جلالی جاری"
                  value={data.grossProfitThisMonth}
                  hint={`هزینه‌ی ماه ${money(data.expensesThisMonth)} — گردش نقدی خالص ماه ${money(data.netCashFlowThisMonth)}${data.grossProfitThisMonthIncomplete ? ' — سود ناقص' : ''}`}
                  onClick={() => go('reports')} />
              </section>

              <section className="stats-grid">
                <KpiCard title="سفارش‌های در انتظار"
                  value={data.pendingOrders.count}
                  hint={`مبلغ ${money(data.pendingOrders.totalAmount)}`}
                  onClick={() => go('orders')} />
                <KpiCard title="سفارش‌های خرید در انتظار"
                  value={data.pendingPurchaseOrders.count}
                  hint={`مبلغ ${money(data.pendingPurchaseOrders.totalAmount)}`}
                  onClick={() => go('purchasing')} />
                <KpiCard title="هشدار کم‌موجودی" danger
                  value={data.lowStockAlertCount}
                  hint={`نزدیک انقضا ${money(data.nearExpiryAlertCount)} — منقضی ${money(data.expiredAlertCount)} — همه‌ی هشدارهای انبار ${money(data.inventoryAlertCount)}`}
                  onClick={() => go('inventory')} />
                <KpiCard title="هشدارهای مالی" danger
                  value={data.financeAlertCount}
                  hint={`بحرانی ${money(data.financeCriticalAlertCount)}`} />
              </section>

              <section className="table-card">
                <div className="table-heading">
                  <div>
                    <h2>فروش و دریافت روزانه</h2>
                    <span>{data.periodLabel} — {formatJalali(data.from)} تا {formatJalali(data.to)}</span>
                  </div>
                </div>
                <DailyChart series={data.dailySeries} />
              </section>

              <section className="table-card">
                <div className="table-heading">
                  <div>
                    <h2>مانده‌ی حساب‌های خزانه</h2>
                    <span>مانده همیشه جمع ردیف‌های دفتر همان حساب است.</span>
                  </div>
                  <button className="text-button"
                    onClick={() => go('treasury')}>
                    خزانه‌داری و دفتر اسناد
                  </button>
                </div>
                {data.accounts.length === 0
                  ? <div className="empty-state">حساب خزانه‌ای ثبت نشده است.</div>
                  : (
                    <div className="table-wrap"><table>
                      <thead><tr>
                        <th>حساب</th><th>نوع</th><th>وضعیت</th><th>مانده</th>
                      </tr></thead>
                      <tbody>{data.accounts.map((account: Any) => (
                        <tr key={account.accountId}>
                          <td>{account.code} — {account.name}
                            {account.isDefault ? ' (پیش‌فرض)' : ''}</td>
                          <td>{account.typeLabel}</td>
                          <td>{account.isActive ? 'فعال' : 'غیرفعال'}</td>
                          <td style={account.balance < 0
                            ? { color: '#c0392b', fontWeight: 700 }
                            : undefined}>
                            {money(account.balance)}
                          </td>
                        </tr>
                      ))}</tbody>
                    </table></div>
                  )}
              </section>
            </>
          )}

      {hasPermission('finance.alerts.view') && (
        <FinanceAlertsPanel onNavigate={go} />
      )}

      <section className="table-card">
        <div className="table-heading">
          <div>
            <h2>مغایرت‌گیری مالی</h2>
            <span>
              آشتی دفتر خزانه، مانده‌ی مشتری/تأمین‌کننده و جمع گزارش‌ها
              با داشبورد؛ اختلاف غیرصفر یعنی باگ.
            </span>
          </div>
          <button className="secondary-button"
            onClick={loadReconciliation}>
            اجرای مغایرت‌گیری
          </button>
        </div>
        {reconciliation && (
          <>
            <div className="alert-summary">
              <span className={`severity-badge severity-${reconciliation.allOk ? 'info' : 'critical'}`}>
                {reconciliation.allOk
                  ? 'همه‌ی بررسی‌ها آشتی دارند'
                  : 'مغایرت پیدا شد'}
              </span>
            </div>
            <div className="table-wrap"><table>
              <thead><tr>
                <th>بررسی</th><th>مقدار مرجع</th><th>مقدار محاسبه‌شده</th>
                <th>اختلاف</th><th>وضعیت</th>
              </tr></thead>
              <tbody>{reconciliation.checks.map((check: Any) => (
                <tr key={check.code}>
                  <td><strong>{check.title}</strong><br />
                    <small>{check.note}</small></td>
                  <td>{money(check.expected)}</td>
                  <td>{money(check.actual)}</td>
                  <td>{money(check.difference)}</td>
                  <td><span className={`severity-badge severity-${check.ok ? 'info' : 'critical'}`}>
                    {check.ok ? 'آشتی' : 'مغایرت'}
                  </span></td>
                </tr>
              ))}</tbody>
            </table></div>
          </>
        )}
      </section>
    </section>
  )
}
