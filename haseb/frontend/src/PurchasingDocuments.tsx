import { useEffect, useRef, useState } from 'react'
import { apiFetch, hasPermission } from './api'

// رسید خرید، فاکتور خرید و تطبیق سه‌جانبه (فاز B خرید و تأمین‌کنندگان؛
// سند طراحی docs/design/purchasing-suppliers-fa.md). سرور مرجع نهایی
// دسترسی و جمع‌هاست؛ مخفی‌کردن دکمه جای بررسی سمت سرور را نمی‌گیرد و
// خطای فارسی سرور همان‌طور که هست نشان داده می‌شود. کلید ضدتکرار هر
// ارسال در همان تلاش ثابت می‌ماند تا پاسخ گم‌شده سند دوم نسازد.

export type PurchaseOrderLite = {
  id: number; orderNumber: string; supplierId: number
  supplierName?: string | null; warehouseId: number
  warehouseName?: string | null; status: string; statusLabel: string
  lines: {
    id: number; productId: number
    productCode?: string | null; productName?: string | null
    baseUnit?: string | null
    trackBatch?: boolean | null; trackExpiry?: boolean | null
    quantity: number; unit: string; conversionFactorToBase: number
    baseQuantity: number; unitCost: number; baseUnitCost: number
    receivedQuantity: number; remainingQuantity: number
  }[]
}

export type WarehouseLite = {
  id: number; code: string; name: string; type: string; isActive: boolean
}

type ReceiptLine = {
  id: number; purchaseOrderLineId?: number | null; productId: number
  productCode?: string | null; productName?: string | null
  baseUnit?: string | null
  quantity: number; unit: string; baseQuantity: number
  rejectedQuantity: number; rejectedBaseQuantity: number
  rejectedDisposition: string; rejectedDispositionLabel: string
  rejectionReason?: string | null
  warehouseName?: string | null; warehouseType?: string | null
  batchCode?: string | null; expiryDate?: string | null
  unitCost: number; baseUnitCost: number; orderedBaseUnitCost: number
  costVarianceAmount: number
  invoicedBaseQuantity: number; remainingToInvoiceBaseQuantity: number
}

type Receipt = {
  id: number; receiptNumber: string
  purchaseOrderId?: number | null; orderNumber?: string | null
  supplierId: number; supplierName?: string | null
  warehouseName?: string | null; receiptDate: string
  notes?: string | null; isOverReceipt: boolean
  overReceiptReason?: string | null; withoutOrderReason?: string | null
  acceptedBaseQuantity: number; rejectedBaseQuantity: number
  createdAt: string; lines: ReceiptLine[]
}

type InvoiceLine = {
  id: number; purchaseReceiptLineId?: number | null
  receiptNumber?: string | null; productId: number
  productCode?: string | null; productName?: string | null
  baseUnit?: string | null
  quantity: number; unit: string; baseQuantity: number
  unitCost: number; baseUnitCost: number; discountPercent: number
  taxRatePercent: number; lineTotal: number
  orderedBaseQuantity: number; receivedBaseQuantity: number
  invoicedBaseQuantity: number; quantityVariance: number
  orderedBaseUnitCost: number; unitCostVariancePercent: number
  hasVariance: boolean
}

type Invoice = {
  id: number; invoiceNumber: string; documentType: string
  documentTypeLabel: string; supplierId: number
  supplierName?: string | null; purchaseOrderId?: number | null
  orderNumber?: string | null; supplierInvoiceNumber: string
  issueDate: string; dueDate: string; paymentTermsDays: number
  status: string; statusLabel: string
  matchStatus: string; matchStatusLabel: string
  priceTolerancePercent: number; matchExceptionReason?: string | null
  subtotal: number; discountTotal: number; taxTotal: number
  grandTotal: number; reversalOfInvoiceId?: number | null
  reversalReason?: string | null; createdAt: string
  amountPaid: number; amountRemaining: number
  paymentStatus: string; paymentStatusLabel: string; isOverdue: boolean
  lines: InvoiceLine[]
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 })
    .format(value || 0)
const dateLabel = (value?: string | null) =>
  value ? new Date(value).toLocaleDateString('fa-IR') : '—'

async function readBody(response: Response) {
  return response.json().catch(() => null)
}

