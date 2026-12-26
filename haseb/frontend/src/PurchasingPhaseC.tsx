import { useEffect, useRef, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import { loadTreasuryAccounts, type TreasuryAccount } from './FinancePage'
import { parseJalaliInput } from './jalali'

// پرداخت به تأمین‌کننده، برگشت کالا، صورت‌حساب و پیشنهاد سفارش مجدد
// (فاز C خرید و تأمین‌کنندگان؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md بخش‌های ۲٫۵، ۲٫۶ و ۷). سرور
// مرجع نهایی دسترسی، مانده و جمع‌هاست؛ خطای فارسی سرور همان‌طور که هست
// نشان داده می‌شود و کلید ضدتکرار هر ارسال در همان تلاش ثابت می‌ماند.

type SupplierLite = { id: number; code: string; name: string; isActive: boolean }

type OpenInvoice = {
  id: number; invoiceNumber: string; supplierInvoiceNumber: string
  documentType: string; status: string; matchStatus: string
  matchStatusLabel: string; dueDate: string; grandTotal: number
  amountPaid: number; amountRemaining: number
  paymentStatus: string; paymentStatusLabel: string; isOverdue: boolean
}

type SupplierPayment = {
  id: number; paymentNumber: string; supplierId: number
  supplierName?: string | null; amount: number; method: string
  methodLabel: string; paymentDate: string; reference?: string | null
  notes?: string | null; varianceApprovalReason?: string | null
  isReversed: boolean; reversalReason?: string | null
  treasuryAccountId?: number | null; treasuryAccountName?: string | null
  allocatedAmount: number; appliedCreditAmount: number
  prepaymentAmount: number
  allocations: {
    id: number; purchaseInvoiceId: number
    invoiceNumber?: string | null; amount: number
  }[]
}

type ReceiptLineLite = {
  id: number; productCode?: string | null; productName?: string | null
  baseUnit?: string | null; quantity: number; unit: string
  baseQuantity: number; rejectedBaseQuantity: number
  rejectedDisposition: string; warehouseName?: string | null
  batchCode?: string | null; expiryDate?: string | null
  baseUnitCost: number
  remainingReturnableBaseQuantity: number
  remainingReturnableRejectedBaseQuantity: number
}

type ReceiptLite = {
  id: number; receiptNumber: string; supplierId: number
  supplierName?: string | null; receiptDate: string
  lines: ReceiptLineLite[]
}

type PurchaseReturn = {
  id: number; returnNumber: string; supplierId: number
  supplierName?: string | null; status: string; statusLabel: string
  reason: string; totalCreditAmount: number; creditAmount: number
  createdAt: string; decidedAt?: string | null
  decisionNotes?: string | null
  lines: {
    id: number; receiptNumber?: string | null
    productCode?: string | null; productName?: string | null
    baseUnit?: string | null; warehouseName?: string | null
    batchCode?: string | null; sourceKind: string
    sourceKindLabel: string; baseQuantity: number
    creditAmount: number; stockMovementId?: number | null
  }[]
}

type Payable = {
  totalInvoiced: number; totalCreditNotes: number
  payableBalance: number; openInvoiceCount: number
  openInvoiceAmount: number; overdueInvoiceCount: number
  overdueAmount: number; totalPayments: number
  totalReturnCredits: number; prepaymentBalance: number
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 })
    .format(value || 0)
const qty = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 3 })
    .format(value || 0)
const dateLabel = (value?: string | null) =>
  value ? new Date(value).toLocaleDateString('fa-IR') : '—'

async function readBody(response: Response) {
  return response.json().catch(() => null)
}