function newKey(prefix: string) {
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`
}

// ---- فرم رسید خرید از جزئیات سفارش خرید ----

type ReceiptLineForm = {
  include: boolean; quantity: string; unitCost: string
  batchCode: string; productionDate: string; expiryDate: string
  warehouseId: string; rejectedQuantity: string
  rejectedDisposition: string; rejectionReason: string
}

export function ReceiptForm({ order, warehouses, onClose, onCreated }: {
  order: PurchaseOrderLite
  warehouses: WarehouseLite[]
  onClose: () => void
  onCreated: (order: PurchaseOrderLite, receiptNumber: string) => void
}) {
  const [receiptDate, setReceiptDate] = useState(
    () => new Date().toISOString().slice(0, 10))
  const [notes, setNotes] = useState('')
  const [overReceiptReason, setOverReceiptReason] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const keyRef = useRef(newKey('purchase-receipt'))
  const [forms, setForms] = useState<ReceiptLineForm[]>(() =>
    order.lines.map(line => ({
      include: line.remainingQuantity > 0,
      quantity: line.remainingQuantity > 0
        ? String(Math.round(
            (line.remainingQuantity / line.conversionFactorToBase) * 1000)
            / 1000)
        : '0',
      unitCost: String(line.unitCost),
      batchCode: '', productionDate: '', expiryDate: '',
      warehouseId: String(order.warehouseId),
      rejectedQuantity: '0', rejectedDisposition: 'NotReceived',
      rejectionReason: '',
    })))

  const destinations = warehouses.filter(w =>
    w.isActive && w.type !== 'Transit')
  const isOverReceipt = order.lines.some((line, index) => {
    const form = forms[index]
    return form.include
      && Number(form.quantity || 0) * line.conversionFactorToBase
        > line.remainingQuantity + 0.0005
  })

  function patch(index: number, changes: Partial<ReceiptLineForm>) {
    setForms(current => current.map((form, i) =>
      i === index ? { ...form, ...changes } : form))
  }

  async function submit(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError('')
    try {
      const lines = order.lines
        .map((line, index) => ({ line, form: forms[index] }))
        .filter(({ form }) => form.include)
        .map(({ line, form }) => ({
          purchaseOrderLineId: line.id,
          quantity: Number(form.quantity || 0),
          unit: line.unit,
          batchCode: line.trackBatch ? form.batchCode.trim() || null : null,
          productionDate: line.trackBatch && form.productionDate
            ? form.productionDate : null,
          expiryDate: line.trackBatch && form.expiryDate
            ? form.expiryDate : null,
          unitCost: form.unitCost === '' ? null : Number(form.unitCost),
          warehouseId: Number(form.warehouseId),
          rejectedQuantity: Number(form.rejectedQuantity || 0),
          rejectedDisposition: Number(form.rejectedQuantity || 0) > 0
            ? form.rejectedDisposition : null,
          rejectionReason: form.rejectionReason.trim() || null,
        }))
      if (lines.length === 0)
        throw new Error('دست‌کم یک ردیف رسید را انتخاب کنید.')
      const response = await apiFetch('/api/v1/purchase-receipts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          purchaseOrderId: order.id,
          receiptDate,
          lines,
          notes: notes.trim() || null,
          overReceiptReason: overReceiptReason.trim() || null,
          idempotencyKey: keyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ثبت رسید خرید ناموفق بود.')
      keyRef.current = newKey('purchase-receipt')
      onCreated(body.order as PurchaseOrderLite,
        body.receipt.receiptNumber as string)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  return (
    <form className="admin-form" onSubmit={submit}>
      <h2>ثبت رسید خرید برای سفارش {order.orderNumber}</h2>
      <p>مقدار باقی‌مانده‌ی هر ردیف پیش‌فرض آمده است؛ رسید جزئی هم ممکن
        است. مقدار ردشده جدا از پذیرفته ثبت می‌شود و وارد موجودی اصلی
        نمی‌شود. کالای منقضی فقط با دلیل به قرنطینه می‌رود.</p>
      {error && <div className="auth-error" role="alert">{error}</div>}
      <div className="admin-form-grid">
        <label>تاریخ رسید
          <input type="date" required value={receiptDate}
            onChange={e => setReceiptDate(e.target.value)} />
        </label>
        <label>یادداشت
          <input maxLength={1000} value={notes}
            onChange={e => setNotes(e.target.value)} />
        </label>
      </div>
      {order.lines.map((line, index) => {
        const form = forms[index]
        return (
          <div key={line.id} className="admin-form">
            <label>
              <input type="checkbox" checked={form.include}
                onChange={e => patch(index, { include: e.target.checked })} />
              {' '}{line.productCode} — {line.productName}
              {' '}(سفارش {money(line.baseQuantity)} {line.baseUnit}،
              دریافتی {money(line.receivedQuantity)}،
              باقی‌مانده {money(line.remainingQuantity)} {line.baseUnit})
            </label>
            {form.include && (
              <div className="admin-form-grid">
                <label>مقدار پذیرفته ({line.unit})
                  <input type="number" min="0" step="any" required
                    value={form.quantity}
                    onChange={e => patch(index, { quantity: e.target.value })} />
                </label>
                <label>بهای واقعی هر {line.unit} (تومان)
                  <input type="number" min="0" step="any"
                    value={form.unitCost}
                    onChange={e => patch(index, { unitCost: e.target.value })} />
                </label>
                {line.trackBatch && (
                  <label>کد بچ
                    <input required maxLength={100} value={form.batchCode}
                      onChange={e => patch(index, { batchCode: e.target.value })} />
                  </label>
                )}
                {line.trackBatch && (
                  <label>تاریخ تولید
                    <input type="date" value={form.productionDate}
                      onChange={e => patch(index,
                        { productionDate: e.target.value })} />
                  </label>
                )}
                {line.trackBatch && line.trackExpiry && (
                  <label>تاریخ انقضا
                    <input type="date" required value={form.expiryDate}
                      onChange={e => patch(index,
                        { expiryDate: e.target.value })} />
                  </label>
                )}
                <label>انبار مقصد
                  <select value={form.warehouseId}
                    onChange={e => patch(index,
                      { warehouseId: e.target.value })}>
                    {destinations.map(w => (
                      <option key={w.id} value={w.id}>
                        {w.name}{w.type === 'Quarantine' ? ' (قرنطینه)' : ''}
                      </option>
                    ))}
                  </select>
                </label>
                <label>مقدار ردشده ({line.unit})
                  <input type="number" min="0" step="any"
                    value={form.rejectedQuantity}
                    onChange={e => patch(index,
                      { rejectedQuantity: e.target.value })} />
                </label>
                {Number(form.rejectedQuantity || 0) > 0 && (
                  <label>سرنوشت مقدار ردشده
                    <select value={form.rejectedDisposition}
                      onChange={e => patch(index,
                        { rejectedDisposition: e.target.value })}>
                      <option value="NotReceived">
                        تحویل گرفته نشد (به تأمین‌کننده برگشت)
                      </option>
                      <option value="Quarantine">به قرنطینه رفت</option>
                    </select>
                  </label>
                )}
                <label>دلیل رد یا قرنطینه
                  <input maxLength={500} value={form.rejectionReason}
                    onChange={e => patch(index,
                      { rejectionReason: e.target.value })} />
                </label>
              </div>
            )}
          </div>
        )
      })}
      {isOverReceipt && (
        <div className="admin-form-grid">
          <label>دلیل بیش‌دریافت (مقدار رسید از سفارش بیشتر است)
            <input required maxLength={500} value={overReceiptReason}
              onChange={e => setOverReceiptReason(e.target.value)} />
          </label>
          {!hasPermission('purchase-orders.over-receive') && (
            <div className="auth-error">
              بیش‌دریافت دسترسی ویژه‌ی مدیر خرید می‌خواهد؛ سرور این رسید را
              رد می‌کند مگر مقدار را به سقف سفارش برگردانید.
            </div>
          )}
        </div>
      )}
      <div className="admin-actions">
        <button className="primary-button" disabled={saving}>
          {saving ? 'در حال ثبت…' : 'ثبت رسید و ورود به انبار'}
        </button>
        <button type="button" className="secondary-button" onClick={onClose}>
          انصراف
        </button>
      </div>
    </form>
  )
}

// ---- فهرست رسیدهای خرید ----

export function ReceiptsTab() {
  const [receipts, setReceipts] = useState<Receipt[]>([])
  const [selected, setSelected] = useState<Receipt | null>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  useEffect(() => {
    setLoading(true)
    apiFetch('/api/v1/purchase-receipts?pageSize=200')
      .then(async response => {
        const body = await readBody(response)
        if (!response.ok)
          throw new Error(body?.error || 'دریافت رسیدهای خرید ناموفق بود.')
        setReceipts(body.items as Receipt[])
      })
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
  }, [])

  return (
    <>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {loading && <div className="admin-notice">در حال دریافت…</div>}
      <div className="table-wrap">
        <table>
          <thead>
            <tr>
              <th>شماره رسید</th><th>سفارش خرید</th><th>تأمین‌کننده</th>
              <th>تاریخ رسید</th><th>پذیرفته (پایه)</th>
              <th>ردشده (پایه)</th><th>توضیح</th>
            </tr>
          </thead>
          <tbody>
            {receipts.length === 0 ? (
              <tr><td colSpan={7} className="empty-state">
                هنوز رسید خریدی ثبت نشده است؛ رسید از جزئیات سفارش خرید
                تأییدشده ثبت می‌شود.</td></tr>
            ) : receipts.map(receipt => (
              <tr key={receipt.id}
                className={selected?.id === receipt.id ? 'row-highlight' : ''}>
                <td>
                  <button type="button" className="text-button"
                    onClick={() => setSelected(receipt)}>
                    {receipt.receiptNumber}
                  </button>
                </td>
                <td>{receipt.orderNumber || 'بدون سفارش'}</td>
                <td>{receipt.supplierName || '—'}</td>
                <td>{dateLabel(receipt.receiptDate)}</td>
                <td>{money(receipt.acceptedBaseQuantity)}</td>
                <td>{money(receipt.rejectedBaseQuantity)}</td>
                <td>
                  {receipt.isOverReceipt
                    ? `بیش‌دریافت: ${receipt.overReceiptReason ?? ''}`
                    : receipt.withoutOrderReason
                      ? `بدون سفارش: ${receipt.withoutOrderReason}`
                      : receipt.notes || '—'}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {selected && (
        <div className="admin-form">
          <h2>جزئیات رسید {selected.receiptNumber}</h2>
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>کالا</th><th>پذیرفته</th><th>ردشده</th><th>بچ</th>
                  <th>انقضا</th><th>انبار</th><th>بهای واحد پایه</th>
                  <th>مغایرت بها</th><th>فاکتورنشده (پایه)</th>
                </tr>
              </thead>
              <tbody>
                {selected.lines.map(line => (
                  <tr key={line.id}>
                    <td>{line.productCode} — {line.productName}</td>
                    <td>{money(line.quantity)} {line.unit}
                      <br /><small>{money(line.baseQuantity)} {line.baseUnit}</small>
                    </td>
                    <td>{line.rejectedBaseQuantity > 0
                      ? `${money(line.rejectedQuantity)} ${line.unit} (${line.rejectedDispositionLabel})`
                      : '—'}
                      {line.rejectionReason
                        ? <><br /><small>{line.rejectionReason}</small></>
                        : null}
                    </td>
                    <td>{line.batchCode || '—'}</td>
                    <td>{dateLabel(line.expiryDate)}</td>
                    <td>{line.warehouseName || '—'}</td>
                    <td>{money(line.baseUnitCost)} تومان</td>
                    <td>{money(line.costVarianceAmount)} تومان</td>
                    <td>{money(line.remainingToInvoiceBaseQuantity)}
                      {' '}{line.baseUnit}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="admin-actions">
            <button type="button" className="secondary-button"
              onClick={() => setSelected(null)}>بستن جزئیات</button>
          </div>
        </div>
      )}
    </>
  )
}

// ---- تطبیق سه‌جانبه ----

type MatchLine = {
  purchaseOrderLineId?: number | null; productId: number
  productCode?: string | null; productName?: string | null
  baseUnit: string; orderedBaseQuantity: number
  receivedBaseQuantity: number; invoicedBaseQuantity: number
  quantityVariance: number; orderedBaseUnitCost: number
  lastInvoicedBaseUnitCost?: number | null
  unitCostVariancePercent: number
  hasQuantityVariance: boolean; hasPriceVariance: boolean
  hasVariance: boolean
}

export function ThreeWayMatchView({ orderId }: { orderId: number }) {
  const [match, setMatch] = useState<{
    orderNumber?: string | null; matchStatusLabel: string
    priceTolerancePercent: number; lines: MatchLine[]
  } | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    apiFetch(`/api/v1/purchase-orders/${orderId}/three-way-match`)
      .then(async response => {
        const body = await readBody(response)
        if (!response.ok)
          throw new Error(body?.error || 'دریافت تطبیق سه‌جانبه ناموفق بود.')
        setMatch(body)
      })
      .catch((err: Error) => setError(err.message))
  }, [orderId])

  if (error) return <div className="auth-error" role="alert">{error}</div>
  if (!match) return <div className="admin-notice">در حال دریافت تطبیق…</div>
  return (
    <div className="admin-form">
      <h2>تطبیق سه‌جانبه‌ی سفارش {match.orderNumber}</h2>
      <div className="admin-notice">
        وضعیت تطبیق: {match.matchStatusLabel} — تلرانس مغایرت بها
        {' '}{money(match.priceTolerancePercent)}٪. ردیف‌های برجسته مغایرت
        مقدار یا بهای بیرون از تلرانس دارند.
      </div>
      <div className="table-wrap">
        <table>
          <thead>
            <tr>
              <th>کالا</th><th>سفارش (پایه)</th><th>رسید (پایه)</th>
              <th>فاکتور (پایه)</th><th>مغایرت مقدار</th>
              <th>بهای سفارش (پایه)</th><th>بهای فاکتور (پایه)</th>
              <th>مغایرت بها</th>
            </tr>
          </thead>
          <tbody>
            {match.lines.map(line => (
              <tr key={line.purchaseOrderLineId ?? line.productId}
                className={line.hasVariance ? 'row-highlight' : ''}>
                <td>{line.productCode} — {line.productName}</td>
                <td>{money(line.orderedBaseQuantity)} {line.baseUnit}</td>
                <td>{money(line.receivedBaseQuantity)} {line.baseUnit}</td>
                <td>{money(line.invoicedBaseQuantity)} {line.baseUnit}</td>
                <td>{money(line.quantityVariance)} {line.baseUnit}</td>
                <td>{money(line.orderedBaseUnitCost)} تومان</td>
                <td>{line.lastInvoicedBaseUnitCost == null
                  ? '—' : `${money(line.lastInvoicedBaseUnitCost)} تومان`}</td>
                <td>{money(line.unitCostVariancePercent)}٪</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  )
}

// ---- مانده‌ی تأمین‌کننده ----

export function SupplierPayableView({ supplierId }: { supplierId: number }) {
  const [payable, setPayable] = useState<{
    totalInvoiced: number; totalCreditNotes: number
    payableBalance: number; openInvoiceCount: number
    openInvoiceAmount: number; overdueInvoiceCount: number
    overdueAmount: number; totalPayments: number
    totalReturnCredits: number; prepaymentBalance: number
  } | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    apiFetch(`/api/v1/suppliers/${supplierId}/payable`)
      .then(async response => {
        const body = await readBody(response)
        if (!response.ok)
          throw new Error(body?.error || 'دریافت مانده‌ی تأمین‌کننده ناموفق بود.')
        setPayable(body)
      })
      .catch((err: Error) => setError(err.message))
  }, [supplierId])

  if (error) return <div className="auth-error" role="alert">{error}</div>
  if (!payable)
    return <div className="admin-notice">در حال دریافت مانده…</div>
  return (
    <div className="admin-notice">
      مانده‌ی بدهی به تأمین‌کننده: {money(payable.payableBalance)} تومان
      (فاکتورها {money(payable.totalInvoiced)} تومان، سندهای برگشتی
      {' '}{money(payable.totalCreditNotes)} تومان، بستانکاری برگشت‌ها
      {' '}{money(payable.totalReturnCredits)} تومان، پرداخت‌ها
      {' '}{money(payable.totalPayments)} تومان؛
      {' '}{money(payable.openInvoiceCount)} فاکتور باز به مانده‌ی
      {' '}{money(payable.openInvoiceAmount)} تومان، از آن
      {' '}{money(payable.overdueInvoiceCount)} فاکتور سررسیدگذشته به مبلغ
      {' '}{money(payable.overdueAmount)} تومان؛
      پیش‌پرداخت مصرف‌نشده {money(payable.prepaymentBalance)} تومان).
    </div>
  )
}

// ---- فاکتورهای خرید ----

type InvoiceLineForm = {
  receiptLine: ReceiptLine; receiptNumber: string
  include: boolean; quantity: string; unitCost: string
  discountPercent: string
}

export function InvoicesTab() {
  const [invoices, setInvoices] = useState<Invoice[]>([])
  const [orders, setOrders] = useState<PurchaseOrderLite[]>([])
  const [selected, setSelected] = useState<Invoice | null>(null)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [formOpen, setFormOpen] = useState(false)
  const [saving, setSaving] = useState(false)
  const [orderId, setOrderId] = useState('')
  const [supplierInvoiceNumber, setSupplierInvoiceNumber] = useState('')
  const [issueDate, setIssueDate] = useState(
    () => new Date().toISOString().slice(0, 10))
  const [notes, setNotes] = useState('')
  const [exceptionReason, setExceptionReason] = useState('')
  const [lineForms, setLineForms] = useState<InvoiceLineForm[]>([])
  const [matchOrderId, setMatchOrderId] = useState('')
  const keyRef = useRef(newKey('purchase-invoice'))
  const reverseKeysRef = useRef<Record<number, string>>({})

  async function loadInvoices() {
    const response = await apiFetch('/api/v1/purchase-invoices?pageSize=200')
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت فاکتورهای خرید ناموفق بود.')
    setInvoices(body.items as Invoice[])
  }

  useEffect(() => {
    setLoading(true)
    const jobs = [loadInvoices()]
    if (hasPermission('purchase-orders.view')) {
      jobs.push((async () => {
        const response = await apiFetch('/api/v1/purchase-orders?pageSize=500')
        if (response.ok) {
          const body = await readBody(response)
          setOrders((body.items as PurchaseOrderLite[]).filter(o =>
            ['Confirmed', 'PartiallyReceived', 'Received', 'Completed']
              .includes(o.status)))
        }
      })())
    }
    Promise.all(jobs)
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function chooseOrder(value: string) {
    setOrderId(value)
    setLineForms([])
    if (!value) return
    setError('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-receipts?purchaseOrderId=${value}&pageSize=200`)
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت رسیدهای سفارش ناموفق بود.')
      const forms: InvoiceLineForm[] = []
      for (const receipt of body.items as Receipt[]) {
        for (const line of receipt.lines) {
          if (line.baseQuantity <= 0) continue
          const remaining = Math.max(0, line.remainingToInvoiceBaseQuantity)
          const factor = line.baseQuantity / (line.quantity || 1)
          forms.push({
            receiptLine: line,
            receiptNumber: receipt.receiptNumber,
            include: remaining > 0,
            quantity: String(Math.round((remaining / factor) * 1000) / 1000),
            unitCost: String(line.unitCost),
            discountPercent: '0',
          })
        }
      }
      setLineForms(forms)
    } catch (err) {
      setError((err as Error).message)
    }
  }

  function patchLine(index: number, changes: Partial<InvoiceLineForm>) {
    setLineForms(current => current.map((form, i) =>
      i === index ? { ...form, ...changes } : form))
  }

  async function submitInvoice(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError(''); setNotice('')
    try {
      const lines = lineForms.filter(f => f.include).map(f => ({
        purchaseReceiptLineId: f.receiptLine.id,
        quantity: Number(f.quantity || 0),
        unit: f.receiptLine.unit,
        unitCost: f.unitCost === '' ? null : Number(f.unitCost),
        discountPercent: Number(f.discountPercent || 0),
      }))
      if (lines.length === 0)
        throw new Error('دست‌کم یک ردیف فاکتور را انتخاب کنید.')
      const response = await apiFetch('/api/v1/purchase-invoices', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          supplierInvoiceNumber: supplierInvoiceNumber.trim(),
          issueDate,
          lines,
          notes: notes.trim() || null,
          matchExceptionReason: exceptionReason.trim() || null,
          idempotencyKey: keyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ثبت فاکتور خرید ناموفق بود.')
      keyRef.current = newKey('purchase-invoice')
      setFormOpen(false)
      setSelected(body as Invoice)
      setNotice(
        `فاکتور خرید ${body.invoiceNumber} نهایی شد؛ جمع ${money(body.grandTotal)} تومان، سررسید ${dateLabel(body.dueDate)}، وضعیت تطبیق: ${body.matchStatusLabel}.`)
      await loadInvoices()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  async function reverseInvoice(invoice: Invoice) {
    const reason = window.prompt(
      `دلیل برگشت فاکتور ${invoice.invoiceNumber} را بنویسید؛ سند برگشتی هم‌مبلغ ثبت می‌شود و فاکتور اصلی حذف نمی‌شود:`)
    if (reason === null) return
    if (!reason.trim()) {
      setError('برگشت فاکتور خرید دلیل می‌خواهد.')
      return
    }
    if (!reverseKeysRef.current[invoice.id])
      reverseKeysRef.current[invoice.id] = newKey('purchase-invoice-reverse')
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-invoices/${invoice.id}/reverse`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: reason.trim(),
            idempotencyKey: reverseKeysRef.current[invoice.id],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'برگشت فاکتور خرید ناموفق بود.')
      delete reverseKeysRef.current[invoice.id]
      setNotice(
        `سند برگشتی ${body.invoiceNumber} برای فاکتور ${invoice.invoiceNumber} ثبت شد.`)
      await loadInvoices()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      {loading && <div className="admin-notice">در حال دریافت…</div>}

      {hasPermission('purchase-invoices.create') && !formOpen && (
        <div className="admin-actions">
          <button className="primary-button" onClick={() => {
            keyRef.current = newKey('purchase-invoice')
            setFormOpen(true)
          }}>
            <span>＋</span> فاکتور خرید جدید
          </button>
        </div>
      )}

      {formOpen && (
        <form className="admin-form" onSubmit={submitInvoice}>
          <h2>ثبت فاکتور تأمین‌کننده</h2>
          <p>فاکتور روی ردیف‌های رسید سفارش ثبت و همان لحظه نهایی می‌شود؛
            شماره‌ی فاکتور نزد تأمین‌کننده تکراری پذیرفته نمی‌شود و اصلاح
            فقط با سند برگشتی است.</p>
          <div className="admin-form-grid">
            <label>سفارش خرید
              <select required value={orderId}
                onChange={e => chooseOrder(e.target.value)}>
                <option value="">انتخاب کنید</option>
                {orders.map(order => (
                  <option key={order.id} value={order.id}>
                    {order.orderNumber} — {order.supplierName}
                    {' '}({order.statusLabel})
                  </option>
                ))}
              </select>
            </label>
            <label>شماره‌ی فاکتور نزد تأمین‌کننده
              <input required maxLength={100} value={supplierInvoiceNumber}
                onChange={e => setSupplierInvoiceNumber(e.target.value)} />
            </label>
            <label>تاریخ صدور
              <input type="date" required value={issueDate}
                onChange={e => setIssueDate(e.target.value)} />
            </label>
            <label>یادداشت
              <input maxLength={1000} value={notes}
                onChange={e => setNotes(e.target.value)} />
            </label>
            <label>دلیل استثنای تطبیق (فقط اگر مقدار فاکتور از دریافتی بیشتر است)
              <input maxLength={500} value={exceptionReason}
                onChange={e => setExceptionReason(e.target.value)} />
            </label>
          </div>
          {orderId && lineForms.length === 0 && (
            <div className="auth-error">
              برای این سفارش رسیدی با مقدار پذیرفته پیدا نشد؛ اول رسید خرید
              ثبت کنید.
            </div>
          )}
          {lineForms.map((form, index) => (
            <div key={form.receiptLine.id} className="admin-form">
              <label>
                <input type="checkbox" checked={form.include}
                  onChange={e => patchLine(index,
                    { include: e.target.checked })} />
                {' '}{form.receiptLine.productCode} —{' '}
                {form.receiptLine.productName}
                {' '}(رسید {form.receiptNumber}، دریافتی
                {' '}{money(form.receiptLine.baseQuantity)}
                {' '}{form.receiptLine.baseUnit}، فاکتورنشده
                {' '}{money(form.receiptLine.remainingToInvoiceBaseQuantity)}
                {' '}{form.receiptLine.baseUnit})
              </label>
              {form.include && (
                <div className="admin-form-grid">
                  <label>مقدار فاکتور ({form.receiptLine.unit})
                    <input type="number" min="0" step="any" required
                      value={form.quantity}
                      onChange={e => patchLine(index,
                        { quantity: e.target.value })} />
                  </label>
                  <label>بهای صورت‌حساب هر {form.receiptLine.unit} (تومان)
                    <input type="number" min="0" step="any"
                      value={form.unitCost}
                      onChange={e => patchLine(index,
                        { unitCost: e.target.value })} />
                  </label>
                  <label>تخفیف ردیف (٪)
                    <input type="number" min="0" max="100" step="any"
                      value={form.discountPercent}
                      onChange={e => patchLine(index,
                        { discountPercent: e.target.value })} />
                  </label>
                </div>
              )}
            </div>
          ))}
          <div className="admin-actions">
            <button className="primary-button" disabled={saving}>
              {saving ? 'در حال ثبت…' : 'ثبت و نهایی‌کردن فاکتور'}
            </button>
            <button type="button" className="secondary-button"
              onClick={() => setFormOpen(false)}>انصراف</button>
          </div>
        </form>
      )}

      <div className="admin-form">
        <div className="admin-form-grid">
          <label>تطبیق سه‌جانبه‌ی سفارش خرید
            <select value={matchOrderId}
              onChange={e => setMatchOrderId(e.target.value)}>
              <option value="">انتخاب کنید</option>
              {orders.map(order => (
                <option key={order.id} value={order.id}>
                  {order.orderNumber} — {order.supplierName}
                </option>
              ))}
            </select>
          </label>
        </div>
        {matchOrderId && (
          <ThreeWayMatchView orderId={Number(matchOrderId)} />
        )}
      </div>

      <div className="table-wrap">
        <table>
          <thead>
            <tr>
              <th>شماره داخلی</th><th>شماره تأمین‌کننده</th>
              <th>تأمین‌کننده</th><th>سفارش</th><th>صدور</th>
              <th>سررسید</th><th>جمع نهایی (تومان)</th><th>تطبیق</th>
              <th>وضعیت</th><th>پرداخت</th><th>عملیات</th>
            </tr>
          </thead>
          <tbody>
            {invoices.length === 0 ? (
              <tr><td colSpan={10} className="empty-state">
                هنوز فاکتور خریدی ثبت نشده است.</td></tr>
            ) : invoices.map(invoice => (
              <tr key={invoice.id}
                className={invoice.matchStatus === 'Variance'
                  ? 'row-highlight' : ''}>
                <td>
                  <button type="button" className="text-button"
                    onClick={() => setSelected(invoice)}>
                    {invoice.invoiceNumber}
                  </button>
                  <br /><small>{invoice.documentTypeLabel}</small>
                </td>
                <td>{invoice.supplierInvoiceNumber}</td>
                <td>{invoice.supplierName || '—'}</td>
                <td>{invoice.orderNumber || 'بدون سفارش'}</td>
                <td>{dateLabel(invoice.issueDate)}</td>
                <td>{dateLabel(invoice.dueDate)}</td>
                <td>{money(invoice.grandTotal)}</td>
                <td>
                  <span className={`status ${invoice.matchStatus === 'Variance' ? 'status-inactive' : 'status-active'}`}>
                    <i />{invoice.matchStatusLabel}
                  </span>
                </td>
                <td>{invoice.statusLabel}</td>
                <td>{invoice.documentType === 'Invoice'
                  ? `${invoice.paymentStatusLabel}؛ مانده ${money(invoice.amountRemaining)} تومان${invoice.isOverdue ? ' (سررسیدگذشته)' : ''}`
                  : '—'}</td>
                <td>
                  {invoice.documentType === 'Invoice'
                    && invoice.status === 'Finalized'
                    && hasPermission('purchase-invoices.reverse') && (
                      <button type="button" className="text-button"
                        onClick={() => reverseInvoice(invoice)}>
                        ثبت سند برگشتی
                      </button>
                    )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {selected && (
        <div className="admin-form">
          <h2>{selected.documentTypeLabel} {selected.invoiceNumber}</h2>
          <div className="admin-notice">
            تأمین‌کننده: {selected.supplierName || '—'}، شماره نزد
            تأمین‌کننده: {selected.supplierInvoiceNumber}، صدور
            {' '}{dateLabel(selected.issueDate)}، سررسید
            {' '}{dateLabel(selected.dueDate)}
            {' '}({money(selected.paymentTermsDays)} روز)، جمع خام
            {' '}{money(selected.subtotal)} تومان، تخفیف
            {' '}{money(selected.discountTotal)} تومان، مالیات
            {' '}{money(selected.taxTotal)} تومان، جمع نهایی
            {' '}{money(selected.grandTotal)} تومان. وضعیت تطبیق:
            {' '}{selected.matchStatusLabel}
            {selected.matchExceptionReason
              ? ` — استثنای تطبیق: ${selected.matchExceptionReason}` : ''}
            {selected.reversalReason
              ? ` — دلیل برگشت: ${selected.reversalReason}` : ''}
            {selected.documentType === 'Invoice'
              ? ` وضعیت پرداخت: ${selected.paymentStatusLabel}؛ تسویه‌شده ${money(selected.amountPaid)} تومان، مانده ${money(selected.amountRemaining)} تومان${selected.isOverdue ? ' (سررسیدگذشته)' : ''}.`
              : ''}
          </div>
          {hasPermission('suppliers.balance.view') && (
            <SupplierPayableView supplierId={selected.supplierId} />
          )}
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>کالا</th><th>رسید</th><th>مقدار فاکتور</th>
                  <th>بهای واحد</th><th>جمع ردیف</th>
                  <th>سفارش/رسید/فاکتور (پایه)</th><th>مغایرت مقدار</th>
                  <th>مغایرت بها</th>
                </tr>
              </thead>
              <tbody>
                {selected.lines.map(line => (
                  <tr key={line.id}
                    className={line.hasVariance ? 'row-highlight' : ''}>
                    <td>{line.productCode} — {line.productName}</td>
                    <td>{line.receiptNumber || '—'}</td>
                    <td>{money(line.quantity)} {line.unit}
                      <br /><small>{money(line.baseQuantity)} {line.baseUnit}</small>
                    </td>
                    <td>{money(line.unitCost)} تومان
                      <br /><small>پایه: {money(line.baseUnitCost)} تومان</small>
                    </td>
                    <td>{money(line.lineTotal)} تومان</td>
                    <td>{money(line.orderedBaseQuantity)} /{' '}
                      {money(line.receivedBaseQuantity)} /{' '}
                      {money(line.invoicedBaseQuantity)} {line.baseUnit}</td>
                    <td>{money(line.quantityVariance)} {line.baseUnit}</td>
                    <td>{money(line.unitCostVariancePercent)}٪</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="admin-actions">
            <button type="button" className="secondary-button"
              onClick={() => setSelected(null)}>بستن جزئیات</button>
          </div>
        </div>
      )}
    </>
  )
}