function newKey(prefix: string) {
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`
}

async function loadSuppliers(): Promise<SupplierLite[]> {
  if (!hasPermission('suppliers.view')) return []
  const response = await apiFetch('/api/v1/suppliers?pageSize=500')
  const body = await readBody(response)
  if (!response.ok)
    throw new Error(body?.error || 'دریافت تأمین‌کنندگان ناموفق بود.')
  return body.items as SupplierLite[]
}

async function loadOpenInvoices(supplierId: number): Promise<OpenInvoice[]> {
  const response = await apiFetch(
    `/api/v1/purchase-invoices?supplierId=${supplierId}&pageSize=500`)
  const body = await readBody(response)
  if (!response.ok)
    throw new Error(body?.error || 'دریافت فاکتورهای تأمین‌کننده ناموفق بود.')
  return (body.items as OpenInvoice[]).filter(invoice =>
    invoice.documentType === 'Invoice'
    && invoice.status === 'Finalized'
    && invoice.amountRemaining > 0)
}

// ---- پرداخت‌های تأمین‌کننده ----

export function PaymentsTab() {
  const [payments, setPayments] = useState<SupplierPayment[]>([])
  const [suppliers, setSuppliers] = useState<SupplierLite[]>([])
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [formOpen, setFormOpen] = useState(false)
  const [saving, setSaving] = useState(false)
  const [supplierId, setSupplierId] = useState('')
  const [amount, setAmount] = useState('')
  const [method, setMethod] = useState('Transfer')
  const [paymentDate, setPaymentDate] = useState(
    () => new Date().toISOString().slice(0, 10))
  const [reference, setReference] = useState('')
  const [notes, setNotes] = useState('')
  const [varianceReason, setVarianceReason] = useState('')
  const [treasuryAccounts, setTreasuryAccounts] = useState<TreasuryAccount[]>([])
  const [treasuryAccountId, setTreasuryAccountId] = useState('')
  // مشخصات چک پرداختی (فاز B مالی)؛ سررسید جلالی وارد می‌شود.
  const [chequeNumber, setChequeNumber] = useState('')
  const [chequeBank, setChequeBank] = useState('')
  const [chequeDueJalali, setChequeDueJalali] = useState('')
  const [openInvoices, setOpenInvoices] = useState<OpenInvoice[]>([])
  const [allocations, setAllocations] = useState<Record<number, string>>({})
  const keyRef = useRef(newKey('supplier-payment'))
  const reverseKeysRef = useRef<Record<number, string>>({})

  async function loadPayments() {
    const response = await apiFetch('/api/v1/supplier-payments?pageSize=200')
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت پرداخت‌ها ناموفق بود.')
    setPayments(body.items as SupplierPayment[])
  }

  useEffect(() => {
    setLoading(true)
    Promise.all([loadPayments(), loadSuppliers().then(setSuppliers),
      hasPermission('finance.accounts.view')
        ? loadTreasuryAccounts().then(setTreasuryAccounts)
            .catch(() => setTreasuryAccounts([]))
        : Promise.resolve()])
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function chooseSupplier(value: string) {
    setSupplierId(value)
    setOpenInvoices([])
    setAllocations({})
    if (!value) return
    setError('')
    try {
      setOpenInvoices(await loadOpenInvoices(Number(value)))
    } catch (err) {
      setError((err as Error).message)
    }
  }

  const allocatedTotal = openInvoices.reduce(
    (sum, invoice) => sum + Number(allocations[invoice.id] || 0), 0)
  const amountValue = Number(amount || 0)
  const prepayment = amountValue - allocatedTotal
  const hasVarianceAllocation = openInvoices.some(invoice =>
    invoice.matchStatus === 'Variance'
    && Number(allocations[invoice.id] || 0) > 0)

  async function submitPayment(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError(''); setNotice('')
    try {
      if (!supplierId) throw new Error('تأمین‌کننده را انتخاب کنید.')
      if (!(amountValue > 0)) throw new Error('مبلغ پرداخت باید مثبت باشد.')
      if (prepayment < 0)
        throw new Error('جمع تخصیص‌ها از مبلغ پرداخت بیشتر است.')
      const chequeDueDate = method === 'Cheque'
        ? parseJalaliInput(chequeDueJalali) : null
      if (method === 'Cheque'
        && (!chequeNumber.trim() || !chequeBank.trim() || !chequeDueDate))
        throw new Error(
          'برای روش چک، شماره چک، بانک و سررسید جلالی (مثل ۱۴۰۵/۰۲/۱۵) الزامی است.')
      if (hasVarianceAllocation && !varianceReason.trim())
        throw new Error(
          'پرداخت فاکتور دارای مغایرت دلیل تأیید مدیر خرید/مالی می‌خواهد.')
      const response = await apiFetch('/api/v1/supplier-payments', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          supplierId: Number(supplierId),
          amount: amountValue,
          method,
          paymentDate: new Date(paymentDate).toISOString(),
          reference: reference.trim() || null,
          notes: notes.trim() || null,
          allocations: openInvoices
            .filter(invoice => Number(allocations[invoice.id] || 0) > 0)
            .map(invoice => ({
              purchaseInvoiceId: invoice.id,
              amount: Number(allocations[invoice.id]),
            })),
          varianceApprovalReason: varianceReason.trim() || null,
          // پرداخت با چک تا پاس‌شدن حساب خزانه ندارد.
          treasuryAccountId: method === 'Cheque'
            ? null
            : treasuryAccountId ? Number(treasuryAccountId) : null,
          cheque: method === 'Cheque' ? {
            chequeNumber: chequeNumber.trim(),
            bankName: chequeBank.trim(), dueDate: chequeDueDate,
          } : null,
          idempotencyKey: keyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ثبت پرداخت ناموفق بود.')
      keyRef.current = newKey('supplier-payment')
      setFormOpen(false)
      setNotice(
        `پرداخت ${body.paymentNumber} ثبت شد؛ تخصیص‌یافته ${money(body.allocatedAmount)} تومان`
        + (body.prepaymentAmount > 0
          ? ` و پیش‌پرداخت ${money(body.prepaymentAmount)} تومان برای فاکتورهای بعدی ماند.`
          : '.'))
      await loadPayments()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  async function reversePayment(payment: SupplierPayment) {
    const reason = window.prompt(
      `دلیل برگشت پرداخت ${payment.paymentNumber} را بنویسید؛ سند حذف نمی‌شود و از محاسبه‌ی مانده کنار می‌رود:`)
    if (reason === null) return
    if (!reason.trim()) {
      setError('برگشت پرداخت دلیل می‌خواهد.')
      return
    }
    if (!reverseKeysRef.current[payment.id])
      reverseKeysRef.current[payment.id] = newKey('supplier-payment-reverse')
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/supplier-payments/${payment.id}/reverse`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: reason.trim(),
            idempotencyKey: reverseKeysRef.current[payment.id],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'برگشت پرداخت ناموفق بود.')
      setNotice(`پرداخت ${payment.paymentNumber} برگشت خورد.`)
      await loadPayments()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <>
      <div className="admin-actions">
        {hasPermission('supplier-payments.create') && (
          <button className="primary-button"
            onClick={() => { setFormOpen(!formOpen); setError('') }}>
            <span>＋</span> پرداخت جدید به تأمین‌کننده
          </button>
        )}
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      {loading && <div className="admin-notice">در حال دریافت…</div>}

      {formOpen && (
        <form className="admin-form" onSubmit={submitPayment}>
          <div className="admin-form-grid">
            <label>تأمین‌کننده
              <select value={supplierId} required
                onChange={e => chooseSupplier(e.target.value)}>
                <option value="">انتخاب کنید…</option>
                {suppliers.map(supplier => (
                  <option key={supplier.id} value={supplier.id}>
                    {supplier.code} — {supplier.name}
                    {supplier.isActive ? '' : ' (غیرفعال)'}
                  </option>
                ))}
              </select>
            </label>
            <label>مبلغ پرداخت (تومان)
              <input type="number" min="0" step="any" required
                value={amount} onChange={e => setAmount(e.target.value)} />
            </label>
            <label>روش پرداخت
              <select value={method} onChange={e => setMethod(e.target.value)}>
                <option value="Transfer">حواله/کارت‌به‌کارت</option>
                <option value="Cash">نقد</option>
                <option value="Cheque">چک</option>
                <option value="Card">کارت</option>
                <option value="Other">سایر</option>
              </select>
            </label>
            <label>تاریخ پرداخت
              <input type="date" required value={paymentDate}
                onChange={e => setPaymentDate(e.target.value)} />
            </label>
            {method === 'Cheque' && (
              <>
                <label>شماره چک
                  <input required value={chequeNumber}
                    onChange={e => setChequeNumber(e.target.value)} />
                </label>
                <label>بانک چک
                  <input required value={chequeBank}
                    onChange={e => setChequeBank(e.target.value)} />
                </label>
                <label>سررسید چک (جلالی)
                  <input required value={chequeDueJalali}
                    inputMode="numeric" placeholder="۱۴۰۵/۰۲/۱۵"
                    onChange={e => setChequeDueJalali(e.target.value)} />
                </label>
              </>
            )}
            {treasuryAccounts.length > 0 && method !== 'Cheque' && (
              <label>حساب خزانه‌ی پرداخت
                <select value={treasuryAccountId}
                  onChange={e => setTreasuryAccountId(e.target.value)}>
                  <option value="">حساب پیش‌فرض خزانه</option>
                  {treasuryAccounts.map(account => (
                    <option key={account.id} value={account.id}>
                      {account.name} ({account.typeLabel}، مانده {money(account.balance)} تومان)
                    </option>
                  ))}
                </select>
              </label>
            )}
            <label>مرجع (شماره حواله/چک)
              <input value={reference}
                onChange={e => setReference(e.target.value)} />
            </label>
            <label>یادداشت
              <input value={notes} onChange={e => setNotes(e.target.value)} />
            </label>
          </div>

          {supplierId && (
            openInvoices.length === 0
              ? <div className="admin-notice">
                  فاکتور بازی برای این تأمین‌کننده نیست؛ کل مبلغ پیش‌پرداخت
                  می‌شود و روی فاکتور بعدی اعمال خواهد شد.
                </div>
              : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>فاکتور</th><th>سررسید</th><th>تطبیق</th>
                        <th>جمع فاکتور</th><th>تسویه‌شده</th>
                        <th>مانده</th><th>تخصیص این پرداخت</th>
                      </tr>
                    </thead>
                    <tbody>
                      {openInvoices.map(invoice => (
                        <tr key={invoice.id}>
                          <td>{invoice.invoiceNumber}
                            {' '}({invoice.supplierInvoiceNumber})</td>
                          <td>{dateLabel(invoice.dueDate)}
                            {invoice.isOverdue ? ' — سررسیدگذشته' : ''}</td>
                          <td>{invoice.matchStatusLabel}</td>
                          <td>{money(invoice.grandTotal)}</td>
                          <td>{money(invoice.amountPaid)}</td>
                          <td>{money(invoice.amountRemaining)}</td>
                          <td>
                            <input type="number" min="0" step="any"
                              value={allocations[invoice.id] ?? ''}
                              placeholder="۰"
                              onChange={e => setAllocations(current => ({
                                ...current, [invoice.id]: e.target.value,
                              }))} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )
          )}
          <div className="admin-notice">
            جمع تخصیص: {money(allocatedTotal)} تومان؛
            {prepayment >= 0
              ? ` پیش‌پرداخت باقی‌مانده: ${money(prepayment)} تومان`
              : ` تخصیص ${money(-prepayment)} تومان از مبلغ پرداخت بیشتر است.`}
          </div>
          {hasVarianceAllocation && (
            <label>دلیل تأیید پرداخت فاکتور دارای مغایرت (الزامی)
              <input required value={varianceReason}
                onChange={e => setVarianceReason(e.target.value)}
                placeholder="تأیید مدیر خرید/مالی و دلیل آن" />
            </label>
          )}
          <div className="admin-actions">
            <button className="primary-button" disabled={saving}>
              {saving ? 'در حال ثبت…' : 'ثبت پرداخت'}
            </button>
            <button type="button" className="secondary-button"
              onClick={() => setFormOpen(false)}>انصراف</button>
          </div>
        </form>
      )}

      {payments.length === 0 && !loading
        ? <div className="empty-state">هنوز پرداختی ثبت نشده است.</div>
        : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>شماره سند</th><th>تأمین‌کننده</th><th>تاریخ</th>
                  <th>روش</th><th>مبلغ</th><th>تخصیص‌یافته</th>
                  <th>پیش‌پرداخت</th><th>وضعیت</th><th></th>
                </tr>
              </thead>
              <tbody>
                {payments.map(payment => (
                  <tr key={payment.id}>
                    <td>{payment.paymentNumber}</td>
                    <td>{payment.supplierName ?? '—'}</td>
                    <td>{dateLabel(payment.paymentDate)}</td>
                    <td>{payment.methodLabel}
                      {payment.reference ? ` (${payment.reference})` : ''}</td>
                    <td>{money(payment.amount)}</td>
                    <td>{money(payment.allocatedAmount
                      + payment.appliedCreditAmount)}</td>
                    <td>{money(payment.prepaymentAmount)}</td>
                    <td>{payment.isReversed
                      ? `برگشت‌خورده: ${payment.reversalReason ?? ''}`
                      : 'ثبت‌شده'}</td>
                    <td>
                      {!payment.isReversed
                        && hasPermission('supplier-payments.reverse') && (
                        <button className="text-button"
                          onClick={() => reversePayment(payment)}>
                          برگشت پرداخت
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
    </>
  )
}

// ---- برگشت کالا به تأمین‌کننده ----

type ReturnLineForm = {
  receiptLine: ReceiptLineLite; receiptNumber: string
  quantity: string; sourceKind: string
}

export function ReturnsTab() {
  const [returns, setReturns] = useState<PurchaseReturn[]>([])
  const [suppliers, setSuppliers] = useState<SupplierLite[]>([])
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [formOpen, setFormOpen] = useState(false)
  const [saving, setSaving] = useState(false)
  const [supplierId, setSupplierId] = useState('')
  const [reason, setReason] = useState('')
  const [notes, setNotes] = useState('')
  const [lineForms, setLineForms] = useState<ReturnLineForm[]>([])
  const keyRef = useRef(newKey('purchase-return'))
  const decideKeysRef = useRef<Record<string, string>>({})

  async function loadReturns() {
    const response = await apiFetch('/api/v1/purchase-returns?pageSize=200')
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت برگشت‌ها ناموفق بود.')
    setReturns(body.items as PurchaseReturn[])
  }

  useEffect(() => {
    setLoading(true)
    Promise.all([loadReturns(), loadSuppliers().then(setSuppliers)])
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function chooseSupplier(value: string) {
    setSupplierId(value)
    setLineForms([])
    if (!value) return
    setError('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-receipts?supplierId=${value}&pageSize=200`)
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت رسیدهای تأمین‌کننده ناموفق بود.')
      const forms: ReturnLineForm[] = []
      for (const receipt of body.items as ReceiptLite[]) {
        for (const line of receipt.lines) {
          if (line.remainingReturnableBaseQuantity <= 0
            && line.remainingReturnableRejectedBaseQuantity <= 0)
            continue
          forms.push({
            receiptLine: line,
            receiptNumber: receipt.receiptNumber,
            quantity: '',
            sourceKind: line.remainingReturnableBaseQuantity > 0
              ? 'Accepted' : 'RejectedQuarantine',
          })
        }
      }
      setLineForms(forms)
    } catch (err) {
      setError((err as Error).message)
    }
  }

  function patchLine(index: number, changes: Partial<ReturnLineForm>) {
    setLineForms(current => current.map((form, i) =>
      i === index ? { ...form, ...changes } : form))
  }

  async function submitReturn(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError(''); setNotice('')
    try {
      if (!supplierId) throw new Error('تأمین‌کننده را انتخاب کنید.')
      if (!reason.trim())
        throw new Error('دلیل برگشت کالا الزامی است.')
      const lines = lineForms
        .filter(form => Number(form.quantity || 0) > 0)
        .map(form => ({
          purchaseReceiptLineId: form.receiptLine.id,
          quantity: Number(form.quantity),
          unit: form.receiptLine.baseUnit ?? undefined,
          sourceKind: form.sourceKind,
        }))
      if (lines.length === 0)
        throw new Error('مقدار برگشتی دست‌کم یک ردیف را وارد کنید.')
      const response = await apiFetch('/api/v1/purchase-returns', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          supplierId: Number(supplierId),
          reason: reason.trim(),
          notes: notes.trim() || null,
          lines,
          idempotencyKey: keyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ثبت برگشت کالا ناموفق بود.')
      keyRef.current = newKey('purchase-return')
      setFormOpen(false)
      setNotice(
        `برگشت ${body.returnNumber} ثبت و کالا از انبار خارج شد؛ بستانکاری ${money(body.totalCreditAmount)} تومان پس از تأیید روی مانده می‌نشیند.`)
      await loadReturns()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  async function decide(purchaseReturn: PurchaseReturn, approve: boolean) {
    const text = window.prompt(approve
      ? `تأیید بستانکاری ${money(purchaseReturn.totalCreditAmount)} تومان برگشت ${purchaseReturn.returnNumber}؛ توضیح اختیاری:`
      : `دلیل رد بستانکاری برگشت ${purchaseReturn.returnNumber} را بنویسید:`)
    if (text === null) return
    if (!approve && !text.trim()) {
      setError('رد بستانکاری برگشت دلیل می‌خواهد.')
      return
    }
    const decideKey = `${purchaseReturn.id}-${approve ? 'approve' : 'reject'}`
    if (!decideKeysRef.current[decideKey])
      decideKeysRef.current[decideKey] = newKey('purchase-return-decide')
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-returns/${purchaseReturn.id}/${approve ? 'approve' : 'reject'}`,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: text.trim() || null,
            idempotencyKey: decideKeysRef.current[decideKey],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'تصمیم برگشت ناموفق بود.')
      setNotice(approve
        ? `بستانکاری برگشت ${purchaseReturn.returnNumber} تأیید و روی مانده اعمال شد.`
        : `بستانکاری برگشت ${purchaseReturn.returnNumber} رد شد؛ مانده تغییری نکرد.`)
      await loadReturns()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <>
      <div className="admin-actions">
        {hasPermission('purchase-returns.create') && (
          <button className="primary-button"
            onClick={() => { setFormOpen(!formOpen); setError('') }}>
            <span>＋</span> برگشت جدید به تأمین‌کننده
          </button>
        )}
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      {loading && <div className="admin-notice">در حال دریافت…</div>}

      {formOpen && (
        <form className="admin-form" onSubmit={submitReturn}>
          <div className="admin-form-grid">
            <label>تأمین‌کننده
              <select value={supplierId} required
                onChange={e => chooseSupplier(e.target.value)}>
                <option value="">انتخاب کنید…</option>
                {suppliers.map(supplier => (
                  <option key={supplier.id} value={supplier.id}>
                    {supplier.code} — {supplier.name}
                  </option>
                ))}
              </select>
            </label>
            <label>دلیل برگشت (الزامی)
              <input required value={reason}
                onChange={e => setReason(e.target.value)}
                placeholder="خراب، منقضی، اضافی…" />
            </label>
            <label>یادداشت
              <input value={notes} onChange={e => setNotes(e.target.value)} />
            </label>
          </div>
          {supplierId && (
            lineForms.length === 0
              ? <div className="admin-notice">
                  ردیف رسید برگشت‌پذیری برای این تأمین‌کننده نیست.
                </div>
              : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>رسید</th><th>کالا</th><th>بچ / انقضا</th>
                        <th>انبار</th><th>قابل برگشت (پذیرفته)</th>
                        <th>قابل برگشت (ردشده قرنطینه)</th>
                        <th>منشأ</th><th>مقدار برگشت</th>
                      </tr>
                    </thead>
                    <tbody>
                      {lineForms.map((form, index) => (
                        <tr key={form.receiptLine.id}>
                          <td>{form.receiptNumber}</td>
                          <td>{form.receiptLine.productCode} —{' '}
                            {form.receiptLine.productName}</td>
                          <td>{form.receiptLine.batchCode ?? '—'}
                            {form.receiptLine.expiryDate
                              ? ` / ${dateLabel(form.receiptLine.expiryDate)}`
                              : ''}</td>
                          <td>{form.receiptLine.warehouseName ?? '—'}</td>
                          <td>{qty(form.receiptLine
                            .remainingReturnableBaseQuantity)}{' '}
                            {form.receiptLine.baseUnit}</td>
                          <td>{qty(form.receiptLine
                            .remainingReturnableRejectedBaseQuantity)}{' '}
                            {form.receiptLine.baseUnit}</td>
                          <td>
                            <select value={form.sourceKind}
                              onChange={e => patchLine(index,
                                { sourceKind: e.target.value })}>
                              <option value="Accepted">پذیرفته‌شده</option>
                              <option value="RejectedQuarantine">
                                ردشده‌ی قرنطینه
                              </option>
                            </select>
                          </td>
                          <td>
                            <input type="number" min="0" step="any"
                              value={form.quantity} placeholder="۰"
                              onChange={e => patchLine(index,
                                { quantity: e.target.value })} />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )
          )}
          <div className="admin-notice">
            با ثبت برگشت، کالا از انبار خارج می‌شود؛ بستانکاری فقط پس از
            تأیید مدیر خرید/مالی روی مانده‌ی تأمین‌کننده می‌نشیند.
          </div>
          <div className="admin-actions">
            <button className="primary-button" disabled={saving}>
              {saving ? 'در حال ثبت…' : 'ثبت برگشت و خروج از انبار'}
            </button>
            <button type="button" className="secondary-button"
              onClick={() => setFormOpen(false)}>انصراف</button>
          </div>
        </form>
      )}

      {returns.length === 0 && !loading
        ? <div className="empty-state">هنوز برگشتی ثبت نشده است.</div>
        : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>شماره سند</th><th>تأمین‌کننده</th><th>تاریخ</th>
                  <th>دلیل</th><th>ردیف‌ها</th><th>بستانکاری</th>
                  <th>وضعیت</th><th></th>
                </tr>
              </thead>
              <tbody>
                {returns.map(purchaseReturn => (
                  <tr key={purchaseReturn.id}>
                    <td>{purchaseReturn.returnNumber}</td>
                    <td>{purchaseReturn.supplierName ?? '—'}</td>
                    <td>{dateLabel(purchaseReturn.createdAt)}</td>
                    <td>{purchaseReturn.reason}</td>
                    <td>{purchaseReturn.lines.map(line =>
                      `${line.productName ?? ''} ${qty(line.baseQuantity)} ${line.baseUnit ?? ''} (${line.sourceKindLabel}، بچ ${line.batchCode ?? '—'})`)
                      .join('؛ ')}</td>
                    <td>{money(purchaseReturn.status === 'Approved'
                      ? purchaseReturn.creditAmount
                      : purchaseReturn.totalCreditAmount)}</td>
                    <td>{purchaseReturn.statusLabel}
                      {purchaseReturn.decisionNotes
                        ? `: ${purchaseReturn.decisionNotes}` : ''}</td>
                    <td>
                      {purchaseReturn.status === 'PendingApproval'
                        && hasPermission('purchase-returns.approve') && (
                        <>
                          <button className="text-button"
                            onClick={() => decide(purchaseReturn, true)}>
                            تأیید بستانکاری
                          </button>
                          <button className="text-button"
                            onClick={() => decide(purchaseReturn, false)}>
                            رد بستانکاری
                          </button>
                        </>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
    </>
  )
}

// ---- صورت‌حساب تأمین‌کننده ----

type StatementEntry = {
  date: string; type: string; typeLabel: string; documentNumber: string
  description?: string | null; debit: number; credit: number
  runningBalance: number
}

export function StatementTab() {
  const [suppliers, setSuppliers] = useState<SupplierLite[]>([])
  const [supplierId, setSupplierId] = useState('')
  const [summary, setSummary] = useState<Payable | null>(null)
  const [entries, setEntries] = useState<StatementEntry[]>([])
  const [openInvoices, setOpenInvoices] = useState<OpenInvoice[]>([])
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const applyKeysRef = useRef<Record<number, string>>({})

  useEffect(() => {
    loadSuppliers().then(setSuppliers)
      .catch((err: Error) => setError(err.message))
  }, [])

  async function loadStatement(value: string) {
    setSupplierId(value)
    setSummary(null)
    setEntries([])
    setOpenInvoices([])
    if (!value) return
    setLoading(true); setError(''); setNotice('')
    try {
      const response = await apiFetch(`/api/v1/suppliers/${value}/statement`)
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت صورت‌حساب ناموفق بود.')
      setSummary(body.summary as Payable)
      setEntries(body.entries as StatementEntry[])
      if (hasPermission('purchase-invoices.view'))
        setOpenInvoices(await loadOpenInvoices(Number(value)))
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }

  async function applyCredit(invoice: OpenInvoice) {
    const isVariance = invoice.matchStatus === 'Variance'
    const reason = isVariance
      ? window.prompt(
        'اعمال بستانکاری روی فاکتور دارای مغایرت دلیل تأیید مدیر خرید/مالی می‌خواهد:')
      : null
    if (isVariance && (reason === null || !reason.trim())) {
      if (reason !== null)
        setError('دلیل تأیید پرداخت مغایرت الزامی است.')
      return
    }
    if (!applyKeysRef.current[invoice.id])
      applyKeysRef.current[invoice.id] = newKey('supplier-credit-apply')
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/suppliers/${supplierId}/apply-credit`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            purchaseInvoiceId: invoice.id,
            varianceApprovalReason: reason?.trim() || null,
            idempotencyKey: applyKeysRef.current[invoice.id],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'اعمال بستانکاری ناموفق بود.')
      delete applyKeysRef.current[invoice.id]
      setNotice(
        `بستانکاری روی فاکتور ${invoice.invoiceNumber} اعمال شد؛ مانده‌ی فاکتور ${money(body.amountRemaining)} تومان.`)
      await loadStatement(supplierId)
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      <form className="admin-form" onSubmit={e => e.preventDefault()}>
        <div className="admin-form-grid">
          <label>تأمین‌کننده
            <select value={supplierId}
              onChange={e => loadStatement(e.target.value)}>
              <option value="">انتخاب کنید…</option>
              {suppliers.map(supplier => (
                <option key={supplier.id} value={supplier.id}>
                  {supplier.code} — {supplier.name}
                </option>
              ))}
            </select>
          </label>
        </div>
      </form>
      {loading && <div className="admin-notice">در حال دریافت…</div>}
      {summary && (
        <>
          <div className="admin-notice">
            مانده‌ی بدهی: {money(summary.payableBalance)} تومان
            (فاکتورها {money(summary.totalInvoiced)}، سندهای برگشتی
            {' '}{money(summary.totalCreditNotes)}، بستانکاری برگشت‌ها
            {' '}{money(summary.totalReturnCredits)}، پرداخت‌ها
            {' '}{money(summary.totalPayments)} تومان)؛
            {' '}{money(summary.openInvoiceCount)} فاکتور باز به مانده‌ی
            {' '}{money(summary.openInvoiceAmount)} تومان، از آن
            {' '}{money(summary.overdueInvoiceCount)} سررسیدگذشته به مبلغ
            {' '}{money(summary.overdueAmount)} تومان؛
            پیش‌پرداخت/بستانکاری مصرف‌نشده:
            {' '}{money(summary.prepaymentBalance)} تومان.
          </div>
          {summary.prepaymentBalance > 0 && openInvoices.length > 0
            && hasPermission('supplier-payments.create') && (
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>فاکتور باز</th><th>سررسید</th><th>تطبیق</th>
                    <th>مانده</th><th></th>
                  </tr>
                </thead>
                <tbody>
                  {openInvoices.map(invoice => (
                    <tr key={invoice.id}>
                      <td>{invoice.invoiceNumber}</td>
                      <td>{dateLabel(invoice.dueDate)}
                        {invoice.isOverdue ? ' — سررسیدگذشته' : ''}</td>
                      <td>{invoice.matchStatusLabel}</td>
                      <td>{money(invoice.amountRemaining)}</td>
                      <td>
                        <button className="text-button"
                          onClick={() => applyCredit(invoice)}>
                          اعمال بستانکاری مصرف‌نشده
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {entries.length === 0
            ? <div className="empty-state">
                سندی برای این تأمین‌کننده ثبت نشده است.
              </div>
            : (
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th>تاریخ</th><th>نوع سند</th><th>شماره</th>
                      <th>شرح</th><th>بدهکار</th><th>بستانکار</th>
                      <th>مانده‌ی جاری</th>
                    </tr>
                  </thead>
                  <tbody>
                    {entries.map((entry, index) => (
                      <tr key={index}>
                        <td>{dateLabel(entry.date)}</td>
                        <td>{entry.typeLabel}</td>
                        <td>{entry.documentNumber}</td>
                        <td>{entry.description ?? '—'}</td>
                        <td>{entry.debit ? money(entry.debit) : '—'}</td>
                        <td>{entry.credit ? money(entry.credit) : '—'}</td>
                        <td>{money(entry.runningBalance)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
        </>
      )}
    </>
  )
}

// ---- پیشنهاد سفارش مجدد ----

type ReorderItem = {
  productId: number; productCode: string; productName: string
  baseUnit: string; warehouseName: string
  physicalQuantity: number; reservedQuantity: number
  expiredQuantity: number; availableQuantity: number
  minimumQuantity: number; shortageQuantity: number
  suggestedQuantity: number
  lastSupplierCode?: string | null; lastSupplierName?: string | null
  lastBaseUnitCost?: number | null; lastSourceNumber?: string | null
  lastSourceDate?: string | null; estimatedCost?: number | null
}

export function ReorderTab() {
  const [items, setItems] = useState<ReorderItem[]>([])
  const [coverFactor, setCoverFactor] = useState('2')
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  async function load(factor: string) {
    setLoading(true); setError('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-orders/reorder-suggestions?coverFactor=${encodeURIComponent(factor)}`)
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'دریافت پیشنهاد سفارش ناموفق بود.')
      setItems(body.items as ReorderItem[])
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    load('2')
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  return (
    <>
      {error && <div className="auth-error" role="alert">{error}</div>}
      <form className="admin-form"
        onSubmit={e => { e.preventDefault(); load(coverFactor) }}>
        <div className="admin-form-grid">
          <label>ضریب پوشش حداقل موجودی (۱ تا ۱۰)
            <input type="number" min="1" max="10" step="any"
              value={coverFactor}
              onChange={e => setCoverFactor(e.target.value)} />
          </label>
        </div>
        <div className="admin-actions">
          <button className="primary-button" disabled={loading}>
            محاسبه‌ی پیشنهاد
          </button>
        </div>
        <div className="admin-notice">
          پیشنهاد فقط‌خواندنی است و سفارش خریدی خودکار ساخته نمی‌شود؛
          موجودی قابل فروش یعنی فیزیکی منهای رزروشده و بدون بچ منقضی در
          انبار اصلی.
        </div>
      </form>
      {loading && <div className="admin-notice">در حال دریافت…</div>}
      {items.length === 0 && !loading
        ? <div className="empty-state">
            کالایی به حداقل موجودی نرسیده است.
          </div>
        : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>کالا</th><th>انبار</th><th>فیزیکی</th>
                  <th>رزروشده</th><th>منقضی</th><th>قابل فروش</th>
                  <th>حداقل</th><th>کسری</th><th>مقدار پیشنهادی</th>
                  <th>آخرین تأمین‌کننده</th><th>آخرین بها</th>
                  <th>برآورد مبلغ</th>
                </tr>
              </thead>
              <tbody>
                {items.map(item => (
                  <tr key={`${item.warehouseName}-${item.productId}`}>
                    <td>{item.productCode} — {item.productName}</td>
                    <td>{item.warehouseName}</td>
                    <td>{qty(item.physicalQuantity)} {item.baseUnit}</td>
                    <td>{qty(item.reservedQuantity)}</td>
                    <td>{qty(item.expiredQuantity)}</td>
                    <td>{qty(item.availableQuantity)}</td>
                    <td>{qty(item.minimumQuantity)}</td>
                    <td>{qty(item.shortageQuantity)}</td>
                    <td>{qty(item.suggestedQuantity)} {item.baseUnit}</td>
                    <td>{item.lastSupplierName
                      ? `${item.lastSupplierCode} — ${item.lastSupplierName}`
                      : '—'}</td>
                    <td>{item.lastBaseUnitCost == null
                      ? '—' : `${money(item.lastBaseUnitCost)} تومان`}</td>
                    <td>{item.estimatedCost == null
                      ? '—' : `${money(item.estimatedCost)} تومان`}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
    </>
  )
}
